// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Caching.InMemory.Tests;

/// <summary>
/// 进程内的限流存储：按注入的时钟回放判定序列、分区数上限与淘汰次序、取消
/// </summary>
/// <remarks>
/// 规范 RFC-0006「限流」（ADR-0361）
/// </remarks>
public sealed class InMemoryRateLimitStoreTests
{
    /// <summary>
    /// 一小时补一个许可的额度：测试期间补不出新的许可
    /// </summary>
    private static readonly RateLimit _hourly = new(1, TimeSpan.FromHours(1));

    [Fact]
    public async Task Sequences_ReplayOnTheInjectedClock()
    {
        var sequences = ReadSequences();
        Assert.NotEmpty(sequences);
        foreach (var sequence in sequences)
        {
            var clock = new FakeTimeProvider();
            var store = new InMemoryRateLimitStore(new InMemoryCachingOptions(), clock);
            var limit = new RateLimit(sequence.PermitLimit, TimeSpan.FromTicks(sequence.PeriodMicroseconds * TimeSpan.TicksPerMicrosecond), sequence.Burst);
            var partition = new CacheKey("vectors:sequence");
            var at = 0L;
            for (var index = 0; index < sequence.Steps.Length; index++)
            {
                var step = sequence.Steps[index];
                clock.Advance(TimeSpan.FromTicks((step.At - at) * TimeSpan.TicksPerMicrosecond));
                at = step.At;
                var decision = await store.AcquireAsync(partition, limit, step.Permits, CancellationToken.None);
                Assert.True(
                    decision.IsAllowed == step.Allowed
                    && decision.Remaining == step.Remaining
                    && decision.RetryAfter.Ticks == step.RetryAfter * TimeSpan.TicksPerMicrosecond
                    && decision.ResetAfter.Ticks == step.ResetAfter * TimeSpan.TicksPerMicrosecond,
                    $"{sequence.Name} step {index}: {decision}");
            }
        }
    }

    [Fact]
    public async Task FullTable_EvictsTheLeastRecentlyUsedPartition_WhichStartsFullAgain()
    {
        var store = new InMemoryRateLimitStore(new InMemoryCachingOptions { RateLimitPartitions = 2 }, new FakeTimeProvider());

        Assert.True((await store.AcquireAsync(Key("a"), _hourly, 1, CancellationToken.None)).IsAllowed);
        Assert.True((await store.AcquireAsync(Key("b"), _hourly, 1, CancellationToken.None)).IsAllowed);
        Assert.True((await store.AcquireAsync(Key("c"), _hourly, 1, CancellationToken.None)).IsAllowed);

        // 表不超过上限；最久没用的 a 被淘汰，重新从满额开始，c 仍记着
        Assert.Equal(2, store.Count);
        Assert.True((await store.AcquireAsync(Key("a"), _hourly, 1, CancellationToken.None)).IsAllowed);
        Assert.False((await store.AcquireAsync(Key("c"), _hourly, 1, CancellationToken.None)).IsAllowed);
    }

    [Fact]
    public async Task DeniedAcquire_KeepsThePartition_FromBeingEvicted()
    {
        var store = new InMemoryRateLimitStore(new InMemoryCachingOptions { RateLimitPartitions = 2 }, new FakeTimeProvider());
        Assert.True((await store.AcquireAsync(Key("a"), _hourly, 1, CancellationToken.None)).IsAllowed);
        Assert.True((await store.AcquireAsync(Key("b"), _hourly, 1, CancellationToken.None)).IsAllowed);

        // a 正被限流：不放行也算一次使用，新分区挤掉的是 b；否则超额的调用方换个分区就能把自己的限制挤掉
        Assert.False((await store.AcquireAsync(Key("a"), _hourly, 1, CancellationToken.None)).IsAllowed);
        Assert.True((await store.AcquireAsync(Key("c"), _hourly, 1, CancellationToken.None)).IsAllowed);
        Assert.False((await store.AcquireAsync(Key("a"), _hourly, 1, CancellationToken.None)).IsAllowed);
    }

    [Fact]
    public async Task ReplenishedPartition_IsAllowedAgain_OnTheInjectedClock()
    {
        var clock = new FakeTimeProvider();
        var store = new InMemoryRateLimitStore(new InMemoryCachingOptions(), clock);
        Assert.True((await store.AcquireAsync(Key("a"), _hourly, 1, CancellationToken.None)).IsAllowed);
        var denied = await store.AcquireAsync(Key("a"), _hourly, 1, CancellationToken.None);
        Assert.Equal(TimeSpan.FromHours(1), denied.RetryAfter);

        clock.Advance(denied.RetryAfter);
        Assert.True((await store.AcquireAsync(Key("a"), _hourly, 1, CancellationToken.None)).IsAllowed);
    }

    [Fact]
    public async Task CancelledToken_Throws_WithoutTakingPermits()
    {
        var store = new InMemoryRateLimitStore(new InMemoryCachingOptions(), new FakeTimeProvider());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.AcquireAsync(Key("a"), _hourly, 1, cancelled.Token).AsTask());
        Assert.Equal(0, store.Count);
        Assert.True((await store.AcquireAsync(Key("a"), _hourly, 1, CancellationToken.None)).IsAllowed);
    }

    [Fact]
    public void Options_ReadThePartitionLimit_AndRejectNonPositive()
    {
        Assert.Equal(100_000, new InMemoryCachingOptions().RateLimitPartitions);
        Assert.Throws<ArgumentOutOfRangeException>(static () => new InMemoryCachingOptions { RateLimitPartitions = 0 });
    }

    /// <summary>
    /// 测试用的分区
    /// </summary>
    private static CacheKey Key(string name) => new("test:" + name);

    /// <summary>
    /// 读出向量文件里的判定序列
    /// </summary>
    /// <remarks>
    /// 只读本测试用到的部分；完整的对象模型在 <c>Caching.Abstractions.Tests</c>，那里按严格的映射读整个文件
    /// </remarks>
    private static List<RateLimitSequence> ReadSequences()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(SpecVectors.PathOf("caching", "rate-limits.json")));
        return
        [
            .. document.RootElement.GetProperty("sequences").EnumerateArray().Select(static sequence => new RateLimitSequence(
                sequence.GetProperty("name").ToString(),
                sequence.GetProperty("permitLimit").GetInt32(),
                sequence.GetProperty("periodMicroseconds").GetInt64(),
                sequence.GetProperty("burst").ValueKind == JsonValueKind.Null ? null : sequence.GetProperty("burst").GetInt32(),
                [
                    .. sequence.GetProperty("steps").EnumerateArray().Select(static step => new RateLimitStep(
                        step.GetProperty("at").GetInt64(),
                        step.GetProperty("permits").GetInt32(),
                        step.GetProperty("allowed").GetBoolean(),
                        step.GetProperty("remaining").GetInt32(),
                        step.GetProperty("retryAfter").GetInt64(),
                        step.GetProperty("resetAfter").GetInt64())),
                ])),
        ];
    }

    /// <summary>
    /// 一个判定序列
    /// </summary>
    /// <param name="Name">用例的说明</param>
    /// <param name="PermitLimit">每个周期补充的许可数</param>
    /// <param name="PeriodMicroseconds">周期（微秒）</param>
    /// <param name="Burst">Burst；缺省为 <see langword="null"/></param>
    /// <param name="Steps">按顺序的取许可</param>
    private sealed record RateLimitSequence(string Name, int PermitLimit, long PeriodMicroseconds, int? Burst, RateLimitStep[] Steps);

    /// <summary>
    /// 判定序列里的一次取许可
    /// </summary>
    /// <param name="At">相对序列起点的时刻（微秒）</param>
    /// <param name="Permits">许可数</param>
    /// <param name="Allowed">是否放行</param>
    /// <param name="Remaining">剩余许可</param>
    /// <param name="RetryAfter">重试等待（微秒）</param>
    /// <param name="ResetAfter">补满等待（微秒）</param>
    private sealed record RateLimitStep(long At, int Permits, bool Allowed, int Remaining, long RetryAfter, long ResetAfter);
}
