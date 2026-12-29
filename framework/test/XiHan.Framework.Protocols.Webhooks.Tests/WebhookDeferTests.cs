// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

namespace XiHan.Framework.Protocols.Webhooks.Tests;

/// <summary>
/// 先存后应答方式（<c>spec/protocol/webhooks.md</c>「处理方式」）
/// </summary>
public sealed class WebhookDeferTests
{
    [Fact]
    public async Task DeferredWebhook_IsAcknowledgedAtOnce_AndProcessedInTheBackground()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("pay-later", "application/x-www-form-urlencoded", "order=L-12");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("success", await response.Content.ReadAsStringAsync());
        var record = await host.Store.ProcessedAsync(host.Store.Last.Id);
        Assert.True(record.Processing!.Outcome.IsSuccess);
        Assert.Equal(1, record.Processing.Attempt);
        Assert.Equal("L-12", record.Processing.BusinessKey);
        var call = Assert.Single(host.Ledger.Calls);
        Assert.Equal("pay-later", call.PrincipalId);
        // 后台调用没有网络对端
        Assert.Null(call.RemoteAddress);
    }

    [Fact]
    public async Task DeferredWebhook_WithInvalidSignature_IsNotQueued()
    {
        await using var host = await WebhookHost.StartAsync();

        var response = await host.PostAsync("pay-later", "text/plain", "M-13", signature: "forged");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var record = await host.Store.RecordAsync(host.Store.Last.Id);
        Assert.False(record.Verification!.Outcome.IsSuccess);
        Assert.Null(record.Processing);
        Assert.Empty(host.Ledger.Calls);
    }

    [Fact]
    public async Task FullBackgroundQueue_RejectsTheWebhook_AndRecordsWhy()
    {
        await using var host = await WebhookHost.StartAsync(null, ("XiHan:Protocols:Webhooks:DeferredCapacity", "1"));
        var gate = host.App.Services.GetRequiredService<ReceiverGate>();

        // 第一条被后台取走、停在闸门上；第二条占满容量为 1 的队列；第三条进不去
        var first = await host.PostAsync("gated", "text/plain", "1");
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        var second = await host.PostAsync("gated", "text/plain", "2");
        var third = await host.PostAsync("gated", "text/plain", "3");
        gate.Release();

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, third.StatusCode);
        Assert.Equal(WebhooksErrors.DeferredFull, await third.Content.ReadAsStringAsync());
        var rejected = await host.Store.RecordAsync(host.Store.Last.Id);
        Assert.Equal(WebhooksErrors.DeferredFull, rejected.Processing!.Outcome.Error!.Code);
        var queued = host.Store.Saved.ElementAt(1);
        Assert.True((await host.Store.ProcessedAsync(queued.Id)).Processing!.Outcome.IsSuccess);
    }
}
