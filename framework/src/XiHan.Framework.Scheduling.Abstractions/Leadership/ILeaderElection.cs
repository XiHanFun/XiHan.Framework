// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Abstractions.Leadership;

/// <summary>
/// 租约式领导选举（RFC-0013）
/// </summary>
/// <remarks>
/// 空闲（或过期）的资源授予租约，被持有时返回 <see cref="SchedulingErrors.LeaseHeld"/>。不可重入
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface ILeaderElection
{
    /// <summary>
    /// 尝试获取资源的领导租约，存活 <paramref name="timeToLive"/>
    /// </summary>
    /// <param name="resource">资源名：同一个名字同一时刻只有一个领导</param>
    /// <param name="timeToLive">租约的存活时间，到期前须续约</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>拿到的租约；被别人持有或后端不可用时为失败</returns>
    ValueTask<Result<LeaderLease>> TryAcquireAsync(JobName resource, TimeSpan timeToLive, CancellationToken cancellationToken);
}
