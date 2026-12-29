// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Protocols.Webhooks.Inbound;
using XiHan.Framework.Protocols.Webhooks.Storage;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 测试宿主
/// </summary>
/// <remarks>
/// Minimal 组合 + Webhook 适配器 + 确认支付操作；接收方 <c>pay</c>（同步派发）、<c>pay-later</c>（先存后应答）、<c>echo</c>（握手）、<c>gated</c>（后台停在闸门上），存储是 <see cref="RecordingStore"/>
/// </remarks>
internal sealed class WebhookHost : IAsyncDisposable
{
    /// <summary>
    /// 创建
    /// </summary>
    private WebhookHost(WebApplication app)
    {
        App = app;
        Client = app.GetTestClient();
    }

    /// <summary>
    /// 应用
    /// </summary>
    public WebApplication App { get; }

    /// <summary>
    /// 测试客户端
    /// </summary>
    public HttpClient Client { get; }

    /// <summary>
    /// 支付账本
    /// </summary>
    public PaymentLedger Ledger => App.Services.GetRequiredService<PaymentLedger>();

    /// <summary>
    /// 存储
    /// </summary>
    public RecordingStore Store => (RecordingStore)App.Services.GetRequiredService<IInboundWebhookStore>();

    /// <summary>
    /// 重放器
    /// </summary>
    public WebhookReplayer Replayer => App.Services.GetRequiredService<WebhookReplayer>();

    /// <summary>
    /// 启动
    /// </summary>
    /// <param name="services">额外的服务登记，在缺省登记之前执行</param>
    /// <param name="configuration">额外的配置项</param>
    public static async Task<WebhookHost> StartAsync(Action<IServiceCollection>? services = null, params (string Key, string Value)[] configuration)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(configuration.Select(static c => new KeyValuePair<string, string?>(c.Key, c.Value)));
        services?.Invoke(builder.Services);
        builder.Services.AddSingleton<PaymentLedger>();
        builder.Services.AddSingleton<ReceiverGate>();
        builder.Services.TryAddSingleton<IInboundWebhookStore, RecordingStore>();
        builder.Services
            .AddWebhookReceiver<SignedReceiver>("pay")
            .AddWebhookReceiver<DeferredReceiver>("pay-later")
            .AddWebhookReceiver<EchoReceiver>("echo")
            .AddWebhookReceiver<GatedReceiver>("gated");
        builder.AddXiHan(static xihan => xihan.UseMinimalProfile().UseFeature<WebhooksProtocolFeature>().UseFeature<PaymentsFeature>());

        var app = builder.Build();
        app.UseXiHan();
        app.MapXiHanWebhooks();
        await app.StartAsync();
        return new WebhookHost(app);
    }

    /// <summary>
    /// 发一条签过名的报文
    /// </summary>
    /// <param name="kind">接收方类型</param>
    /// <param name="contentType">内容类型</param>
    /// <param name="body">请求体</param>
    /// <param name="signature">签名；不给时按请求体算出正确的签名</param>
    public Task<HttpResponseMessage> PostAsync(string kind, string contentType, string body, string? signature = null)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/" + kind)
        {
            Content = new ByteArrayContent(bytes) { Headers = { ContentType = MediaTypeHeaderValue.Parse(contentType) } },
        };
        request.Headers.Add(SignedReceiver.SignatureHeader, signature ?? SignedReceiver.Sign(bytes));
        return Client.SendAsync(request);
    }

    /// <summary>
    /// 读 Problem Details 的错误码
    /// </summary>
    public static async Task<string> CodeOf(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.GetProperty("code").GetString()!;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => App.DisposeAsync();
}
