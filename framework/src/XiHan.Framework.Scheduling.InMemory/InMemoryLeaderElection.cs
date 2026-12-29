// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Leadership;

namespace XiHan.Framework.Scheduling.InMemory;

/// <summary>
/// 进程内租约式领导选举
/// </summary>
/// <remarks>
/// 每个资源一条记录（持有者、存活时间、到期时刻），过期视为空闲。单实例下正确；多实例换数据库或 Kubernetes Lease 的 Provider
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class InMemoryLeaderElection : ILeaderElection
{
    /// <summary>
    /// 一条租约记录
    /// </summary>
    /// <param name="Holder">持有者</param>
    /// <param name="TimeToLive">每次续约延长的时间</param>
    /// <param name="ExpiresAt">到期时刻</param>
    private sealed record LeaseRecord(string Holder, TimeSpan TimeToLive, DateTimeOffset ExpiresAt);

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 保护记录表的锁
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// 资源 → 记录
    /// </summary>
    private readonly Dictionary<string, LeaseRecord> _leases = new(StringComparer.Ordinal);

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="clock">时钟</param>
    public InMemoryLeaderElection(TimeProvider clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <inheritdoc />
    public ValueTask<Result<LeaderLease>> TryAcquireAsync(JobName resource, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        if (timeToLive <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeToLive), timeToLive, "The time to live must be positive.");
        }

        // 核对与登记在同一把锁内，并发竞选时只有一个能拿到
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            // 未过期的租约由他人持有即拒绝；过期的记录视为空闲，直接覆盖
            if (_leases.TryGetValue(resource.Value, out var existing) && existing.ExpiresAt > now)
            {
                return ValueTask.FromResult<Result<LeaderLease>>(Error.Conflict(SchedulingErrors.LeaseHeld, SchedulingMessages.LeaseHeld, MessageArguments.Of(("resource", resource.Value))));
            }

            var holder = Guid.NewGuid().ToString("N");
            _leases[resource.Value] = new LeaseRecord(holder, timeToLive, now + timeToLive);
            return ValueTask.FromResult(Result.Success<LeaderLease>(new InMemoryLeaderLease(this, resource, holder)));
        }
    }

    /// <summary>
    /// 资源当前是否由 <paramref name="holder"/> 持有且未过期
    /// </summary>
    /// <param name="resource">资源</param>
    /// <param name="holder">持有者标识，每次获得租约时新生成</param>
    /// <returns>由它持有且未过期为真</returns>
    internal bool IsHeldBy(JobName resource, string holder)
    {
        lock (_lock)
        {
            return _leases.TryGetValue(resource.Value, out var record) && record.Holder == holder && record.ExpiresAt > _clock.GetUtcNow();
        }
    }

    /// <summary>
    /// 持有者的到期时刻
    /// </summary>
    /// <remarks>
    /// 不是持有者时为 <see cref="DateTimeOffset.MinValue"/>
    /// </remarks>
    /// <param name="resource">资源</param>
    /// <param name="holder">持有者标识</param>
    /// <returns>到期时刻；不是持有者时为 <c>DateTimeOffset.MinValue</c></returns>
    internal DateTimeOffset ExpiresAt(JobName resource, string holder)
    {
        lock (_lock)
        {
            return _leases.TryGetValue(resource.Value, out var record) && record.Holder == holder ? record.ExpiresAt : DateTimeOffset.MinValue;
        }
    }

    /// <summary>
    /// 续约：仍是未过期的持有者才延长
    /// </summary>
    /// <param name="resource">资源</param>
    /// <param name="holder">持有者标识</param>
    /// <returns>续约成功；已过期或被他人持有时返回冲突错误</returns>
    internal Result Renew(JobName resource, string holder)
    {
        // 核对持有者与延长期限在同一把锁内，不会把他人的租约续上
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            // 没有记录、换了持有者或已过期都算失去租约：不能续，只能重新竞选
            if (!_leases.TryGetValue(resource.Value, out var record) || record.Holder != holder || record.ExpiresAt <= now)
            {
                return Error.Conflict(SchedulingErrors.LeaseHeld, SchedulingMessages.LeaseHeld, MessageArguments.Of(("resource", resource.Value)));
            }

            _leases[resource.Value] = record with { ExpiresAt = now + record.TimeToLive };
            return Result.Success();
        }
    }

    /// <summary>
    /// 释放
    /// </summary>
    /// <remarks>
    /// 仍是持有者才删除记录；幂等
    /// </remarks>
    /// <param name="resource">资源</param>
    /// <param name="holder">持有者标识</param>
    internal void Release(JobName resource, string holder)
    {
        // 核对持有者与删除在同一把锁内
        lock (_lock)
        {
            // 仍由自己持有才删；租约已被他人接手时什么都不做
            if (_leases.TryGetValue(resource.Value, out var record) && record.Holder == holder)
            {
                _leases.Remove(resource.Value);
            }
        }
    }
}
