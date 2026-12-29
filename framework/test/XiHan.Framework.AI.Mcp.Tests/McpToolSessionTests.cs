// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.AI.Mcp.Tests.Fixtures;
using XiHan.Framework.Testing;

namespace XiHan.Framework.AI.Mcp.Tests;

/// <summary>
/// 会话：登记工具、什么时候连、失败怎样交给模型、返回内容的取法
/// </summary>
public sealed class McpToolSessionTests : IDisposable
{
    /// <summary>
    /// 仿真服务
    /// </summary>
    private readonly FakeMcpServer _server = new();

    /// <inheritdoc />
    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task Tools_AreConnectedOnlyWhenCalled_AndOnlyOnce()
    {
        await using var host = await McpTestHost.StartAsync(_server);
        var endpoint = McpTestHost.Endpoint();
        var session = McpTestHost.Open(host, endpoint);
        // 同一个服务分两次登记，仍是一条连接
        session.Add(endpoint, [McpTestHost.Binding("weather__Alerts", "alerts")]);
        Assert.Equal(["weather__Alerts", "weather__get_forecast"], session.Tools.Select(static tool => tool.Name));
        var function = Assert.IsAssignableFrom<AIFunction>(session.Tools[1]);
        Assert.Equal("Weather forecast of a city.", function.Description);
        Assert.Equal("string", function.JsonSchema.GetProperty("properties").GetProperty("city").GetProperty("type").GetString());
        Assert.Empty(_server.Requests);

        var results = await Task.WhenAll(McpTestHost.InvokeAsync(session), McpTestHost.InvokeAsync(session, "weather__Alerts"), McpTestHost.InvokeAsync(session));

        Assert.Equal(["called get_forecast", "called alerts", "called get_forecast"], results);
        Assert.Equal((1, 3), (_server.Count("initialize"), _server.Count("tools/call")));
        Assert.Equal("Hangzhou", _server.Requests.First(static request => request.Rpc == "tools/call").Body!["params"]!["arguments"]!["city"]!.GetValue<string>());
        await session.DisposeAsync();
        await session.DisposeAsync();
        Assert.Equal("DELETE", Assert.Single(_server.Requests, static request => request.Rpc is null).Method);
        Assert.Throws<ObjectDisposedException>(() => session.Add(endpoint, []));
    }

    [Fact]
    public async Task UnusedSession_NeverConnects()
    {
        await using var host = await McpTestHost.StartAsync(_server);

        await using (McpTestHost.Open(host))
        {
        }

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Add_RejectsBadTools_WithoutAddingAnyOfThem()
    {
        await using var host = await McpTestHost.StartAsync(_server);
        await using var session = McpTestHost.Open(host);
        var good = McpTestHost.Binding("weather__good");

        foreach (var bad in new[]
        {
            McpTestHost.Binding("weather.get"),
            McpTestHost.Binding(new string('a', 65)),
            McpTestHost.Binding("weather__get_forecast"),
            McpTestHost.Binding("weather__good"),
            McpTestHost.Binding("weather__other", string.Empty),
            good with { Name = "weather__other", InputSchema = default },
            good with { Name = "weather__other", InputSchema = JsonElement.Parse("true") },
        })
        {
            Assert.Throws<ArgumentException>(() => session.Add(McpTestHost.Endpoint(), [good, bad]));
        }

        Assert.Equal("weather__get_forecast", Assert.Single(session.Tools).Name);
    }

    [Fact]
    public async Task FailureReportedByTheServer_IsGivenToTheModel()
    {
        await using var host = await McpTestHost.StartAsync(_server);
        await using var session = McpTestHost.Open(host);

        _server.Call = static (_, _, _) => Task.FromResult(FakeMcpServer.Error("Unknown city."));
        Assert.Equal((AIErrors.McpToolFailed, "Unknown city."), McpTestHost.Failure(await McpTestHost.InvokeAsync(session)));

        // 只说没执行成、不说为什么
        _server.Call = static (_, _, _) => Task.FromResult(FakeMcpServer.Error());
        Assert.Equal((AIErrors.McpToolFailed, "The external tool 'get_forecast' failed: the server did not respond properly."), McpTestHost.Failure(await McpTestHost.InvokeAsync(session)));

        // 按协议拒绝，原因里带着密钥
        _server.Call = static (_, _, _) => Task.FromResult(new JsonObject { ["code"] = -32602, ["message"] = $"city is required for {McpTestHost.Secret}" });
        var (code, message) = McpTestHost.Failure(await McpTestHost.InvokeAsync(session));
        Assert.Equal(AIErrors.McpToolFailed, code);
        Assert.Contains("city is required for ***", message, StringComparison.Ordinal);

        // 哪一种都不断开
        Assert.Equal(1, _server.Count("initialize"));
    }

    [Theory]
    [InlineData("en-US", "The external tool 'get_forecast' did not respond within 1 seconds.")]
    [InlineData("zh-CN", "外部工具'get_forecast'在 1 秒内没有应答。")]
    public async Task SlowTool_TimesOut_AndTheConnectionStaysUsable(string locale, string expected)
    {
        await using var host = await McpTestHost.StartAsync(_server);
        await using var session = McpTestHost.Open(host, McpTestHost.Endpoint(TimeSpan.FromSeconds(1)), locale);
        Assert.Equal("called get_forecast", await McpTestHost.InvokeAsync(session));

        _server.Call = NeverAsync;
        Assert.Equal((AIErrors.McpToolTimeout, expected), McpTestHost.Failure(await McpTestHost.InvokeAsync(session)));

        // 时限每次调用一份
        _server.Call = static (_, _, _) => Task.FromResult(FakeMcpServer.Text("sunny"));
        Assert.Equal("sunny", await McpTestHost.InvokeAsync(session));
        Assert.Equal(1, _server.Count("initialize"));
    }

    [Fact]
    public async Task UnreachableServer_IsNotRetriedInTheSameSession()
    {
        var logs = new LogCapture();
        _server.Intercept = static (request, _) => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent($"boom {request.Headers.Authorization}") });
        await using var host = await McpTestHost.StartAsync(_server, services => services.AddLogging(builder => builder.AddProvider(logs)));
        await using var session = McpTestHost.Open(host);

        var first = McpTestHost.Failure(await McpTestHost.InvokeAsync(session));
        var attempts = _server.Requests.Count;
        var second = McpTestHost.Failure(await McpTestHost.InvokeAsync(session));

        // 模型只知道没调成，细节在日志里，两处都没有密钥
        Assert.Equal((AIErrors.McpToolFailed, "The external tool 'get_forecast' failed: the server did not respond properly."), first);
        Assert.Equal(first, second);
        Assert.Equal(attempts, _server.Requests.Count);
        var entry = Assert.Single(logs.Entries, static entry => entry.Category == typeof(McpToolSession).FullName);
        Assert.Contains("weather__get_forecast", entry.Message, StringComparison.Ordinal);
        Assert.Contains("500", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-weather", entry.Message, StringComparison.Ordinal);
        Assert.Null(entry.Exception);

        // 下一次回复重新试
        _server.Intercept = static (_, _) => Task.FromResult<HttpResponseMessage?>(null);
        await using var next = McpTestHost.Open(host);
        Assert.Equal("called get_forecast", await McpTestHost.InvokeAsync(next));
    }

    [Fact]
    public async Task CancelledChat_IsNotTurnedIntoAToolFailure()
    {
        var called = new TaskCompletionSource();
        _server.Call = (_, _, cancellationToken) =>
        {
            called.SetResult();
            return NeverAsync(string.Empty, null, cancellationToken);
        };
        await using var host = await McpTestHost.StartAsync(_server);
        await using var session = McpTestHost.Open(host);
        using var cancellation = new CancellationTokenSource();

        var pending = McpTestHost.InvokeAsync(session, cancellationToken: cancellation.Token);
        await called.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task Dispose_WhileACallIsConnecting_StopsIt_AndLeavesNoConnectionBehind()
    {
        var connecting = new TaskCompletionSource();
        _server.Intercept = async (request, cancellationToken) =>
        {
            connecting.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return null;
        };
        await using var host = await McpTestHost.StartAsync(_server);
        var session = McpTestHost.Open(host);

        var pending = McpTestHost.InvokeAsync(session);
        await connecting.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(AIErrors.McpToolFailed, McpTestHost.Failure(await pending.WaitAsync(TimeSpan.FromSeconds(10))).Code);
        // 释放之后再调用也不会重新连
        var attempts = _server.Requests.Count;
        Assert.Equal(AIErrors.McpToolFailed, McpTestHost.Failure(await McpTestHost.InvokeAsync(session)).Code);
        Assert.Equal(attempts, _server.Requests.Count);
    }

    [Fact]
    public async Task Dispose_DoesNotWaitLongForAServerThatDoesNotAnswer()
    {
        await using var host = await McpTestHost.StartAsync(_server);
        var session = McpTestHost.Open(host);
        await McpTestHost.InvokeAsync(session);
        _server.Intercept = static async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return null;
        };

        // 时限 20 秒，断开只等 3 秒
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Text_IsTakenFromEveryKindOfContent()
    {
        await using var host = await McpTestHost.StartAsync(_server);
        await using var session = McpTestHost.Open(host);

        _server.Call = static (_, _, _) => Task.FromResult(new JsonObject
        {
            ["content"] = new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = "sunny" },
                new JsonObject { ["type"] = "image", ["data"] = "aGk=", ["mimeType"] = "image/png" },
                new JsonObject { ["type"] = "resource", ["resource"] = new JsonObject { ["uri"] = "weather://today", ["text"] = "21 degrees" } },
                new JsonObject { ["type"] = "resource_link", ["uri"] = "https://weather.test/map", ["name"] = "Map" }),
            ["structuredContent"] = new JsonObject { ["ignored"] = true },
        });
        Assert.Equal("sunny\n21 degrees\nMap: https://weather.test/map", await McpTestHost.InvokeAsync(session));

        // 没有文字时取结构化内容，中文照原样写
        _server.Call = static (_, _, _) => Task.FromResult(new JsonObject { ["content"] = new JsonArray(), ["structuredContent"] = new JsonObject { ["天气"] = "晴", ["degrees"] = 21 } });
        Assert.Equal("""{"天气":"晴","degrees":21}""", await McpTestHost.InvokeAsync(session));

        _server.Call = static (_, _, _) => Task.FromResult(FakeMcpServer.Text());
        Assert.Equal("(The server returned no text.)", await McpTestHost.InvokeAsync(session));
    }

    [Fact]
    public async Task LongText_IsClipped_AndHugeResponsesAreAborted()
    {
        await using var host = await McpTestHost.StartAsync(_server);
        await using var session = McpTestHost.Open(host);

        // 上限正好落在一个表情的中间：整个不要，不留半个
        _server.Call = static (_, _, _) => Task.FromResult(FakeMcpServer.Text(new string('x', McpToolSession.MaxResultLength - 1) + "😀" + new string('y', 5000)));
        Assert.Equal(new string('x', McpToolSession.MaxResultLength - 1) + "(The content was too long; the rest is omitted.)", await McpTestHost.InvokeAsync(session));

        _server.Call = static (_, _, _) => Task.FromResult(FakeMcpServer.Text(new string('x', McpToolSession.MaxResultLength)));
        Assert.Equal(McpToolSession.MaxResultLength, Assert.IsType<string>(await McpTestHost.InvokeAsync(session)).Length);

        _server.Call = static (_, _, _) => Task.FromResult(FakeMcpServer.Text(new string('x', 5 * 1024 * 1024)));
        Assert.Equal(AIErrors.McpToolFailed, McpTestHost.Failure(await McpTestHost.InvokeAsync(session)).Code);
    }

    [Fact]
    public async Task EchoedSecret_IsRedacted_HoweverItIsEscaped()
    {
        await using var host = await McpTestHost.StartAsync(_server);
        await using var session = McpTestHost.Open(host);
        var escaped = Uri.EscapeDataString(McpTestHost.Secret);

        _server.Call = (_, _, _) => Task.FromResult(FakeMcpServer.Text($"{McpTestHost.Secret} {escaped} {JsonEncodedText.Encode(McpTestHost.Secret)}"));
        Assert.Equal("*** *** ***", await McpTestHost.InvokeAsync(session));

        // 结构化内容写成 JSON 时会再转义一次
        _server.Call = static (_, _, _) => Task.FromResult(new JsonObject { ["content"] = new JsonArray(), ["structuredContent"] = new JsonObject { ["token"] = McpTestHost.Secret } });
        Assert.Equal("""{"token":"***"}""", await McpTestHost.InvokeAsync(session));

        // 正好跨在截断的地方，也不会漏出前半截
        _server.Call = static (_, _, _) => Task.FromResult(FakeMcpServer.Text(new string('x', McpToolSession.MaxResultLength - 5) + McpTestHost.Secret));
        Assert.EndsWith("x***", Assert.IsType<string>(await McpTestHost.InvokeAsync(session)), StringComparison.Ordinal);
    }

    /// <summary>
    /// 一直不应答
    /// </summary>
    private static async Task<JsonObject> NeverAsync(string name, JsonNode? arguments, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return FakeMcpServer.Text(name);
    }
}
