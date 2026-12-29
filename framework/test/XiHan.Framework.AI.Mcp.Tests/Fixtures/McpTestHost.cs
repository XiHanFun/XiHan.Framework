// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using XiHan.Framework.Localization.InMemory;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.AI.Mcp.Tests.Fixtures;

/// <summary>
/// 装配了外部 MCP 工具与本地化的测试宿主
/// </summary>
internal static class McpTestHost
{
    /// <summary>
    /// 带着要转义的字符的密钥：放进地址与 JSON 都会变样
    /// </summary>
    public const string Secret = "sk-weather/42+x\"y";

    /// <summary>
    /// 启动
    /// </summary>
    /// <remarks>
    /// 给了 <paramref name="server"/> 时它代替命名客户端的主处理器，请求不触网
    /// </remarks>
    public static Task<TestHost> StartAsync(FakeMcpServer? server, Action<IServiceCollection>? services = null, StubFeature? extra = null, params (string Key, string Value)[] configuration)
        => TestHost.StartAsync(
            app =>
            {
                app.UseFeature<InMemoryLocalizationFeature>().UseFeature<McpClientFeature>();
                if (extra is not null)
                {
                    app.UseFeature(extra);
                }
            },
            configuration.Select(static pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            collection =>
            {
                services?.Invoke(collection);
                if (server is not null)
                {
                    collection.PostConfigure<HttpClientFactoryOptions>(McpClientFeature.HttpClientName, options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = server));
                }
            });

    /// <summary>
    /// 连接仿真服务的配置，带 Bearer 密钥
    /// </summary>
    public static McpEndpoint Endpoint(TimeSpan? timeout = null, McpCredential? credential = null, Uri? address = null)
        => new("weather", address ?? FakeMcpServer.Address) { Credential = credential ?? McpCredential.Bearer(Secret), Timeout = timeout ?? TimeSpan.FromSeconds(20) };

    /// <summary>
    /// 把对方的 <c>get_forecast</c> 以 <c>weather__get_forecast</c> 交给模型
    /// </summary>
    public static McpToolBinding Binding(string name = "weather__get_forecast", string remoteName = "get_forecast")
        => new(name, remoteName, "Weather forecast of a city.", JsonElement.Parse("""{"type":"object","properties":{"city":{"type":"string"}}}"""));

    /// <summary>
    /// 调用上下文
    /// </summary>
    public static InvocationContext Caller(TestHost host, string? locale = null, CancellationToken cancellationToken = default)
        => TestInvocationContext.Create(host.Services, baggage: locale is null ? null : new Dictionary<string, string> { [BaggageKeys.Locale] = locale }, cancellationToken: cancellationToken);

    /// <summary>
    /// 开一个只有 <c>weather__get_forecast</c> 的会话
    /// </summary>
    public static McpToolSession Open(TestHost host, McpEndpoint? endpoint = null, string? locale = null)
    {
        var session = host.Services.GetRequiredService<McpConnector>().OpenSession(Caller(host, locale));
        session.Add(endpoint ?? Endpoint(), [Binding()]);
        return session;
    }

    /// <summary>
    /// 像模型那样调用会话里的一个工具
    /// </summary>
    public static async Task<object?> InvokeAsync(McpToolSession session, string name = "weather__get_forecast", CancellationToken cancellationToken = default)
        => await ((AIFunction)session.Tools.Single(tool => tool.Name == name)).InvokeAsync(new AIFunctionArguments { ["city"] = "Hangzhou" }, cancellationToken);

    /// <summary>
    /// 取失败的错误码与原因
    /// </summary>
    public static (string Code, string Message) Failure(object? result)
    {
        var failure = Assert.IsType<JsonElement>(result);
        Assert.Equal(["error", "message"], failure.EnumerateObject().Select(static property => property.Name));
        return (failure.GetProperty("error").GetString()!, failure.GetProperty("message").GetString()!);
    }
}
