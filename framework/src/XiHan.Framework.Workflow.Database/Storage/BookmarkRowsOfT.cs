// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Tasks;
using XiHan.Framework.Workflow.Abstractions.Values;
using XiHan.Framework.Workflow.Database.Entities;

namespace XiHan.Framework.Workflow.Database.Storage;

/// <summary>
/// 一个分区（平台或租户）的书签表的读写
/// </summary>
/// <remarks>
/// 租户分区的表由持久化按工作单元的租户过滤，查询里不写租户条件。到期查询按到期时间升序，其余查询按创建时间升序，同刻按写入序号。待办查询下推到 SQL：书签行带所属实例的定义名、状态与实例一侧的关键字查询列（标题、关联 ID、定义名），写书签时从同一分区的实例行算出，实例新增或这几列变了由 <see cref="SyncAsync"/> 同步；任务标题查询列写书签时从载荷算出
/// </remarks>
/// <typeparam name="TRow">行类型</typeparam>
/// <typeparam name="TInstance">同一分区的实例行类型</typeparam>
/// <param name="repository">书签行仓储</param>
/// <param name="instances">同一分区的实例行仓储，写书签时从它取定义名与状态</param>
/// <param name="sequence">写入序号，同刻的行按它排先后</param>
internal sealed class BookmarkRows<TRow, TInstance>(IRepository<TRow, string> repository, IRepository<TInstance, string> instances, WriteSequence sequence)
    where TRow : WorkflowBookmarkRow, new()
    where TInstance : WorkflowInstanceRow
{
    /// <summary>
    /// 按 ID 找
    /// </summary>
    /// <param name="id">书签 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>书签；不存在为无值</returns>
    public async ValueTask<Result<Maybe<WorkflowBookmark>>> FindAsync(string id, CancellationToken cancellationToken)
    {
        var found = await repository.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return Result.Success(found.TryGetValue(out var record) ? Maybe.Some(WorkflowJson.DeserializeBookmark(record.Document)) : Maybe.None<WorkflowBookmark>());
    }

    /// <summary>
    /// 按 ID 批量找
    /// </summary>
    /// <param name="ids">书签 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>找到的书签，不存在的不在其中</returns>
    public async ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> FindManyAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
        => ToBookmarks(await RecordQueries.FindManyAsync(repository, ids, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// 实例的全部书签
    /// </summary>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>书签，按创建时间升序</returns>
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ByInstanceAsync(string instanceId, CancellationToken cancellationToken)
        => ListAsync(ByCreation(new Specification<TRow>(record => record.InstanceId == instanceId)), null, cancellationToken);

    /// <summary>
    /// 到期的书签
    /// </summary>
    /// <param name="now">当前时刻</param>
    /// <param name="limit">最多取几条</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>到期的书签，按到期时间升序</returns>
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> DueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        // 没有名额：不访问数据库
        if (limit <= 0)
        {
            return ValueTask.FromResult(Result.Success<IReadOnlyList<WorkflowBookmark>>([]));
        }

        // 到期时间升序，同刻按写入序号升序。不写 DueAt != null：SQL 里 NULL <= 值 本来就不成立，而 SqlSugar 会把该比较翻译成 `<> @参数(NULL)`，永远不匹配
        var query = EntityQuery.All<TRow>()
            .Where(new Specification<TRow>(record => record.DueAt <= now))
            .OrderBy(static record => record.DueAt)
            .OrderBy(static record => record.Sequence)
            .OrderBy(static record => record.Id);
        return ListAsync(query, limit, cancellationToken);
    }

    /// <summary>
    /// 按种类与键找
    /// </summary>
    /// <param name="kind">书签种类</param>
    /// <param name="key">书签的键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>书签，按创建时间升序</returns>
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ByKindAndKeyAsync(string kind, string key, CancellationToken cancellationToken)
        => ListAsync(ByCreation(new Specification<TRow>(record => record.Kind == kind && record.Key == key)), null, cancellationToken);

    /// <summary>
    /// 此刻可以领取的书签
    /// </summary>
    /// <param name="kind">书签种类</param>
    /// <param name="key">书签的键</param>
    /// <param name="now">当前时刻</param>
    /// <param name="limit">最多取几条</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>没有到期时间或已到期的书签，按创建时间升序</returns>
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> AvailableAsync(string kind, string key, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        // 没有名额：不访问数据库
        if (limit <= 0)
        {
            return ValueTask.FromResult(Result.Success<IReadOnlyList<WorkflowBookmark>>([]));
        }

        // 到期条件先写比较再写判空：SqlSugar 把可空 DateTimeOffset 的 `== null || <= 参数` 这一写法翻译失败（KERNEL_UNEXPECTED_001），反过来写正常
        var filter = new Specification<TRow>(record => record.Kind == kind && record.Key == key && (record.DueAt <= now || record.DueAt == null));
        return ListAsync(ByCreation(filter), limit, cancellationToken);
    }

    /// <summary>
    /// 信号书签
    /// </summary>
    /// <param name="signalName">信号名，即信号书签的键</param>
    /// <param name="correlationId">关联 ID；为 <see langword="null"/> 时不按关联过滤</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>书签，按创建时间升序</returns>
    public ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> BySignalAsync(string signalName, string? correlationId, CancellationToken cancellationToken)
    {
        var kind = BookmarkKinds.Signal;
        // 给了关联 ID 时取关联为空或相等的；没给时取该信号的全部
        var filter = correlationId is null
            ? new Specification<TRow>(record => record.Kind == kind && record.Key == signalName)
            : new Specification<TRow>(record => record.Kind == kind && record.Key == signalName && (record.CorrelationId == null || record.CorrelationId == correlationId));
        return ListAsync(ByCreation(filter), null, cancellationToken);
    }

    /// <summary>
    /// 新增或整体替换
    /// </summary>
    /// <remarks>
    /// 先按 ID 批量取回所属实例的行，把定义名、状态与实例一侧的关键字查询列写进书签行：引擎的写回先写实例再写书签，同一事务里读得到刚写的实例
    /// </remarks>
    /// <param name="bookmarks">要写入的书签</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入成功；存储失败时为对应的错误</returns>
    public async ValueTask<Result> SaveAsync(IReadOnlyList<WorkflowBookmark> bookmarks, CancellationToken cancellationToken)
    {
        // 没有要写的：不访问数据库
        if (bookmarks.Count == 0)
        {
            return Result.Success();
        }

        var owners = (await RecordQueries.FindManyAsync(instances, bookmarks.Select(static bookmark => bookmark.InstanceId).Distinct(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false))
            .ToDictionary(static owner => owner.Id, StringComparer.Ordinal);
        return await RecordQueries.UpsertAsync(repository, bookmarks.Select(bookmark => ToRecord(bookmark, owners.GetValueOrDefault(bookmark.InstanceId))).ToList(), Copy, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 把实例的定义名、状态与实例一侧的关键字查询列同步到它们的书签行
    /// </summary>
    /// <remarks>
    /// 实例存储在新增实例、实例的状态、定义名或关键字查询列（标题、关联 ID）变化之后调用；只更新与实例不一致的行
    /// </remarks>
    /// <param name="owners">刚写过的实例行</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>同步成功；存储失败时为对应的错误</returns>
    public async ValueTask<Result> SyncAsync(IReadOnlyList<TInstance> owners, CancellationToken cancellationToken)
    {
        var byId = new Dictionary<string, TInstance>(StringComparer.Ordinal);
        foreach (var owner in owners)
        {
            byId[owner.Id] = owner;
        }

        // 分批取出这些实例的书签行，与实例比较
        foreach (var batch in RecordQueries.Batches(byId.Keys))
        {
            var query = EntityQuery.All<TRow>()
                .Where(new Specification<TRow>(record => batch.Contains(record.InstanceId)))
                .OrderBy(static record => record.Id);
            var rows = await repository.ListAllAsync(query, cancellationToken).ConfigureAwait(false);
            var stale = new List<TRow>();
            // 只挑出与实例不一致的行，一致的不写
            foreach (var row in rows)
            {
                var owner = byId[row.InstanceId];
                var instanceText = InstanceSearchText(owner);
                // 状态、定义名或关键字查询列有一项不同就改成实例现在的值
                if (!string.Equals(row.InstanceStatus, owner.Status, StringComparison.Ordinal) || !string.Equals(row.DefinitionName, owner.DefinitionName, StringComparison.Ordinal) || !string.Equals(row.SearchInstanceText, instanceText, StringComparison.Ordinal))
                {
                    row.InstanceStatus = owner.Status;
                    row.DefinitionName = owner.DefinitionName;
                    row.SearchInstanceText = instanceText;
                    stale.Add(row);
                }
            }

            var updated = await RecordQueries.UpdateManyAsync(repository, stale, cancellationToken).ConfigureAwait(false);
            // 有一批没写成：整体失败，由调用方回滚
            if (updated.IsFailure)
            {
                return updated;
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// 待办查询的一页：所属实例运行中的用户任务书签
    /// </summary>
    /// <remarks>
    /// 按创建时间排序，同刻按写入序号，再按 ID 补成全序
    /// </remarks>
    /// <param name="query">待办查询</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>这一页的书签</returns>
    public async ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ListUserTasksAsync(UserTaskQuery query, CancellationToken cancellationToken)
    {
        // 排序只有创建时间一种，这里只决定升降；写入序号与 ID 随它的方向
        var descending = query.Sorts is [{ Field: UserTaskSortField.CreatedAt, Descending: true }, ..];
        var paged = UserTasks(query)
            .OrderBy(static record => record.CreatedAt, descending)
            .OrderBy(static record => record.Sequence, descending)
            .OrderBy(static record => record.Id, descending)
            .Page(query.Skip, query.Take);
        var records = await repository.ListAsync(paged, cancellationToken).ConfigureAwait(false);
        return ToBookmarks([.. records]);
    }

    /// <summary>
    /// 待办查询的总数
    /// </summary>
    /// <param name="query">待办查询；分页不参与计数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>符合条件的总数</returns>
    public async ValueTask<Result<long>> CountUserTasksAsync(UserTaskQuery query, CancellationToken cancellationToken)
        => await repository.CountAsync(UserTasks(query), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 按 ID 删除
    /// </summary>
    /// <param name="ids">书签 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除成功，不存在的忽略；存储失败时为对应的错误</returns>
    public async ValueTask<Result> DeleteAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var rows = await RecordQueries.FindManyAsync(repository, ids, cancellationToken).ConfigureAwait(false);
        return await RecordQueries.RemoveManyAsync(repository, rows, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 删除这些实例的全部书签
    /// </summary>
    /// <param name="instanceIds">实例 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除成功；存储失败时为对应的错误</returns>
    public async ValueTask<Result> DeleteByInstanceAsync(IReadOnlyList<string> instanceIds, CancellationToken cancellationToken)
    {
        // 实例 ID 分批放进 IN 条件，逐批取出书签再删
        foreach (var batch in RecordQueries.Batches(instanceIds))
        {
            var query = EntityQuery.All<TRow>()
                .Where(new Specification<TRow>(record => batch.Contains(record.InstanceId)))
                .OrderBy(static record => record.Id);
            var owned = await repository.ListAllAsync(query, cancellationToken).ConfigureAwait(false);
            var removed = await RecordQueries.RemoveManyAsync(repository, owned, cancellationToken).ConfigureAwait(false);
            // 有一批没删成：整体失败，由调用方回滚
            if (removed.IsFailure)
            {
                return removed;
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// 待办查询的过滤条件
    /// </summary>
    /// <remarks>
    /// 每个给出的条件一个规约，由查询取交集；没给的条件不写进 SQL（不写 <c>参数 == null ||</c> 这类条件，SqlSugar 对它的翻译不可靠）
    /// </remarks>
    /// <param name="query">待办查询</param>
    /// <returns>只带过滤项的查询，排序与分页由调用方加</returns>
    private static EntityQuery<TRow> UserTasks(UserTaskQuery query)
    {
        var kind = BookmarkKinds.UserTask;
        var running = nameof(WorkflowInstanceStatus.Running);
        // 固定条件：用户任务书签，且所属实例在运行中
        var filtered = EntityQuery.All<TRow>().Where(new Specification<TRow>(record => record.Kind == kind && record.InstanceStatus == running));
        // 办理人就是用户任务书签的键
        if (query.AssigneeId is { } assigneeId)
        {
            filtered = filtered.Where(new Specification<TRow>(record => record.Key == assigneeId));
        }

        // 只看某个实例的待办
        if (query.InstanceId is { } instanceId)
        {
            filtered = filtered.Where(new Specification<TRow>(record => record.InstanceId == instanceId));
        }

        // 只看某个节点的待办
        if (query.NodeId is { } nodeId)
        {
            filtered = filtered.Where(new Specification<TRow>(record => record.NodeId == nodeId));
        }

        // 只看某个定义的待办
        if (query.DefinitionName is { } name)
        {
            var definitionName = name.Value;
            filtered = filtered.Where(new Specification<TRow>(record => record.DefinitionName == definitionName));
        }

        // 创建时间的范围：含起点
        if (query.CreatedFrom is { } createdFrom)
        {
            filtered = filtered.Where(new Specification<TRow>(record => record.CreatedAt >= createdFrom));
        }

        // 创建时间的范围：不含终点
        if (query.CreatedTo is { } createdTo)
        {
            filtered = filtered.Where(new Specification<TRow>(record => record.CreatedAt < createdTo));
        }

        if (WorkflowKeyword.Normalize(query.Keyword) is { } keyword)
        {
            // 任务标题，或实例一侧的标题、关联 ID、定义名任一包含即匹配（实例一侧一列里以分隔符隔开，折叠后的关键字里没有分隔符，不跨字段）；两边都已小写折叠（EF Core 与 PostgreSQL、Oracle 的匹配区分大小写），按字面由持久化的 Contains 保证（ADR-0098）；每列先判非空，升级前写入、还没回填的行不匹配
            filtered = filtered.Where(new Specification<TRow>(record => (record.SearchTitle != null && record.SearchTitle.Contains(keyword)) || (record.SearchInstanceText != null && record.SearchInstanceText.Contains(keyword))));
        }

        return filtered;
    }

    /// <summary>
    /// 创建时间升序、同刻按写入序号升序、再按 ID 补成全序的查询
    /// </summary>
    /// <param name="filter">过滤条件</param>
    /// <returns>带过滤与排序的查询，排序是全序，可以分页</returns>
    private static EntityQuery<TRow> ByCreation(Specification<TRow> filter)
        => EntityQuery.All<TRow>().Where(filter).OrderBy(static record => record.CreatedAt).OrderBy(static record => record.Sequence).OrderBy(static record => record.Id);

    /// <summary>
    /// 按查询读完（或读到上限）并反序列化
    /// </summary>
    /// <param name="query">带过滤与全序排序的查询</param>
    /// <param name="limit">最多取几条；为 <see langword="null"/> 时读完</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>书签，次序与查询一致</returns>
    private async ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> ListAsync(EntityQuery<TRow> query, int? limit, CancellationToken cancellationToken)
        => ToBookmarks(limit is { } max
            ? await RecordQueries.ListUpToAsync(repository, query, max, cancellationToken).ConfigureAwait(false)
            : await repository.ListAllAsync(query, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// 多行 → 书签
    /// </summary>
    /// <param name="records">书签行</param>
    /// <returns>书签，次序与入参一致</returns>
    private static Result<IReadOnlyList<WorkflowBookmark>> ToBookmarks(IReadOnlyList<TRow> records)
        => Result.Success<IReadOnlyList<WorkflowBookmark>>(records.Select(static record => WorkflowJson.DeserializeBookmark(record.Document)).ToList());

    /// <summary>
    /// 书签 → 行
    /// </summary>
    /// <remarks>
    /// 序号只对新增的行生效，替换已有行时 <see cref="Copy"/> 不复制它；租户列由持久化在新增时写入。所属实例的行不存在（定义级定时书签）时定义名、状态与实例一侧的关键字查询列为空；任务标题查询列取自载荷的 <c>title</c>
    /// </remarks>
    /// <param name="bookmark">书签</param>
    /// <param name="owner">所属实例的行；不存在为 <see langword="null"/></param>
    /// <returns>新的书签行</returns>
    private TRow ToRecord(WorkflowBookmark bookmark, TInstance? owner)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        var row = new TRow
        {
            Id = bookmark.Id,
            Sequence = sequence.Next(),
            InstanceId = bookmark.InstanceId,
            NodeInstanceId = bookmark.NodeInstanceId,
            Kind = bookmark.Kind,
            Key = bookmark.Key,
            CorrelationId = bookmark.CorrelationId,
            DueAt = bookmark.DueAt,
            CreatedAt = bookmark.CreatedAt,
            Document = WorkflowJson.Serialize(bookmark),
        };
        RefreshQueryColumns(row, bookmark, owner, apply: true);
        return row;
    }

    /// <summary>
    /// 由书签与所属实例行算出书签行的查询列，返回它们与行里现有的值是否不同
    /// </summary>
    /// <remarks>
    /// 查询列是升级时给已有行的表加的五列：节点 ID、所属实例的定义名与状态、任务标题与实例一侧的关键字查询列（ADR-0096、ADR-0099）；前两类取自所属实例的行，所属实例的行不存在（定义级定时书签）时为空。写入行与回填（<see cref="DatabaseWorkflowBackfill"/>，ADR-0304）共用这一份算法。<paramref name="apply"/> 为假时只比较、不改行
    /// </remarks>
    /// <param name="row">书签行</param>
    /// <param name="bookmark">书签</param>
    /// <param name="owner">所属实例的行；不存在为 <see langword="null"/></param>
    /// <param name="apply">是否把算出的值写进行；为假时只比较</param>
    /// <returns>与行里现有的值不同为真</returns>
    internal static bool RefreshQueryColumns(TRow row, WorkflowBookmark bookmark, TInstance? owner, bool apply)
    {
        var nodeId = bookmark.NodeId;
        var definitionName = owner?.DefinitionName;
        var instanceStatus = owner?.Status;
        var searchTitle = TaskTitle(bookmark) is { } title ? WorkflowKeyword.Fold(title) : null;
        var searchInstanceText = owner is null ? null : InstanceSearchText(owner);
        var stale = !QueryColumns.SameText(row.NodeId, nodeId)
            || !QueryColumns.SameText(row.DefinitionName, definitionName)
            || !QueryColumns.SameText(row.InstanceStatus, instanceStatus)
            || !QueryColumns.SameText(row.SearchTitle, searchTitle)
            || !QueryColumns.SameText(row.SearchInstanceText, searchInstanceText);
        // 比较完再写，返回的仍是改之前是否不同
        if (apply)
        {
            row.NodeId = nodeId;
            row.DefinitionName = definitionName;
            row.InstanceStatus = instanceStatus;
            row.SearchTitle = searchTitle;
            row.SearchInstanceText = searchInstanceText;
        }

        return stale;
    }

    /// <summary>
    /// 由所属实例行算出书签行的实例一侧关键字查询列
    /// </summary>
    /// <remarks>
    /// 实例行的 <c>SearchText</c>（标题与关联 ID）再拼上折叠后的定义名，结果与 <c>WorkflowKeyword.Join(标题, 关联 ID, 定义名)</c> 相同：<c>SearchText</c> 就是前两个字段的 <c>Join</c>，这里只按同一分隔符接上第三个字段，不必从文档取回标题。实例行的 <c>SearchText</c> 为空（升级前写入、还没回填）时为空，与实例列表一样不被关键字匹配
    /// </remarks>
    /// <param name="owner">所属实例的行</param>
    /// <returns>关键字查询列的文本；实例行还没有这一列的值时为 <see langword="null"/></returns>
    private static string? InstanceSearchText(TInstance owner)
        => owner.SearchText is { } text ? string.Join(WorkflowKeyword.FieldSeparator, text, WorkflowKeyword.Fold(owner.DefinitionName)) : null;

    /// <summary>
    /// 用户任务书签载荷里的任务标题
    /// </summary>
    /// <remarks>
    /// 与 <c>UserTask.From</c> 取标题的方式相同；没有或不是字符串为空
    /// </remarks>
    /// <param name="bookmark">书签</param>
    /// <returns>任务标题；没有或不是字符串为 <see langword="null"/></returns>
    private static string? TaskTitle(WorkflowBookmark bookmark)
        => bookmark.Payload.TryGetPropertyValue(UserTaskPayloadKeys.Title, out var title) && title is JsonValue value ? WorkflowValues.AsString(value) : null;

    /// <summary>
    /// 把新行的内容复制到已有行上
    /// </summary>
    /// <param name="source">新内容</param>
    /// <param name="target">已取回的行，标识、写入序号与租户列不动</param>
    private static void Copy(TRow source, TRow target)
    {
        // 除标识、写入序号与租户列外整体替换
        target.InstanceId = source.InstanceId;
        target.NodeInstanceId = source.NodeInstanceId;
        target.NodeId = source.NodeId;
        target.DefinitionName = source.DefinitionName;
        target.InstanceStatus = source.InstanceStatus;
        target.SearchTitle = source.SearchTitle;
        target.SearchInstanceText = source.SearchInstanceText;
        target.Kind = source.Kind;
        target.Key = source.Key;
        target.CorrelationId = source.CorrelationId;
        target.DueAt = source.DueAt;
        target.CreatedAt = source.CreatedAt;
        target.Document = source.Document;
    }
}
