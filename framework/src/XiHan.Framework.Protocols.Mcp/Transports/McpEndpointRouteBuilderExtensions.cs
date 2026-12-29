// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Mcp.Server;

namespace XiHan.Framework.Protocols.Mcp.Transports;

/// <summary>
/// MCP 的 Streamable HTTP 传输端点
/// </summary>
/// <remarks>
/// 一个 <c>POST</c> 端点收 JSON-RPC 消息，答复以 <c>application/json</c> 返回（不开 SSE 流，不建会话；<c>GET</c> / <c>DELETE</c> 为 405）。端点经过 <c>UseXiHan()</c> 的内核管道：请求的凭据先在外层认证（凭据无效时整个请求以 401 Problem Details 拒绝），每个 <c>tools/call</c> 再以自己的作用域与上下文经完整管道执行。必须放在 <c>UseXiHan()</c> 之后
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class McpEndpointRouteBuilderExtensions
{
    /// <summary>
    /// 映射 MCP 端点
    /// </summary>
    /// <remarks>
    /// 需要 <see cref="McpProtocolFeature"/> 已装配。本节点没有 <see cref="NodeRoles.Http"/> 角色时不映射，返回不含端点的路由组（RFC-0002「节点角色」，ADR-0370）
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <param name="pattern">端点的路径</param>
    /// <returns>端点约定构建器，可继续加授权等约定</returns>
    public static IEndpointConventionBuilder MapXiHanMcp(this IEndpointRouteBuilder endpoints, string pattern = "/mcp")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        var server = endpoints.ServiceProvider.GetService<McpServer>()
            ?? throw new FrameworkException(KernelErrors.InvalidAppState, "MapXiHanMcp() requires the MCP protocol feature; add UseFeature<McpProtocolFeature>() to the application.");
        var options = endpoints.ServiceProvider.GetRequiredService<McpProtocolOptions>();
        // 装配错误在每个节点上都报出，之后才看角色：没有 http 角色的节点返回空的路由组
        if (!endpoints.ServiceProvider.GetRequiredService<NodeRoles>().Has(NodeRoles.Http))
        {
            return endpoints.MapGroup(string.Empty);
        }

        // 每个 tools/call 另起内层调用：幂等键交给它，外层请求不去重（ADR-0205）
        return InnerInvocationsMetadata.HandsIdempotencyToInnerInvocations(endpoints.MapPost(pattern, httpContext => HandleAsync(httpContext, server, options)).WithName("xihan.protocols.mcp"));
    }

    /// <summary>
    /// 端点处理
    /// </summary>
    /// <remarks>
    /// 先做入口校验（源、内容类型、请求体大小，ADR-0199），再校验协议版本头，读请求体，交给服务端；通知回 202，不合法的消息回 400，其余 200
    /// </remarks>
    /// <param name="httpContext">当前请求</param>
    /// <param name="server">MCP 服务端</param>
    /// <param name="options">MCP 协议的选项</param>
    private static async Task HandleAsync(HttpContext httpContext, McpServer server, McpProtocolOptions options)
    {
        // 没有调用上下文说明 UseXiHan() 没有先执行：宿主装配错误，不是调用方的错
        if (!httpContext.FindXiHanContext().TryGetValue(out var context))
        {
            throw new FrameworkException(KernelErrors.InvalidAppState, "The MCP endpoint requires UseXiHan() to run after routing and before the endpoint executes; the invocation context is missing.");
        }

        // 源先于一切：浏览器里的网页借 DNS 重绑定能把请求发到本机端口，带着别处的 Origin，规范要求服务端拒绝（403）
        var origin = httpContext.Request.Headers.Origin;
        if (origin.Count > 0 && !options.IsAllowedOrigin(origin.ToString()))
        {
            await WriteAsync(httpContext, StatusCodes.Status403Forbidden, McpServer.TransportErrorReply(McpErrors.OriginDenied, McpMessages.OriginDenied.L(("origin", origin.ToString()))), context.CancellationToken).ConfigureAwait(false);
            return;
        }

        // 只收 JSON：text/plain 与表单是浏览器不经预检就能跨站发出的简单请求
        var contentType = httpContext.Request.ContentType;
        if (!IsJson(contentType))
        {
            await WriteAsync(httpContext, StatusCodes.Status415UnsupportedMediaType, McpServer.TransportErrorReply(McpErrors.ContentTypeInvalid, McpMessages.ContentTypeInvalid.L(("contentType", contentType ?? string.Empty))), context.CancellationToken).ConfigureAwait(false);
            return;
        }

        // 协议版本头缺失按当前版本处理（规范允许）；给了不支持的版本按规范回 400
        var version = httpContext.Request.Headers[McpServer.ProtocolVersionHeader].ToString();
        if (version.Length > 0 && !string.Equals(version, McpServer.ProtocolVersion, StringComparison.Ordinal))
        {
            await WriteAsync(httpContext, StatusCodes.Status400BadRequest, McpServer.UnsupportedVersionReply(version), context.CancellationToken).ConfigureAwait(false);
            return;
        }

        var read = await HttpInvocation.ReadBodyAsync(httpContext, options.MaxRequestBodyBytes, context.CancellationToken).ConfigureAwait(false);
        // 请求体超过上限：按 413 答复，不解析
        if (!read.TryGetValue(out var body))
        {
            await WriteAsync(httpContext, StatusCodes.Status413PayloadTooLarge, McpServer.TransportErrorReply(McpErrors.BodyTooLarge, McpMessages.BodyTooLarge.L(("max", options.MaxRequestBodyBytes))), context.CancellationToken).ConfigureAwait(false);
            return;
        }

        // 每个 tools/call 在自己的服务作用域里执行：工作单元等作用域服务不与本次 HTTP 请求的外层调用共享
        await using var scope = httpContext.RequestServices.CreateAsyncScope();
        var reply = await server.HandleAsync(body, context, () => HttpInvocation.CreateContext(httpContext, scope.ServiceProvider)).ConfigureAwait(false);
        // 没有答复即通知或客户端的响应：只告诉对方已收到
        if (!reply.TryGetValue(out var response))
        {
            httpContext.Response.StatusCode = StatusCodes.Status202Accepted;
            return;
        }

        // 消息不合法回 400；操作失败写在响应里，HTTP 状态仍是 200
        await WriteAsync(httpContext, response.IsMalformed ? StatusCodes.Status400BadRequest : StatusCodes.Status200OK, response.Body, context.CancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 内容类型是否 <c>application/json</c>
    /// </summary>
    /// <remarks>
    /// 不分大小写，忽略参数（如 <c>charset</c>）
    /// </remarks>
    /// <param name="contentType">内容类型，可带参数；没有时为 <see langword="null"/></param>
    /// <returns>是 JSON 为真</returns>
    private static bool IsJson(string? contentType)
    {
        // 没有声明内容类型：不当作 JSON
        if (string.IsNullOrEmpty(contentType))
        {
            return false;
        }

        var separator = contentType.IndexOf(';', StringComparison.Ordinal);
        var mediaType = (separator < 0 ? contentType : contentType[..separator]).Trim();
        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 写 JSON 响应
    /// </summary>
    /// <param name="httpContext">当前请求</param>
    /// <param name="statusCode">HTTP 状态码</param>
    /// <param name="body">响应的 UTF-8 JSON</param>
    /// <param name="cancellationToken">取消令牌</param>
    private static async Task WriteAsync(HttpContext httpContext, int statusCode, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        httpContext.Response.StatusCode = statusCode;
        httpContext.Response.ContentType = "application/json; charset=utf-8";
        await httpContext.Response.Body.WriteAsync(body, cancellationToken).ConfigureAwait(false);
    }
}
