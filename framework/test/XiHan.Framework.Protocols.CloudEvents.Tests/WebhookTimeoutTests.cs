// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Protocols.CloudEvents.Outbound;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Protocols.CloudEvents.Tests;

/// <summary>
/// Webhook 超时按连不上返回失败，调用方取消照常抛出（ADR-0379）
/// </summary>
/// <remarks>
/// 接收方一直不作答：命名客户端的 <see cref="HttpClient.Timeout"/> 到期时结果是 <c>PROTOCOLS_UNAVAILABLE_002</c>、<c>reason</c> 为 <see cref="TimeoutException"/> 的类型全名、完整异常记 Warning；调用方的令牌取消时抛出 <see cref="OperationCanceledException"/>、不记日志
/// </remarks>
public sealed class WebhookTimeoutTests
{
    /// <summary>
    /// 一条事件
    /// </summary>
    private static readonly MessageEnvelope _envelope = new() { Id = "evt-1", Source = "/orders", Type = "orders.placed" };

    /// <summary>
    /// 命名客户端的主处理器一直不作答、超时取给定值的发布者
    /// </summary>
    private static (CloudEventsWebhookPublisher Publisher, ServiceProvider Provider) Create(LogCapture logs, TimeSpan timeout)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(CloudEventsWebhookPublisher.HttpClientName)
            .ConfigureHttpClient(client => client.Timeout = timeout)
            .ConfigurePrimaryHttpMessageHandler(static () => new SilentHandler());
        var provider = services.BuildServiceProvider();
        var options = new CloudEventsProtocolOptions { Webhooks = new Dictionary<string, Uri> { ["orders"] = new("https://hooks.test/orders") } };
        return (new CloudEventsWebhookPublisher(provider.GetRequiredService<IHttpClientFactory>(), options, logs), provider);
    }

    [Fact]
    public async Task HttpClientTimeout_IsReturnedAsUnreachable_ForSingleAndBatchPublishes()
    {
        var logs = new LogCapture();
        var (publisher, provider) = Create(logs, TimeSpan.FromMilliseconds(100));
        await using var host = provider;

        // 修之前 HttpClient.Timeout 到期抛出的 TaskCanceledException 从发布者冒出去
        var single = await publisher.PublishAsync("orders", _envelope, CancellationToken.None);
        Assert.Equal(CloudEventsErrors.WebhookUnreachable, single.Error?.Code);
        Assert.Equal("orders", single.Error?.Details?["topic"]);
        Assert.Equal(typeof(TimeoutException).FullName, single.Error?.Details?["reason"]);
        var warning = Assert.Single(logs.Entries, static entry => entry.Level == LogLevel.Warning);
        Assert.IsType<TimeoutException>(Assert.IsType<TaskCanceledException>(warning.Exception).InnerException);

        // batch 一次 POST，超时对整批生效
        var batch = await publisher.PublishManyAsync("orders", [_envelope, _envelope with { Id = "evt-2" }], CancellationToken.None);
        Assert.Equal(2, batch.Count);
        Assert.All(batch, static result => Assert.Equal(CloudEventsErrors.WebhookUnreachable, result.Error?.Code));
    }

    [Fact]
    public async Task CallerCancellation_IsThrown_AndNotLogged()
    {
        var logs = new LogCapture();
        var (publisher, provider) = Create(logs, Timeout.InfiniteTimeSpan);
        await using var host = provider;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await publisher.PublishAsync("orders", _envelope, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await publisher.PublishManyAsync("orders", [_envelope, _envelope with { Id = "evt-2" }], cancellation.Token));
        Assert.Empty(logs.Entries);
    }

    /// <summary>
    /// 收下请求后一直不作答，直到被取消
    /// </summary>
    private sealed class SilentHandler : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("The silent handler never answers.");
        }
    }
}
