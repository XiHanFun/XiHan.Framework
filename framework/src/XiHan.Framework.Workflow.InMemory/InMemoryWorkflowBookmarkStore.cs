// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Storage;
using XiHan.Framework.Workflow.Abstractions.Tasks;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.InMemory;

/// <summary>
/// 有界内存的书签存储
/// </summary>
/// <remarks>
/// 按分区（平台或租户）隔离：键是分区加 ID，查询只看给定分区。保存与返回都是深拷贝；按实例建索引；容量按全部分区合计。没有事务：写入立即生效。待办查询与同一特性的实例存储连接，取实例的状态、定义名、标题与关联 ID
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class InMemoryWorkflowBookmarkStore : IWorkflowBookmarkStore
{
    /// <summary>
    /// 保护表的锁
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// 分区与书签 ID → (书签, 写入序号)
    /// </summary>
    private readonly Dictionary<PartitionKey, (WorkflowBookmark Bookmark, long Sequence)> _bookmarks = [];

    /// <summary>
    /// 分区与实例 ID → 它的书签 ID
    /// </summary>
    private readonly Dictionary<PartitionKey, HashSet<string>> _byInstance = [];

    /// <summary>
    /// 容量
    /// </summary>
    private readonly int _capacity;

    /// <summary>
    /// 同一特性的实例存储：待办查询按它取实例的状态、定义名、标题与关联 ID
    /// </summary>
    private readonly InMemoryWorkflowInstanceStore _instances;

    /// <summary>
    /// 写入序号
    /// </summary>
    private long _sequence;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">内存工作流选项，提供书签容量</param>
    /// <param name="instances">同一特性的实例存储，待办查询要用它连接实例</param>
    public InMemoryWorkflowBookmarkStore(InMemoryWorkflowOptions options, InMemoryWorkflowInstanceStore instances)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(instances);
        _instances = instances;
        _capacity = options.MaxBookmarks;
    }

    /// <summary>
    /// 当前条数（全部分区）
    /// </summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _bookmarks.Count;
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<Maybe<WorkflowBookmark>>> FindAsync(string? tenantId, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_lock)
        {
            return ValueTask.FromResult(Result.Success(_bookmarks.TryGetValue(PartitionKey.In(tenantId, id), out var entry) ? Maybe.Some(WorkflowJson.Clone(entry.Bookmark)) : Maybe.None<WorkflowBookmark>()));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> FindManyAsync(string? tenantId, IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        // 在锁里查并拷贝：返回的都是副本，调用方改它不影响表
        lock (_lock)
        {
            // 重复的 ID 只取一次，不存在或在别的分区的 ID 跳过
            IReadOnlyList<WorkflowBookmark> found = ids.Distinct(StringComparer.Ordinal)
                .Select(id => _bookmarks.TryGetValue(PartitionKey.In(tenantId, id), out var entry) ? entry.Bookmark : null)
                .OfType<WorkflowBookmark>()
                .Select(WorkflowJson.Clone)
                .ToList();
            return ValueTask.FromResult(Result.Success(found));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ByInstanceAsync(string? tenantId, string instanceId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instanceId);
        lock (_lock)
        {
            return ValueTask.FromResult(Result.Success<IReadOnlyList<WorkflowBookmark>>(Ordered(_byInstance.TryGetValue(PartitionKey.In(tenantId, instanceId), out var ids) ? ids.Select(id => _bookmarks[PartitionKey.In(tenantId, id)]) : [])));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> DueAsync(string? tenantId, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        // 在锁里查并拷贝，返回副本
        lock (_lock)
        {
            // 到期最早的在前，同刻按写入先后，取够一批为止；没有到期时间的书签不参与
            IReadOnlyList<WorkflowBookmark> due = InPartition(tenantId)
                .Where(entry => entry.Bookmark.DueAt is { } dueAt && dueAt <= now)
                .OrderBy(static entry => entry.Bookmark.DueAt)
                .ThenBy(static entry => entry.Sequence)
                .Take(Math.Max(0, limit))
                .Select(static entry => WorkflowJson.Clone(entry.Bookmark))
                .ToList();
            return ValueTask.FromResult(Result.Success(due));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ByKindAndKeyAsync(string? tenantId, string kind, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(key);
        lock (_lock)
        {
            return ValueTask.FromResult(Result.Success<IReadOnlyList<WorkflowBookmark>>(Ordered(InPartition(tenantId).Where(entry => string.Equals(entry.Bookmark.Kind, kind, StringComparison.Ordinal) && string.Equals(entry.Bookmark.Key, key, StringComparison.Ordinal)))));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ListUserTasksAsync(string? tenantId, UserTaskQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 用到了本实现不认识的条件即失败：不读不认识的条件，也不给出放宽了的结果（ADR-0228）
        if (query.Validate(UserTaskQuery.Revision).Error is { } unsupported)
        {
            return ValueTask.FromResult(Result.Failure<IReadOnlyList<WorkflowBookmark>>(unsupported));
        }

        var matched = UserTasks(tenantId, query);
        // 唯一的排序字段是创建时间：第一项决定方向，缺省升序
        var ordered = query.Sorts is [{ Field: UserTaskSortField.CreatedAt, Descending: true }, ..]
            ? matched.OrderByDescending(static entry => entry.Bookmark.CreatedAt).ThenByDescending(static entry => entry.Sequence)
            : matched.OrderBy(static entry => entry.Bookmark.CreatedAt).ThenBy(static entry => entry.Sequence);
        IReadOnlyList<WorkflowBookmark> page = ordered.Skip(query.Skip).Take(query.Take).Select(static entry => entry.Bookmark).ToList();
        return ValueTask.FromResult(Result.Success(page));
    }

    /// <inheritdoc />
    public ValueTask<Result<long>> CountUserTasksAsync(string? tenantId, UserTaskQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 用到了本实现不认识的条件即失败：不读不认识的条件，也不给出放宽了的结果（ADR-0228）
        if (query.Validate(UserTaskQuery.Revision).Error is { } unsupported)
        {
            return ValueTask.FromResult(Result.Failure<long>(unsupported));
        }

        return ValueTask.FromResult(Result.Success((long)UserTasks(tenantId, query).Count));
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> AvailableAsync(string? tenantId, string kind, string key, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(key);
        // 在锁里查并拷贝，返回副本
        lock (_lock)
        {
            // 种类与键都相同，且没有到期时间或已经到期的才可领取
            IReadOnlyList<WorkflowBookmark> available = Ordered(InPartition(tenantId).Where(entry =>
                    string.Equals(entry.Bookmark.Kind, kind, StringComparison.Ordinal)
                    && string.Equals(entry.Bookmark.Key, key, StringComparison.Ordinal)
                    && (entry.Bookmark.DueAt is not { } dueAt || dueAt <= now)), Math.Max(0, limit));
            return ValueTask.FromResult(Result.Success(available));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> BySignalAsync(string? tenantId, string signalName, string? correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(signalName);
        lock (_lock)
        {
            return ValueTask.FromResult(Result.Success<IReadOnlyList<WorkflowBookmark>>(Ordered(InPartition(tenantId).Where(entry =>
                string.Equals(entry.Bookmark.Kind, BookmarkKinds.Signal, StringComparison.Ordinal)
                && string.Equals(entry.Bookmark.Key, signalName, StringComparison.Ordinal)
                && (correlationId is null || entry.Bookmark.CorrelationId is null || string.Equals(entry.Bookmark.CorrelationId, correlationId, StringComparison.Ordinal))))));
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> SaveAsync(string? tenantId, IReadOnlyList<WorkflowBookmark> bookmarks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bookmarks);
        // 先核对整批的归属，再动表
        foreach (var bookmark in bookmarks)
        {
            PartitionKey.EnsureOwned(tenantId, bookmark.TenantId, "bookmark", bookmark.Id);
        }

        // 容量判定与写入在同一次持锁里，中间插不进别的写入
        lock (_lock)
        {
            // 整批里表上还没有的才占新的容量
            var added = bookmarks.Select(bookmark => PartitionKey.In(tenantId, bookmark.Id)).Distinct().Count(key => !_bookmarks.ContainsKey(key));
            // 装不下：整批都不写
            if (_bookmarks.Count + added > _capacity)
            {
                return ValueTask.FromResult(Result.Failure(Error.Unavailable(WorkflowErrors.StoreCapacity, WorkflowMessages.StoreCapacity, MessageArguments.Of(("store", "bookmarks"), ("limit", _capacity)))));
            }

            // 逐条写入副本，同时维护按实例的索引
            foreach (var bookmark in bookmarks)
            {
                var key = PartitionKey.In(tenantId, bookmark.Id);
                // 覆盖已有的书签时沿用原来的写入序号，先后次序不变
                var sequence = _bookmarks.TryGetValue(key, out var existing) ? existing.Sequence : ++_sequence;
                _bookmarks[key] = (WorkflowJson.Clone(bookmark), sequence);
                var owner = PartitionKey.In(tenantId, bookmark.InstanceId);
                // 这个实例的第一个书签：先建它的索引项
                if (!_byInstance.TryGetValue(owner, out var ids))
                {
                    ids = new HashSet<string>(StringComparer.Ordinal);
                    _byInstance[owner] = ids;
                }

                ids.Add(bookmark.Id);
            }

            return ValueTask.FromResult(Result.Success());
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> DeleteAsync(string? tenantId, IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        // 两张表在同一次持锁里改，索引与书签始终一致
        lock (_lock)
        {
            // 逐个删除，不存在的 ID 跳过
            foreach (var id in ids)
            {
                // 真的删掉了才需要改索引
                if (_bookmarks.Remove(PartitionKey.In(tenantId, id), out var entry))
                {
                    var owner = PartitionKey.In(tenantId, entry.Bookmark.InstanceId);
                    if (_byInstance.TryGetValue(owner, out var set))
                    {
                        set.Remove(id);
                        // 实例的最后一个书签也没了：索引项一并移除，不留空集合
                        if (set.Count == 0)
                        {
                            _byInstance.Remove(owner);
                        }
                    }
                }
            }

            return ValueTask.FromResult(Result.Success());
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> DeleteByInstanceAsync(string? tenantId, IReadOnlyList<string> instanceIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instanceIds);
        // 两张表在同一次持锁里改，索引与书签始终一致
        lock (_lock)
        {
            // 逐个实例删除它的全部书签
            foreach (var instanceId in instanceIds)
            {
                // 没有书签的实例跳过
                if (_byInstance.Remove(PartitionKey.In(tenantId, instanceId), out var ids))
                {
                    foreach (var id in ids)
                    {
                        _bookmarks.Remove(PartitionKey.In(tenantId, id));
                    }
                }
            }

            return ValueTask.FromResult(Result.Success());
        }
    }

    /// <summary>
    /// 一个分区里的书签（调用方持锁）
    /// </summary>
    /// <param name="tenantId">租户 ID，即分区；平台为 <see langword="null"/></param>
    /// <returns>该分区的书签与写入序号，是表里的原件而不是副本</returns>
    private IEnumerable<(WorkflowBookmark Bookmark, long Sequence)> InPartition(string? tenantId)
    {
        var partition = PartitionKey.Of(tenantId);
        return _bookmarks.Where(entry => string.Equals(entry.Key.Tenant, partition, StringComparison.Ordinal)).Select(static entry => entry.Value);
    }

    /// <summary>
    /// 满足待办查询条件的用户任务书签（深拷贝，未排序）
    /// </summary>
    /// <remarks>
    /// 先在本表的锁里按书签自己的列筛出候选并拷贝，放锁之后再问实例存储哪些实例在运行中：两把锁不嵌套，不会死锁。没有事务，两步之间实例的状态可能变化
    /// </remarks>
    /// <param name="tenantId">租户 ID，即分区；平台为 <see langword="null"/></param>
    /// <param name="query">待办查询条件；排序与分页由调用方处理</param>
    /// <returns>满足条件的书签与写入序号；没有为空列表</returns>
    private List<(WorkflowBookmark Bookmark, long Sequence)> UserTasks(string? tenantId, UserTaskQuery query)
    {
        List<(WorkflowBookmark Bookmark, long Sequence)> candidates;
        // 第一步：只用书签自己的列筛选，并在锁里拷贝出来
        lock (_lock)
        {
            candidates = InPartition(tenantId)
                .Where(entry => string.Equals(entry.Bookmark.Kind, BookmarkKinds.UserTask, StringComparison.Ordinal)
                    && (query.AssigneeId is null || string.Equals(entry.Bookmark.Key, query.AssigneeId, StringComparison.Ordinal))
                    && (query.InstanceId is null || string.Equals(entry.Bookmark.InstanceId, query.InstanceId, StringComparison.Ordinal))
                    && (query.NodeId is null || string.Equals(entry.Bookmark.NodeId, query.NodeId, StringComparison.Ordinal))
                    && (query.CreatedFrom is not { } from || entry.Bookmark.CreatedAt >= from)
                    && (query.CreatedTo is not { } to || entry.Bookmark.CreatedAt < to))
                .Select(static entry => (WorkflowJson.Clone(entry.Bookmark), entry.Sequence))
                .ToList();
        }

        // 第二步：取候选所属的、在运行中的实例
        var running = _instances.RunningDefinitions(tenantId, candidates.Select(static entry => entry.Bookmark.InstanceId).Distinct(StringComparer.Ordinal));
        var keyword = WorkflowKeyword.Normalize(query.Keyword);
        // 第三步：实例不在运行中的去掉，再按定义名与关键字筛
        return candidates.Where(entry => running.TryGetValue(entry.Bookmark.InstanceId, out var owner)
            && (query.DefinitionName is not { } name || owner.Definition == name)
            && (keyword is null || WorkflowKeyword.Matches(keyword, TaskTitle(entry.Bookmark), owner.Title, owner.Definition.Value, owner.CorrelationId))).ToList();
    }

    /// <summary>
    /// 用户任务书签载荷里的任务标题
    /// </summary>
    /// <remarks>
    /// 与 <see cref="UserTask.From"/> 取标题的方式相同；没有或不是字符串为空
    /// </remarks>
    /// <param name="bookmark">书签</param>
    /// <returns>任务标题；没有为 <see langword="null"/></returns>
    private static string? TaskTitle(WorkflowBookmark bookmark)
        => bookmark.Payload.TryGetPropertyValue(UserTaskPayloadKeys.Title, out var title) && title is JsonValue value ? WorkflowValues.AsString(value) : null;

    /// <summary>
    /// 创建时间升序、同刻按写入顺序，深拷贝
    /// </summary>
    /// <param name="entries">书签与写入序号</param>
    /// <param name="limit">最多取几条，缺省不限</param>
    /// <returns>排好序的副本</returns>
    private static List<WorkflowBookmark> Ordered(IEnumerable<(WorkflowBookmark Bookmark, long Sequence)> entries, int limit = int.MaxValue)
        => entries.OrderBy(static entry => entry.Bookmark.CreatedAt).ThenBy(static entry => entry.Sequence).Take(limit).Select(static entry => WorkflowJson.Clone(entry.Bookmark)).ToList();
}
