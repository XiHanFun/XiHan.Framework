// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;
using XiHan.Framework.Protocols.Webhooks.Storage;

namespace XiHan.Framework.Protocols.Webhooks.Tests;

/// <summary>
/// 缺省的内存存储：有容量上限的环形缓冲（<c>spec/protocol/webhooks.md</c>「存储」）
/// </summary>
public sealed class InMemoryInboundWebhookStoreTests
{
    [Fact]
    public async Task FullStore_EvictsTheOldestWebhook()
    {
        var store = new InMemoryInboundWebhookStore(2);
        var token = TestContext.Current.CancellationToken;

        await store.SaveAsync(Webhook("a"), token);
        await store.SaveAsync(Webhook("b"), token);
        await store.SaveAsync(Webhook("c"), token);

        Assert.Equal(2, store.Count);
        var found = await store.FindManyAsync(["a", "b", "c"], token);
        Assert.Equal(["b", "c"], found.Select(static r => r.Webhook.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Results_AreWrittenBack_AndIgnoredForEvictedWebhooks()
    {
        var store = new InMemoryInboundWebhookStore(1);
        var token = TestContext.Current.CancellationToken;
        await store.SaveAsync(Webhook("a"), token);

        await store.RecordVerificationAsync("a", new WebhookVerificationResult { Outcome = Result.Success(), VerifiedAt = DateTimeOffset.UnixEpoch }, token);
        await store.RecordProcessingAsync("a", new WebhookProcessingResult { Outcome = Result.Success(), Attempt = 1, BusinessKey = "k", ProcessedAt = DateTimeOffset.UnixEpoch }, token);
        await store.SaveAsync(Webhook("b"), token);
        await store.RecordProcessingAsync("a", new WebhookProcessingResult { Outcome = Result.Success(), Attempt = 2, ProcessedAt = DateTimeOffset.UnixEpoch }, token);

        Assert.Empty(await store.FindManyAsync(["a"], token));
        var b = Assert.Single(await store.FindManyAsync(["b"], token));
        Assert.Null(b.Verification);
        Assert.Null(b.Processing);
    }

    [Fact]
    public async Task WrittenBackResults_AreReturnedWithTheWebhook()
    {
        var store = new InMemoryInboundWebhookStore(10);
        var token = TestContext.Current.CancellationToken;
        await store.SaveAsync(Webhook("a"), token);

        await store.RecordProcessingAsync("a", new WebhookProcessingResult { Outcome = Result.Success(), Attempt = 1, BusinessKey = "k", ProcessedAt = DateTimeOffset.UnixEpoch }, token);

        var record = Assert.Single(await store.FindManyAsync(["a", "a", "z"], token));
        Assert.Equal("k", record.Processing!.BusinessKey);
    }

    [Fact]
    public void Capacity_MustBePositive()
        => Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryInboundWebhookStore(0));

    /// <summary>
    /// 一条最小的报文
    /// </summary>
    private static InboundWebhook Webhook(string id) => new()
    {
        Id = id,
        Kind = "pay",
        Method = "POST",
        Path = "/webhooks/pay",
        ReceivedAt = DateTimeOffset.UnixEpoch,
    };
}
