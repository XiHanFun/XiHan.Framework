// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Abstractions.Storage;

/// <summary>
/// 作业存储（RFC-0013）
/// </summary>
/// <remarks>
/// 作业、触发器、运行历史与节点。Provider 实现；读出来的记录都是快照。不可达 → <see cref="SchedulingErrors.StoreUnavailable"/>，容量已满 → <see cref="SchedulingErrors.StoreCapacity"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IJobStore
{
    /// <summary>
    /// 存储是否跨实例共享
    /// </summary>
    /// <remarks>
    /// 共享时抢占即集群唯一；不共享（进程内）时集群唯一的作业只在持有领导租约的实例上按计划运行
    /// </remarks>
    bool IsShared { get; }

    /// <summary>
    /// 按名找作业
    /// </summary>
    /// <remarks>
    /// 不存在为无值
    /// </remarks>
    /// <param name="name">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>作业记录；不存在为无值，存储读不到时为失败</returns>
    ValueTask<Result<Maybe<JobRecord>>> FindJobAsync(JobName name, CancellationToken cancellationToken);

    /// <summary>
    /// 全部作业，按名升序
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>作业记录；存储读不到时为失败</returns>
    ValueTask<Result<IReadOnlyList<JobRecord>>> ListJobsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 新增或整体替换作业的定义与暂停状态（不含触发器）
    /// </summary>
    /// <remarks>
    /// 已有行的 <see cref="JobRecord.ActiveRunId"/> 由存储保留，只有 <see cref="TryBeginRunAsync"/>、<see cref="CompleteRunAsync"/> 与 <see cref="RecoverNodesAsync"/> 改它
    /// </remarks>
    /// <param name="jobs">要写入的作业记录</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>整批写入成功；存储失败时为对应的错误</returns>
    ValueTask<Result> SaveJobsAsync(IReadOnlyList<JobRecord> jobs, CancellationToken cancellationToken);

    /// <summary>
    /// 删除作业并级联其触发器
    /// </summary>
    /// <remarks>
    /// 不存在的忽略。运行历史保留
    /// </remarks>
    /// <param name="names">要删除的作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除成功；存储失败时为对应的错误</returns>
    ValueTask<Result> DeleteJobsAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken);

    /// <summary>
    /// 触发器
    /// </summary>
    /// <remarks>
    /// <paramref name="job"/> 为空取全部；按作业名、触发器名升序
    /// </remarks>
    /// <param name="job">作业名；为 <see langword="null"/> 时取全部作业的触发器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>触发器记录；存储读不到时为失败</returns>
    ValueTask<Result<IReadOnlyList<TriggerRecord>>> ListTriggersAsync(JobName? job, CancellationToken cancellationToken);

    /// <summary>
    /// 新增或整体替换触发器
    /// </summary>
    /// <param name="triggers">要写入的触发器记录</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>整批写入成功；存储失败时为对应的错误</returns>
    ValueTask<Result> SaveTriggersAsync(IReadOnlyList<TriggerRecord> triggers, CancellationToken cancellationToken);

    /// <summary>
    /// 删除触发器
    /// </summary>
    /// <remarks>
    /// 不存在的忽略
    /// </remarks>
    /// <param name="keys">要删除的触发器键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除成功；存储失败时为对应的错误</returns>
    ValueTask<Result> DeleteTriggersAsync(IReadOnlyList<TriggerKey> keys, CancellationToken cancellationToken);

    /// <summary>
    /// 原子地抢占到期的触发器
    /// </summary>
    /// <remarks>
    /// <see cref="TriggerState.Waiting"/>、非本地、<c>NextFireAt</c> ≤ <paramref name="dueBefore"/> 的触发器按到期时刻升序、优先级降序取至多 <paramref name="limit"/> 条，改为 <see cref="TriggerState.Acquired"/>（<c>AcquiredBy</c> = <paramref name="nodeId"/>，<c>AcquiredAt</c> = <paramref name="now"/>）并返回；多个节点同时调用时每条触发器只被一个节点拿到
    /// </remarks>
    /// <param name="dueBefore">到期界限，含</param>
    /// <param name="limit">最多抢占几条</param>
    /// <param name="nodeId">抢占者的节点 ID</param>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>抢占到的触发器，没有到期的为空列表；存储失败时为对应的错误</returns>
    ValueTask<Result<IReadOnlyList<TriggerRecord>>> AcquireDueAsync(DateTimeOffset dueBefore, int limit, string nodeId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// 写入运行记录并开始运行
    /// </summary>
    /// <remarks>
    /// <paramref name="exclusive"/> 时原子地占用作业的 <see cref="JobRecord.ActiveRunId"/>，已被别的运行占用返回 <see langword="false"/>（记录不写入）。作业不存在 → <see cref="SchedulingErrors.JobNotFound"/>
    /// </remarks>
    /// <param name="run">状态为运行中的新记录</param>
    /// <param name="exclusive">是否独占作业：不允许并发的作业为真</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已开始为真；独占时作业已被别的运行占用为假；作业不存在或存储失败时为对应的错误</returns>
    ValueTask<Result<bool>> TryBeginRunAsync(JobRunRecord run, bool exclusive, CancellationToken cancellationToken);

    /// <summary>
    /// 写回已结束的运行
    /// </summary>
    /// <remarks>
    /// 释放它占用的 <see cref="JobRecord.ActiveRunId"/>，并把该作业 <see cref="TriggerState.Blocked"/> 的触发器改回 <see cref="TriggerState.Waiting"/>
    /// </remarks>
    /// <param name="run">带最终状态与结束时刻的运行记录</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写回成功；存储失败时为对应的错误</returns>
    ValueTask<Result> CompleteRunAsync(JobRunRecord run, CancellationToken cancellationToken);

    /// <summary>
    /// 把抢占到的触发器存为阻塞
    /// </summary>
    /// <remarks>
    /// 用在 <see cref="TryBeginRunAsync"/> 因作业被占用返回 <see langword="false"/> 之后：同一个原子操作里确认作业的 <see cref="JobRecord.ActiveRunId"/> 仍指向未结束的运行，是则存为 <see cref="TriggerState.Blocked"/> 并返回 <see langword="true"/>；占用已释放（上一次恰在此时结束）则存为 <see cref="TriggerState.Waiting"/> 并返回 <see langword="false"/>。两种情况都清掉 <c>AcquiredBy</c> / <c>AcquiredAt</c>，其余字段按传入的写入。与 <see cref="CompleteRunAsync"/> 的释放互斥：阻塞的触发器总能在占用释放时回到等待。作业不存在 → <see cref="SchedulingErrors.JobNotFound"/>
    /// </remarks>
    /// <param name="trigger">本节点抢占着的触发器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已存为阻塞为真；占用刚好释放、已放回等待为假；作业不存在或存储失败时为对应的错误</returns>
    ValueTask<Result<bool>> BlockTriggerAsync(TriggerRecord trigger, CancellationToken cancellationToken);

    /// <summary>
    /// 运行历史查询
    /// </summary>
    /// <remarks>
    /// 调度器先校验分页（<see cref="SchedulingErrors.RunQueryInvalid"/>），存储收到的查询分页在范围内
    /// </remarks>
    /// <param name="query">过滤条件与分页</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>符合条件的运行记录，按计划时刻倒序；存储失败或用到了不支持的条件时为对应的错误</returns>
    ValueTask<Result<IReadOnlyList<JobRunRecord>>> ListRunsAsync(JobRunQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 运行历史的总数
    /// </summary>
    /// <remarks>
    /// 与 <see cref="ListRunsAsync"/> 同一组过滤项，不看分页
    /// </remarks>
    /// <param name="query">过滤条件；分页不参与计数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>符合条件的总数；存储失败或用到了不支持的条件时为对应的错误</returns>
    ValueTask<Result<long>> CountRunsAsync(JobRunQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 运行中的记录
    /// </summary>
    /// <remarks>
    /// <paramref name="job"/> 为空取全部；按开始时刻升序
    /// </remarks>
    /// <param name="job">作业名；为 <see langword="null"/> 时取全部作业的</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>运行中的记录；存储读不到时为失败</returns>
    ValueTask<Result<IReadOnlyList<JobRunRecord>>> ListRunningRunsAsync(JobName? job, CancellationToken cancellationToken);

    /// <summary>
    /// 每个作业最近一次已结束的运行（没有的作业不在结果里）
    /// </summary>
    /// <param name="jobs">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>每个作业至多一条；存储读不到时为失败</returns>
    ValueTask<Result<IReadOnlyList<JobRunRecord>>> ListLastRunsAsync(IReadOnlyList<JobName> jobs, CancellationToken cancellationToken);

    /// <summary>
    /// 请求取消运行：逐项结果，不在运行中 → <see cref="SchedulingErrors.RunNotFound"/>
    /// </summary>
    /// <param name="runIds">运行 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> RequestCancelAsync(IReadOnlyList<string> runIds, CancellationToken cancellationToken);

    /// <summary>
    /// <paramref name="nodeId"/> 上被请求取消且仍在运行的运行 ID
    /// </summary>
    /// <param name="nodeId">节点 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>运行 ID；存储读不到时为失败</returns>
    ValueTask<Result<IReadOnlyList<string>>> ListCancelRequestedRunsAsync(string nodeId, CancellationToken cancellationToken);

    /// <summary>
    /// 删除在 <paramref name="before"/> 之前结束的运行记录
    /// </summary>
    /// <remarks>
    /// 返回删除条数
    /// </remarks>
    /// <param name="before">界限时刻，不含</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除的条数；存储失败时为对应的错误</returns>
    ValueTask<Result<int>> PurgeRunsAsync(DateTimeOffset before, CancellationToken cancellationToken);

    /// <summary>
    /// 写节点心跳（新增或更新）
    /// </summary>
    /// <param name="node">节点记录，带本次心跳的时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入成功；存储失败时为对应的错误</returns>
    ValueTask<Result> HeartbeatAsync(SchedulerNodeRecord node, CancellationToken cancellationToken);

    /// <summary>
    /// 全部节点，按 ID 升序
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>节点记录；存储读不到时为失败</returns>
    ValueTask<Result<IReadOnlyList<SchedulerNodeRecord>>> ListNodesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 恢复失联节点
    /// </summary>
    /// <remarks>
    /// 它们 <see cref="TriggerState.Acquired"/> / <see cref="TriggerState.Blocked"/> 的触发器改回 <see cref="TriggerState.Waiting"/>（没有下一次时刻的补为 <paramref name="now"/>），<see cref="JobRunState.Running"/> 的运行记为 <see cref="JobRunState.Lost"/>（结束时刻 = <paramref name="now"/>）并释放其占用的 <see cref="JobRecord.ActiveRunId"/>，删除节点记录；返回标记为 Lost 的运行
    /// </remarks>
    /// <param name="nodeIds">失联节点的 ID</param>
    /// <param name="now">当前时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>被标为丢失的运行；存储失败时为对应的错误</returns>
    ValueTask<Result<IReadOnlyList<JobRunRecord>>> RecoverNodesAsync(IReadOnlyList<string> nodeIds, DateTimeOffset now, CancellationToken cancellationToken);
}
