// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using StackExchange.Redis;
using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Caching.InMemory;
using XiHan.Framework.Testing;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Caching.Redis.Tests;

/// <summary>
/// Redis 的限流存储与能力包的登记
/// </summary>
/// <remarks>
/// 按给定的时刻回放判定序列、多实例共用一份额度、值的编码与键管理、能力包只登记一份。规范 RFC-0006「限流」（ADR-0361）。没有真实 Redis 时跳过
/// </remarks>
public sealed class RedisRateLimitStoreTests
{
    [Fact]
    public async Task Sequences_ReplayWithTheGivenTime()
    {
        var configuration = RedisTestServer.RequireConfiguration();
        var sequences = ReadSequences();
        Assert.NotEmpty(sequences);
        foreach (var sequence in sequences)
        {
            // 时刻由测试给出，代替服务端的 TIME：脚本里的公式与 RateLimit.Acquire 同一套，这里逐步核对
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero));
            var store = new RedisRateLimitStore(RedisTestServer.Connect(), RedisTestServer.Options(configuration), clock);
            var limit = new RateLimit(sequence.PermitLimit, TimeSpan.FromTicks(sequence.PeriodMicroseconds * TimeSpan.TicksPerMicrosecond), sequence.Burst);
            var at = 0L;
            for (var index = 0; index < sequence.Steps.Count; index++)
            {
                var step = sequence.Steps[index];
                clock.Advance(TimeSpan.FromTicks((step.At - at) * TimeSpan.TicksPerMicrosecond));
                at = step.At;
                var decision = await store.AcquireAsync(new CacheKey("vectors:sequence"), limit, step.Permits, CancellationToken.None);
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
    public async Task TwoInstances_ShareOneLimit()
    {
        var configuration = RedisTestServer.RequireConfiguration();
        var options = RedisTestServer.Options(configuration);
        // 两个实例各有自己的连接，额度在 Redis 里只有一份
        await using var other = await ConnectionMultiplexer.ConnectAsync(configuration);
        var first = new RedisRateLimitStore(RedisTestServer.Connect(), options);
        var second = new RedisRateLimitStore(other, options);
        var limit = new RateLimit(4, TimeSpan.FromHours(1));
        var partition = new CacheKey("shared:partition");

        var decisions = await Task.WhenAll(Enumerable.Range(0, 16).Select(async index =>
        {
            await Task.Yield();
            return await (index % 2 == 0 ? first : second).AcquireAsync(partition, limit, 1, CancellationToken.None);
        }));

        Assert.Equal(4, decisions.Count(static decision => decision.IsAllowed));
    }

    [Fact]
    public async Task StoredValue_UsesTheStoreEncoding_AndCanBeInspectedAndRemoved()
    {
        var configuration = RedisTestServer.RequireConfiguration();
        var options = RedisTestServer.Options(configuration);
        var store = new RedisRateLimitStore(RedisTestServer.Connect(), options);
        using var cache = new RedisCacheStore(RedisTestServer.Connect(), options);
        var limit = new RateLimit(1, TimeSpan.FromHours(1));
        var partition = new CacheKey("ratelimit:inspected:partition");
        Assert.True((await store.AcquireAsync(partition, limit, 1, CancellationToken.None)).IsAllowed);

        // 字节存储读得出：头部 0 加十进制的理论到达时刻，存活时间到额度补满为止
        var value = await cache.GetAsync(partition, CancellationToken.None);
        Assert.True(value.TryGetValue(out var payload));
        Assert.True(long.TryParse(Encoding.ASCII.GetString(payload.Span), NumberStyles.None, CultureInfo.InvariantCulture, out var arrival) && arrival > 0);
        var info = await cache.InspectAsync(partition, CancellationToken.None);
        Assert.True(info.TryGetValue(out var entry) && entry.TimeToLive is { } ttl && ttl > TimeSpan.Zero && ttl <= TimeSpan.FromHours(1));

        // 删掉即重新从满额开始
        Assert.False((await store.AcquireAsync(partition, limit, 1, CancellationToken.None)).IsAllowed);
        Assert.True(await cache.RemoveAsync(partition, CancellationToken.None));
        Assert.True((await store.AcquireAsync(partition, limit, 1, CancellationToken.None)).IsAllowed);
    }

    [Fact]
    public async Task Feature_RegistersTheRedisStore_AndTheMiddlewareOnce()
    {
        var configuration = RedisTestServer.RequireConfiguration();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryCachingFeature>().UseFeature<RedisCachingFeature>(),
            [
                new("XiHan:Caching:Redis:Configuration", configuration),
                new("XiHan:Caching:Redis:KeyPrefix", $"xihan-test:{Guid.NewGuid():N}:"),
                new("XiHan:Caching:RateLimiting:Rules:by-address:PartitionBy:0", "address"),
                new("XiHan:Caching:RateLimiting:Rules:by-address:PermitLimit", "10"),
                new("XiHan:Caching:RateLimiting:Rules:by-address:PeriodSeconds", "1"),
            ]);

        // 内存包被 Redis 顶替了共享缓存，限流存储与中间件只由 Redis 登记一份
        Assert.IsType<RedisRateLimitStore>(host.Services.GetRequiredService<IRateLimitStore>());
        Assert.Equal(1, host.App.DescribePipeline().Split("." + nameof(RateLimitMiddleware)).Length - 1);
    }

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
    private sealed record RateLimitSequence(string Name, int PermitLimit, long PeriodMicroseconds, int? Burst, List<RateLimitStep> Steps);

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
