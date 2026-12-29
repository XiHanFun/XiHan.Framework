// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Http.Routing;

/// <summary>
/// 把登记表里暴露给 HTTP 的操作映射为端点
/// </summary>
/// <remarks>
/// 路由按操作 ID 推导或由选项覆盖，端点元数据携带 <see cref="OperationDescriptor"/> 与 <see cref="OperationPayloadBinder"/>（<c>UseXiHan()</c> 据此在进入管道前把描述放入上下文并把路由值、请求体与查询串绑定为 XGI 载荷，Authorize 阶段按契约判定、Validate 阶段按 Schema 校验并解码），端点内只在当前调用里执行；成功的响应编码后留给 <c>UseXiHan()</c> 在管道结束之后写出，失败结果留在上下文，由 <c>UseXiHan()</c> 写成 Problem Details（ADR-0375）。必须放在 <c>UseXiHan()</c> 之后
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class OperationEndpointRouteBuilderExtensions
{
    /// <summary>
    /// 映射全部暴露给 HTTP 且非 <see cref="Stability.Internal"/> 的操作
    /// </summary>
    /// <remarks>
    /// 端点随登记表变化（ADR-0251）：此后登记的操作（插件运行期加载）立即有路由，撤回的随即没有，请求按宿主对未匹配地址的处理答复；已经在执行的请求照常完成。加在返回值上的约定（授权、限流、CORS、标签、过滤器）作用于每个操作端点，此后出现的也一样，与其他 <c>MapXiHan*</c> 一样（ADR-0144）。授权约定与各操作契约的权限叠加判定，不顶替它（ADR-0174）
    /// 映射时同时挂上路由的整组核对：此后登记的一组与已登记的、组内各项之间得到同一条路由，整组不登记，登记返回 <see cref="HttpErrors.DuplicateRoute"/>
    /// 本节点没有 <see cref="NodeRoles.Http"/> 角色时不映射任何操作端点，返回不含端点的路由组；路由的整组核对照样挂上（RFC-0002「节点角色」，ADR-0370）
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <returns>这组操作端点的约定构建器</returns>
    /// <exception cref="FrameworkException">映射时已登记的两个操作得到同一条路由（<see cref="HttpErrors.DuplicateRoute"/>）</exception>
    public static IEndpointConventionBuilder MapXiHanOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var registry = endpoints.ServiceProvider.GetRequiredService<OperationRegistry>();
        var options = endpoints.ServiceProvider.GetService<HttpProtocolOptions>() ?? new HttpProtocolOptions();
        // 同一方法 + 模板只能有一个操作：无 id 的 get 与 list 都是 GET /{resource}。已登记的在映射时报出来，此后登记的在登记时整组被拒，都不留给路由匹配时的 500
        if (registry.EnforceAdditions((existing, added) => OperationEndpointDataSource.RouteConflictOf(options, existing, added)) is { } conflict)
        {
            throw new FrameworkException(HttpErrors.DuplicateRoute, $"Operations '{conflict.Details?["existing"]}' and '{conflict.Details?["id"]}' derive the same HTTP route '{conflict.Details?["route"]}'. Set 'HttpRoute' on one of them, or override it via 'XiHan:Protocols:Http:Routes'.");
        }

        // 路由冲突在每个节点上同样报出、同样拒绝此后的登记（各节点的登记表一致）；只是没有 http 角色的节点不映射，返回空的路由组
        if (!endpoints.ServiceProvider.GetRequiredService<NodeRoles>().Has(NodeRoles.Http))
        {
            return endpoints.MapGroup(string.Empty);
        }

        // 写出方式挂在元数据上：UseXiHan() 在管道结束之后用它写出端点放下的响应，Idempotency 阶段回放（端点没有执行）时写出首次调用的同样的状态码与正文
        var source = new OperationEndpointDataSource(registry, options, endpoints.ServiceProvider, HandleAsync, BinderOf, WriteResponseAsync);
        endpoints.DataSources.Add(source);
        return source.Conventions;
    }

    /// <summary>
    /// 一个操作的绑定委托
    /// </summary>
    /// <remarks>
    /// 挂在端点元数据上：<c>UseXiHan()</c> 把它包成载荷来源，Validate 阶段（Authorize 之后）才读请求体（ADR-0176）
    /// </remarks>
    /// <param name="descriptor">操作描述符</param>
    /// <returns>从请求读出操作载荷的委托</returns>
    private static OperationPayloadBinder BinderOf(OperationDescriptor descriptor)
        => (httpContext, cancellationToken) => OperationRequestBinder.BindAsync(httpContext, descriptor, cancellationToken);

    /// <summary>
    /// 端点处理
    /// </summary>
    /// <remarks>
    /// 用 Validate 阶段读好的载荷在当前调用里执行操作（已解码时直接执行）；关掉内置中间件、没有 Validate 阶段时在这里读。
    /// 成功时只把编码好的响应交给宿主，由 <c>UseXiHan()</c> 在 Transaction 阶段提交之后写出；失败把结果留给宿主（ADR-0375）
    /// </remarks>
    /// <param name="httpContext">当前请求</param>
    /// <param name="descriptor">操作描述符</param>
    private static async Task HandleAsync(HttpContext httpContext, OperationDescriptor descriptor)
    {
        // 没有调用上下文说明 UseXiHan() 没有先执行：宿主装配错误，不是调用方的错
        if (!httpContext.FindXiHanContext().TryGetValue(out var context))
        {
            throw new FrameworkException(KernelErrors.InvalidAppState, "Operation endpoints require UseXiHan() to run after routing and before the endpoint executes; the invocation context is missing.");
        }

        // 通常 Validate 阶段已经读过；没有 Validate 阶段时在这里读（ADR-0176）
        var resolved = await context.ResolveOperationPayloadAsync().ConfigureAwait(false);
        if (!resolved.TryGetValue(out var found))
        {
            // 结果留在上下文里，UseXiHan() 写成 Problem Details
            context.SetOutcome(resolved.Error!);
            return;
        }

        // 没有失败却也没有载荷：绑定委托没被挂上，同样是宿主装配错误
        if (!found.TryGetValue(out var bytes))
        {
            throw new FrameworkException(KernelErrors.InvalidAppState, $"Operation endpoint '{descriptor.Id}' has no payload source; UseXiHan() must run after routing and before the endpoint executes, so the payload binder is attached to the invocation.");
        }

        // 载荷已备好，在当前调用里执行操作
        var invoker = httpContext.RequestServices.GetRequiredService<IOperationInvoker>();
        var response = await invoker.ExecuteAsync(context, new OperationRequest(descriptor.Id, bytes)).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            // 结果已在上下文里，UseXiHan() 在响应未开始时写成 Problem Details
            return;
        }

        // 这里还在 Handle 阶段，Transaction 阶段的派发与提交在其后：响应一旦开始写出就改不了状态码，提交失败时调用方会收到成功，
        // 所以只放下编码好的正文，等管道结束、调用仍是成功时由 UseXiHan() 写出（ADR-0375）
        PendingOperationResponse.Hold(context, response.Payload);
    }

    /// <summary>
    /// 写出成功响应
    /// </summary>
    /// <remarks>
    /// 状态码按约定（<c>create</c> 为 201，其余 200），正文是响应的 JSON
    /// </remarks>
    /// <param name="httpContext">当前请求</param>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="payload">响应的 JSON 字节</param>
    /// <param name="cancellationToken">取消令牌</param>
    private static async Task WriteResponseAsync(HttpContext httpContext, OperationDescriptor descriptor, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        httpContext.Response.StatusCode = HttpRouteConvention.SuccessStatusCode(descriptor.Contract);
        httpContext.Response.ContentType = "application/json; charset=utf-8";
        await httpContext.Response.Body.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
    }
}
