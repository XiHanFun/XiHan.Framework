// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.RateLimiting;

/// <summary>
/// 限流存储：在一个分区上原子地取许可
/// </summary>
/// <remarks>
/// <c>caching.distributed</c> 的 Provider 可选地提供（RFC-0006「限流」）：内存实现单实例下正确，Redis 实现多实例共用一份额度，远程 Provider 不提供。判定按 <see cref="RateLimit.Acquire"/> 的 GCRA；分区与字节存储的条目不共用键空间。存储失败抛出携带 <see cref="CachingErrors.StoreUnavailable"/> 的异常，不放行也不降级
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IRateLimitStore
{
    /// <summary>
    /// 在分区上取许可
    /// </summary>
    /// <param name="partition">分区</param>
    /// <param name="limit">额度</param>
    /// <param name="permits">许可数，1 到 <see cref="RateLimit.Burst"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>判定；不放行时分区的状态不变</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="permits"/> 不在 1 到 <see cref="RateLimit.Burst"/> 之间</exception>
    ValueTask<RateLimitDecision> AcquireAsync(CacheKey partition, RateLimit limit, int permits, CancellationToken cancellationToken);
}
