// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Grpc.Methods;

namespace XiHan.Framework.Protocols.Grpc.Services;

/// <summary>
/// 映射 gRPC 端点
/// </summary>
/// <remarks>
/// 操作表里的每个操作一个一元方法（<c>/{package}.{Service}/{Method}</c>），以及发布生成的 <c>.proto</c> 文本的端点。需要 HTTP/2 的监听端点（明文 h2c 时 Kestrel 该端点的 <c>Protocols</c> 须为 <c>Http2</c>）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class OperationGrpcEndpointRouteBuilderExtensions
{
    /// <summary>
    /// 映射全部暴露给 gRPC 的操作
    /// </summary>
    /// <remarks>
    /// 需要 <see cref="GrpcProtocolFeature"/> 已装配。本节点没有 <see cref="NodeRoles.Http"/> 角色时不映射，返回不含端点的路由组（RFC-0002「节点角色」，ADR-0370）
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <returns>端点约定构建器，可继续加授权等约定</returns>
    public static IEndpointConventionBuilder MapXiHanGrpc(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        _ = endpoints.ServiceProvider.GetService<GrpcOperationTable>()
            ?? throw new FrameworkException(KernelErrors.InvalidAppState, "MapXiHanGrpc() requires the gRPC protocol feature; add UseFeature<GrpcProtocolFeature>() to the application.");
        // 装配错误在每个节点上都报出，之后才看角色：没有 http 角色的节点返回空的路由组
        if (!endpoints.ServiceProvider.GetRequiredService<NodeRoles>().Has(NodeRoles.Http))
        {
            return endpoints.MapGroup(string.Empty);
        }

        return endpoints.MapGrpcService<OperationsGrpcService>();
    }

    /// <summary>
    /// 映射 <c>.proto</c> 文本端点（<c>text/plain</c>），不经过内核管道
    /// </summary>
    /// <remarks>
    /// 供客户端用 protoc / grpcurl 生成或调用。本节点没有 <see cref="NodeRoles.Http"/> 角色时不映射，返回不含端点的路由组
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <param name="pattern">端点的路径</param>
    /// <returns>端点约定构建器，可继续加授权等约定</returns>
    public static IEndpointConventionBuilder MapXiHanProto(this IEndpointRouteBuilder endpoints, string pattern = "/operations.proto")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        var table = endpoints.ServiceProvider.GetService<GrpcOperationTable>()
            ?? throw new FrameworkException(KernelErrors.InvalidAppState, "MapXiHanProto() requires the gRPC protocol feature; add UseFeature<GrpcProtocolFeature>() to the application.");
        // 没有 http 角色的节点不对外提供端点，返回空的路由组
        if (!endpoints.ServiceProvider.GetRequiredService<NodeRoles>().Has(NodeRoles.Http))
        {
            return endpoints.MapGroup(string.Empty);
        }

        // 文本在启动后不再变，编码一次反复使用
        var proto = Encoding.UTF8.GetBytes(table.Proto);

        return PipelineBypassMetadata.BypassXiHanPipeline(endpoints.MapGet(pattern, async httpContext =>
        {
            httpContext.Response.ContentType = "text/plain; charset=utf-8";
            await httpContext.Response.Body.WriteAsync(proto, httpContext.RequestAborted).ConfigureAwait(false);
        }));
    }
}
