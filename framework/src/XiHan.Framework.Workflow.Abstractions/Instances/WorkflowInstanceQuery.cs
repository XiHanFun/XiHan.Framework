// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Validation;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Instances;

/// <summary>
/// 实例列表查询
/// </summary>
/// <remarks>
/// 过滤项都可空、同时给出的取交集；结果按排序项 <see cref="Sorts"/> 排序（缺省创建时间降序），跳过 <see cref="Skip"/> 条后最多 <see cref="Take"/> 条。查询只在调用方自己的分区里进行（平台调用只查平台的实例，租户只查本租户的），没有跨租户的查询；过滤、排序、分页与计数都由存储执行（数据库实现是 SQL）。分页、关联 ID 集合与排序项越界不在构造时抛出：查询常由请求绑定而来，越界是调用方可以改正的输入，由 <see cref="Engine.IWorkflowEngine.ListInstancesAsync"/> 与 <see cref="Engine.IWorkflowEngine.CountInstancesAsync"/> 返回 <c>WORKFLOW_VALIDATION_002</c>（HTTP 400）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WorkflowInstanceQuery
{
    /// <summary>
    /// 本版查询条件的修订号
    /// </summary>
    /// <remarks>
    /// Provider 在入口以 <c>Validate(WorkflowInstanceQuery.Revision)</c> 传入，常量在编译时写进 Provider，遇到更新的条件即失败；以后新增条件时加 1，新条件记在新修订号下（RFC-0001「Provider 契约的演进」，ADR-0228）。修订 1：5.0 的全部条件
    /// </remarks>
    public const int Revision = 1;

    /// <summary>
    /// 这次查询用到的条件里最高的修订号
    /// </summary>
    /// <remarks>
    /// 没有用到新条件时不变，旧 Provider 照常服务。5.0 的条件都属于修订 1；以后新增条件时改为实例方法，按设置了的条件取其中最高的修订号，不要直接返回 <see cref="Revision"/>
    /// </remarks>
    /// <returns>修订号</returns>
    private static int RequiredRevision() => 1;

    /// <summary>
    /// 核对这次用到的条件 Provider 是否都认识
    /// </summary>
    /// <param name="supportedRevision">Provider 编译时取到的 <see cref="Revision"/></param>
    /// <returns>成功；用到了更新的条件时为 <c>KERNEL_VALIDATION_007</c></returns>
    public Result Validate(int supportedRevision) => QueryRevision.Check(nameof(WorkflowInstanceQuery), RequiredRevision(), supportedRevision);

    /// <summary>
    /// 上限的最大值
    /// </summary>
    public const int MaxTake = 1000;

    /// <summary>
    /// 关联 ID 集合的最大个数
    /// </summary>
    /// <remarks>
    /// 与一页的上限相同：一页业务单据各查一次进度，一次查询就够；数据库实现翻译成一个 <c>IN</c>（ADR-0096）
    /// </remarks>
    public const int MaxCorrelationIds = 1000;

    /// <summary>
    /// 排序项个数的上限
    /// </summary>
    /// <remarks>
    /// 等于可排序字段（<see cref="WorkflowInstanceSortField"/>）的个数：每个字段最多出现一次（ADR-0104）
    /// </remarks>
    public const int MaxSorts = 5;

    /// <summary>
    /// 状态（单个）
    /// </summary>
    /// <remarks>
    /// 与 <see cref="Statuses"/> 同时给出时取并集
    /// </remarks>
    public WorkflowInstanceStatus? Status { get; init; }

    /// <summary>
    /// 状态集合
    /// </summary>
    /// <remarks>
    /// 空集合视同未限定
    /// </remarks>
    public IReadOnlyList<WorkflowInstanceStatus>? Statuses { get; init; }

    /// <summary>
    /// 定义名
    /// </summary>
    public WorkflowName? DefinitionName { get; init; }

    /// <summary>
    /// 关联 ID 集合：实例的关联 ID 是其中之一即匹配
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 不过滤；空集合不匹配任何实例（要找的业务键一个都没有，列表为空、计数为 0，不进存储）——与 <see cref="Statuses"/> 的「空集合视同未限定」不同，免得一页没有单据时查出全部实例。重复的 ID 只算一个。最多 <see cref="MaxCorrelationIds"/> 个、每个都不能为空白或有孤立的代理项（ADR-0321），否则 <c>WORKFLOW_VALIDATION_002</c>（消息键 <c>workflow.instance.query_correlations_invalid</c>）。子流程继承父实例的关联 ID：按单据查进度时配合 <see cref="TopLevelOnly"/>
    /// </remarks>
    public IReadOnlyList<string>? CorrelationIds { get; init; }

    /// <summary>
    /// 父实例 ID
    /// </summary>
    public string? ParentInstanceId { get; init; }

    /// <summary>
    /// 是否只取顶层实例（没有父实例）
    /// </summary>
    /// <remarks>
    /// 子流程继承父实例的发起人与关联 ID，「我发起的」与按单据查进度要排除它们（ADR-0096）。与 <see cref="ParentInstanceId"/> 同时给出时取交集，结果为空
    /// </remarks>
    public bool TopLevelOnly { get; init; }

    /// <summary>
    /// 关键字
    /// </summary>
    /// <remarks>
    /// 不区分大小写地包含在实例标题（<see cref="WorkflowInstance.Title"/>：启动时给的显示名，没给取定义的显示名，再没有取定义名）或关联 ID（<see cref="WorkflowInstance.CorrelationId"/>）里即匹配（ADR-0099），规则见 <see cref="WorkflowKeyword"/>；为 <see langword="null"/>、空或只有空白时不过滤
    /// </remarks>
    public string? Keyword { get; init; }

    /// <summary>
    /// 发起人
    /// </summary>
    /// <remarks>
    /// 有孤立的代理项时 <see cref="Engine.IWorkflowEngine.ListInstancesAsync"/> 与 <see cref="Engine.IWorkflowEngine.CountInstancesAsync"/> 返回 <c>WORKFLOW_VALIDATION_002</c>（消息键 <c>workflow.instance.starter_invalid</c>），不进存储（ADR-0334）
    /// </remarks>
    public string? StarterId { get; init; }

    /// <summary>
    /// 创建时间下界（含）
    /// </summary>
    public DateTimeOffset? CreatedFrom { get; init; }

    /// <summary>
    /// 创建时间上界（不含）
    /// </summary>
    public DateTimeOffset? CreatedTo { get; init; }

    /// <summary>
    /// 只取在此时刻之前（不含）结束的实例
    /// </summary>
    /// <remarks>
    /// 未结束的实例不匹配。清理历史用
    /// </remarks>
    public DateTimeOffset? EndedBefore { get; init; }

    /// <summary>
    /// 排序项，有序：第一项是主排序字段，后面依次是次级排序字段
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 或空列表时按创建时间降序（最新的在前）。每项的方向缺省升序。全部排序项之后接次序键创建时间降序、写入先后降序（数据库实现最后再按 ID 降序；排序项里已有创建时间时跳过它，写入先后与 ID 随它的方向），同值的行分页不重不漏（ADR-0102、ADR-0104）。文本按数据库列的排序规则比较，内存实现按序数；状态按生命周期的先后（运行中、已挂起、已完成、已取消、故障、已终止，ADR-0103）；没结束的实例结束时间为空，空值的位置照数据库（内存实现当作最小）。不合法时 <see cref="Engine.IWorkflowEngine.ListInstancesAsync"/> 返回 <c>WORKFLOW_VALIDATION_002</c>，按顺序检查：项数超过 <see cref="MaxSorts"/>（消息键 <c>workflow.instance.query_sorts_too_many</c>），某项为空或字段不是 <see cref="WorkflowInstanceSortField"/> 里定义的值（<c>workflow.instance.query_sort_invalid</c>），同一字段出现两次（<c>workflow.instance.query_sort_duplicate</c>）；计数不看排序
    /// </remarks>
    public IReadOnlyList<WorkflowInstanceSort>? Sorts { get; init; }

    /// <summary>
    /// 跳过条数
    /// </summary>
    /// <remarks>
    /// 默认 0，不能为负
    /// </remarks>
    public int Skip { get; init; }

    /// <summary>
    /// 最多返回条数，1 到 <see cref="MaxTake"/>
    /// </summary>
    /// <remarks>
    /// 默认 100
    /// </remarks>
    public int Take { get; init; } = 100;

    /// <summary>
    /// 实例是否匹配全部过滤项（不含分页）
    /// </summary>
    /// <remarks>
    /// 存储实现可用它在内存里复核
    /// </remarks>
    /// <param name="instance">流程实例</param>
    /// <returns>全部匹配为真</returns>
    public bool Matches(WorkflowInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        // 单个状态与状态集合取并集：任一命中即匹配；都没给出视同未限定
        var statusRestricted = Status is not null || Statuses is { Count: > 0 };
        var statusMatches = !statusRestricted
            || (Status is { } single && instance.Status == single)
            || (Statuses is { Count: > 0 } set && set.Contains(instance.Status));
        var keyword = WorkflowKeyword.Normalize(Keyword);
        // 各项条件同时成立才匹配，没给的条件不限制；创建时间含下界、不含上界
        return statusMatches
            && (DefinitionName is null || instance.DefinitionName == DefinitionName.Value)
            && (CorrelationIds is null || (instance.CorrelationId is { } correlation && CorrelationIds.Contains(correlation, StringComparer.Ordinal)))
            && (ParentInstanceId is null || string.Equals(instance.ParentInstanceId, ParentInstanceId, StringComparison.Ordinal))
            && (!TopLevelOnly || instance.ParentInstanceId is null)
            && (keyword is null || WorkflowKeyword.Matches(keyword, instance.Title, instance.CorrelationId))
            && (StarterId is null || string.Equals(instance.StarterId, StarterId, StringComparison.Ordinal))
            && (CreatedFrom is null || instance.CreatedAt >= CreatedFrom.Value)
            && (CreatedTo is null || instance.CreatedAt < CreatedTo.Value)
            && (EndedBefore is null || (instance.EndedAt is { } ended && ended < EndedBefore.Value));
    }

    /// <summary>
    /// 排序项的校验错误
    /// </summary>
    /// <remarks>
    /// 按顺序检查、遇到第一个就返回：项数超过上限，某项为空或字段不在白名单，同一字段出现两次（不论方向）。没给或空列表、全部合法时为 <see langword="null"/>
    /// </remarks>
    /// <returns>第一个不合法之处的校验错误</returns>
    internal Error? SortsError()
    {
        // 没给排序项：用缺省排序，不必校验
        if (Sorts is not { Count: > 0 } sorts)
        {
            return null;
        }

        // 先看项数：上限就是可排序字段数，超出的列表必然有重复或非法的项，直接报个数最清楚
        if (sorts.Count > MaxSorts)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.InstanceQuerySortsTooMany, MessageArguments.Of(("count", sorts.Count), ("max", MaxSorts)));
        }

        // 先整体看字段是否合法，再看重复：两类问题并存时先报非法字段
        foreach (var sort in sorts)
        {
            // 空项，或字段不在白名单
            if (sort is null || !IsSortable(sort.Field))
            {
                return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.InstanceQuerySortInvalid, MessageArguments.Of(("sort", sort?.Field.ToString() ?? "null")));
            }
        }

        var seen = new HashSet<WorkflowInstanceSortField>();
        // 同一字段排两次，后一次永远用不上
        foreach (var sort in sorts)
        {
            // 这个字段前面出现过
            if (!seen.Add(sort.Field))
            {
                return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.InstanceQuerySortDuplicate, MessageArguments.Of(("sort", sort.Field.ToString())));
            }
        }

        return null;
    }

    /// <summary>
    /// 字段是否在白名单里
    /// </summary>
    /// <param name="field">排序字段</param>
    /// <returns>可以排序为真</returns>
    private static bool IsSortable(WorkflowInstanceSortField field) => field is WorkflowInstanceSortField.CreatedAt or WorkflowInstanceSortField.EndedAt or WorkflowInstanceSortField.Status or WorkflowInstanceSortField.DefinitionName or WorkflowInstanceSortField.Title;
}
