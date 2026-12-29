// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Abstractions.Leadership;

/// <summary>
/// 领导租约
/// </summary>
/// <remarks>
/// 持有期间本实例是资源的领导；到期前须 <see cref="RenewAsync"/>，不再需要时 <see cref="ReleaseAsync"/>。释放即放弃
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class LeaderLease : IAsyncDisposable
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="resource">资源名</param>
    /// <param name="holder">持有者标识</param>
    protected LeaderLease(JobName resource, string holder)
    {
        Resource = resource;
        Holder = holder ?? throw new ArgumentNullException(nameof(holder));
    }

    /// <summary>
    /// 资源名
    /// </summary>
    public JobName Resource { get; }

    /// <summary>
    /// 持有者标识：实例的身份（进程内实现每次获取生成新值，Kubernetes 实现是 Pod 名）
    /// </summary>
    public string Holder { get; }

    /// <summary>
    /// 到期时刻
    /// </summary>
    public abstract DateTimeOffset ExpiresAt { get; }

    /// <summary>
    /// 是否仍持有（未过期、未释放、未被他人取得）
    /// </summary>
    public abstract bool IsHeld { get; }

    /// <summary>
    /// 续约一个存活时间
    /// </summary>
    /// <remarks>
    /// 已过期或已释放返回 <see cref="SchedulingErrors.LeaseHeld"/>
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>续约成功；已过期、已释放或后端没能续上时为失败</returns>
    public abstract ValueTask<Result> RenewAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 释放
    /// </summary>
    /// <remarks>
    /// 幂等：调用后本实例不再是领导，已释放或已失去的租约直接成功。后端没能删掉租约（不可达、已被接管）时返回那个失败，租约到期后自然可被接管；释放与 <see cref="RenewAsync"/> 一样收令牌、以结果报告（ADR-0157）
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>释放成功（含本来就没持有）；后端没能删掉租约时为那个失败</returns>
    public abstract ValueTask<Result> ReleaseAsync(CancellationToken cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// 以 <see cref="CancellationToken.None"/> 释放并忽略结果：释放失败由实现记日志，租约到期自然失效
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        _ = await ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
