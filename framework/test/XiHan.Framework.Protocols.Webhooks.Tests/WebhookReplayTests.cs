// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

namespace XiHan.Framework.Protocols.Webhooks.Tests;

/// <summary>
/// 按存储的标识重放（<c>spec/protocol/webhooks.md</c>「重放」）
/// </summary>
public sealed class WebhookReplayTests
{
    [Fact]
    public async Task ReplayingTheSameWebhook_RunsTheReceiverAgain_AndTheHandlerStaysIdempotent()
    {
        await using var host = await WebhookHost.StartAsync();
        await host.PostAsync("pay", "application/json", "{\"order\":\"N-14\"}");
        var id = host.Store.Last.Id;

        var replayed = await host.Replayer.ReplayAsync([id], TestContext.Current.CancellationToken);

        var result = Assert.Single(replayed.ValueOrThrow());
        Assert.Equal(id, result.Id);
        Assert.True(result.Outcome.IsSuccess);
        Assert.Equal("N-14", result.BusinessKey);
        // 操作被调用了两次，业务上只确认一个订单
        Assert.Equal(2, host.Ledger.Calls.Count);
        Assert.Equal(2, host.Ledger.Confirmed["N-14"]);
        Assert.Single(host.Ledger.Confirmed);
        Assert.All(host.Ledger.Calls, call => Assert.Equal(id, call.Correlation));
        // 重放的调用没有网络对端，处理次数加 1
        Assert.Null(host.Ledger.Calls.Last().RemoteAddress);
        var record = await host.Store.RecordAsync(id);
        Assert.Equal(2, record.Processing!.Attempt);
    }

    [Fact]
    public async Task ReplayingADeferredWebhook_CountsFromItsBackgroundAttempt()
    {
        await using var host = await WebhookHost.StartAsync();
        await host.PostAsync("pay-later", "text/plain", "O-15");
        var id = host.Store.Last.Id;
        await host.Store.ProcessedAsync(id);

        var replayed = await host.Replayer.ReplayAsync([id, id], TestContext.Current.CancellationToken);

        // 重复的标识只处理一次
        Assert.Single(replayed.ValueOrThrow());
        Assert.Equal(2, (await host.Store.RecordAsync(id)).Processing!.Attempt);
    }

    [Fact]
    public async Task Replay_ReverifiesTheSignature()
    {
        await using var host = await WebhookHost.StartAsync();
        var response = await host.PostAsync("pay", "text/plain", "P-16", signature: "forged");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var id = host.Store.Last.Id;

        var replayed = await host.Replayer.ReplayAsync([id], TestContext.Current.CancellationToken);

        Assert.Equal(WebhooksErrors.SignatureInvalid, Assert.Single(replayed.ValueOrThrow()).Outcome.Error!.Code);
        Assert.Empty(host.Ledger.Calls);
    }

    [Fact]
    public async Task Replay_GivesOneResultPerDistinctId_InFirstSeenOrder()
    {
        await using var host = await WebhookHost.StartAsync();
        await host.PostAsync("pay", "text/plain", "Q-17");
        var known = host.Store.Last.Id;

        var replayed = await host.Replayer.ReplayAsync(["missing", known, "missing"], TestContext.Current.CancellationToken);

        Assert.Collection(
            replayed.ValueOrThrow(),
            missing =>
            {
                Assert.Equal("missing", missing.Id);
                Assert.Equal(WebhooksErrors.RecordNotFound, missing.Outcome.Error!.Code);
            },
            found =>
            {
                Assert.Equal(known, found.Id);
                Assert.True(found.Outcome.IsSuccess);
            });
    }

    [Fact]
    public async Task ReceiverThatCannotBeResolved_FailsOnlyItsOwnWebhook()
    {
        // 收到报文时还建得出接收方，重放时它的依赖已经坏了
        var broken = false;
        await using var host = await WebhookHost.StartAsync(services => services.AddScoped(_ => broken ? throw new InvalidOperationException("The receiver key is gone.") : new EchoReceiver()));
        await host.PostAsync("echo", "text/plain", string.Empty);
        var echo = host.Store.Last.Id;
        await host.PostAsync("pay", "text/plain", "Q-18");
        var pay = host.Store.Last.Id;
        broken = true;

        var replayed = await host.Replayer.ReplayAsync([echo, pay], TestContext.Current.CancellationToken);

        // 修之前异常从整批里抛出，排在后面的报文不再重放，前面的结果也拿不到
        var results = replayed.ValueOrThrow();
        Assert.Equal([echo, pay], results.Select(static result => result.Id));
        Assert.Equal(WebhooksMessages.ReceiverFailed, results[0].Outcome.Error!.MessageKey);
        Assert.Equal("resolve", results[0].Outcome.Error!.Details!["stage"]);
        Assert.DoesNotContain("key is gone", results[0].Outcome.Error!.Message, StringComparison.Ordinal);
        Assert.True(results[1].Outcome.IsSuccess);
    }

    [Fact]
    public async Task EmptyReplay_ReturnsNoResults()
    {
        await using var host = await WebhookHost.StartAsync();

        var replayed = await host.Replayer.ReplayAsync([], TestContext.Current.CancellationToken);

        Assert.Empty(replayed.ValueOrThrow());
    }

    [Fact]
    public async Task ReplayOverTheLimit_FailsWithoutProcessingAny()
    {
        await using var host = await WebhookHost.StartAsync(null, ("XiHan:Protocols:Webhooks:MaxReplayBatchSize", "2"));
        await host.PostAsync("pay", "text/plain", "R-18");
        var id = host.Store.Last.Id;

        var replayed = await host.Replayer.ReplayAsync([id, "b", "c"], TestContext.Current.CancellationToken);

        Assert.Equal(WebhooksErrors.ReplayTooLarge, replayed.Error!.Code);
        Assert.Single(host.Ledger.Calls);
    }
}
