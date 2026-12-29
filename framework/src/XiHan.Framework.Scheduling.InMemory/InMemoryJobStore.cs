// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Storage;

namespace XiHan.Framework.Scheduling.InMemory;

/// <summary>
/// 进程内作业存储
/// </summary>
/// <remarks>
/// 作业、触发器、运行历史（有界，超出丢弃最旧的已结束记录）与节点都在内存里，读出来的是深拷贝。不跨实例共享（<see cref="IsShared"/> 为假）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class InMemoryJobStore : IJobStore
{
    /// <summary>
    /// 保护全部表
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// 作业，按名
    /// </summary>
    private readonly SortedDictionary<string, JobRecord> _jobs = new(StringComparer.Ordinal);

    /// <summary>
    /// 触发器，按键文本（作业名/触发器名）
    /// </summary>
    private readonly SortedDictionary<string, TriggerRecord> _triggers = new(StringComparer.Ordinal);

    /// <summary>
    /// 运行记录，按运行 ID
    /// </summary>
    private readonly Dictionary<string, JobRunRecord> _runs = new(StringComparer.Ordinal);

    /// <summary>
    /// 运行记录的写入顺序，淘汰最旧的已结束记录用
    /// </summary>
    private readonly List<string> _runOrder = [];

    /// <summary>
    /// 节点，按 ID
    /// </summary>
    private readonly SortedDictionary<string, SchedulerNodeRecord> _nodes = new(StringComparer.Ordinal);

    /// <summary>
    /// 运行历史上限
    /// </summary>
    private readonly int _maxRuns;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">内存存储的选项</param>
    public InMemoryJobStore(InMemorySchedulingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _maxRuns = options.MaxRuns;
    }

    /// <inheritdoc />
    public bool IsShared => false;

    /// <summary>
    /// 运行记录数
    /// </summary>
    public int RunCount
    {
        get
        {
            lock (_lock)
            {
                return _runs.Count;
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<Maybe<JobRecord>>> FindJobAsync(JobName name, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return ValueTask.FromResult(Result.Success(_jobs.TryGetValue(name.Value, out var job) ? Maybe.Some(job.Clone()) : Maybe.None<JobRecord>()));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRecord>>> ListJobsAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return ValueTask.FromResult(Result.Success<IReadOnlyList<JobRecord>>(_jobs.Values.Select(static job => job.Clone()).ToList()));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> SaveJobsAsync(IReadOnlyList<JobRecord> jobs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        // 整批在同一把锁内写入，读方看不到只写了一半的批次
        lock (_lock)
        {
            foreach (var job in jobs)
            {
                // 占用的运行 ID 由存储自己维护：替换定义不动它
                var replaced = job.Clone();
                if (_jobs.TryGetValue(job.Name.Value, out var existing))
                {
                    replaced.ActiveRunId = existing.ActiveRunId;
                }

                _jobs[job.Name.Value] = replaced;
            }

            return ValueTask.FromResult(Result.Success());
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> DeleteJobsAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        // 作业与它名下的触发器在同一把锁内一起删，不留下没有作业的触发器
        lock (_lock)
        {
            foreach (var name in names)
            {
                _jobs.Remove(name.Value);
                // 触发器的键是「作业名/触发器名」，按前缀找出这个作业的全部触发器；先取快照再删，避免边遍历边改
                foreach (var key in _triggers.Keys.Where(key => key.StartsWith(name.Value + "/", StringComparison.Ordinal)).ToList())
                {
                    _triggers.Remove(key);
                }
            }

            return ValueTask.FromResult(Result.Success());
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<TriggerRecord>>> ListTriggersAsync(JobName? job, CancellationToken cancellationToken)
    {
        // 锁内查询并拷贝，调用方拿到的是快照，改它不影响存储
        lock (_lock)
        {
            IReadOnlyList<TriggerRecord> listed = _triggers.Values.Where(trigger => job is null || trigger.Job == job.Value).Select(static trigger => trigger.Clone()).ToList();
            return ValueTask.FromResult(Result.Success(listed));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> SaveTriggersAsync(IReadOnlyList<TriggerRecord> triggers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(triggers);
        // 整批在同一把锁内覆盖写入，存的是拷贝
        lock (_lock)
        {
            foreach (var trigger in triggers)
            {
                _triggers[trigger.Key.ToString()] = trigger.Clone();
            }

            return ValueTask.FromResult(Result.Success());
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> DeleteTriggersAsync(IReadOnlyList<TriggerKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        // 整批在同一把锁内删除；不存在的键直接忽略
        lock (_lock)
        {
            foreach (var key in keys)
            {
                _triggers.Remove(key.ToString());
            }

            return ValueTask.FromResult(Result.Success());
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<TriggerRecord>>> AcquireDueAsync(DateTimeOffset dueBefore, int limit, string nodeId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        lock (_lock)
        {
            // 锁内选取并改状态：同一进程里多个引擎（测试）同时抢占也不会拿到同一条
            var acquired = new List<TriggerRecord>();
            foreach (var trigger in _triggers.Values
                .Where(trigger => trigger.State == TriggerState.Waiting && !trigger.Local && trigger.NextFireAt is { } next && next <= dueBefore)
                .OrderBy(static trigger => trigger.NextFireAt)
                .ThenByDescending(static trigger => trigger.Priority)
                .ThenBy(static trigger => trigger.Key.ToString(), StringComparer.Ordinal)
                .Take(Math.Max(0, limit)))
            {
                trigger.State = TriggerState.Acquired;
                trigger.AcquiredBy = nodeId;
                trigger.AcquiredAt = now;
                acquired.Add(trigger.Clone());
            }

            return ValueTask.FromResult(Result.Success<IReadOnlyList<TriggerRecord>>(acquired));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<bool>> TryBeginRunAsync(JobRunRecord run, bool exclusive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        // 作业是否存在、是否被占用、容量是否够，三项判断与登记运行在同一把锁内完成，并发开始时只有一个能成功
        lock (_lock)
        {
            // 作业已被删除：没有可运行的对象
            if (!_jobs.TryGetValue(run.Job.Value, out var job))
            {
                return ValueTask.FromResult<Result<bool>>(Error.NotFound(SchedulingErrors.JobNotFound, SchedulingMessages.JobNotFound, MessageArguments.Of(("name", run.Job.Value))));
            }

            // 独占：作业上已有未结束的运行即拒绝；结束但没清理的占用视为空闲
            if (exclusive && job.ActiveRunId is { } active && _runs.TryGetValue(active, out var current) && current.State == JobRunState.Running)
            {
                return ValueTask.FromResult(Result.Success(false));
            }

            // 新记录且已达上限：先淘汰最旧的已结束记录，全部在运行中腾不出位置时拒绝
            if (!_runs.ContainsKey(run.Id) && _runs.Count >= _maxRuns && !EvictOldestFinished())
            {
                return ValueTask.FromResult<Result<bool>>(Error.Unavailable(SchedulingErrors.StoreCapacity, SchedulingMessages.StoreCapacity, MessageArguments.Of(("store", "runs"), ("limit", _maxRuns))));
            }

            // 独占运行：把作业标成被这次运行占用，直到运行结束才释放
            if (exclusive)
            {
                job.ActiveRunId = run.Id;
            }

            Upsert(run);
            return ValueTask.FromResult(Result.Success(true));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> CompleteRunAsync(JobRunRecord run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        // 写回结果、释放占用、唤醒触发器在同一把锁内完成
        lock (_lock)
        {
            Upsert(run);
            // 占用者仍是这次运行才释放，避免误放后来者的占用
            if (_jobs.TryGetValue(run.Job.Value, out var job) && string.Equals(job.ActiveRunId, run.Id, StringComparison.Ordinal))
            {
                job.ActiveRunId = null;
            }

            // 作业空出来了：因它忙而阻塞的触发器回到等待，重新参与触发
            foreach (var trigger in _triggers.Values)
            {
                if (trigger.Job == run.Job && trigger.State == TriggerState.Blocked)
                {
                    trigger.State = TriggerState.Waiting;
                }
            }

            return ValueTask.FromResult(Result.Success());
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<bool>> BlockTriggerAsync(TriggerRecord trigger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        // 判断占用与改触发器状态在同一把锁内，中间不会插进一次运行结束
        lock (_lock)
        {
            // 作业已被删除：触发器没有归属
            if (!_jobs.TryGetValue(trigger.Job.Value, out var job))
            {
                return ValueTask.FromResult<Result<bool>>(Error.NotFound(SchedulingErrors.JobNotFound, SchedulingMessages.JobNotFound, MessageArguments.Of(("name", trigger.Job.Value))));
            }

            // 与运行结束同一把锁：占用仍在才阻塞，已释放就直接回到等待
            var occupied = job.ActiveRunId is { } active && _runs.TryGetValue(active, out var current) && current.State == JobRunState.Running;
            var stored = trigger.Clone();
            stored.State = occupied ? TriggerState.Blocked : TriggerState.Waiting;
            stored.AcquiredBy = null;
            stored.AcquiredAt = null;
            _triggers[stored.Key.ToString()] = stored;
            return ValueTask.FromResult(Result.Success(occupied));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRunRecord>>> ListRunsAsync(JobRunQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 用到了本实现不认识的条件即失败：不读不认识的条件，也不给出放宽了的结果（ADR-0228）
        if (query.Validate(JobRunQuery.Revision).Error is { } unsupported)
        {
            return ValueTask.FromResult(Result.Failure<IReadOnlyList<JobRunRecord>>(unsupported));
        }

        // 锁内过滤、按计划时间倒序、分页并拷贝，返回的是快照
        lock (_lock)
        {
            IReadOnlyList<JobRunRecord> listed = _runs.Values
                .Where(query.Matches)
                .OrderByDescending(static run => run.ScheduledAt)
                .ThenByDescending(static run => run.Id, StringComparer.Ordinal)
                .Skip(query.Skip)
                .Take(query.Take)
                .Select(static run => run.Clone())
                .ToList();
            return ValueTask.FromResult(Result.Success(listed));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<long>> CountRunsAsync(JobRunQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 用到了本实现不认识的条件即失败：不读不认识的条件，也不给出放宽了的结果（ADR-0228）
        if (query.Validate(JobRunQuery.Revision).Error is { } unsupported)
        {
            return ValueTask.FromResult(Result.Failure<long>(unsupported));
        }

        lock (_lock)
        {
            return ValueTask.FromResult(Result.Success((long)_runs.Values.Count(query.Matches)));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRunRecord>>> ListRunningRunsAsync(JobName? job, CancellationToken cancellationToken)
    {
        // 只列运行中的记录，先开始的在前
        lock (_lock)
        {
            IReadOnlyList<JobRunRecord> listed = _runs.Values
                .Where(run => run.State == JobRunState.Running && (job is null || run.Job == job.Value))
                .OrderBy(static run => run.StartedAt)
                .ThenBy(static run => run.Id, StringComparer.Ordinal)
                .Select(static run => run.Clone())
                .ToList();
            return ValueTask.FromResult(Result.Success(listed));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRunRecord>>> ListLastRunsAsync(IReadOnlyList<JobName> jobs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        // 每个作业取最近结束的一条；运行中的不算
        lock (_lock)
        {
            var wanted = jobs.Select(static job => job.Value).ToHashSet(StringComparer.Ordinal);
            IReadOnlyList<JobRunRecord> listed = _runs.Values
                .Where(run => run.State != JobRunState.Running && run.CompletedAt is not null && wanted.Contains(run.Job.Value))
                .GroupBy(static run => run.Job.Value, StringComparer.Ordinal)
                .Select(static group => group.OrderByDescending(static run => run.CompletedAt).ThenByDescending(static run => run.Id, StringComparer.Ordinal).First().Clone())
                .OrderBy(static run => run.Job.Value, StringComparer.Ordinal)
                .ToList();
            return ValueTask.FromResult(Result.Success(listed));
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> RequestCancelAsync(IReadOnlyList<string> runIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        // 逐项给结果：单个运行找不到不影响其他运行
        lock (_lock)
        {
            var results = new List<Result>(runIds.Count);
            foreach (var id in runIds)
            {
                // 只对运行中的记录打取消标记，真正停下由执行它的节点完成；不存在或已结束的按找不到返回
                if (_runs.TryGetValue(id, out var run) && run.State == JobRunState.Running)
                {
                    run.CancelRequested = true;
                    results.Add(Result.Success());
                }
                else
                {
                    results.Add(Error.NotFound(SchedulingErrors.RunNotFound, SchedulingMessages.RunNotFound, MessageArguments.Of(("id", id))));
                }
            }

            return ValueTask.FromResult<IReadOnlyList<Result>>(results);
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<string>>> ListCancelRequestedRunsAsync(string nodeId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        // 某个节点上被请求取消、但还在运行的记录
        lock (_lock)
        {
            IReadOnlyList<string> ids = _runs.Values.Where(run => run.State == JobRunState.Running && run.CancelRequested && string.Equals(run.NodeId, nodeId, StringComparison.Ordinal)).Select(static run => run.Id).ToList();
            return ValueTask.FromResult(Result.Success(ids));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<int>> PurgeRunsAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        // 记录与写入顺序表同步删除，两张表始终一致
        lock (_lock)
        {
            var purged = 0;
            // 只清理早于界限的已结束记录；先取快照再删，避免边遍历边改
            foreach (var id in _runs.Values.Where(run => run.CompletedAt is { } completed && completed < before).Select(static run => run.Id).ToList())
            {
                _runs.Remove(id);
                _runOrder.Remove(id);
                purged++;
            }

            return ValueTask.FromResult(Result.Success(purged));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> HeartbeatAsync(SchedulerNodeRecord node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        // 心跳即整条覆盖节点记录，首次心跳等于登记
        lock (_lock)
        {
            _nodes[node.Id] = node.Clone();
            return ValueTask.FromResult(Result.Success());
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<SchedulerNodeRecord>>> ListNodesAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return ValueTask.FromResult(Result.Success<IReadOnlyList<SchedulerNodeRecord>>(_nodes.Values.Select(static node => node.Clone()).ToList()));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<JobRunRecord>>> RecoverNodesAsync(IReadOnlyList<string> nodeIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(nodeIds);
        // 接管失联节点：运行标记丢失、触发器放回、节点除名，在同一把锁内完成
        lock (_lock)
        {
            var dead = nodeIds.ToHashSet(StringComparer.Ordinal);
            var lost = new List<JobRunRecord>();
            // 第一步：失联节点上还在运行的记录转为丢失，并收集起来返回给调用方
            foreach (var run in _runs.Values)
            {
                if (run.State == JobRunState.Running && dead.Contains(run.NodeId))
                {
                    run.State = JobRunState.Lost;
                    run.CompletedAt = now;
                    // 运行已丢失，它占着的作业一并释放，后续触发才能继续
                    if (_jobs.TryGetValue(run.Job.Value, out var job) && string.Equals(job.ActiveRunId, run.Id, StringComparison.Ordinal))
                    {
                        job.ActiveRunId = null;
                    }

                    lost.Add(run.Clone());
                }
            }

            // 第二步：让被牵连的触发器重新可触发
            foreach (var trigger in _triggers.Values)
            {
                // 已被失联节点抢占、还没来得及触发：退回等待；没有下次触发时刻的按现在补触发
                if (trigger.State is TriggerState.Acquired && trigger.AcquiredBy is { } holder && dead.Contains(holder))
                {
                    trigger.State = TriggerState.Waiting;
                    trigger.AcquiredBy = null;
                    trigger.AcquiredAt = null;
                    trigger.NextFireAt ??= now;
                }
                else if (trigger.State == TriggerState.Blocked && !_jobs.TryGetValue(trigger.Job.Value, out var job2) || (trigger.State == TriggerState.Blocked && _jobs[trigger.Job.Value].ActiveRunId is null))
                {
                    // 因作业忙而阻塞，但作业已不存在或占用刚被释放：解除阻塞
                    trigger.State = TriggerState.Waiting;
                }
            }

            // 第三步：把失联节点除名
            foreach (var id in nodeIds)
            {
                _nodes.Remove(id);
            }

            return ValueTask.FromResult(Result.Success<IReadOnlyList<JobRunRecord>>(lost.OrderBy(static run => run.Id, StringComparer.Ordinal).ToList()));
        }
    }

    /// <summary>
    /// 写入或替换运行记录，保持写入顺序
    /// </summary>
    /// <param name="run">要写入的运行记录</param>
    private void Upsert(JobRunRecord run)
    {
        // 首次写入才记顺序，替换已有记录不改变它的先后
        if (!_runs.ContainsKey(run.Id))
        {
            _runOrder.Add(run.Id);
        }

        _runs[run.Id] = run.Clone();
    }

    /// <summary>
    /// 淘汰最旧的已结束记录
    /// </summary>
    /// <remarks>
    /// 全部在运行中时无法淘汰
    /// </remarks>
    /// <returns>腾出了一个位置为真；全部在运行中时为假</returns>
    private bool EvictOldestFinished()
    {
        // 写入顺序从旧到新，遇到第一条已结束的就淘汰它
        for (var index = 0; index < _runOrder.Count; index++)
        {
            var id = _runOrder[index];
            if (_runs.TryGetValue(id, out var run) && run.State != JobRunState.Running)
            {
                _runs.Remove(id);
                _runOrder.RemoveAt(index);
                return true;
            }
        }

        return false;
    }
}
