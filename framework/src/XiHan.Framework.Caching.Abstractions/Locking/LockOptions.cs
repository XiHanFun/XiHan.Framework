// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Locking;

/// <summary>
/// 带选项获取分布式锁时的存活时间、等待与自动续期
/// </summary>
/// <remarks>
/// 交给 <see cref="DistributedLockExtensions.TryAcquireAsync(IDistributedLock, Stores.CacheKey, LockOptions, TimeProvider, Microsoft.Extensions.Logging.ILoggerFactory, CancellationToken)"/> 与同参数的 <c>AcquireAsync</c>。
/// 缺省只试一次、不续期；不合法的取值在构造或 <c>init</c> 时抛出 <see cref="ArgumentOutOfRangeException"/>，不访问存储（RFC-0006「等待获取、自动续期与失锁通知」，ADR-0369）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record LockOptions
{
    /// <summary>
    /// 间隔的上限（毫秒）
    /// </summary>
    /// <remarks>
    /// 与 <see cref="PeriodicTimer"/> 和按时钟延时接受的最长间隔一致
    /// </remarks>
    private const long MaxIntervalMilliseconds = 0xFFFFFFFE;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="timeToLive">存活时间，必须为正</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeToLive"/> 不为正</exception>
    public LockOptions(TimeSpan timeToLive)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeToLive, TimeSpan.Zero);
        TimeToLive = timeToLive;
    }

    /// <summary>
    /// 缺省的重试间隔
    /// </summary>
    /// <remarks>
    /// 100 毫秒
    /// </remarks>
    public static TimeSpan DefaultRetryInterval { get; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// 锁的存活时间
    /// </summary>
    /// <remarks>
    /// 获取与每次自动续期都按它设置存储侧的到期
    /// </remarks>
    public TimeSpan TimeToLive { get; }

    /// <summary>
    /// 被占用时最多等多久
    /// </summary>
    /// <remarks>
    /// 缺省 <see cref="TimeSpan.Zero"/>，只试一次；不能为负。等待期间按 <see cref="RetryInterval"/> 重试，最后一次在截止时刻；等待不排队，不保证先到先得
    /// </remarks>
    public TimeSpan WaitTime
    {
        get => field;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero, nameof(WaitTime));
            field = value;
        }
    }

    /// <summary>
    /// 等待期间相邻两次尝试的间隔
    /// </summary>
    /// <remarks>
    /// 缺省 <see cref="DefaultRetryInterval"/>；1 毫秒到 4294967294 毫秒。计时从上一次尝试发出之前开始，存储慢不拉长重试的节奏
    /// </remarks>
    public TimeSpan RetryInterval
    {
        get => field;
        init => field = ValidateInterval(value, nameof(RetryInterval));
    } = DefaultRetryInterval;

    /// <summary>
    /// 自动续期的间隔
    /// </summary>
    /// <remarks>
    /// 缺省 <see langword="null"/>，不自动续期。给出时 1 毫秒起，且必须小于 <see cref="TimeToLive"/> 的一半，存储侧到期之前至少有两次续期的机会；常用存活时间的三分之一
    /// </remarks>
    public TimeSpan? RenewInterval
    {
        get => field;
        init
        {
            if (value is { } interval)
            {
                ValidateInterval(interval, nameof(RenewInterval));
                if (interval * 2 >= TimeToLive)
                {
                    throw new ArgumentOutOfRangeException(nameof(RenewInterval), interval, "The renew interval must be less than half of the time to live.");
                }
            }

            field = value;
        }
    }

    /// <summary>
    /// 核对间隔在 1 毫秒到 4294967294 毫秒之间
    /// </summary>
    /// <param name="value">要核对的间隔</param>
    /// <param name="name">属性名，写进异常</param>
    /// <returns>原样返回 <paramref name="value"/>；越界时抛出</returns>
    private static TimeSpan ValidateInterval(TimeSpan value, string name)
    {
        var milliseconds = (long)value.TotalMilliseconds;
        return milliseconds is < 1 or > MaxIntervalMilliseconds
            ? throw new ArgumentOutOfRangeException(name, value, "The interval must be between 1 millisecond and 4294967294 milliseconds.")
            : value;
    }
}
