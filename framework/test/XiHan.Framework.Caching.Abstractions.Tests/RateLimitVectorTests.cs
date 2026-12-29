// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Caching.Abstractions.Tests;

/// <summary>
/// 回放 <c>rate-limits.json</c> 的四组向量
/// </summary>
/// <remarks>
/// 额度的取值范围、GCRA 的判定、来源地址的归一化与分区键的派生。规范 RFC-0006「限流」（ADR-0361）。判定序列在这里按 <see cref="RateLimit.Acquire"/> 回放；内存与 Redis 实现各自在自己的测试里再回放一遍
/// </remarks>
public sealed class RateLimitVectorTests
{
    /// <summary>
    /// 向量文件的内容
    /// </summary>
    private static readonly RateLimitVectors _vectors = SpecVectors.Read<RateLimitVectors>("caching", "rate-limits.json");

    [Fact]
    public void ValidLimits_GiveTheIntervalAndBurst()
    {
        Assert.NotEmpty(_vectors.Limits.Valid);
        foreach (var c in _vectors.Limits.Valid)
        {
            var limit = new RateLimit(c.PermitLimit, Period(c.PeriodMicroseconds), c.Burst);
            Assert.True(c.IntervalMicroseconds == limit.IntervalMicroseconds, c.Name);
            Assert.True(c.BurstPermits == limit.Burst, c.Name);
        }
    }

    [Fact]
    public void InvalidLimits_AreRejected()
    {
        Assert.NotEmpty(_vectors.Limits.Invalid);
        foreach (var c in _vectors.Limits.Invalid)
        {
            Assert.True(Rejects(() => _ = new RateLimit(c.PermitLimit, Period(c.PeriodMicroseconds), c.Burst)), c.Name);
        }
    }

    [Fact]
    public void Sequences_FollowGcra()
    {
        Assert.NotEmpty(_vectors.Sequences);
        foreach (var sequence in _vectors.Sequences)
        {
            var limit = new RateLimit(sequence.PermitLimit, Period(sequence.PeriodMicroseconds), sequence.Burst);
            foreach (var permits in sequence.InvalidPermits)
            {
                Assert.True(Rejects(() => limit.Acquire(null, 0, permits, out _)), $"{sequence.Name}: {permits} permits");
            }

            long? arrival = null;
            for (var index = 0; index < sequence.Steps.Length; index++)
            {
                var step = sequence.Steps[index];
                var decision = limit.Acquire(arrival, step.At, step.Permits, out var next);
                Assert.True(Matches(step, decision), $"{sequence.Name} step {index}: {decision}");
                // 不放行时状态不变
                Assert.Equal(step.Allowed, next is not null);
                arrival = next ?? arrival;
            }
        }
    }

    [Fact]
    public void Addresses_Normalize()
    {
        Assert.NotEmpty(_vectors.Addresses);
        Assert.All(_vectors.Addresses, static c => Assert.True(string.Equals(c.Value, RateLimitRule.NormalizeAddress(c.Input), StringComparison.Ordinal), c.Name));
    }

    [Fact]
    public void Partitions_DeriveTheCanonicalStringAndKey()
    {
        Assert.NotEmpty(_vectors.Partitions);
        foreach (var c in _vectors.Partitions)
        {
            var canonical = RateLimitRule.Canonical(c.Operation, c.Address, c.Tenant, c.Principal?.Scheme, c.Principal?.Id);
            Assert.True(string.Equals(c.Canonical, canonical, StringComparison.Ordinal), $"{c.Name}: {canonical}");
            Assert.True(string.Equals(c.Key, RateLimitRule.PartitionKey(c.Rule, canonical).Value, StringComparison.Ordinal), c.Name);
            Assert.True(RateLimitRule.IsValidName(c.Rule), c.Name);
        }
    }

    /// <summary>
    /// 判定与向量的一步是否相同
    /// </summary>
    private static bool Matches(RateLimitStep step, RateLimitDecision decision)
        => decision.IsAllowed == step.Allowed
            && decision.Remaining == step.Remaining
            && decision.RetryAfter.Ticks == step.RetryAfter * TimeSpan.TicksPerMicrosecond
            && decision.ResetAfter.Ticks == step.ResetAfter * TimeSpan.TicksPerMicrosecond;

    /// <summary>
    /// 微秒换成周期
    /// </summary>
    private static TimeSpan Period(long microseconds) => TimeSpan.FromTicks(microseconds * TimeSpan.TicksPerMicrosecond);

    /// <summary>
    /// 构造或判定是否以越界拒绝
    /// </summary>
    private static bool Rejects(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            return true;
        }
    }

    /// <summary>
    /// 向量文件的对象模型
    /// </summary>
    /// <param name="Limits">额度的样例</param>
    /// <param name="Sequences">判定序列</param>
    /// <param name="Addresses">来源地址的归一化</param>
    /// <param name="Partitions">分区键的派生</param>
    private sealed record RateLimitVectors(LimitCases Limits, RateLimitSequence[] Sequences, AddressCase[] Addresses, PartitionCase[] Partitions);

    /// <summary>
    /// 合法与不合法的额度
    /// </summary>
    /// <param name="Valid">合法的</param>
    /// <param name="Invalid">不合法的</param>
    private sealed record LimitCases(LimitCase[] Valid, LimitCase[] Invalid);

    /// <summary>
    /// 一个额度
    /// </summary>
    /// <param name="Name">用例的说明</param>
    /// <param name="PermitLimit">每个周期补充的许可数</param>
    /// <param name="PeriodMicroseconds">周期（微秒）</param>
    /// <param name="Burst">Burst；缺省为 <see langword="null"/></param>
    /// <param name="IntervalMicroseconds">补充间隔（合法的才有）</param>
    /// <param name="BurstPermits">生效的 Burst（合法的才有）</param>
    private sealed record LimitCase(string Name, int PermitLimit, long PeriodMicroseconds, int? Burst, long IntervalMicroseconds = 0, int BurstPermits = 0);

    /// <summary>
    /// 来源地址的归一化
    /// </summary>
    /// <param name="Name">用例的说明</param>
    /// <param name="Input">对端地址</param>
    /// <param name="Value">写进规范串的值</param>
    private sealed record AddressCase(string Name, string Input, string Value);

    /// <summary>
    /// 一次分区键的派生
    /// </summary>
    /// <param name="Name">用例的说明</param>
    /// <param name="Rule">规则名</param>
    /// <param name="Operation">操作 ID；不按它分区为 <see langword="null"/></param>
    /// <param name="Address">归一化后的地址；不按它分区为 <see langword="null"/></param>
    /// <param name="Tenant">租户 ID；不按它分区为 <see langword="null"/></param>
    /// <param name="Principal">主体；不按它分区为 <see langword="null"/></param>
    /// <param name="Canonical">规范串</param>
    /// <param name="Key">分区键</param>
    private sealed record PartitionCase(string Name, string Rule, string? Operation, string? Address, string? Tenant, PrincipalCase? Principal, string Canonical, string Key);

    /// <summary>
    /// 主体的两个字段
    /// </summary>
    /// <param name="Scheme">认证方案</param>
    /// <param name="Id">主体 ID</param>
    private sealed record PrincipalCase(string Scheme, string Id);

    /// <summary>
    /// 一个判定序列
    /// </summary>
    /// <param name="Name">用例的说明</param>
    /// <param name="PermitLimit">每个周期补充的许可数</param>
    /// <param name="PeriodMicroseconds">周期（微秒）</param>
    /// <param name="Burst">Burst；缺省为 <see langword="null"/></param>
    /// <param name="InvalidPermits">必须拒绝的许可数</param>
    /// <param name="Steps">按顺序的取许可</param>
    private sealed record RateLimitSequence(string Name, int PermitLimit, long PeriodMicroseconds, int? Burst, int[] InvalidPermits, RateLimitStep[] Steps);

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
