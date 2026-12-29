// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Storage;

namespace XiHan.Framework.Scheduling.InMemory.Tests;

/// <summary>
/// 指定的操作按次数返回存储不可用的作业存储
/// </summary>
/// <remarks>
/// 其余操作交给内层的内存存储；用来模拟存储的短暂故障
/// </remarks>
/// <param name="inner">实际保存数据的存储</param>
internal sealed class FaultyJobStore(IJobStore inner) : IJobStore
{
    /// <summary>
    /// 各操作还要失败的次数，按方法名
    /// </summary>
    private readonly Dictionary<string, int> _failures = new(StringComparer.Ordinal);

    /// <summary>
    /// 开始失败的触发条件：看到抢占结果之后才启用登记的失败
    /// </summary>
    private bool _armed;

    /// <inheritdoc />
    public bool IsShared => Shared ?? inner.IsShared;

    /// <summary>
    /// 是否声称由多个节点共享
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 时照内层的
    /// </remarks>
    public bool? Shared { get; set; }

    /// <summary>
    /// 写回运行结果之前调用
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 时直接写
    /// </remarks>
    public Func<Task>? OnCompleting { get; set; }

    /// <summary>
    /// 下一次抢占到触发器之后，让指定操作失败若干次
    /// </summary>
    /// <param name="operation">方法名</param>
    /// <param name="times">失败次数</param>
    public void FailAfterAcquire(string operation, int times = 1)
    {
        _failures[operation] = times;
        _armed = false;
    }

    /// <summary>
    /// 从现在起，让指定操作失败若干次
    /// </summary>
    /// <param name="operation">方法名</param>
    /// <param name="times">失败次数</param>
    public void FailNow(string operation, int times = 1)
    {
        _failures[operation] = times;
        _armed = true;
    }

    /// <inheritdoc />
    public ValueTask<Result<Maybe<JobRecord>>> FindJobAsync(JobName name, CancellationToken cancellationToken)
        => TakeFailure(nameof(FindJobAsync)) ? ValueTask.FromResult<Result<Maybe<JobRecord>>>(Unavailable()) : inner.FindJobAsync(name, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRecord>>> ListJobsAsync(CancellationToken cancellationToken) => inner.ListJobsAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result> SaveJobsAsync(IReadOnlyList<JobRecord> jobs, CancellationToken cancellationToken) => inner.SaveJobsAsync(jobs, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result> DeleteJobsAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken) => inner.DeleteJobsAsync(names, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<TriggerRecord>>> ListTriggersAsync(JobName? job, CancellationToken cancellationToken)
        => TakeFailure(nameof(ListTriggersAsync)) ? ValueTask.FromResult<Result<IReadOnlyList<TriggerRecord>>>(Unavailable()) : inner.ListTriggersAsync(job, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result> SaveTriggersAsync(IReadOnlyList<TriggerRecord> triggers, CancellationToken cancellationToken)
        => TakeFailure(nameof(SaveTriggersAsync)) ? ValueTask.FromResult<Result>(Unavailable()) : inner.SaveTriggersAsync(triggers, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result> DeleteTriggersAsync(IReadOnlyList<TriggerKey> keys, CancellationToken cancellationToken)
        => TakeFailure(nameof(DeleteTriggersAsync)) ? ValueTask.FromResult<Result>(Unavailable()) : inner.DeleteTriggersAsync(keys, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<Result<IReadOnlyList<TriggerRecord>>> AcquireDueAsync(DateTimeOffset dueBefore, int limit, string nodeId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var acquired = await inner.AcquireDueAsync(dueBefore, limit, nodeId, now, cancellationToken);
        // 抢到了才启用失败：周期前半段的读写不受影响
        _armed |= acquired.TryGetValue(out var triggers) && triggers.Count > 0;
        return acquired;
    }

    /// <inheritdoc />
    public ValueTask<Result<bool>> TryBeginRunAsync(JobRunRecord run, bool exclusive, CancellationToken cancellationToken)
        => TakeFailure(nameof(TryBeginRunAsync)) ? ValueTask.FromResult<Result<bool>>(Unavailable()) : inner.TryBeginRunAsync(run, exclusive, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<Result> CompleteRunAsync(JobRunRecord run, CancellationToken cancellationToken)
    {
        // 用例要在写回途中做事：等它做完再写
        if (OnCompleting is { } hook)
        {
            await hook();
        }

        return TakeFailure(nameof(CompleteRunAsync)) ? Unavailable() : await inner.CompleteRunAsync(run, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<Result<bool>> BlockTriggerAsync(TriggerRecord trigger, CancellationToken cancellationToken)
        => TakeFailure(nameof(BlockTriggerAsync)) ? ValueTask.FromResult<Result<bool>>(Unavailable()) : inner.BlockTriggerAsync(trigger, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRunRecord>>> ListRunsAsync(JobRunQuery query, CancellationToken cancellationToken) => inner.ListRunsAsync(query, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<long>> CountRunsAsync(JobRunQuery query, CancellationToken cancellationToken) => inner.CountRunsAsync(query, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRunRecord>>> ListRunningRunsAsync(JobName? job, CancellationToken cancellationToken) => inner.ListRunningRunsAsync(job, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRunRecord>>> ListLastRunsAsync(IReadOnlyList<JobName> jobs, CancellationToken cancellationToken) => inner.ListLastRunsAsync(jobs, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> RequestCancelAsync(IReadOnlyList<string> runIds, CancellationToken cancellationToken) => inner.RequestCancelAsync(runIds, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<string>>> ListCancelRequestedRunsAsync(string nodeId, CancellationToken cancellationToken) => inner.ListCancelRequestedRunsAsync(nodeId, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<int>> PurgeRunsAsync(DateTimeOffset before, CancellationToken cancellationToken) => inner.PurgeRunsAsync(before, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result> HeartbeatAsync(SchedulerNodeRecord node, CancellationToken cancellationToken) => inner.HeartbeatAsync(node, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<SchedulerNodeRecord>>> ListNodesAsync(CancellationToken cancellationToken) => inner.ListNodesAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRunRecord>>> RecoverNodesAsync(IReadOnlyList<string> nodeIds, DateTimeOffset now, CancellationToken cancellationToken) => inner.RecoverNodesAsync(nodeIds, now, cancellationToken);

    /// <summary>
    /// 存储不可用的错误
    /// </summary>
    private static Error Unavailable() => Error.Unavailable(SchedulingErrors.StoreUnavailable, SchedulingMessages.StoreUnavailable, MessageArguments.Of(("reason", "test")));

    /// <summary>
    /// 取走一次登记的失败
    /// </summary>
    /// <param name="operation">方法名</param>
    /// <returns>这次调用应当失败为真</returns>
    private bool TakeFailure(string operation)
    {
        // 还没抢到触发器，或这个操作没有剩余的失败次数：照常执行
        if (!_armed || !_failures.TryGetValue(operation, out var left) || left == 0)
        {
            return false;
        }

        _failures[operation] = left - 1;
        return true;
    }
}
