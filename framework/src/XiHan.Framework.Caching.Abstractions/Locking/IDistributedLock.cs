// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Locking;

/// <summary>
/// 租约式分布式锁
/// </summary>
/// <remarks>
/// 获取即持有到释放或存活时间到期；不可重入，可经 <see cref="LockHandle.TryExtendAsync"/> 手动续约。等待获取、自动续期与失锁通知用 <see cref="DistributedLockExtensions"/> 带 <see cref="LockOptions"/> 的重载（ADR-0369）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IDistributedLock
{
    /// <summary>
    /// 尝试获取
    /// </summary>
    /// <remarks>
    /// 被占用时无值
    /// </remarks>
    /// <param name="resource">被锁的资源</param>
    /// <param name="timeToLive">锁的存活时间，必须为正；到期没有续约即自动释放</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>锁的句柄，用完必须释放；被占用时无值</returns>
    ValueTask<Maybe<LockHandle>> TryAcquireAsync(CacheKey resource, TimeSpan timeToLive, CancellationToken cancellationToken);
}
