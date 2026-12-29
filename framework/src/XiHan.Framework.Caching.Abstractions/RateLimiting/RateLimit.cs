// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.RateLimiting;

/// <summary>
/// 一个分区的额度
/// </summary>
/// <remarks>
/// 每个周期 <see cref="Period"/> 补充 <see cref="PermitLimit"/> 个许可，最多攒下 <see cref="Burst"/> 个（RFC-0006「限流」）。补充间隔按微秒取整：<c>T = floor(Period / PermitLimit)</c>，必须至少 1 微秒；容量 <c>τ = T × Burst</c>。判定按 GCRA（<see cref="Acquire"/>），持续速率是每个周期补 <see cref="PermitLimit"/> 个，从空开始能连续取 <see cref="Burst"/> 个
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record RateLimit
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="permitLimit">每个周期补充的许可数，至少 1</param>
    /// <param name="period">周期，1 毫秒到 24 小时，按微秒向下取整</param>
    /// <param name="burst">最多攒下的许可数，1 到 <paramref name="permitLimit"/>；<see langword="null"/> 等于 <paramref name="permitLimit"/></param>
    /// <exception cref="ArgumentOutOfRangeException">任一项越界，或补充间隔不足 1 微秒</exception>
    public RateLimit(int permitLimit, TimeSpan period, int? burst = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(permitLimit, 1);
        if (period < MinPeriod || period > MaxPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(period), period, "The period must be between 1 millisecond and 24 hours.");
        }

        var interval = period.Ticks / TimeSpan.TicksPerMicrosecond / permitLimit;
        if (interval < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(permitLimit), permitLimit, "The permit limit must not exceed the period in microseconds.");
        }

        var permits = burst ?? permitLimit;
        if (permits < 1 || permits > permitLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(burst), burst, "The burst must be between 1 and the permit limit.");
        }

        PermitLimit = permitLimit;
        Period = period;
        Burst = permits;
        IntervalMicroseconds = interval;
    }

    /// <summary>
    /// 最短周期
    /// </summary>
    public static TimeSpan MinPeriod { get; } = TimeSpan.FromMilliseconds(1);

    /// <summary>
    /// 最长周期
    /// </summary>
    public static TimeSpan MaxPeriod { get; } = TimeSpan.FromHours(24);

    /// <summary>
    /// 每个周期补充的许可数
    /// </summary>
    public int PermitLimit { get; }

    /// <summary>
    /// 周期
    /// </summary>
    public TimeSpan Period { get; }

    /// <summary>
    /// 最多攒下的许可数
    /// </summary>
    /// <remarks>
    /// 一次突发的上限，也是一次最多能取的许可数
    /// </remarks>
    public int Burst { get; }

    /// <summary>
    /// 补充间隔 <c>T</c>（微秒）
    /// </summary>
    public long IntervalMicroseconds { get; }

    /// <summary>
    /// 核对许可数
    /// </summary>
    /// <param name="permits">这次要取的许可数</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="permits"/> 不在 1 到 <see cref="Burst"/> 之间</exception>
    public void ValidatePermits(int permits)
    {
        if (permits < 1 || permits > Burst)
        {
            throw new ArgumentOutOfRangeException(nameof(permits), permits, "The permits must be between 1 and the burst.");
        }
    }

    /// <summary>
    /// 按 GCRA 判定一次取许可
    /// </summary>
    /// <remarks>
    /// 供进程内的实现直接使用；跨进程的实现在存储里执行同一个公式（RFC-0006「限流」）。<c>t = max(TAT, now)</c>，<c>u = t + permits × T</c>；<c>u − now</c> 超过容量即不放行、状态不变，否则放行、<c>TAT</c> 改为 <c>u</c>
    /// </remarks>
    /// <param name="theoreticalArrival">分区记下的理论到达时刻（微秒）；没有记录为 <see langword="null"/></param>
    /// <param name="now">现在的时刻（微秒），与 <paramref name="theoreticalArrival"/> 同一个时间基准</param>
    /// <param name="permits">许可数，1 到 <see cref="Burst"/></param>
    /// <param name="next">放行时要记下的理论到达时刻；不放行为 <see langword="null"/>，分区的状态不变</param>
    /// <returns>判定</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="permits"/> 不在 1 到 <see cref="Burst"/> 之间</exception>
    public RateLimitDecision Acquire(long? theoreticalArrival, long now, int permits, out long? next)
    {
        ValidatePermits(permits);
        var tolerance = IntervalMicroseconds * Burst;
        // 没有记录、或记录已经落后于现在，都与从现在起算等价：额度已经补满
        var start = theoreticalArrival is { } stored && stored > now ? stored : now;
        var arrival = start + (permits * IntervalMicroseconds);
        if (arrival - now > tolerance)
        {
            next = null;
            return new RateLimitDecision
            {
                IsAllowed = false,
                Remaining = (int)((tolerance - (start - now)) / IntervalMicroseconds),
                RetryAfter = FromMicroseconds(arrival - now - tolerance),
                ResetAfter = FromMicroseconds(start - now),
            };
        }

        next = arrival;
        return new RateLimitDecision
        {
            IsAllowed = true,
            Remaining = (int)((tolerance - (arrival - now)) / IntervalMicroseconds),
            RetryAfter = TimeSpan.Zero,
            ResetAfter = FromMicroseconds(arrival - now),
        };
    }

    /// <summary>
    /// 微秒换成时长
    /// </summary>
    /// <param name="microseconds">微秒数</param>
    /// <returns>同样长短的时长</returns>
    internal static TimeSpan FromMicroseconds(long microseconds) => TimeSpan.FromTicks(microseconds * TimeSpan.TicksPerMicrosecond);
}
