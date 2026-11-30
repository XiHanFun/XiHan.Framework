// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
    ValueTask<Maybe<LockHandle>> TryAcquireAsync(CacheKey resource, TimeSpan timeToLive, CancellationToken cancellationToken);
}
