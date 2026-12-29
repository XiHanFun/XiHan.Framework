// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace XiHan.Framework.AI.Mcp.Tests.Fixtures;

/// <summary>
/// 仿真的 MCP 服务：只会 <c>initialize</c> 握手，记录收到的请求
/// </summary>
/// <remarks>
/// 当作命名客户端的主处理器用，不触网；要看真正发出去的样子时放到 <see cref="LoopbackMcpServer"/> 后面
/// </remarks>
internal sealed class FakeMcpServer : HttpMessageHandler
{
    /// <summary>
    /// 仿真服务的地址
    /// </summary>
    public static readonly Uri Address = new("https://weather.test/mcp");

    /// <summary>
    /// 保护 <see cref="_requests"/> 的锁
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// 收到的请求，按到达顺序
    /// </summary>
    private readonly List<ReceivedRequest> _requests = [];

    /// <summary>
    /// 提供的工具
    /// </summary>
    public List<JsonObject> Tools { get; } = [];

    /// <summary>
    /// 每页给几个工具
    /// </summary>
    public int PageSize { get; set; } = 100;

    /// <summary>
    /// 怎样应答工具调用
    /// </summary>
    /// <remarks>
    /// 参数是工具名与参数，返回 JSON-RPC 的 <c>result</c>；带 <c>code</c> 的当成 <c>error</c>
    /// </remarks>
    public Func<string, JsonNode?, CancellationToken, Task<JsonObject>> Call { get; set; } = static (name, _, _) => Task.FromResult(Text($"called {name}"));

    /// <summary>
    /// 在应答之前先过一遍：返回非空即直接用它应答
    /// </summary>
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage?>> Intercept { get; set; } = static (_, _) => Task.FromResult<HttpResponseMessage?>(null);

    /// <summary>
    /// 收到的请求
    /// </summary>
    public IReadOnlyList<ReceivedRequest> Requests
    {
        get
        {
            lock (_lock)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>
    /// 一个工具的声明
    /// </summary>
    public static JsonObject Tool(string name, string? description = null, bool? readOnly = null)
    {
        var tool = new JsonObject { ["name"] = name, ["inputSchema"] = new JsonObject { ["type"] = "object" } };
        if (description is not null)
        {
            tool["description"] = description;
        }

        if (readOnly is { } hint)
        {
            tool["annotations"] = new JsonObject { ["readOnlyHint"] = hint };
        }

        return tool;
    }

    /// <summary>
    /// 若干段文字的返回
    /// </summary>
    public static JsonObject Text(params string[] texts)
        => new() { ["content"] = new JsonArray([.. texts.Select(static text => new JsonObject { ["type"] = "text", ["text"] = text })]) };

    /// <summary>
    /// 对方说工具没有执行成
    /// </summary>
    public static JsonObject Error(params string[] texts)
    {
        var result = Text(texts);
        result["isError"] = true;
        return result;
    }

    /// <summary>
    /// 收到几次这个 JSON-RPC 方法
    /// </summary>
    public int Count(string rpc) => Requests.Count(request => request.Rpc == rpc);

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var message = string.IsNullOrEmpty(body) ? null : JsonNode.Parse(body);
        var rpc = message?["method"]?.GetValue<string>();
        lock (_lock)
        {
            _requests.Add(new ReceivedRequest(request.Method.Method, request.RequestUri!, request.Headers.ToDictionary(static h => h.Key, static h => string.Join(',', h.Value), StringComparer.OrdinalIgnoreCase), rpc, message));
        }

        if (await Intercept(request, cancellationToken).ConfigureAwait(false) is { } intercepted)
        {
            return intercepted;
        }

        // 结束会话与通知都不带结果
        if (rpc is null || message!["id"] is not { } id)
        {
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }

        switch (rpc)
        {
            case "initialize":
                var opened = Reply(id, "result", new JsonObject
                {
                    ["protocolVersion"] = "2025-06-18",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "Fake weather", ["version"] = "3.2.1" },
                });
                opened.Headers.Add("Mcp-Session-Id", "session-1");
                return opened;
            case "tools/list":
                // 游标就是下一页从第几个开始
                var start = int.Parse(message["params"]?["cursor"]?.GetValue<string>() ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                var page = new JsonObject { ["tools"] = new JsonArray([.. Tools.Skip(start).Take(PageSize).Select(static tool => tool.DeepClone())]) };
                if (start + PageSize < Tools.Count)
                {
                    page["nextCursor"] = (start + PageSize).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                return Reply(id, "result", page);
            case "tools/call":
                var result = await Call(message["params"]!["name"]!.GetValue<string>(), message["params"]!["arguments"], cancellationToken).ConfigureAwait(false);
                return Reply(id, result.ContainsKey("code") ? "error" : "result", result);
            default:
                return Reply(id, "error", new JsonObject { ["code"] = -32601, ["message"] = "Method not found" });
        }
    }

    /// <summary>
    /// JSON-RPC 应答
    /// </summary>
    private static HttpResponseMessage Reply(JsonNode id, string kind, JsonObject payload)
        => new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), [kind] = payload }.ToJsonString(), Encoding.UTF8, "application/json") };
}
