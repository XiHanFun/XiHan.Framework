// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Events;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Storage;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Tasks;

/// <summary>
/// 用户任务服务
/// </summary>
/// <remarks>
/// 待办按书签查、完成经引擎消费书签、转办、加签、减签、认领与释放在实例锁内改书签与节点状态、退回经引擎跳转、撤销与重新提交经引擎在实例锁内改节点、催办只发事件。作用域服务：每个操作在调用方的事务里执行（没有可加入的事务时自己开一次调用），只读写调用方租户的分区
/// </remarks>
internal sealed class WorkflowTaskService : IWorkflowTaskService
{
    /// <summary>
    /// 引擎
    /// </summary>
    private readonly WorkflowEngine _engine;

    /// <summary>
    /// 定义存储
    /// </summary>
    private readonly IWorkflowDefinitionStore _definitions;

    /// <summary>
    /// 实例存储
    /// </summary>
    private readonly IWorkflowInstanceStore _instances;

    /// <summary>
    /// 书签存储
    /// </summary>
    private readonly IWorkflowBookmarkStore _bookmarks;


    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 事件发布
    /// </summary>
    private readonly WorkflowEventPublisher _events;

    /// <summary>
    /// 执行范围：事务的加入或自开、调用方租户、实例锁的持有
    /// </summary>
    private readonly WorkflowScope _scope;

    /// <summary>
    /// 创建（作用域服务）
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="definitions">定义存储</param>
    /// <param name="instances">实例存储</param>
    /// <param name="bookmarks">书签存储</param>
    /// <param name="clock">时钟</param>
    /// <param name="services">服务提供者</param>
    /// <param name="loggerFactory">日志工厂</param>
    public WorkflowTaskService(WorkflowEngine engine, IWorkflowDefinitionStore definitions, IWorkflowInstanceStore instances, IWorkflowBookmarkStore bookmarks, TimeProvider clock, IServiceProvider services, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _bookmarks = bookmarks ?? throw new ArgumentNullException(nameof(bookmarks));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _events = new WorkflowEventPublisher(services, loggerFactory.CreateLogger<WorkflowTaskService>());
        _scope = services.GetRequiredService<WorkflowScope>();
    }

    /// <summary>
    /// 调用方的分区：调用的租户，空为平台
    /// </summary>
    private string? Tenant => _scope.TenantId;

    /// <inheritdoc />
    public ValueTask<Result<UserTaskPage>> QueryAsync(UserTaskQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return _scope.RunAsync<IWorkflowTaskService, UserTaskPage>(false, "workflow.task.query", () => QueryCoreAsync(query, cancellationToken), service => service.QueryAsync(query, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 按条件查询待办（在事务里）
    /// </summary>
    /// <remarks>
    /// 过滤、排序与分页都下推到存储；这里只校验条件、把书签换成任务视图
    /// </remarks>
    /// <param name="query">过滤、排序与分页的条件，指派人与实例至少给一个</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>一页待办与总数；条件不合法或存储失败为错误</returns>
    private async ValueTask<Result<UserTaskPage>> QueryCoreAsync(UserTaskQuery query, CancellationToken cancellationToken)
    {
        var assigneeId = query.AssigneeId?.Trim();
        var instanceId = query.InstanceId?.Trim();
        // 指派人与实例都没给：不允许列出整个租户的待办
        if (string.IsNullOrEmpty(assigneeId) && string.IsNullOrEmpty(instanceId))
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskQueryTargetMissing);
        }

        // 分页越界是调用方可以改正的输入（查询常由请求绑定），以校验错误返回而不是抛出；上限与持久化的查询条数上限一致
        if (query.Skip < 0 || query.Take is < 1 or > UserTaskQuery.MaxTake)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskQueryPageInvalid, MessageArguments.Of(("skip", query.Skip), ("take", query.Take), ("max", UserTaskQuery.MaxTake)));
        }

        // 排序项与定义、实例查询同一套核对：项数，再逐项看字段是否定义
        if (query.Sorts is { Count: > UserTaskQuery.MaxSorts } tooMany)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskQuerySortsTooMany, MessageArguments.Of(("count", tooMany.Count), ("max", UserTaskQuery.MaxSorts)));
        }

        foreach (var sort in query.Sorts ?? [])
        {
            // 空项，或字段没有定义
            if (sort is null || !Enum.IsDefined(sort.Field))
            {
                return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskQuerySortInvalid, MessageArguments.Of(("sort", sort?.Field.ToString() ?? "null")));
            }
        }

        // 空白的条件当作没给，有值的去掉首尾空白再交给存储
        var nodeId = query.NodeId?.Trim();
        var normalized = query with
        {
            AssigneeId = string.IsNullOrEmpty(assigneeId) ? null : assigneeId,
            InstanceId = string.IsNullOrEmpty(instanceId) ? null : instanceId,
            NodeId = string.IsNullOrEmpty(nodeId) ? null : nodeId,
        };
        // 先取这一页，再按同样的条件取总数
        var listed = await _bookmarks.ListUserTasksAsync(Tenant, normalized, cancellationToken).ConfigureAwait(false);
        // 这一页没读出来
        if (!listed.TryGetValue(out var bookmarks))
        {
            return listed.Error!;
        }

        var counted = await _bookmarks.CountUserTasksAsync(Tenant, normalized, cancellationToken).ConfigureAwait(false);
        // 总数没读出来
        if (!counted.TryGetValue(out var total))
        {
            return counted.Error!;
        }

        // 存储已经只给运行中实例的书签；换视图时再按实例过滤一次只为防御（数据库实现在同一事务里，两次读一致）
        var tasks = await ToTasksAsync(bookmarks, cancellationToken).ConfigureAwait(false);
        return tasks.TryGetValue(out var items) ? new UserTaskPage { Items = items, Total = total } : tasks.Error!;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> CompleteAsync(IReadOnlyList<UserTaskCompletion> completions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completions);
        return _scope.RunBatchAsync<IWorkflowTaskService, WorkflowInstance>(completions.Count, "workflow.task.complete", () => EachAsync(completions, CompleteOneAsync, cancellationToken), service => service.CompleteAsync(completions, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> TransferAsync(IReadOnlyList<UserTaskTransfer> transfers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transfers);
        return _scope.RunBatchAsync<IWorkflowTaskService>(transfers.Count, "workflow.task.transfer", () => EachAsync(transfers, TransferOneAsync, cancellationToken), service => service.TransferAsync(transfers, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> AddAssigneesAsync(IReadOnlyList<UserTaskAddition> additions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(additions);
        return _scope.RunBatchAsync<IWorkflowTaskService>(additions.Count, "workflow.task.add-assignees", () => EachAsync(additions, AddOneAsync, cancellationToken), service => service.AddAssigneesAsync(additions, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> ClaimAsync(IReadOnlyList<UserTaskClaim> claims, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claims);
        return _scope.RunBatchAsync<IWorkflowTaskService>(claims.Count, "workflow.task.claim", () => EachAsync(claims, ClaimOneAsync, cancellationToken), service => service.ClaimAsync(claims, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> ReleaseAsync(IReadOnlyList<UserTaskRelease> releases, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(releases);
        return _scope.RunBatchAsync<IWorkflowTaskService>(releases.Count, "workflow.task.release", () => EachAsync(releases, ReleaseOneAsync, cancellationToken), service => service.ReleaseAsync(releases, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> ReturnAsync(IReadOnlyList<UserTaskReturn> returns, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(returns);
        return _scope.RunBatchAsync<IWorkflowTaskService, WorkflowInstance>(returns.Count, "workflow.task.return", () => EachAsync(returns, ReturnOneAsync, cancellationToken), service => service.ReturnAsync(returns, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> UrgeAsync(IReadOnlyList<UserTaskUrge> urges, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(urges);
        return _scope.RunBatchAsync<IWorkflowTaskService>(urges.Count, "workflow.task.urge", () => EachAsync(urges, UrgeOneAsync, cancellationToken), service => service.UrgeAsync(urges, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> RemoveAssigneesAsync(IReadOnlyList<UserTaskRemoval> removals, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(removals);
        return _scope.RunBatchAsync<IWorkflowTaskService>(removals.Count, "workflow.task.remove-assignees", () => EachAsync(removals, RemoveOneAsync, cancellationToken), service => service.RemoveAssigneesAsync(removals, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> RevokeAsync(IReadOnlyList<UserTaskRevocation> revocations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revocations);
        return _scope.RunBatchAsync<IWorkflowTaskService, WorkflowInstance>(revocations.Count, "workflow.task.revoke", () => EachAsync(revocations, RevokeOneAsync, cancellationToken), service => service.RevokeAsync(revocations, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> ResubmitAsync(IReadOnlyList<UserTaskResubmission> resubmissions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resubmissions);
        return _scope.RunBatchAsync<IWorkflowTaskService, WorkflowInstance>(resubmissions.Count, "workflow.task.resubmit", () => EachAsync(resubmissions, ResubmitOneAsync, cancellationToken), service => service.ResubmitAsync(resubmissions, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 按入参顺序逐项执行，逐项结果
    /// </summary>
    /// <typeparam name="TItem">批量的一项</typeparam>
    /// <typeparam name="TResult">一项的结果</typeparam>
    /// <param name="items">要执行的各项</param>
    /// <param name="action">对一项的操作</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序的逐项结果</returns>
    private static async ValueTask<IReadOnlyList<TResult>> EachAsync<TItem, TResult>(IReadOnlyList<TItem> items, Func<TItem, CancellationToken, ValueTask<TResult>> action, CancellationToken cancellationToken)
    {
        var results = new List<TResult>(items.Count);
        // 一项做完再做下一项：后一项看得见前一项的效果
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await action(item, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    /// <summary>
    /// 完成一个任务：校验操作者与结果后经引擎消费书签，再发任务完成事件
    /// </summary>
    /// <param name="completion">任务 ID、操作者、结果、意见与变量</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例执行后的状态；校验不过或恢复失败为错误</returns>
    private async ValueTask<Result<WorkflowInstance>> CompleteOneAsync(UserTaskCompletion completion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completion);
        // 第一步：任务在本租户、操作者是指派人、不是重新提交任务
        var found = await FindWorkTaskAsync(completion.TaskId, completion.ActorId, cancellationToken).ConfigureAwait(false);
        // 三项有一项不满足，各有各的错误
        if (!found.TryGetValue(out var bookmark))
        {
            return found.Error!;
        }

        // 第二步：结果必须是节点允许的，大小写不限
        var allowed = await AllowedOutcomesAsync(bookmark, cancellationToken).ConfigureAwait(false);
        // 实例不存在或存储失败
        if (!allowed.TryGetValue(out var outcomes))
        {
            return allowed.Error!;
        }

        // 没给结果，或不在允许的范围
        if (string.IsNullOrWhiteSpace(completion.Outcome) || !outcomes.Contains(completion.Outcome, StringComparer.OrdinalIgnoreCase))
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskOutcomeInvalid, MessageArguments.Of(("outcome", completion.Outcome)));
        }

        // 第三步：连同变量交给用户任务活动，节点是否就此完成由它按完成策略判断
        var inputs = WorkflowJson.CloneObject(completion.Variables);
        inputs[UserTaskPayloadKeys.ActorId] = completion.ActorId;
        inputs[UserTaskPayloadKeys.Outcome] = completion.Outcome;
        inputs[UserTaskPayloadKeys.Comment] = completion.Comment;
        // 以操作者作为书签键的期望值：锁外核对之后任务又转给了别人，引擎会拒绝
        var resumed = await _engine.ResumeOwnedAsync(bookmark.Id, inputs, completion.ActorId, cancellationToken).ConfigureAwait(false);
        // 已被抢先办理，或实例不在运行中：不发完成事件
        if (!resumed.TryGetValue(out var instance))
        {
            return resumed.Error!;
        }

        await _events.FlushAsync([new PendingEvent(WorkflowTopics.TaskCompleted, EventData(instance, bookmark) with { ActorId = completion.ActorId, Outcome = completion.Outcome, Reason = completion.Comment })], cancellationToken).ConfigureAwait(false);
        return instance;
    }

    /// <summary>
    /// 转办一个任务：在实例锁内把书签的键换成目标并更新节点状态里的指派人
    /// </summary>
    /// <param name="transfer">任务 ID、操作者、新的指派人与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>转办完成为成功；校验不过或目标已是指派人为错误</returns>
    private async ValueTask<Result> TransferOneAsync(UserTaskTransfer transfer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        // 没给目标指派人
        if (string.IsNullOrWhiteSpace(transfer.TargetAssigneeId))
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskAssigneeExists, MessageArguments.Of(("assignee", string.Empty)));
        }

        var found = await FindWorkTaskAsync(transfer.TaskId, transfer.ActorId, cancellationToken).ConfigureAwait(false);
        // 任务不存在、操作者不是指派人，或是重新提交任务
        if (!found.TryGetValue(out var peek))
        {
            return found.Error!;
        }

        return await WithLockedTaskAsync(peek, transfer.ActorId, async (bookmark, nodeInstance, instance) =>
        {
            var target = transfer.TargetAssigneeId.Trim();
            var assignees = WorkflowValues.ToStringList(nodeInstance.State[UserTaskPayloadKeys.Assignees]).ToList();
            // 目标已经在指派人里：转过去会变成一个人两份任务
            if (assignees.Contains(target, StringComparer.Ordinal))
            {
                return Error.Conflict(WorkflowErrors.AssigneeExists, WorkflowMessages.TaskAssigneeExists, MessageArguments.Of(("assignee", target)));
            }

            var index = assignees.FindIndex(assignee => string.Equals(assignee, transfer.ActorId, StringComparison.Ordinal));
            // 在原位换成目标，顺序会签的次序不变；名单里没有操作者时排到末尾
            if (index >= 0)
            {
                assignees[index] = target;
            }
            else
            {
                assignees.Add(target);
            }

            nodeInstance.State[UserTaskPayloadKeys.Assignees] = StringArray(assignees);
            if (string.Equals(ClaimedBy(nodeInstance), transfer.ActorId, StringComparison.Ordinal))
            {
                // 认领人把任务转出去：认领随任务一起转给目标
                nodeInstance.State[UserTaskPayloadKeys.ClaimedBy] = target;
                bookmark.Payload[UserTaskPayloadKeys.ClaimedBy] = target;
            }

            // 书签的键就是指派人：改了键，任务就到了目标名下
            bookmark.Key = target;
            var saved = await _bookmarks.SaveAsync(Tenant, [bookmark], cancellationToken).ConfigureAwait(false);
            // 书签没写进去：到此为止，不发事件
            if (saved.IsFailure)
            {
                return saved;
            }

            saved = await _instances.SaveNodeInstancesAsync(Tenant, [nodeInstance], cancellationToken).ConfigureAwait(false);
            // 节点状态没写进去：到此为止，不发事件
            if (saved.IsFailure)
            {
                return saved;
            }

            await _events.FlushAsync([new PendingEvent(WorkflowTopics.TaskTransferred, EventData(instance, bookmark) with { ActorId = transfer.ActorId, AssigneeId = target, Reason = transfer.Comment })], cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 加签
    /// </summary>
    /// <remarks>
    /// 在实例锁内追加指派人；Any / All 立即建书签（已认领的任务只有认领人还持有书签，所以只有认领人能加签），Sequential 排到队尾
    /// </remarks>
    /// <param name="addition">任务 ID、操作者、增加的指派人与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>加签完成为成功；校验不过或没有新的指派人为错误</returns>
    private async ValueTask<Result> AddOneAsync(UserTaskAddition addition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(addition);
        var found = await FindWorkTaskAsync(addition.TaskId, addition.ActorId, cancellationToken).ConfigureAwait(false);
        // 任务不存在、操作者不是指派人，或是重新提交任务
        if (!found.TryGetValue(out var peek))
        {
            return found.Error!;
        }

        return await WithLockedTaskAsync(peek, addition.ActorId, async (bookmark, nodeInstance, instance) =>
        {
            var assignees = WorkflowValues.ToStringList(nodeInstance.State[UserTaskPayloadKeys.Assignees]).ToList();
            // 去掉空白与重复，再去掉已经是指派人的
            var added = (addition.AssigneeIds ?? []).Select(static assignee => assignee.Trim()).Where(static assignee => assignee.Length > 0).Distinct(StringComparer.Ordinal)
                .Where(assignee => !assignees.Contains(assignee, StringComparer.Ordinal)).ToList();
            // 一个新的人都没有
            if (added.Count == 0)
            {
                return Error.Conflict(WorkflowErrors.AssigneeExists, WorkflowMessages.TaskAssigneeExists, MessageArguments.Of(("assignee", string.Join(", ", addition.AssigneeIds ?? []))));
            }

            assignees.AddRange(added);
            nodeInstance.State[UserTaskPayloadKeys.Assignees] = StringArray(assignees);
            var policy = WorkflowValues.ConvertOr(nodeInstance.State[UserTaskPayloadKeys.Policy], UserTaskCompletionPolicy.Any);
            // 顺序会签轮到谁才给谁建任务，这里只排进名单末尾；别的策略立即各建一份
            List<WorkflowBookmark> created = policy != UserTaskCompletionPolicy.Sequential
                ? added.Select(assignee => CloneBookmark(bookmark, assignee)).ToList()
                : [];
            var saved = await _instances.SaveNodeInstancesAsync(Tenant, [nodeInstance], cancellationToken).ConfigureAwait(false);
            // 名单没写进去：到此为止，不建任务
            if (saved.IsFailure)
            {
                return saved;
            }

            // 立即建了任务的才有要写的书签与创建事件
            if (created.Count > 0)
            {
                saved = await _bookmarks.SaveAsync(Tenant, created, cancellationToken).ConfigureAwait(false);
                // 书签没写进去：不发事件
                if (saved.IsFailure)
                {
                    return saved;
                }

                await _events.FlushAsync(created.Select(task => new PendingEvent(WorkflowTopics.TaskCreated, EventData(instance, task) with { ActorId = addition.ActorId, Reason = addition.Comment, Payload = WorkflowJson.CloneObject(task.Payload) })).ToList(), cancellationToken).ConfigureAwait(false);
            }

            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 认领
    /// </summary>
    /// <remarks>
    /// 只对 <c>Any</c> 策略；在实例锁内记认领人、撤下其他指派人的书签、本人书签记 <c>claimedBy</c>
    /// </remarks>
    /// <param name="claim">任务 ID 与认领人</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>认领完成为成功，本人重复认领也是；校验不过或已被别人认领为错误</returns>
    private async ValueTask<Result> ClaimOneAsync(UserTaskClaim claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        var found = await FindWorkTaskAsync(claim.TaskId, claim.ActorId, cancellationToken).ConfigureAwait(false);
        // 任务不存在、操作者不是指派人，或是重新提交任务
        if (!found.TryGetValue(out var peek))
        {
            return found.Error!;
        }

        return await WithLockedTaskAsync(peek, claim.ActorId, async (bookmark, nodeInstance, instance) =>
        {
            var policy = WorkflowValues.ConvertOr(nodeInstance.State[UserTaskPayloadKeys.Policy], UserTaskCompletionPolicy.Any);
            // 会签与顺序会签每个人各办各的，没有认领
            if (policy != UserTaskCompletionPolicy.Any)
            {
                return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskNotClaimable, MessageArguments.Of(("task", bookmark.Id)));
            }

            // 已被别人认领即冲突；本人重复认领幂等
            var claimedBy = ClaimedBy(nodeInstance);
            if (!string.IsNullOrEmpty(claimedBy) && !string.Equals(claimedBy, claim.ActorId, StringComparison.Ordinal))
            {
                return Error.Conflict(WorkflowErrors.AssigneeExists, WorkflowMessages.TaskClaimed, MessageArguments.Of(("task", bookmark.Id), ("actor", claimedBy)));
            }

            // 认领之前先记下其他指派人的任务，后面要撤下它们
            var others = await OtherTaskBookmarksAsync(bookmark, cancellationToken).ConfigureAwait(false);
            // 其他人的任务没读出来
            if (!others.TryGetValue(out var siblings))
            {
                return others.Error!;
            }

            // 节点状态与本人的书签都记下认领人
            nodeInstance.State[UserTaskPayloadKeys.ClaimedBy] = claim.ActorId;
            bookmark.Payload[UserTaskPayloadKeys.ClaimedBy] = claim.ActorId;
            var saved = await _instances.SaveNodeInstancesAsync(Tenant, [nodeInstance], cancellationToken).ConfigureAwait(false);
            // 节点状态没写进去
            if (saved.IsFailure)
            {
                return saved;
            }

            saved = await _bookmarks.SaveAsync(Tenant, [bookmark], cancellationToken).ConfigureAwait(false);
            // 本人的书签没写进去
            if (saved.IsFailure)
            {
                return saved;
            }

            // 其他人的任务撤下：待办里不再出现，只剩认领人能办
            if (siblings.Count > 0)
            {
                saved = await _bookmarks.DeleteAsync(Tenant, siblings.Select(static sibling => sibling.Id).ToList(), cancellationToken).ConfigureAwait(false);
                // 其他人的任务没删掉：不发认领事件
                if (saved.IsFailure)
                {
                    return saved;
                }
            }

            await _events.FlushAsync([new PendingEvent(WorkflowTopics.TaskClaimed, EventData(instance, bookmark) with { ActorId = claim.ActorId })], cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 释放认领
    /// </summary>
    /// <remarks>
    /// 操作者必须是认领人；在实例锁内清认领人、按节点状态里的指派人为其他人重建书签
    /// </remarks>
    /// <param name="release">任务 ID 与操作者</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>释放完成为成功；校验不过或操作者不是认领人为错误</returns>
    private async ValueTask<Result> ReleaseOneAsync(UserTaskRelease release, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        var found = await FindWorkTaskAsync(release.TaskId, release.ActorId, cancellationToken).ConfigureAwait(false);
        // 任务不存在、操作者不是指派人，或是重新提交任务
        if (!found.TryGetValue(out var peek))
        {
            return found.Error!;
        }

        return await WithLockedTaskAsync(peek, release.ActorId, async (bookmark, nodeInstance, instance) =>
        {
            // 没有人认领，或认领人是别人
            if (!string.Equals(ClaimedBy(nodeInstance), release.ActorId, StringComparison.Ordinal))
            {
                return Error.Denied(WorkflowErrors.TaskDenied, WorkflowMessages.TaskDenied, MessageArguments.Of(("task", bookmark.Id), ("actor", release.ActorId)));
            }

            var others = await OtherTaskBookmarksAsync(bookmark, cancellationToken).ConfigureAwait(false);
            // 其他人的任务没读出来
            if (!others.TryGetValue(out var siblings))
            {
                return others.Error!;
            }

            // 清掉认领人，再给名单里没有任务的其他人各补建一份
            nodeInstance.State[UserTaskPayloadKeys.ClaimedBy] = null;
            bookmark.Payload.Remove(UserTaskPayloadKeys.ClaimedBy);
            var existing = siblings.Select(static sibling => sibling.Key).ToHashSet(StringComparer.Ordinal);
            var created = WorkflowValues.ToStringList(nodeInstance.State[UserTaskPayloadKeys.Assignees])
                .Where(assignee => !string.Equals(assignee, release.ActorId, StringComparison.Ordinal) && !existing.Contains(assignee))
                .Select(assignee => CloneBookmark(bookmark, assignee))
                .ToList();
            var saved = await _instances.SaveNodeInstancesAsync(Tenant, [nodeInstance], cancellationToken).ConfigureAwait(false);
            // 节点状态没写进去
            if (saved.IsFailure)
            {
                return saved;
            }

            saved = await _bookmarks.SaveAsync(Tenant, [bookmark, .. created], cancellationToken).ConfigureAwait(false);
            // 书签没写进去：不发事件
            if (saved.IsFailure)
            {
                return saved;
            }

            var events = new List<PendingEvent> { new(WorkflowTopics.TaskReleased, EventData(instance, bookmark) with { ActorId = release.ActorId }) };
            events.AddRange(created.Select(task => new PendingEvent(WorkflowTopics.TaskCreated, EventData(instance, task) with { ActorId = release.ActorId, Payload = WorkflowJson.CloneObject(task.Payload) })));
            await _events.FlushAsync(events, cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 退回
    /// </summary>
    /// <remarks>
    /// 在实例锁内定目标并把 <c>returned</c> 记进节点历史，释放锁后经引擎跳转到目标节点，再发退回事件
    /// </remarks>
    /// <param name="request">任务 ID、操作者、目标与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例退回后的状态；校验不过、定不出目标或跳转失败为错误</returns>
    private async ValueTask<Result<WorkflowInstance>> ReturnOneAsync(UserTaskReturn request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // 退回发起人与指定目标节点只能选一个
        if (request.ToStarter && !string.IsNullOrWhiteSpace(request.TargetNodeId))
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskReturnTargetConflict, MessageArguments.Of(("task", request.TaskId)));
        }

        var found = await FindWorkTaskAsync(request.TaskId, request.ActorId, cancellationToken).ConfigureAwait(false);
        // 任务不存在、操作者不是指派人，或是重新提交任务
        if (!found.TryGetValue(out var peek))
        {
            return found.Error!;
        }

        string? target = null;
        var prepared = await WithLockedTaskAsync(peek, request.ActorId, async (bookmark, nodeInstance, instance) =>
        {
            // 第一步：在实例锁内定出目标，把退回记进节点历史
            var resolved = request.ToStarter
                ? await StarterTargetAsync(bookmark, instance, cancellationToken).ConfigureAwait(false)
                : await ReturnTargetAsync(request, bookmark, nodeInstance, instance, cancellationToken).ConfigureAwait(false);
            // 定不出目标：不写历史，也不跳转
            if (!resolved.TryGetValue(out var nodeId))
            {
                return resolved.Error!;
            }

            target = nodeId;
            // 拷贝已有历史、追加这一条，再整个写回节点状态
            var history = (nodeInstance.State[UserTaskPayloadKeys.History] as JsonArray)?.DeepClone() as JsonArray ?? [];
            history.Add((JsonNode?)new JsonObject
            {
                [UserTaskPayloadKeys.ActorId] = request.ActorId,
                [UserTaskPayloadKeys.Outcome] = UserTaskOutcomes.Returned,
                [UserTaskPayloadKeys.Comment] = request.Comment,
                ["at"] = _clock.GetUtcNow(),
            });
            nodeInstance.State[UserTaskPayloadKeys.History] = history;
            return await _instances.SaveNodeInstancesAsync(Tenant, [nodeInstance], cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        // 没定出目标，或历史没写进去：不跳转
        if (prepared.IsFailure)
        {
            return prepared.Error!;
        }

        // 跳转由引擎自己加锁执行：上一步交还的锁在本作用域里空闲，引擎复用它；跳转会取消本节点实例与它的书签
        var jumped = request.ToStarter
            ? await _engine.ReturnToStarterAsync(peek.InstanceId, request.ActorId, request.Comment, cancellationToken).ConfigureAwait(false)
            : (await _engine.JumpAsync([new WorkflowJump(peek.InstanceId, target!)
            {
                Reason = request.Comment,
                ActorId = request.ActorId,
            }], cancellationToken).ConfigureAwait(false))[0];
        if (!jumped.TryGetValue(out var result))
        {
            return jumped.Error!;
        }

        await _events.FlushAsync([new PendingEvent(WorkflowTopics.TaskReturned, EventData(result, peek) with { ActorId = request.ActorId, NodeId = target, Reason = request.Comment })], cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 减签
    /// </summary>
    /// <remarks>
    /// 在实例锁内从指派人里拿掉还没办理的人：<c>Any</c> / <c>All</c> 删他们的书签，<c>Sequential</c> 只能拿掉还没轮到的；<c>All</c> 按剩下的人数重算阈值，会立即得出结论的不减
    /// </remarks>
    /// <param name="removal">任务 ID、操作者、撤下的指派人与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>减签完成为成功；校验不过、有人不能减或会直接得出结论为错误</returns>
    private async ValueTask<Result> RemoveOneAsync(UserTaskRemoval removal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(removal);
        var found = await FindWorkTaskAsync(removal.TaskId, removal.ActorId, cancellationToken).ConfigureAwait(false);
        // 任务不存在、操作者不是指派人，或是重新提交任务
        if (!found.TryGetValue(out var peek))
        {
            return found.Error!;
        }

        return await WithLockedTaskAsync(peek, removal.ActorId, async (bookmark, nodeInstance, instance) =>
        {
            var state = nodeInstance.State;
            var assignees = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Assignees]).ToList();
            var approved = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Approved]);
            var rejected = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Rejected]);
            var policy = WorkflowValues.ConvertOr(state[UserTaskPayloadKeys.Policy], UserTaskCompletionPolicy.Any);
            var removed = (removal.AssigneeIds ?? []).Select(static assignee => assignee.Trim()).Where(static assignee => assignee.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            // 去掉空白后没有要减的人
            if (removed.Count == 0)
            {
                return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskNotRemovable, MessageArguments.Of(("task", bookmark.Id), ("assignee", string.Empty)));
            }

            // 顺序会签里排在正轮到的人（操作者）之前的都已办理：只能拿掉排在后面的
            var current = policy == UserTaskCompletionPolicy.Sequential ? approved.Count : -1;
            foreach (var assignee in removed)
            {
                var index = assignees.FindIndex(candidate => string.Equals(candidate, assignee, StringComparison.Ordinal));
                // 不在名单里、是操作者自己、已经表过态，或顺序会签里已轮到：一个不能减就整项失败
                if (index < 0 || string.Equals(assignee, removal.ActorId, StringComparison.Ordinal)
                    || approved.Contains(assignee, StringComparer.Ordinal) || rejected.Contains(assignee, StringComparer.Ordinal)
                    || (policy == UserTaskCompletionPolicy.Sequential && index <= current))
                {
                    return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskNotRemovable, MessageArguments.Of(("task", bookmark.Id), ("assignee", assignee)));
                }
            }

            var remaining = assignees.Where(assignee => !removed.Contains(assignee, StringComparer.Ordinal)).ToList();
            // 会签的阈值随人数变：先按剩下的人数算一遍有没有结论
            if (policy == UserTaskCompletionPolicy.All)
            {
                var decided = await DecidesAsync(instance, bookmark.NodeId, remaining.Count, approved.Count, rejected.Count, cancellationToken).ConfigureAwait(false);
                // 定义没读出来，或阈值写法不合法
                if (!decided.TryGetValue(out var decides))
                {
                    return decided.Error!;
                }

                // 减完立即就会通过或拒绝：不允许用减签来定结果
                if (decides)
                {
                    return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskRemovalDecides, MessageArguments.Of(("task", bookmark.Id)));
                }
            }

            var others = await OtherTaskBookmarksAsync(bookmark, cancellationToken).ConfigureAwait(false);
            // 其他人的任务没读出来
            if (!others.TryGetValue(out var siblings))
            {
                return others.Error!;
            }

            // 只撤下被减掉的人的任务，名单同时改掉
            var deleted = siblings.Where(sibling => removed.Contains(sibling.Key ?? string.Empty, StringComparer.Ordinal)).ToList();
            state[UserTaskPayloadKeys.Assignees] = StringArray(remaining);
            var saved = await _instances.SaveNodeInstancesAsync(Tenant, [nodeInstance], cancellationToken).ConfigureAwait(false);
            // 名单没写进去：不删任务
            if (saved.IsFailure)
            {
                return saved;
            }

            // 顺序会签里还没轮到的人没有任务，不用删
            if (deleted.Count > 0)
            {
                saved = await _bookmarks.DeleteAsync(Tenant, deleted.Select(static sibling => sibling.Id).ToList(), cancellationToken).ConfigureAwait(false);
                // 任务没删掉：不发事件
                if (saved.IsFailure)
                {
                    return saved;
                }
            }

            // 每个减掉的人一条：有任务的带任务 ID，顺序会签里还没轮到的没有任务
            var events = removed.Select(assignee =>
            {
                var task = deleted.FirstOrDefault(sibling => string.Equals(sibling.Key, assignee, StringComparison.Ordinal));
                return new PendingEvent(WorkflowTopics.TaskRemoved, EventData(instance, task ?? bookmark) with { TaskId = task?.Id, AssigneeId = assignee, ActorId = removal.ActorId, Reason = removal.Comment });
            }).ToList();
            await _events.FlushAsync(events, cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 撤销
    /// </summary>
    /// <remarks>
    /// 先在调用方分区里找到节点实例，再由引擎在实例锁内收回这一票
    /// </remarks>
    /// <param name="revocation">节点实例 ID、操作者与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例撤销后的状态；没有可撤销的一票或引擎拒绝为错误</returns>
    private async ValueTask<Result<WorkflowInstance>> RevokeOneAsync(UserTaskRevocation revocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(revocation);
        var nothing = Error.NotFound(WorkflowErrors.BookmarkNotFound, WorkflowMessages.TaskNothingToRevoke, MessageArguments.Of(("id", revocation.NodeInstanceId ?? string.Empty), ("actor", revocation.ActorId ?? string.Empty)));
        // 缺节点实例或操作者：与没有可撤销的同样处理
        if (string.IsNullOrWhiteSpace(revocation.NodeInstanceId) || string.IsNullOrWhiteSpace(revocation.ActorId))
        {
            return nothing;
        }

        var nodeFound = await _instances.FindNodeInstanceAsync(Tenant, revocation.NodeInstanceId, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!nodeFound.TryGetValue(out var nodeMaybe))
        {
            return nodeFound.Error!;
        }

        // 本分区没有这个节点实例时也按没有可撤销的处理，不区分原因
        return nodeMaybe.TryGetValue(out var nodeInstance)
            ? await _engine.RevokeAsync(nodeInstance.InstanceId, nodeInstance.Id, revocation.ActorId, revocation.Comment, cancellationToken).ConfigureAwait(false)
            : nothing;
    }

    /// <summary>
    /// 重新提交
    /// </summary>
    /// <remarks>
    /// 操作者必须是任务的指派人（发起人）、任务必须是重新提交任务；由引擎在实例锁内合并变量、沿开始节点再走，再发任务完成事件
    /// </remarks>
    /// <param name="resubmission">任务 ID、操作者、变量与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例执行后的状态；校验不过或推进失败为错误</returns>
    private async ValueTask<Result<WorkflowInstance>> ResubmitOneAsync(UserTaskResubmission resubmission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resubmission);
        var found = await FindTaskBookmarkAsync(resubmission.TaskId, resubmission.ActorId, cancellationToken).ConfigureAwait(false);
        // 任务不存在，或操作者不是指派人
        if (!found.TryGetValue(out var bookmark))
        {
            return found.Error!;
        }

        // 普通任务要经完成来办理，不能重新提交
        if (!UserTask.IsResubmit(bookmark))
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskNotResubmittable, MessageArguments.Of(("task", bookmark.Id)));
        }

        var resubmitted = await _engine.ResubmitAsync(bookmark.InstanceId, bookmark.Id, resubmission.ActorId, resubmission.Variables, resubmission.Comment, cancellationToken).ConfigureAwait(false);
        // 任务已被办理、实例不在运行中或变量超过上限：不发事件
        if (!resubmitted.TryGetValue(out var instance))
        {
            return resubmitted.Error!;
        }

        await _events.FlushAsync([new PendingEvent(WorkflowTopics.TaskCompleted, EventData(instance, bookmark) with { ActorId = resubmission.ActorId, Outcome = UserTaskOutcomes.Resubmitted, Reason = resubmission.Comment })], cancellationToken).ConfigureAwait(false);
        return instance;
    }

    /// <summary>
    /// 退回发起人时的目标：开始节点
    /// </summary>
    /// <remarks>
    /// 实例没有发起人 → <see cref="WorkflowErrors.InputInvalid"/>
    /// </remarks>
    /// <param name="bookmark">书签</param>
    /// <param name="instance">流程实例</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>开始节点的 ID；没有发起人或找不到开始节点为错误</returns>
    private async ValueTask<Result<string>> StarterTargetAsync(WorkflowBookmark bookmark, WorkflowInstance instance, CancellationToken cancellationToken)
    {
        // 没有发起人：退回之后没有人能重新提交
        if (string.IsNullOrEmpty(instance.StarterId))
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskNoStarter, MessageArguments.Of(("task", bookmark.Id)));
        }

        var definitionFound = await _definitions.FindAsync(Tenant, instance.DefinitionId, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!definitionFound.TryGetValue(out var definitionMaybe))
        {
            return definitionFound.Error!;
        }

        return definitionMaybe.TryGetValue(out var definition) && definition.Nodes.FirstOrDefault(static node => string.Equals(node.ActivityType.Value, ActivityTypes.Start, StringComparison.Ordinal)) is { } start
            ? start.Id
            : Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.DefinitionStartMissing);
    }

    /// <summary>
    /// 会签按给定人数与票数是否已有结论
    /// </summary>
    /// <remarks>
    /// 阈值取节点的 <c>ApprovalThreshold</c>，按 <paramref name="assigneeCount"/> 重算
    /// </remarks>
    /// <param name="instance">流程实例</param>
    /// <param name="nodeId">会签节点的 ID</param>
    /// <param name="assigneeCount">指派人数</param>
    /// <param name="approvedCount">已通过的人数</param>
    /// <param name="rejectedCount">已拒绝的人数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已有结论为真；存储失败或阈值写法不合法为错误</returns>
    private async ValueTask<Result<bool>> DecidesAsync(WorkflowInstance instance, string nodeId, int assigneeCount, int approvedCount, int rejectedCount, CancellationToken cancellationToken)
    {
        var definitionFound = await _definitions.FindAsync(Tenant, instance.DefinitionId, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!definitionFound.TryGetValue(out var definitionMaybe))
        {
            return definitionFound.Error!;
        }

        JsonNode? property = null;
        // 找不到定义或节点时当作没配阈值，要求全部通过
        if (definitionMaybe.TryGetValue(out var definition) && definition.FindNode(nodeId).TryGetValue(out var node))
        {
            node.Properties.TryGetPropertyValue(UserTaskActivity.ApprovalThresholdProperty, out property);
        }

        var threshold = UserTaskActivity.RequiredApprovals(property, assigneeCount);
        // 阈值写法不合法
        if (!threshold.TryGetValue(out var required))
        {
            return threshold.Error!;
        }

        // 通过的够了，或剩下的人全部通过也不够：都已有结论
        return approvedCount >= required || assigneeCount - rejectedCount < required;
    }

    /// <summary>
    /// 催办
    /// </summary>
    /// <remarks>
    /// 任务存在且属于本租户、实例运行中即发布催办事件；不要求操作者是指派人
    /// </remarks>
    /// <param name="urge">任务 ID、催办人与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>核对通过、催办事件已发出为成功；任务不存在或实例不在运行中为错误</returns>
    private async ValueTask<Result> UrgeOneAsync(UserTaskUrge urge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(urge);
        var found = await FindTenantTaskBookmarkAsync(urge.TaskId, cancellationToken).ConfigureAwait(false);
        // 任务不存在，或在别的分区
        if (!found.TryGetValue(out var bookmark))
        {
            return found.Error!;
        }

        var instanceFound = await FindRunningInstanceAsync(bookmark.InstanceId, cancellationToken).ConfigureAwait(false);
        // 实例不存在或不在运行中：不必再催
        if (!instanceFound.TryGetValue(out var instance))
        {
            return instanceFound.Error!;
        }

        await _events.FlushAsync([new PendingEvent(WorkflowTopics.TaskUrged, EventData(instance, bookmark) with { ActorId = urge.ActorId, Reason = urge.Comment })], cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// 退回目标
    /// </summary>
    /// <remarks>
    /// 给了就用给的；否则本节点实例之前最近完成的 <c>UserTask</c> 节点，再没有则 <c>Start</c> 的首条出边目标
    /// </remarks>
    /// <param name="request">任务 ID、操作者、目标与意见</param>
    /// <param name="bookmark">书签</param>
    /// <param name="current">正在办理的节点实例</param>
    /// <param name="instance">流程实例</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>目标节点的 ID；目标不存在或推算不出为错误</returns>
    private async ValueTask<Result<string>> ReturnTargetAsync(UserTaskReturn request, WorkflowBookmark bookmark, WorkflowNodeInstance current, WorkflowInstance instance, CancellationToken cancellationToken)
    {
        var definitionFound = await _definitions.FindAsync(Tenant, instance.DefinitionId, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!definitionFound.TryGetValue(out var definitionMaybe))
        {
            return definitionFound.Error!;
        }

        definitionMaybe.TryGetValue(out var definition);
        if (!string.IsNullOrWhiteSpace(request.TargetNodeId))
        {
            // 给定目标先对定义核一遍：目标不存在时不写历史、不跳转
            var target = request.TargetNodeId.Trim();
            return definition is not null && definition.FindNode(target).TryGetValue(out _)
                ? target
                : Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.NodeNotFound, MessageArguments.Of(("id", instance.Id), ("node", target)));
        }

        // 没给目标：从走过的节点里找
        var nodesFound = await _instances.NodeInstancesAsync(Tenant, instance.Id, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!nodesFound.TryGetValue(out var nodeInstances))
        {
            return nodesFound.Error!;
        }

        // 节点实例按开始时间升序：取本节点实例之前最后一个已完成的用户任务
        string? previous = null;
        foreach (var candidate in nodeInstances)
        {
            // 到本节点实例为止，之后开始的不算上游
            if (string.Equals(candidate.Id, current.Id, StringComparison.Ordinal))
            {
                break;
            }

            // 记下来并继续找，最后留下的就是最近的一个
            if (candidate.Status == WorkflowNodeInstanceStatus.Completed && string.Equals(candidate.ActivityType.Value, ActivityTypes.UserTask, StringComparison.Ordinal))
            {
                previous = candidate.NodeId;
            }
        }

        // 找到了上游的用户任务
        if (previous is not null)
        {
            return previous;
        }

        // 前面没有用户任务：退到开始节点之后的第一个节点，按出边的优先级取
        if (definition is not null
            && definition.Nodes.FirstOrDefault(static node => string.Equals(node.ActivityType.Value, ActivityTypes.Start, StringComparison.Ordinal)) is { } start
            && definition.Transitions.Where(transition => string.Equals(transition.SourceNodeId, start.Id, StringComparison.Ordinal)).OrderBy(static transition => transition.Priority).FirstOrDefault() is { } first)
        {
            return first.TargetNodeId;
        }

        // 连开始节点的出边都没有：没有可退的地方
        return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskNoReturnTarget, MessageArguments.Of(("task", bookmark.Id)));
    }

    /// <summary>
    /// 在实例锁内重读书签与节点实例后执行 <paramref name="action"/>
    /// </summary>
    /// <param name="peek">锁外读到的书签，只用它的实例 ID 与书签 ID</param>
    /// <param name="actorId">操作者</param>
    /// <param name="action">在锁内对重读的书签、节点实例与实例执行的操作</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>操作自己的结果；取锁、重读失败或实例不在运行中为错误</returns>
    private async ValueTask<Result> WithLockedTaskAsync(WorkflowBookmark peek, string actorId, Func<WorkflowBookmark, WorkflowNodeInstance, WorkflowInstance, ValueTask<Result>> action, CancellationToken cancellationToken)
    {
        var acquired = await _scope.LockAsync(peek.InstanceId, cancellationToken).ConfigureAwait(false);
        // 等锁超时
        if (!acquired.TryGetValue(out var handle))
        {
            return acquired.Error!;
        }

        await using (handle.ConfigureAwait(false))
        {
            // 锁内重读：书签可能已被消费、转办
            var refreshed = await FindTaskBookmarkAsync(peek.Id, actorId, cancellationToken).ConfigureAwait(false);
            if (!refreshed.TryGetValue(out var bookmark))
            {
                return refreshed.Error!;
            }

            var instanceFound = await FindRunningInstanceAsync(bookmark.InstanceId, cancellationToken).ConfigureAwait(false);
            // 实例不存在，或挂起、故障、已结束
            if (!instanceFound.TryGetValue(out var instance))
            {
                return instanceFound.Error!;
            }

            var nodeFound = await _instances.FindNodeInstanceAsync(Tenant, bookmark.NodeInstanceId, cancellationToken).ConfigureAwait(false);
            // 存储失败
            if (!nodeFound.TryGetValue(out var nodeMaybe))
            {
                return nodeFound.Error!;
            }

            // 书签还在而节点实例没有了：按任务不存在处理
            if (!nodeMaybe.TryGetValue(out var nodeInstance))
            {
                return Error.NotFound(WorkflowErrors.BookmarkNotFound, WorkflowMessages.BookmarkNotFound, MessageArguments.Of(("id", bookmark.Id)));
            }

            return await action(bookmark, nodeInstance, instance).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 找实例并要求运行中：不存在 → <see cref="WorkflowErrors.InstanceNotFound"/>，不在运行中 → <see cref="WorkflowErrors.InstanceStatus"/>
    /// </summary>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>运行中的实例</returns>
    private async ValueTask<Result<WorkflowInstance>> FindRunningInstanceAsync(string instanceId, CancellationToken cancellationToken)
    {
        var instanceFound = await _instances.FindAsync(Tenant, instanceId, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!instanceFound.TryGetValue(out var instanceMaybe))
        {
            return instanceFound.Error!;
        }

        // 不存在，或在别的分区
        if (!instanceMaybe.TryGetValue(out var instance))
        {
            return Error.NotFound(WorkflowErrors.InstanceNotFound, WorkflowMessages.InstanceNotFound, MessageArguments.Of(("id", instanceId)));
        }

        // 挂起、故障或已结束的实例不办理任务
        if (instance.Status != WorkflowInstanceStatus.Running)
        {
            return WorkflowStatusConflicts.Of(instance);
        }

        return instance;
    }

    /// <summary>
    /// 找能办理、转办、加减签、认领与退回的任务
    /// </summary>
    /// <remarks>
    /// 校验操作者是指派人；重新提交任务只能重新提交 → <see cref="WorkflowErrors.InputInvalid"/>
    /// </remarks>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>任务的书签；找不到、操作者不是指派人或是重新提交任务为错误</returns>
    private async ValueTask<Result<WorkflowBookmark>> FindWorkTaskAsync(string taskId, string actorId, CancellationToken cancellationToken)
    {
        var found = await FindTaskBookmarkAsync(taskId, actorId, cancellationToken).ConfigureAwait(false);
        // 任务不存在，或操作者不是指派人
        if (!found.TryGetValue(out var bookmark))
        {
            return found.Error!;
        }

        return UserTask.IsResubmit(bookmark)
            ? Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskResubmitOnly, MessageArguments.Of(("task", bookmark.Id)))
            : bookmark;
    }

    /// <summary>
    /// 找用户任务书签并校验操作者是它的指派人
    /// </summary>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>任务的书签；找不到或操作者不是指派人为错误</returns>
    private async ValueTask<Result<WorkflowBookmark>> FindTaskBookmarkAsync(string taskId, string actorId, CancellationToken cancellationToken)
    {
        var found = await FindTenantTaskBookmarkAsync(taskId, cancellationToken).ConfigureAwait(false);
        // 任务不存在，或在别的分区
        if (!found.TryGetValue(out var bookmark))
        {
            return found.Error!;
        }

        // 认证 → 租户 → 授权：租户已在上一步确认，这里确认操作者就是指派人
        if (string.IsNullOrWhiteSpace(actorId) || !string.Equals(bookmark.Key, actorId, StringComparison.Ordinal))
        {
            return Error.Denied(WorkflowErrors.TaskDenied, WorkflowMessages.TaskDenied, MessageArguments.Of(("task", taskId), ("actor", actorId ?? string.Empty)));
        }

        return bookmark;
    }

    /// <summary>
    /// 找调用方分区的用户任务书签
    /// </summary>
    /// <remarks>
    /// 不存在、种类不对或在别的分区的都按不存在处理（不泄露别的租户的任务）
    /// </remarks>
    /// <param name="taskId">任务 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>任务的书签；找不到为不存在错误</returns>
    private async ValueTask<Result<WorkflowBookmark>> FindTenantTaskBookmarkAsync(string taskId, CancellationToken cancellationToken)
    {
        // 没给任务 ID：按不存在处理
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return Error.NotFound(WorkflowErrors.BookmarkNotFound, WorkflowMessages.BookmarkNotFound, MessageArguments.Of(("id", taskId ?? string.Empty)));
        }

        var found = await _bookmarks.FindAsync(Tenant, taskId, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        // 不存在、在别的分区，或是别的种类的书签：对外都一样
        if (!maybe.TryGetValue(out var bookmark) || !string.Equals(bookmark.Kind, BookmarkKinds.UserTask, StringComparison.Ordinal))
        {
            return Error.NotFound(WorkflowErrors.BookmarkNotFound, WorkflowMessages.BookmarkNotFound, MessageArguments.Of(("id", taskId)));
        }

        return bookmark;
    }

    /// <summary>
    /// 同一节点实例上其他指派人的用户任务书签
    /// </summary>
    /// <param name="bookmark">书签</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>其他人的任务书签；没有为空列表</returns>
    private async ValueTask<Result<IReadOnlyList<WorkflowBookmark>>> OtherTaskBookmarksAsync(WorkflowBookmark bookmark, CancellationToken cancellationToken)
    {
        var found = await _bookmarks.ByInstanceAsync(Tenant, bookmark.InstanceId, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!found.TryGetValue(out var bookmarks))
        {
            return found.Error!;
        }

        // 同一实例的书签里，留下同一节点实例上别人的用户任务
        return bookmarks.Where(candidate =>
                string.Equals(candidate.Kind, BookmarkKinds.UserTask, StringComparison.Ordinal)
                && string.Equals(candidate.NodeInstanceId, bookmark.NodeInstanceId, StringComparison.Ordinal)
                && !string.Equals(candidate.Id, bookmark.Id, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>
    /// 任务所在节点允许的结果
    /// </summary>
    /// <remarks>
    /// 缺省 <c>approved</c> / <c>rejected</c>
    /// </remarks>
    /// <param name="bookmark">书签</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>允许的结果标签；实例不存在或存储失败为错误</returns>
    private async ValueTask<Result<IReadOnlyList<string>>> AllowedOutcomesAsync(WorkflowBookmark bookmark, CancellationToken cancellationToken)
    {
        var instanceFound = await _instances.FindAsync(Tenant, bookmark.InstanceId, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!instanceFound.TryGetValue(out var instanceMaybe))
        {
            return instanceFound.Error!;
        }

        // 书签还在而实例没有了
        if (!instanceMaybe.TryGetValue(out var instance))
        {
            return Error.NotFound(WorkflowErrors.InstanceNotFound, WorkflowMessages.InstanceNotFound, MessageArguments.Of(("id", bookmark.InstanceId)));
        }

        var definitionFound = await _definitions.FindAsync(Tenant, instance.DefinitionId, cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!definitionFound.TryGetValue(out var definitionMaybe))
        {
            return definitionFound.Error!;
        }

        IReadOnlyList<string> allowed = [];
        // 定义或节点找不到时按没有限定结果处理
        if (definitionMaybe.TryGetValue(out var definition) && definition.FindNode(bookmark.NodeId).TryGetValue(out var node))
        {
            allowed = WorkflowValues.ToStringList(node.Properties.TryGetPropertyValue(UserTaskActivity.AllowedOutcomesProperty, out var outcomes) ? outcomes : null);
        }

        // 节点没有限定结果：只允许通过与拒绝
        return allowed.Count == 0 ? Result.Success<IReadOnlyList<string>>([UserTaskOutcomes.Approved, UserTaskOutcomes.Rejected]) : Result.Success(allowed);
    }

    /// <summary>
    /// 书签 → 任务视图：只保留实例运行中的（书签本来就只来自调用方的分区）
    /// </summary>
    /// <param name="bookmarks">用户任务书签</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>任务视图，次序与书签相同</returns>
    private async ValueTask<Result<IReadOnlyList<UserTask>>> ToTasksAsync(IReadOnlyList<WorkflowBookmark> bookmarks, CancellationToken cancellationToken)
    {
        var mine = bookmarks;
        // 一条都没有：不再查实例
        if (mine.Count == 0)
        {
            return Result.Success<IReadOnlyList<UserTask>>([]);
        }

        var found = await _instances.FindManyAsync(Tenant, mine.Select(static bookmark => bookmark.InstanceId).Distinct(StringComparer.Ordinal).ToList(), cancellationToken).ConfigureAwait(false);
        // 存储失败
        if (!found.TryGetValue(out var instances))
        {
            return found.Error!;
        }

        var running = instances.Where(static instance => instance.Status == WorkflowInstanceStatus.Running).ToDictionary(static instance => instance.Id, StringComparer.Ordinal);
        var tasks = new List<UserTask>(mine.Count);
        // 按书签的次序逐条换成视图
        foreach (var bookmark in mine)
        {
            // 实例不在运行中的任务不列出
            if (running.TryGetValue(bookmark.InstanceId, out var instance))
            {
                tasks.Add(UserTask.From(bookmark, instance));
            }
        }

        return tasks;
    }

    /// <summary>
    /// 以同一节点实例、同样载荷给另一个指派人建书签（载荷不带认领人）
    /// </summary>
    /// <param name="bookmark">书签</param>
    /// <param name="assignee">新的指派人</param>
    /// <returns>还没写入存储的书签</returns>
    private WorkflowBookmark CloneBookmark(WorkflowBookmark bookmark, string assignee)
    {
        var payload = WorkflowJson.CloneObject(bookmark.Payload);
        payload.Remove(UserTaskPayloadKeys.ClaimedBy);
        return new WorkflowBookmark
        {
            Id = WorkflowIdentifiers.NewId(),
            InstanceId = bookmark.InstanceId,
            NodeId = bookmark.NodeId,
            NodeInstanceId = bookmark.NodeInstanceId,
            Kind = BookmarkKinds.UserTask,
            Key = assignee,
            Payload = payload,
            CorrelationId = bookmark.CorrelationId,
            CreatedAt = _clock.GetUtcNow(),
            TenantId = bookmark.TenantId,
        };
    }

    /// <summary>
    /// 任务事件的数据
    /// </summary>
    /// <param name="instance">流程实例</param>
    /// <param name="bookmark">书签</param>
    /// <returns>取自实例与书签的事件数据，时刻是现在</returns>
    private WorkflowEventData EventData(WorkflowInstance instance, WorkflowBookmark bookmark) => new()
    {
        InstanceId = instance.Id,
        DefinitionId = instance.DefinitionId,
        DefinitionName = instance.DefinitionName.Value,
        DefinitionVersion = instance.DefinitionVersion,
        Status = instance.Status,
        Title = instance.Title,
        NodeId = bookmark.NodeId,
        NodeInstanceId = bookmark.NodeInstanceId,
        TaskId = bookmark.Id,
        AssigneeId = bookmark.Key,
        CorrelationId = instance.CorrelationId,
        StarterId = instance.StarterId,
        ParentInstanceId = instance.ParentInstanceId,
        TenantId = instance.TenantId,
        CcUserIds = WorkflowValues.ToStringList(bookmark.Payload.TryGetPropertyValue(UserTaskPayloadKeys.CcUserIds, out var cc) ? cc : null),
        At = _clock.GetUtcNow(),
    };

    /// <summary>
    /// 节点状态里的认领人
    /// </summary>
    /// <remarks>
    /// 没有为空
    /// </remarks>
    /// <param name="nodeInstance">节点实例</param>
    /// <returns>认领人；没有为 <see langword="null"/></returns>
    private static string? ClaimedBy(WorkflowNodeInstance nodeInstance)
        => nodeInstance.State.TryGetPropertyValue(UserTaskPayloadKeys.ClaimedBy, out var value) && value is JsonValue scalar ? WorkflowValues.AsString(scalar) : null;

    /// <summary>
    /// 字符串数组
    /// </summary>
    /// <param name="values">各项文本</param>
    /// <returns>次序相同的 JSON 数组</returns>
    private static JsonArray StringArray(IEnumerable<string> values) => new(values.Select(static value => (JsonNode?)JsonValue.Create(value)).ToArray());
}
