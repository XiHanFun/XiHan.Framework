// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Database.Entities;

namespace XiHan.Framework.Workflow.Database.Storage;

/// <summary>
/// 一张定义表（平台或租户分区）的读写
/// </summary>
/// <remarks>
/// 租户分区的表由持久化按工作单元的租户过滤，查询里不写租户条件；平台分区的表只有平台的行。定义以 JSON 文档存储，读出来的对象天然是快照
/// </remarks>
/// <typeparam name="TRow">行类型</typeparam>
/// <param name="repository">定义行仓储</param>
internal sealed class DefinitionRows<TRow>(IRepository<TRow, string> repository)
    where TRow : WorkflowDefinitionRow, new()
{
    /// <summary>
    /// 按 ID 找
    /// </summary>
    /// <param name="id">定义 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>定义；不存在为无值，文档不合法时为失败</returns>
    public async ValueTask<Result<Maybe<WorkflowDefinition>>> FindAsync(string id, CancellationToken cancellationToken)
    {
        var found = await repository.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return found.TryGetValue(out var record) ? ToDefinition(record).Map(static definition => Maybe.Some(definition)) : Result.Success(Maybe.None<WorkflowDefinition>());
    }

    /// <summary>
    /// 按 ID 批量找
    /// </summary>
    /// <param name="ids">定义 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>找到的定义，不存在的不在其中；有文档不合法时为失败</returns>
    public async ValueTask<Result<IReadOnlyList<WorkflowDefinition>>> FindManyAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
        => ToDefinitions(await RecordQueries.FindManyAsync(repository, ids, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// 按名字与版本找
    /// </summary>
    /// <param name="name">定义名</param>
    /// <param name="version">版本号</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>定义；不存在为无值，文档不合法时为失败</returns>
    public ValueTask<Result<Maybe<WorkflowDefinition>>> FindAsync(WorkflowName name, int version, CancellationToken cancellationToken)
    {
        var value = name.Value;
        return FirstAsync(EntityQuery.All<TRow>().Where(new Specification<TRow>(record => record.Name == value && record.Version == version)), cancellationToken);
    }

    /// <summary>
    /// 该名字下版本号最大的已发布定义
    /// </summary>
    /// <param name="name">定义名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>定义；没有已发布的为无值，文档不合法时为失败</returns>
    public ValueTask<Result<Maybe<WorkflowDefinition>>> FindLatestPublishedAsync(WorkflowName name, CancellationToken cancellationToken)
    {
        var value = name.Value;
        var published = nameof(WorkflowDefinitionStatus.Published);
        return FirstAsync(
            EntityQuery.All<TRow>()
                .Where(new Specification<TRow>(record => record.Name == value && record.Status == published))
                .OrderBy(static record => record.Version, descending: true),
            cancellationToken);
    }

    /// <summary>
    /// 该名字下的最大版本号，没有为 0
    /// </summary>
    /// <param name="name">定义名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>最大版本号</returns>
    public async ValueTask<Result<int>> MaxVersionAsync(WorkflowName name, CancellationToken cancellationToken)
    {
        var value = name.Value;
        // 按版本降序只取第一条，就是最大的版本
        var query = EntityQuery.All<TRow>()
            .Where(new Specification<TRow>(record => record.Name == value))
            .OrderBy(static record => record.Version, descending: true)
            .Page(0, 1);
        var top = await repository.ListAsync(query, cancellationToken).ConfigureAwait(false);
        return top.Count == 0 ? 0 : top[0].Version;
    }

    /// <summary>
    /// 列表：名字升序、版本降序
    /// </summary>
    /// <param name="name">定义名；为 <see langword="null"/> 时不过滤</param>
    /// <param name="status">状态；为 <see langword="null"/> 时不过滤</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部符合条件的定义；有文档不合法时为失败</returns>
    public async ValueTask<Result<IReadOnlyList<WorkflowDefinition>>> ListAsync(WorkflowName? name, WorkflowDefinitionStatus? status, CancellationToken cancellationToken)
    {
        var query = EntityQuery.All<TRow>();
        // 给出了定义名才加条件
        if (name is { } wanted)
        {
            var value = wanted.Value;
            query = query.Where(new Specification<TRow>(record => record.Name == value));
        }

        // 给出了状态才加条件
        if (status is { } state)
        {
            var statusName = state.ToString();
            query = query.Where(new Specification<TRow>(record => record.Status == statusName));
        }

        // 名字升序、版本降序；再按 ID 把排序补成全序，分页才稳定
        query = query.OrderBy(static record => record.Name).OrderBy(static record => record.Version, descending: true).OrderBy(static record => record.Id);
        return ToDefinitions(await RecordQueries.ListAllAsync(repository, query, null, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// 定义查询的一页摘要
    /// </summary>
    /// <remarks>
    /// 过滤、排序与分页都在 SQL 里；按排序字段与方向，再接名字升序、版本降序与 ID 补成全序（<see cref="Sorted"/>）。仓储读回整行，摘要从文档取，与按 ID 找到的定义一致
    /// </remarks>
    /// <param name="query">定义查询</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>这一页的摘要；有文档不合法时为失败</returns>
    public async ValueTask<Result<IReadOnlyList<WorkflowDefinitionSummary>>> ListSummariesAsync(WorkflowDefinitionQuery query, CancellationToken cancellationToken)
    {
        var paged = Sorted(Filter(query), query).Page(query.Skip, query.Take);
        var definitions = ToDefinitions([.. await repository.ListAsync(paged, cancellationToken).ConfigureAwait(false)]);
        return definitions.TryGetValue(out var values)
            ? Result.Success<IReadOnlyList<WorkflowDefinitionSummary>>(values.Select(WorkflowDefinitionSummary.From).ToList())
            : definitions.Error!;
    }

    /// <summary>
    /// 定义查询的总数
    /// </summary>
    /// <param name="query">定义查询；分页与排序不参与计数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>符合条件的总数</returns>
    public async ValueTask<Result<long>> CountAsync(WorkflowDefinitionQuery query, CancellationToken cancellationToken)
        => await repository.CountAsync(Filter(query), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 新增或整体替换
    /// </summary>
    /// <param name="definitions">要写入的定义</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入成功；存储失败时为对应的错误</returns>
    public ValueTask<Result> SaveAsync(IReadOnlyList<WorkflowDefinition> definitions, CancellationToken cancellationToken)
        => RecordQueries.UpsertAsync(repository, definitions.Select(ToRecord).ToList(), Copy, cancellationToken);

    /// <summary>
    /// 删除，不存在的忽略
    /// </summary>
    /// <param name="ids">定义 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除成功；存储失败时为对应的错误</returns>
    public async ValueTask<Result> DeleteAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var rows = await RecordQueries.FindManyAsync(repository, ids, cancellationToken).ConfigureAwait(false);
        return await RecordQueries.RemoveManyAsync(repository, rows, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 把定义查询的过滤项逐项翻译成条件
    /// </summary>
    /// <remarks>
    /// 每个给出的条件一个规约，由查询取交集；没给的条件不写进 SQL（不写 <c>参数 == null ||</c> 这类条件，SqlSugar 对它的翻译不可靠）。关键字对查询列做包含判断：两边都已小写折叠，按字面由持久化的 <c>Contains</c> 保证（RFC-0005，ADR-0098）；先判非空，升级前写入、还没回填的行不匹配
    /// </remarks>
    /// <param name="query">定义查询</param>
    /// <returns>只带过滤项的查询，排序与分页由调用方加</returns>
    private static EntityQuery<TRow> Filter(WorkflowDefinitionQuery query)
    {
        var filtered = EntityQuery.All<TRow>();
        // 空白的关键字规范化后为空，等于不过滤
        if (WorkflowKeyword.Normalize(query.Keyword) is { } keyword)
        {
            filtered = filtered.Where(new Specification<TRow>(record => record.SearchText != null && record.SearchText.Contains(keyword)));
        }

        // 按定义名等值过滤
        if (query.Name is { } name)
        {
            var value = name.Value;
            filtered = filtered.Where(new Specification<TRow>(record => record.Name == value));
        }

        // 按分类等值过滤
        if (query.Category is { } category)
        {
            filtered = filtered.Where(new Specification<TRow>(record => record.Category == category));
        }

        // 按状态等值过滤，列里存的是状态名
        if (query.Status is { } status)
        {
            var statusName = status.ToString();
            filtered = filtered.Where(new Specification<TRow>(record => record.Status == statusName));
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

        return filtered;
    }

    /// <summary>
    /// 没给排序项时的排序：名字升序
    /// </summary>
    private static readonly WorkflowDefinitionSort[] _defaultSorts = [new(WorkflowDefinitionSortField.Name)];

    /// <summary>
    /// 按定义查询的排序项依次排序，再接次序键补成全序
    /// </summary>
    /// <remarks>
    /// 排序项按列表的顺序依次进 <c>ORDER BY</c>（ADR-0104），之后是次序键名字升序、版本降序、ID 升序（ADR-0102）：名字与版本在分区里唯一，ID 只为让全序不依赖唯一索引。文本按列的排序规则比较，状态按状态序号列（生命周期的先后，ADR-0103），发布时间的空值位置照数据库（PostgreSQL、Oracle 当作最大，SQLite、MySQL、SQL Server 当作最小）。排序项为空或字段不在白名单里抛出：调用方（目录）已校验，走到这里是编程错误
    /// </remarks>
    /// <param name="query">已带过滤条件的查询</param>
    /// <param name="definitionQuery">定义查询，取其中的排序项</param>
    /// <returns>排序为全序的查询</returns>
    private static EntityQuery<TRow> Sorted(EntityQuery<TRow> query, WorkflowDefinitionQuery definitionQuery)
    {
        var sorted = query;
        var used = new HashSet<WorkflowDefinitionSortField>();
        // 没给排序项时用默认的名字升序
        foreach (var sort in definitionQuery.Sorts is { Count: > 0 } sorts ? sorts : _defaultSorts)
        {
            if (sort is null)
            {
                throw new ArgumentException("A workflow definition sort item is null.", nameof(definitionQuery));
            }

            // SQL Server 不许同一列在 ORDER BY 里出现两次：重复的字段只按第一次出现的排（调用方已校验，这里不让一条坏查询打到库上）
            if (!used.Add(sort.Field))
            {
                continue;
            }

            var descending = sort.Descending;
            // 排序字段对应到列；白名单之外的字段是编程错误
            sorted = sort.Field switch
            {
                WorkflowDefinitionSortField.Name => sorted.OrderBy(static record => record.Name, descending),
                WorkflowDefinitionSortField.Title => sorted.OrderBy(static record => record.Title, descending),
                WorkflowDefinitionSortField.Version => sorted.OrderBy(static record => record.Version, descending),
                WorkflowDefinitionSortField.Status => sorted.OrderBy(static record => record.StatusOrder, descending),
                WorkflowDefinitionSortField.CreatedAt => sorted.OrderBy(static record => record.CreatedAt, descending),
                WorkflowDefinitionSortField.PublishedAt => sorted.OrderBy(static record => record.PublishedAt, descending),
                _ => throw new ArgumentOutOfRangeException(nameof(definitionQuery), sort.Field, $"The workflow definition sort field '{sort.Field}' is not supported."),
            };
        }

        // 次序键跳过排序项里已有的列，同样是为了 SQL Server
        if (!used.Contains(WorkflowDefinitionSortField.Name))
        {
            sorted = sorted.OrderBy(static record => record.Name);
        }

        // 版本默认降序：同名的新版本排在前面
        if (!used.Contains(WorkflowDefinitionSortField.Version))
        {
            sorted = sorted.OrderBy(static record => record.Version, descending: true);
        }

        return sorted.OrderBy(static record => record.Id);
    }

    /// <summary>
    /// 取查询的第一条
    /// </summary>
    /// <param name="query">带过滤与排序的查询</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>第一条定义；没有为无值，文档不合法时为失败</returns>
    private async ValueTask<Result<Maybe<WorkflowDefinition>>> FirstAsync(EntityQuery<TRow> query, CancellationToken cancellationToken)
    {
        var top = await repository.ListAsync(query.Page(0, 1), cancellationToken).ConfigureAwait(false);
        return top.Count == 0 ? Result.Success(Maybe.None<WorkflowDefinition>()) : ToDefinition(top[0]).Map(static definition => Maybe.Some(definition));
    }

    /// <summary>
    /// 定义 → 行
    /// </summary>
    /// <remarks>
    /// 租户列由持久化在新增时按工作单元的租户写入，这里不设
    /// </remarks>
    /// <param name="definition">流程定义</param>
    /// <returns>新的定义行</returns>
    private static TRow ToRecord(WorkflowDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var row = new TRow
        {
            Id = definition.Id,
            Name = definition.Name.Value,
            Version = definition.Version,
            Status = definition.Status.ToString(),
            CreatedAt = definition.CreatedAt,
            PublishedAt = definition.PublishedAt,
            Document = WorkflowJson.Serialize(definition),
        };
        RefreshQueryColumns(row, definition, apply: true);
        return row;
    }

    /// <summary>
    /// 由定义算出行的查询列，返回它们与行里现有的值是否不同
    /// </summary>
    /// <remarks>
    /// 查询列是升级时给已有行的表加的四列：状态序号、分类、关键字查询列与排序标题（ADR-0096、ADR-0102、ADR-0103），都由文档里的定义算出。写入行与回填（<see cref="DatabaseWorkflowBackfill"/>，ADR-0304）共用这一份算法，回填才能认出已是新值的行而不改写。<paramref name="apply"/> 为假时只比较、不改行
    /// </remarks>
    /// <param name="row">定义行</param>
    /// <param name="definition">流程定义</param>
    /// <param name="apply">是否把算出的值写进行；为假时只比较</param>
    /// <returns>与行里现有的值不同为真</returns>
    internal static bool RefreshQueryColumns(TRow row, WorkflowDefinition definition, bool apply)
    {
        var statusOrder = WorkflowStatusOrder.Of(definition.Status);
        var category = definition.Category;
        var searchText = WorkflowKeyword.Join(definition.Name.Value, definition.DisplayName, definition.Description);
        var title = WorkflowSortKeys.Title(definition.Title);
        var stale = row.StatusOrder != statusOrder || !QueryColumns.SameText(row.Category, category) || !QueryColumns.SameText(row.SearchText, searchText) || !QueryColumns.SameText(row.Title, title);
        // 比较完再写，返回的仍是改之前是否不同
        if (apply)
        {
            row.StatusOrder = statusOrder;
            row.Category = category;
            row.SearchText = searchText;
            row.Title = title;
        }

        return stale;
    }

    /// <summary>
    /// 把新行的内容复制到已有行上
    /// </summary>
    /// <param name="source">新内容</param>
    /// <param name="target">已取回的行，标识与租户列不动</param>
    private static void Copy(TRow source, TRow target)
    {
        // 除标识与租户列外整体替换
        target.Name = source.Name;
        target.Version = source.Version;
        target.Status = source.Status;
        target.StatusOrder = source.StatusOrder;
        target.Category = source.Category;
        target.SearchText = source.SearchText;
        target.Title = source.Title;
        target.CreatedAt = source.CreatedAt;
        target.PublishedAt = source.PublishedAt;
        target.Document = source.Document;
    }

    /// <summary>
    /// 行 → 定义
    /// </summary>
    /// <remarks>
    /// 文档不合法视为存储损坏
    /// </remarks>
    /// <param name="record">定义行</param>
    /// <returns>定义；文档不合法时为失败</returns>
    private static Result<WorkflowDefinition> ToDefinition(TRow record) => WorkflowJson.DeserializeDefinition(record.Document);

    /// <summary>
    /// 多行 → 定义，任一行不合法即失败
    /// </summary>
    /// <param name="records">定义行</param>
    /// <returns>定义，次序与入参一致；任一行的文档不合法时为失败</returns>
    private static Result<IReadOnlyList<WorkflowDefinition>> ToDefinitions(List<TRow> records)
    {
        var definitions = new List<WorkflowDefinition>(records.Count);
        // 逐行从文档还原定义
        foreach (var record in records)
        {
            var definition = ToDefinition(record);
            // 一行损坏就整体失败：不悄悄漏掉它
            if (!definition.TryGetValue(out var value))
            {
                return definition.Error!;
            }

            definitions.Add(value);
        }

        return definitions;
    }
}
