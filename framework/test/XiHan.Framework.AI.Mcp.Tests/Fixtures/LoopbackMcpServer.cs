// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace XiHan.Framework.AI.Mcp.Tests.Fixtures;

/// <summary>
/// 在本机回环地址上监听的 MCP 服务，应答交给 <see cref="FakeMcpServer"/>
/// </summary>
/// <remarks>
/// 出站地址策略、重定向、Cookie 与追踪头都由命名客户端真正的主处理器决定，换掉主处理器就测不到
/// </remarks>
internal sealed class LoopbackMcpServer : IAsyncDisposable
{
    /// <summary>
    /// 监听的应用
    /// </summary>
    private readonly WebApplication _app;

    /// <summary>
    /// 创建
    /// </summary>
    private LoopbackMcpServer(WebApplication app)
    {
        _app = app;
    }

    /// <summary>
    /// 地址
    /// </summary>
    public Uri Address => new(_app.Urls.Single() + "/mcp");

    /// <summary>
    /// 在随机端口上启动
    /// </summary>
    public static async Task<LoopbackMcpServer> StartAsync(FakeMcpServer fake)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.Run(context => ForwardAsync(fake, context));
        await app.StartAsync();
        return new LoopbackMcpServer(app);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>
    /// 把收到的请求交给仿真服务，再把应答写回去
    /// </summary>
    private static async Task ForwardAsync(FakeMcpServer fake, HttpContext context)
    {
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), new Uri($"http://{context.Request.Host}{context.Request.Path}{context.Request.QueryString}"));
        using var reader = new StreamReader(context.Request.Body);
        request.Content = new StringContent(await reader.ReadToEndAsync(context.RequestAborted));
        foreach (var (name, values) in context.Request.Headers)
        {
            request.Headers.TryAddWithoutValidation(name, values.ToArray());
        }

        using var invoker = new HttpMessageInvoker(fake, disposeHandler: false);
        using var response = await invoker.SendAsync(request, context.RequestAborted);
        context.Response.StatusCode = (int)response.StatusCode;
        foreach (var (name, values) in response.Headers)
        {
            context.Response.Headers[name] = values.ToArray();
        }

        context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }
}
