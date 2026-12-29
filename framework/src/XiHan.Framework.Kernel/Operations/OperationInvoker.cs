// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Operations;

/// <summary>
/// <see cref="IOperationInvoker"/> 的内核实现
/// </summary>
/// <remarks>
/// 按登记表找到描述，经 <see cref="App.InvokeAsync"/> 走完整管道，或在当前调用里直接执行；成功的响应先经 <see cref="IOperationResponseFilter"/> 过滤再写进上下文（ADR-0061）。
/// XGI 入口写不出响应时记一条错误日志（ADR-0329）；经完整管道时在 Observe 阶段定结果之前编码，写不出时 Span 与指标记失败（<see cref="OperationCall"/>，ADR-0341）
/// </remarks>
internal sealed partial class OperationInvoker : IOperationInvoker
{
    /// <summary>
    /// 应用
    /// </summary>
    /// <remarks>
    /// 提供完整管道
    /// </remarks>
    private readonly App _app;

    /// <summary>
    /// 操作登记表
    /// </summary>
    private readonly OperationRegistry _registry;

    /// <summary>
    /// 是否登记了响应过滤器
    /// </summary>
    /// <remarks>
    /// 没有时不解析、不分配
    /// </remarks>
    private readonly bool _filtered;

    /// <summary>
    /// 调用器的日志器
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建调用器
    /// </summary>
    /// <param name="app">应用，调用经它进入管道</param>
    /// <param name="registry">操作登记表</param>
    /// <param name="services">服务提供者</param>
    /// <param name="loggerFactory">日志工厂</param>
    public OperationInvoker(App app, OperationRegistry registry, IServiceProvider services, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        // 启动时查一次有没有登记过滤器，没有就省去每次调用的解析；容器答不出来时当作有
        _filtered = services.GetService<IServiceProviderIsService>()?.IsService(typeof(IOperationResponseFilter)) ?? true;
        _logger = (loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory))).CreateLogger<OperationInvoker>();
    }

    /// <inheritdoc />
    public async ValueTask<OperationResponse> InvokeAsync(InvocationContext context, OperationRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        // 操作没有登记：不进入管道，直接返回找不到
        if (!_registry.Find(request.Id).TryGetValue(out var descriptor))
        {
            return OperationResponse.Failure(Unknown(request.Id));
        }

        // 描述与载荷在管道开始前进入上下文：Authorize 阶段按契约判定，Validate 阶段按 Schema 校验载荷并解码；
        // 上下文用过的话先清掉前一个操作的请求，否则 Validate 当成已解码、执行的是前一个的请求
        context.BeginOperation(descriptor);
        context.SetOperationPayload(request.Payload);

        // 处理器是这次调用的 HandleAsync：Observe 阶段的内置中间件据此在定结果之前编码响应（ADR-0341）
        var call = new OperationCall(this, descriptor, request);
        var outcome = await _app.InvokeAsync(context, call.HandleAsync).ConfigureAwait(false);
        return call.Complete(context, outcome);
    }

    /// <inheritdoc />
    public async ValueTask<OperationResponse> ExecuteAsync(InvocationContext context, OperationRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        // 操作没有登记：同时写进上下文，外层的中间件看得到失败
        if (!_registry.Find(request.Id).TryGetValue(out var descriptor))
        {
            var unknown = Unknown(request.Id);
            context.SetOutcome(unknown);
            return OperationResponse.Failure(unknown);
        }

        // 这次调用自己的操作（宿主端点）：请求已由 Validate 阶段解码，响应留在上下文里给外层的中间件
        if (context.IsOperationPending(descriptor))
        {
            await DispatchAsync(context, descriptor, request.Payload).ConfigureAwait(false);
            return ToResponse(context, descriptor, context.FindOutcome().ValueOr(Result.Success()));
        }

        // 在别的操作或非操作调用里另外执行一个：换上它自己的载荷
        var outer = context.CaptureOperation();
        context.BeginOperation(descriptor);
        context.SetOperationPayload(request.Payload);
        try
        {
            await DispatchAsync(context, descriptor, request.Payload).ConfigureAwait(false);
            return ToResponse(context, descriptor, context.FindOutcome().ValueOr(Result.Success()));
        }
        finally
        {
            EndNested(context, outer);
        }
    }

    /// <inheritdoc />
    public async ValueTask<Result<TResponse>> InvokeAsync<TRequest, TResponse>(InvocationContext context, string operationId, TRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        // 操作没登记或类型参数与登记的不符：不进入管道
        if (!TryResolveTyped<TRequest, TResponse>(operationId, out var descriptor, out var error))
        {
            return error;
        }

        // 类型化调用没有载荷：请求对象先进上下文，Validate 阶段按序列化元数据编码一次再校验；
        // 上下文用过的话先清掉前一个操作的载荷，否则 Validate 校验的是它而不是这个对象
        context.BeginOperation(descriptor);
        context.SetOperationRequest(request);
        var outcome = await _app.InvokeAsync(context, ctx => ExecuteTypedAsync(ctx, descriptor, request)).ConfigureAwait(false);
        return ToTypedResult<TResponse>(context, descriptor, outcome);
    }

    /// <inheritdoc />
    public async ValueTask<Result<TResponse>> ExecuteAsync<TRequest, TResponse>(InvocationContext context, string operationId, TRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        // 操作没登记或类型参数与登记的不符：同时写进上下文
        if (!TryResolveTyped<TRequest, TResponse>(operationId, out var descriptor, out var error))
        {
            context.SetOutcome(error);
            return error;
        }

        // 这次调用自己的操作：响应留在上下文里给外层的中间件
        if (context.IsOperationPending(descriptor))
        {
            await ExecuteTypedAsync(context, descriptor, request).ConfigureAwait(false);
            return ToTypedResult<TResponse>(context, descriptor, context.FindOutcome().ValueOr(Result.Success()));
        }

        // 在别的操作或非操作调用里另外执行一个：换上它自己的请求
        var outer = context.CaptureOperation();
        context.BeginOperation(descriptor);
        context.SetOperationRequest(request);
        try
        {
            await ExecuteTypedAsync(context, descriptor, request).ConfigureAwait(false);
            return ToTypedResult<TResponse>(context, descriptor, context.FindOutcome().ValueOr(Result.Success()));
        }
        finally
        {
            EndNested(context, outer);
        }
    }

    /// <summary>
    /// 结束一次另外执行的操作
    /// </summary>
    /// <remarks>
    /// 外层是操作时放回它的状态：外层的中间件在处理器之后还要用，如幂等记录的操作与响应、审计的动作、HTTP 的成功状态码。外层不是操作时留下这一个，审计照它记动作
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="outer">外层操作的状态；外层不是操作时为 <see langword="null"/></param>
    private static void EndNested(InvocationContext context, OperationState? outer)
    {
        // 外层是操作：放回它的描述、载荷、请求与响应
        if (outer is { } state)
        {
            context.RestoreOperation(state);
            return;
        }

        context.SetOperationProgress(OperationProgress.Detached);
    }

    /// <summary>
    /// Handle 阶段的终点
    /// </summary>
    /// <remarks>
    /// Validate 阶段已解码的请求直接执行，否则（没有内置中间件或直接 ExecuteAsync）在这里解码；把结果与响应对象写进上下文
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="payload">原始载荷，只在请求还没解码时使用</param>
    internal async ValueTask DispatchAsync(InvocationContext context, OperationDescriptor descriptor, ReadOnlyMemory<byte> payload)
    {
        // Validate 阶段没有解码过：在这里解码
        if (!context.FindOperationRequest().TryGetValue(out var request))
        {
            var decoded = descriptor.DecodeRequest(payload);
            // 载荷不合法：以解码错误结束，不执行操作
            if (!decoded.TryGetValue(out request))
            {
                context.SetOutcome(decoded.Error!);
                return;
            }

            context.SetOperationRequest(request);
        }

        await ExecuteTypedAsync(context, descriptor, request).ConfigureAwait(false);
    }

    /// <summary>
    /// 执行已解码的请求并记录结果
    /// </summary>
    /// <remarks>
    /// 成功时响应对象经过滤器后进上下文，失败时错误成为调用结果
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="request">解码后的请求对象</param>
    private async ValueTask ExecuteTypedAsync(InvocationContext context, OperationDescriptor descriptor, object request)
    {
        // 从这里起上下文里的请求已经用掉：处理器或外层的中间件再执行操作都是另外一个
        context.SetOperationProgress(OperationProgress.Running);
        Result<object> result;
        try
        {
            result = await descriptor.ExecuteAsync(context, request).ConfigureAwait(false);
        }
        finally
        {
            context.SetOperationProgress(OperationProgress.Completed);
        }

        // 操作成功：响应先过滤再记录；操作失败：把它的错误作为调用结果
        if (result.TryGetValue(out var response))
        {
            // 没有登记过滤器时跳过，不为此解析服务
            if (_filtered)
            {
                response = await FilterAsync(context, descriptor, response).ConfigureAwait(false);
            }

            context.SetOperationResponse(response);
            context.SetOutcome(Result.Success());
        }
        else
        {
            context.SetOutcome(result.Error!);
        }
    }

    /// <summary>
    /// 按登记顺序经过调用作用域里的全部响应过滤器
    /// </summary>
    /// <remarks>
    /// 过滤器返回的不是响应类型的实例时抛出 <see cref="InvalidOperationException"/>，由 Observe 阶段翻译为意外错误
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="response">操作返回的响应对象</param>
    /// <returns>经过全部过滤器之后的响应对象</returns>
    private static async ValueTask<object> FilterAsync(InvocationContext context, OperationDescriptor descriptor, object response)
    {
        // 前一个过滤器的输出是后一个的输入，每一步都核对类型
        foreach (var filter in context.Services.GetServices<IOperationResponseFilter>())
        {
            var filtered = await filter.FilterAsync(context, descriptor, response).ConfigureAwait(false);
            response = descriptor.ResponseType.IsInstanceOfType(filtered)
                ? filtered
                : throw new InvalidOperationException($"Response filter '{filter.GetType().FullName}' returned '{filtered?.GetType().FullName ?? "null"}' for operation '{descriptor.Contract.Id}', but the response type is '{descriptor.ResponseType.FullName}'.");
        }

        return response;
    }

    /// <summary>
    /// 按类型参数校验描述：请求与响应类型必须与登记的一致
    /// </summary>
    /// <typeparam name="TRequest">调用方给的请求类型</typeparam>
    /// <typeparam name="TResponse">调用方给的响应类型</typeparam>
    /// <param name="operationId">操作 ID</param>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="error">返回假时的错误；返回真时没有意义</param>
    /// <returns>操作已登记且类型一致为真</returns>
    private bool TryResolveTyped<TRequest, TResponse>(string operationId, out OperationDescriptor descriptor, out Error error)
    {
        ArgumentNullException.ThrowIfNull(operationId);
        // 操作没有登记：给出找不到的错误
        if (!_registry.Find(operationId).TryGetValue(out var found))
        {
            descriptor = null!;
            error = Unknown(operationId);
            return false;
        }

        descriptor = found;
        if (found.RequestType != typeof(TRequest) || found.ResponseType != typeof(TResponse))
        {
            // 只带操作 ID：类型名是实现语言的，各语言写不出同样的参数（RFC-0011「错误码」，ADR-0236）
            error = new Error(KernelErrors.OperationTypeMismatch, KernelMessages.OperationTypeMismatch, MessageArguments.Of(("id", operationId)));
            return false;
        }

        error = null!;
        return true;
    }

    /// <summary>
    /// 把调用结果与上下文里的响应对象组装成 XGI 响应
    /// </summary>
    /// <remarks>
    /// 结果是成功且有响应对象时编码；写不出时记一条日志，把上下文里的结果换成 <see cref="KernelErrors.Unexpected"/> 并交出它
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="outcome">管道的结果</param>
    /// <returns>操作的响应：结果与编码后的响应载荷</returns>
    internal OperationResponse ToResponse(InvocationContext context, OperationDescriptor descriptor, Result outcome)
    {
        // 管道可能在到达 Handle 之前就以失败结束（鉴权、校验、超时），此时没有响应对象
        if (outcome.IsFailure || !context.FindOperationResponse().TryGetValue(out var response))
        {
            return new OperationResponse { Outcome = outcome };
        }

        ReadOnlyMemory<byte> payload;
        try
        {
            payload = descriptor.EncodeResponse(response);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 响应写不出（如浮点成员是 NaN）与处理器抛出异常一样按未处理的异常结束，不抛给调用方（RFC-0011 规则 5，ADR-0236）；
            // 编码在其余中间件之后，它们看到的仍是成功，Observe 阶段随后照换过的结果记 Span 与指标（ADR-0341）
            var failure = Error.Unexpected(KernelErrors.Unexpected, KernelMessages.UnhandledException, null, exception is FrameworkException framework ? framework.ToError() : null);
            // 异常不经 Observe 阶段的异常翻译，它不会为此记日志：这里记一条，只带操作 ID、调用与错误码，不带响应的内容（ADR-0329）
            LogUnwritableResponse(_logger, exception, descriptor.Id, context.TraceId, failure.Code);
            context.SetOutcome(failure);
            return OperationResponse.Failure(failure);
        }

        return new OperationResponse { Outcome = outcome, Payload = payload };
    }

    /// <summary>
    /// 把调用结果与上下文里的响应对象转成类型化结果
    /// </summary>
    /// <typeparam name="TResponse">调用方给的响应类型</typeparam>
    /// <param name="context">调用上下文</param>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="outcome">管道的结果</param>
    /// <returns>成功时为响应对象，失败时为错误</returns>
    private static Result<TResponse> ToTypedResult<TResponse>(InvocationContext context, OperationDescriptor descriptor, Result outcome)
    {
        // 调用失败：原样交出错误
        if (outcome.IsFailure)
        {
            return outcome.Error!;
        }

        // 成功却没有响应对象：管道里有环节没执行操作就报告了成功，按意外错误处理
        return context.FindOperationResponse().TryGetValue(out var response) && response is TResponse typed
            ? Result.Success(typed)
            : Result.Failure<TResponse>(Error.Unexpected(KernelErrors.Unexpected, KernelMessages.OperationNoResponse, details: MessageArguments.Of(("id", descriptor.Id))));
    }

    /// <summary>
    /// 记录 XGI 入口写不出的响应
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="operation">操作 ID</param>
    /// <param name="traceId">调用的 trace-id</param>
    /// <param name="code">换成的错误码</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The response of operation '{Operation}' could not be written; invocation '{TraceId}' ends with '{Code}'.")]
    private static partial void LogUnwritableResponse(ILogger logger, Exception exception, string operation, string traceId, string code);

    /// <summary>
    /// 未登记操作的错误
    /// </summary>
    /// <param name="operationId">操作 ID</param>
    /// <returns>找不到操作的错误，带操作 ID</returns>
    private static Error Unknown(string operationId)
        => Error.NotFound(KernelErrors.UnknownOperation, KernelMessages.UnknownOperation, MessageArguments.Of(("id", operationId)));
}
