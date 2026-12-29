// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers;
using System.Text.Json;
using Grpc.AspNetCore.Server.Model;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Grpc.Proto;
using XiHan.Framework.Protocols.Grpc.Services;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authorization;

namespace XiHan.Framework.Protocols.Grpc.Methods;

/// <summary>
/// 把操作表绑定为 gRPC 一元方法
/// </summary>
/// <remarks>
/// 消息以字节数组进出，处理器里按 Schema 在 protobuf 与 JSON 之间转换，以请求头构造的调用上下文经 <see cref="IOperationInvoker.InvokeAsync(InvocationContext, OperationRequest)"/> 走完整内核管道；失败映射为 gRPC 状态，错误码与 trace-id 放在尾部元数据。端点带 <see cref="PipelineBypassMetadata"/>：响应完全由 gRPC 处理器写出，不经 <c>UseXiHan()</c> 的 Problem Details 回写
/// </remarks>
internal sealed class OperationMethodProvider : IServiceMethodProvider<OperationsGrpcService>
{
    /// <summary>
    /// 尾部元数据：框架错误码
    /// </summary>
    private const string ErrorCodeTrailer = "xihan-error-code";

    /// <summary>
    /// 尾部元数据：trace-id
    /// </summary>
    private const string TraceIdTrailer = "xihan-trace-id";

    /// <summary>
    /// 字节数组直通的编组器：protobuf 的编解码在处理器里按 Schema 完成
    /// </summary>
    private static readonly Marshaller<byte[]> _bytes = Marshallers.Create<byte[]>(static (bytes, context) => context.Complete(bytes), static context => context.PayloadAsNewBuffer());

    /// <summary>
    /// 操作表
    /// </summary>
    private readonly GrpcOperationTable _table;

    /// <summary>
    /// 应用
    /// </summary>
    /// <remarks>
    /// 提供服务状态
    /// </remarks>
    private readonly App _app;

    /// <summary>
    /// 操作调用器
    /// </summary>
    private readonly IOperationInvoker _invoker;

    /// <summary>
    /// 本地化器
    /// </summary>
    /// <remarks>
    /// 未装配本地化时为空，状态文案按进程默认区域
    /// </remarks>
    private readonly IMessageLocalizer? _localizer;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="table">暴露给 gRPC 的操作及其 protobuf 描述</param>
    /// <param name="app">应用，用来判断是否处于服务状态</param>
    /// <param name="invoker">操作调用器</param>
    /// <param name="localizer">消息本地化器；没有装配时为 <see langword="null"/>，失败文案用错误自带的消息</param>
    public OperationMethodProvider(GrpcOperationTable table, App app, IOperationInvoker invoker, IMessageLocalizer? localizer)
    {
        _table = table ?? throw new ArgumentNullException(nameof(table));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _invoker = invoker ?? throw new ArgumentNullException(nameof(invoker));
        _localizer = localizer;
    }

    /// <inheritdoc />
    public void OnServiceMethodDiscovery(ServiceMethodProviderContext<OperationsGrpcService> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 每个操作登记成一个一元方法，请求与响应都以原始字节交给处理器
        foreach (var operation in _table.Operations)
        {
            var method = new Method<byte[], byte[]>(MethodType.Unary, operation.Method.FullServiceName(_table.Package), operation.Method.Method, _bytes, _bytes);
            // 端点元数据带操作描述（供诊断与工具链），并绕过宿主管道：每次调用在处理器里以自己的上下文走完整管道，端点上的授权要求一并带进去（ADR-0175）
            context.AddUnaryMethod(method, [operation.Descriptor, PipelineBypassMetadata.SelfInvoking], (_, request, call) => InvokeAsync(operation, request, call));
        }
    }

    /// <summary>
    /// 处理一次一元调用
    /// </summary>
    /// <param name="operation">要调用的操作</param>
    /// <param name="request">请求消息的 protobuf 字节</param>
    /// <param name="call">gRPC 调用上下文</param>
    /// <returns>响应消息的 protobuf 字节；失败时抛出带状态码的 gRPC 异常</returns>
    private async Task<byte[]> InvokeAsync(GrpcOperation operation, byte[] request, ServerCallContext call)
    {
        // 第一步：从承载它的 HTTP/2 请求建出调用上下文，补上授权要求与来源
        var httpContext = call.GetHttpContext();
        var context = HttpInvocation.CreateContext(httpContext);
        // MapXiHanGrpc() 上的授权约定与契约的权限叠加判定，与 UseXiHan() 对 HTTP 端点的做法一致（ADR-0174、ADR-0175）
        if (httpContext.GetEndpoint() is { } endpoint)
        {
            foreach (var requirement in endpoint.Metadata.GetOrderedMetadata<AuthorizationRequirement>())
            {
                context.RequireAuthorization(requirement);
            }
        }
        // 协议与请求目标改记 gRPC 方法全名；远端地址与 User-Agent 沿用承载它的 HTTP/2 请求
        context.SetOrigin(context.FindOrigin().ValueOrThrow() with { Protocol = InvocationProtocols.Grpc, Target = call.Method });
        call.ResponseTrailers.Add(TraceIdTrailer, context.TraceId);

        // 未处于服务状态（启动中、停止中）不进管道，但与其他失败一样带错误码与 trace-id 尾部元数据、文案按 accept-language 翻译
        if (!_app.State.IsServing())
        {
            throw Fail(call, context, Error.Unavailable(KernelErrors.NotServing, KernelMessages.NotServing, MessageArguments.Of(("state", _app.State.ToString()))));
        }

        // 第二步：按 Schema 把 protobuf 请求解码成 JSON
        var json = new ArrayBufferWriter<byte>();
        try
        {
            using var writer = new Utf8JsonWriter(json);
            ProtoDecoder.Decode(operation.Request, request, writer);
        }
        catch (ProtoException exception)
        {
            // 字节不是合法的消息或与 Schema 不符：调用方的错误，按校验失败返回
            throw Fail(call, context, Error.Validation(GrpcErrors.RequestMalformed, GrpcMessages.RequestMalformed, MessageArguments.Of(("operation", operation.Descriptor.Id), ("reason", exception.Message))));
        }

        // 第三步：以 JSON 请求走完整管道
        var response = await _invoker.InvokeAsync(context, new OperationRequest(operation.Descriptor.Id, json.WrittenMemory)).ConfigureAwait(false);
        // 操作返回失败：换成对应的 gRPC 状态码
        if (!response.IsSuccess)
        {
            throw Fail(call, context, response.Error!);
        }

        // 操作没有响应内容：空字节就是合法的空消息
        if (response.Payload.Length == 0)
        {
            return [];
        }

        // 第四步：把 JSON 响应按 Schema 编码回 protobuf
        try
        {
            using var document = JsonDocument.Parse(response.Payload);
            var output = new ArrayBufferWriter<byte>();
            ProtoEncoder.Encode(operation.Response, document.RootElement, output);
            return output.WrittenMemory.ToArray();
        }
        catch (ProtoException exception)
        {
            // 响应与 Schema 不符是服务端的编程错误：Internal，不把细节暴露给调用方，原因留在错误详情里供日志
            throw Fail(call, context, Error.Unexpected(GrpcErrors.ResponseUnencodable, GrpcMessages.ResponseUnencodable, details: MessageArguments.Of(("operation", operation.Descriptor.Id), ("reason", exception.Message))));
        }
    }

    /// <summary>
    /// 把失败结果翻译为 gRPC 异常
    /// </summary>
    /// <remarks>
    /// 状态码按错误 KIND，文案按调用方区域，错误码进尾部元数据
    /// </remarks>
    /// <param name="call">gRPC 调用上下文，错误码写进它的尾部元数据</param>
    /// <param name="context">调用上下文</param>
    /// <param name="error">失败的原因</param>
    /// <returns>可直接抛出的 gRPC 异常</returns>
    private RpcException Fail(ServerCallContext call, InvocationContext context, Error error)
    {
        var detail = _localizer is not null ? _localizer.Localize(error, context) : error.Message;
        call.ResponseTrailers.Add(ErrorCodeTrailer, error.Code);
        return new RpcException(new Status(GrpcStatusMapping.StatusCodeFor(error), detail));
    }
}
