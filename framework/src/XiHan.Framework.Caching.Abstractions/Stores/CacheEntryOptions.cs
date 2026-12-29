// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Stores;

/// <summary>
/// 条目过期
/// </summary>
/// <remarks>
/// 绝对存活时间或滑动过期，二选一；都不设时用 Provider 的默认存活时间
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record CacheEntryOptions
{
    /// <summary>
    /// 使用 Provider 默认存活时间
    /// </summary>
    public static CacheEntryOptions Default { get; } = new();

    /// <summary>
    /// 写入后固定存活的时间
    /// </summary>
    public TimeSpan? TimeToLive
    {
        get => field;
        init => field = ValidatePositive(value, nameof(TimeToLive));
    }

    /// <summary>
    /// 每次读取后延长的时间
    /// </summary>
    public TimeSpan? SlidingExpiration
    {
        get => field;
        init => field = ValidatePositive(value, nameof(SlidingExpiration));
    }

    /// <summary>
    /// 固定存活
    /// </summary>
    /// <param name="timeToLive">从写入起算的存活时间，必须为正</param>
    /// <returns>到点即过期的选项，读取不延长</returns>
    public static CacheEntryOptions Expires(TimeSpan timeToLive) => new() { TimeToLive = timeToLive };

    /// <summary>
    /// 滑动过期
    /// </summary>
    /// <param name="slidingExpiration">滑动窗口，必须为正；这么久没有读取才过期</param>
    /// <returns>每次读取都顺延的选项</returns>
    public static CacheEntryOptions Sliding(TimeSpan slidingExpiration) => new() { SlidingExpiration = slidingExpiration };

    /// <summary>
    /// 校验组合约束：绝对与滑动不能同时设置
    /// </summary>
    /// <returns>原选项；两种过期同时设置时抛出</returns>
    public CacheEntryOptions Validated()
        => TimeToLive is not null && SlidingExpiration is not null
            ? throw new ArgumentException("TimeToLive and SlidingExpiration cannot both be set.")
            : this;

    /// <summary>
    /// 校验过期时间：<see langword="null"/> 表示不设置，否则必须为正
    /// </summary>
    /// <param name="value">要核对的时长</param>
    /// <param name="name">属性名，写进异常</param>
    /// <returns>原样返回 <paramref name="value"/>；不为正时抛出</returns>
    private static TimeSpan? ValidatePositive(TimeSpan? value, string name)
        => value is null || value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(name, value, "The expiration must be positive.");
}
