// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.AI.Mcp.Tests.Fixtures;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Mcp.Tests;

/// <summary>
/// 读取工具清单
/// </summary>
public sealed class McpListToolsTests : IDisposable
{
    /// <summary>
    /// 仿真服务
    /// </summary>
    private readonly FakeMcpServer _server = new();

    /// <inheritdoc />
    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task ListTools_ReadsEveryPage_AndDisconnects()
    {
        _server.Tools.AddRange([FakeMcpServer.Tool("get_forecast", "Forecast.", readOnly: true), FakeMcpServer.Tool("report.incident", readOnly: false), FakeMcpServer.Tool("list_cities", "Cities.")]);
        _server.PageSize = 2;
        await using var host = await McpTestHost.StartAsync(_server);

        var listing = await host.Services.GetRequiredService<McpConnector>().ListToolsAsync(McpTestHost.Endpoint(), McpTestHost.Caller(host));

        Assert.Null(listing.FailureReason);
        Assert.Equal([("get_forecast", "Forecast.", true), ("report.incident", null, false), ("list_cities", "Cities.", false)], listing.Tools!.Select(static tool => (tool.Name, tool.Description, tool.IsReadOnly)));
        Assert.Equal("object", listing.Tools![0].InputSchema.GetProperty("type").GetString());
        Assert.Equal(("Fake weather", "3.2.1"), (listing.ServerName, listing.ServerVersion));
        Assert.True(listing.Elapsed > TimeSpan.Zero);
        Assert.Equal(2, _server.Count("tools/list"));
        Assert.Equal("DELETE", _server.Requests[^1].Method);
        // 没有宿主时报框架名；不声明任何客户端能力
        var hello = _server.Requests.Single(static request => request.Rpc == "initialize").Body!["params"]!;
        Assert.Equal(FrameworkInfo.Name, hello["clientInfo"]!["name"]!.GetValue<string>());
        Assert.Empty(hello["capabilities"]!.AsObject());
    }

    [Fact]
    public async Task ListTools_TellsAnEmptyServerFromAnUnreachableOne()
    {
        await using var host = await McpTestHost.StartAsync(_server);
        var connector = host.Services.GetRequiredService<McpConnector>();

        var empty = await connector.ListToolsAsync(McpTestHost.Endpoint(), McpTestHost.Caller(host));
        Assert.Empty(empty.Tools!);
        Assert.Null(empty.FailureReason);

        // 报错页回显了密钥，后面还有一大段：抹掉再截断
        _server.Intercept = static (request, _) => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent($"boom {request.Headers.Authorization} {new string('x', 2000)}") });
        var failed = await connector.ListToolsAsync(McpTestHost.Endpoint(), McpTestHost.Caller(host));
        Assert.Null(failed.Tools);
        Assert.InRange(failed.FailureReason!.Length, 1, 500);
        Assert.DoesNotContain("sk-weather", failed.FailureReason, StringComparison.Ordinal);
        Assert.Contains("500", failed.FailureReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en-US", "No response within 1 seconds.")]
    [InlineData("zh-CN", "1 秒内没有应答。")]
    public async Task ListTools_ThatTimesOut_SaysSoInTheLanguageOfTheCaller(string locale, string expected)
    {
        _server.Intercept = NeverAsync;
        await using var host = await McpTestHost.StartAsync(_server);

        var listing = await host.Services.GetRequiredService<McpConnector>().ListToolsAsync(McpTestHost.Endpoint(TimeSpan.FromMilliseconds(300)), McpTestHost.Caller(host, locale));

        Assert.Null(listing.Tools);
        Assert.Equal(expected, listing.FailureReason);
    }

    [Fact]
    public async Task ListTools_CancelledByTheCaller_Throws()
    {
        _server.Intercept = NeverAsync;
        await using var host = await McpTestHost.StartAsync(_server);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Services.GetRequiredService<McpConnector>().ListToolsAsync(McpTestHost.Endpoint(), McpTestHost.Caller(host, cancellationToken: cancellation.Token)));
    }

    /// <summary>
    /// 一直不应答
    /// </summary>
    private static async Task<HttpResponseMessage?> NeverAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return null;
    }
}
