// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.AI.Mcp.Tests.Fixtures;
using XiHan.Framework.Testing;

namespace XiHan.Framework.AI.Mcp.Tests;

/// <summary>
/// 发出去的请求：密钥放在哪、谁看得到，以及对第三方的几条缺省
/// </summary>
public sealed class McpOutboundTests : IDisposable
{
    /// <summary>
    /// 放行回环地址，连得上本机的仿真服务
    /// </summary>
    private static readonly (string Key, string Value) _loopback = ("XiHan:Security:Outbound:AllowLoopback", "true");

    /// <summary>
    /// 仿真服务
    /// </summary>
    private readonly FakeMcpServer _server = new();

    /// <inheritdoc />
    public void Dispose() => _server.Dispose();

    [Theory]
    [InlineData("bearer")]
    [InlineData("header")]
    [InlineData("query")]
    public async Task Secret_IsSentWhereItBelongs_AndNoHandlerOrLogSeesIt(string placement)
    {
        const string Secret = McpTestHost.Secret;
        var credential = placement switch
        {
            "bearer" => McpCredential.Bearer(Secret),
            "header" => McpCredential.Header("X-Key", Secret),
            _ => McpCredential.Query("a k", Secret),
        };
        var logs = new LogCapture();
        List<string> before = [];
        List<string> after = [];
        // 应用的处理器一个登记在能力包之前，一个在之后
        var late = new StubFeature(TestManifests.Create("xihan.tests.late", requires: ["ai.mcp@1"]))
        {
            OnConfigure = context => context.Services.AddHttpClient(McpClientFeature.HttpClientName).AddHttpMessageHandler(() => new WatchingHandler(after)),
        };
        await using var host = await McpTestHost.StartAsync(
            _server,
            services =>
            {
                services.AddLogging(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
                services.AddHttpClient(McpClientFeature.HttpClientName).AddHttpMessageHandler(() => new WatchingHandler(before));
            },
            late);
        _server.Tools.Add(FakeMcpServer.Tool("get_forecast"));

        var listing = await host.Services.GetRequiredService<McpConnector>().ListToolsAsync(McpTestHost.Endpoint(credential: credential, address: new Uri(FakeMcpServer.Address + "?lang=zh")), McpTestHost.Caller(host));

        Assert.Single(listing.Tools!);
        Assert.All(_server.Requests, request =>
        {
            Assert.Equal(placement == "query" ? $"?lang=zh&a%20k={Uri.EscapeDataString(Secret)}" : "?lang=zh", request.Address.Query);
            Assert.Equal(placement == "bearer" ? "Bearer " + Secret : null, request.Headers.GetValueOrDefault("Authorization"));
            Assert.Equal(placement == "header" ? Secret : null, request.Headers.GetValueOrDefault("X-Key"));
        });
        // 每个请求前后各看一次；工厂自己的日志开到最细也没有
        Assert.Equal(_server.Requests.Count * 2, before.Count);
        Assert.Equal(before.Count, after.Count);
        Assert.NotEmpty(logs.Entries);
        Assert.All([.. before, .. after, .. logs.Entries.Select(static entry => entry.Message)], static text => Assert.DoesNotContain("weather/42", Uri.UnescapeDataString(text), StringComparison.Ordinal));
    }

    [Fact]
    public async Task RequestsTheApplicationSendsItself_CarryNoSecret()
    {
        await using var host = await McpTestHost.StartAsync(_server);
        using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(McpClientFeature.HttpClientName);

        using var response = await client.GetAsync(FakeMcpServer.Address);

        Assert.DoesNotContain("Authorization", Assert.Single(_server.Requests).Headers.Keys);
    }

    [Fact]
    public async Task PrivateAddresses_AreBlocked()
    {
        await using var remote = await LoopbackMcpServer.StartAsync(_server);
        await using var host = await McpTestHost.StartAsync(null);

        var listing = await host.Services.GetRequiredService<McpConnector>().ListToolsAsync(McpTestHost.Endpoint(address: remote.Address), McpTestHost.Caller(host));

        Assert.Null(listing.Tools);
        Assert.Contains("outbound address policy", listing.FailureReason, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Redirects_AreNotFollowed()
    {
        await using var remote = await LoopbackMcpServer.StartAsync(_server);
        await using var host = await McpTestHost.StartAsync(null, configuration: _loopback);
        _server.Intercept = static (request, _) =>
        {
            var moved = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Content = new StringContent(string.Empty) };
            moved.Headers.Location = new Uri("/elsewhere", UriKind.Relative);
            return Task.FromResult<HttpResponseMessage?>(request.RequestUri!.AbsolutePath == "/mcp" ? moved : null);
        };

        var listing = await host.Services.GetRequiredService<McpConnector>().ListToolsAsync(McpTestHost.Endpoint(address: remote.Address), McpTestHost.Caller(host));

        Assert.Null(listing.Tools);
        Assert.All(_server.Requests, static request => Assert.Equal("/mcp", request.Address.AbsolutePath));
    }

    [Fact]
    public async Task CookiesAndTraceContext_AreNotSentToTheServer()
    {
        // 有组件在听 SDK 自己的追踪来源时，SDK 才把追踪上下文写进正文
        using var spans = new SpanCapture(["Experimental.ModelContextProtocol"]);
        await using var remote = await LoopbackMcpServer.StartAsync(_server);
        await using var host = await McpTestHost.StartAsync(null, configuration: _loopback);
        _server.Tools.Add(FakeMcpServer.Tool("get_forecast"));
        _server.Intercept = static async (request, cancellationToken) =>
        {
            if (request.Method != HttpMethod.Post || !(await request.Content!.ReadAsStringAsync(cancellationToken)).Contains("\"notifications/initialized\"", StringComparison.Ordinal))
            {
                return null;
            }

            var accepted = new HttpResponseMessage(HttpStatusCode.Accepted);
            accepted.Headers.Add("Set-Cookie", "session=alice; path=/");
            return accepted;
        };
        using var activity = new Activity("chat").SetIdFormat(ActivityIdFormat.W3C);
        activity.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        activity.TraceStateString = "vendor=internal";
        activity.AddBaggage("xihan.tenant", "acme");
        activity.Start();

        var listing = await host.Services.GetRequiredService<McpConnector>().ListToolsAsync(McpTestHost.Endpoint(address: remote.Address), McpTestHost.Caller(host));

        Assert.Single(listing.Tools!);
        Assert.NotEmpty(spans.Spans(activity.TraceId.ToHexString()));
        Assert.All(_server.Requests, request =>
        {
            Assert.DoesNotContain("Cookie", request.Headers.Keys);
            Assert.All(["traceparent", "tracestate", "baggage", "Request-Id", "Correlation-Context"], name => Assert.DoesNotContain(name, request.Headers.Keys));
            var body = request.Body?.ToJsonString() ?? string.Empty;
            Assert.DoesNotContain("traceparent", body, StringComparison.Ordinal);
            Assert.DoesNotContain("acme", body, StringComparison.Ordinal);
            Assert.DoesNotContain(activity.TraceId.ToHexString(), body, StringComparison.Ordinal);
        });
    }
}
