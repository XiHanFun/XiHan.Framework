// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 给一条连接的请求记上它连的是哪个服务，并去掉正文里的追踪上下文
/// </summary>
/// <remarks>
/// 下面的处理器链各条连接共用，配置跟着请求走；真正写进密钥由最里层的 <see cref="McpSecretHandler"/> 做。SDK 自己的追踪来源有人听时，它把追踪 ID 与 Baggage（含租户）写进 JSON-RPC 的 <c>_meta</c>，关掉请求头的传播器管不到
/// </remarks>
/// <param name="endpoint">连接配置</param>
internal sealed class McpEndpointHandler(McpEndpoint endpoint) : DelegatingHandler
{
    /// <summary>
    /// 请求上的连接配置
    /// </summary>
    private static readonly HttpRequestOptionsKey<McpEndpoint> _key = new("XiHan.Framework.AI.Mcp.Endpoint");

    /// <summary>
    /// 取请求上记的连接配置
    /// </summary>
    /// <param name="request">请求</param>
    /// <returns>连接配置；不是经连接发出的请求为 <see langword="null"/></returns>
    public static McpEndpoint? Of(HttpRequestMessage request) => request.Options.TryGetValue(_key, out var found) ? found : null;

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Options.Set(_key, endpoint);
        if (request.Content is { } content)
        {
            request.Content = await WithoutTraceContextAsync(content, cancellationToken).ConfigureAwait(false);
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 去掉 JSON-RPC 消息里的追踪上下文
    /// </summary>
    /// <param name="content">SDK 写好的正文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>没有追踪上下文的正文；本来就没有时原样返回</returns>
    private static async Task<HttpContent> WithoutTraceContextAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var message = JsonNode.Parse(await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (message?["params"]?["_meta"] is not JsonObject meta)
        {
            return content;
        }

        // 写了哪些键由进程的传播器决定，照它的字段逐个去掉；协议自己的键留着
        var removed = false;
        foreach (var field in DistributedContextPropagator.Current.Fields)
        {
            removed |= meta.Remove(field);
        }

        if (!removed)
        {
            return content;
        }

        var cleaned = new StringContent(message.ToJsonString(), Encoding.UTF8);
        cleaned.Headers.ContentType = content.Headers.ContentType;
        content.Dispose();
        return cleaned;
    }
}
