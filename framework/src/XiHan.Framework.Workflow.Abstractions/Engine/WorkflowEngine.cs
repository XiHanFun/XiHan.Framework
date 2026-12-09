// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Schedules;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Events;
using XiHan.Framework.Workflow.Abstractions.Expressions;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Storage;
using XiHan.Framework.Workflow.Abstractions.Tasks;
using XiHan.Framework.Workflow.Abstractions.Values;
using static XiHan.Framework.Workflow.Abstractions.Engine.WorkflowReservedNames;

namespace XiHan.Framework.Workflow.Abstractions.Engine;

/// <summary>
/// 引擎（RFC-0021）
/// </summary>
/// <remarks>
/// 在实例锁内按波次执行节点，状态先在会话里改、波次结束一次批量写回，事件波次后发布，子流程启动与父流程通知在锁外进行。作用域服务：每个操作在调用方的事务里执行（没有可加入的事务时自己开一次调用），只读写调用方租户的分区，实例锁持有到作用域结束。
/// 保留的变量名与回调输入键在 <see cref="WorkflowReservedNames"/>
/// </remarks>
internal sealed partial class WorkflowEngine : IWorkflowEngine
{
    /// <summary>
    /// 通知父实例时等锁的尝试次数
    /// </summary>
    private const int ParentNotifyAttempts = 3;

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
    /// 活动登记表
    /// </summary>
    private readonly ActivityRegistry _registry;

    /// <summary>
    /// 求值器
    /// </summary>
    private readonly IWorkflowExpressionEvaluator _evaluator;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly WorkflowOptions _options;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 活动执行器
    /// </summary>
    private readonly ActivityExecutor _executor;

    /// <summary>
    /// 事件发布
    /// </summary>
    private readonly WorkflowEventPublisher _events;

    /// <summary>
    /// 执行范围：事务的加入或自开、调用方租户、实例锁的持有
    /// </summary>
    private readonly WorkflowScope _scope;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建（作用域服务）
    /// </summary>
    public WorkflowEngine(IWorkflowDefinitionStore definitions, IWorkflowInstanceStore instances, IWorkflowBookmarkStore bookmarks, ActivityRegistry registry, IWorkflowExpressionEvaluator evaluator, WorkflowOptions options, TimeProvider clock, IServiceProvider services, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _bookmarks = bookmarks ?? throw new ArgumentNullException(nameof(bookmarks));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = loggerFactory.CreateLogger<WorkflowEngine>();
        _scope = services.GetRequiredService<WorkflowScope>();
        // 活动在本引擎所在的作用域与调用里执行：与引擎的写入同一事务
        _executor = new ActivityExecutor(_scope, services, registry, evaluator, clock, _logger);
        // 发布者取本作用域的：装配了发件箱时事件写进调用方事务里的发件箱，随事务提交或回滚
        _events = new WorkflowEventPublisher(services, _logger);
    }

    /// <inheritdoc />
    public ValueTask<Result<WorkflowInstance>> StartAsync(WorkflowStartRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _scope.RunAsync<IWorkflowEngine, WorkflowInstance>(true, "workflow.start", () => StartCoreAsync(request, cancellationToken), engine => engine.StartAsync(request, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 启动（在事务里）
    /// </summary>
    private async ValueTask<Result<WorkflowInstance>> StartCoreAsync(WorkflowStartRequest request, CancellationToken cancellationToken)
    {
        // 关联 ID 先于一切核对：查重的锁键按 UTF-8 散列它、事件的 correlation 扩展属性写出它，
        // 只差在孤立代理项上的两个关联 ID 宽松编码之后相同，进了存储就分不开（ADR-0321）
        if (CorrelationInvalid(request.CorrelationId) is { } correlationInvalid)
        {
            return correlationInvalid;
        }

        // 发起人进实例、待办与事件的 starterId，是「我发起的」的查询条件与 Starter 规则解析出的处理人：同样在进存储之前拒收（ADR-0334）。
        // 子实例继承的发起人也经这里
        if (StarterInvalid(request.StarterId) is { } starterInvalid)
        {
            return starterInvalid;
        }

        if (request.Depth > _options.MaxSubWorkflowDepth)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.InstanceDepth, MessageArguments.Of(("depth", request.Depth), ("max", _options.MaxSubWorkflowDepth)));
        }

        var found = await FindPublishedDefinitionAsync(request, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var definition))
        {
            return found.Error!;
        }

        var created = await CreateInstanceAsync(request, definition, cancellationToken).ConfigureAwait(false);
        if (!created.TryGetValue(out var outcome))
        {
            return created.Error!;
        }

        // 重用策略返回了已有的未结束实例：不再执行
        if (!outcome.Created)
        {
            return outcome.Instance;
        }

        return await RunLockedAsync(outcome.Instance.Id, async session =>
        {
            session.Publish(WorkflowTopics.InstanceStarted, session.EventData());
            if (session.Graph.StartNode is null)
            {
                FaultInstance(session, Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.DefinitionStartMissing), null, null);
                return Result.Success();
            }

            if (session.Definition.Timeout is { } timeout)
            {
                // 实例级超时：书签的节点实例 ID 是实例 ID，到期由引擎直接处理
                session.AddBookmark(session.Graph.StartNode.Id, session.Instance.Id, new BookmarkRequest { Kind = BookmarkKinds.InstanceTimeout, DueAt = session.Now + timeout });
            }

            if (request.StartAt is { } startAt && startAt > session.Now)
            {
                // 延迟启动：开始节点挂起到该时刻，到期后恢复并流出
                var startInstance = session.AddNodeInstance(session.Graph.StartNode);
                startInstance.Status = WorkflowNodeInstanceStatus.Suspended;
                session.AddBookmark(startInstance, new BookmarkRequest { Kind = BookmarkKinds.Timer, DueAt = startAt });
                return Result.Success();
            }

            session.Queue.Enqueue(new WorkItem(WorkItemKind.Fresh, session.Graph.StartNode));
            await RunBurstAsync(session).ConfigureAwait(false);
            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask<Result<WorkflowInstance>> ResumeAsync(string bookmarkId, JsonObject? inputs, string? expectedKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookmarkId);
        return _scope.RunAsync<IWorkflowEngine, WorkflowInstance>(true, "workflow.resume", () => ResumeCoreAsync(bookmarkId, inputs, expectedKey, false, cancellationToken), engine => engine.ResumeAsync(bookmarkId, inputs, expectedKey, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 消费任意种类的书签并恢复节点
    /// </summary>
    /// <remarks>
    /// 框架内部的消费方用：任务服务与外部任务服务在校验指派人、持锁的工作者之后消费自己的书签，轮询器解锁到期的外部任务。公开的 <see cref="ResumeAsync"/> 拒绝这两种书签（ADR-0171）
    /// </remarks>
    internal ValueTask<Result<WorkflowInstance>> ResumeOwnedAsync(string bookmarkId, JsonObject? inputs, string? expectedKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bookmarkId);
        return _scope.RunAsync<WorkflowEngine, WorkflowInstance>(true, "workflow.resume", () => ResumeCoreAsync(bookmarkId, inputs, expectedKey, true, cancellationToken), engine => engine.ResumeOwnedAsync(bookmarkId, inputs, expectedKey, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 恢复书签（在事务里）
    /// </summary>
    /// <remarks>
    /// <paramref name="serviceOwned"/> 为 <see langword="false"/> 时拒绝用户任务与外部任务的书签
    /// </remarks>
    private async ValueTask<Result<WorkflowInstance>> ResumeCoreAsync(string bookmarkId, JsonObject? inputs, string? expectedKey, bool serviceOwned, CancellationToken cancellationToken)
    {
        // 存储只返回调用方分区的书签：别的租户（含平台与租户之间）的书签按不存在处理
        var peek = await _bookmarks.FindAsync(Tenant, bookmarkId, cancellationToken).ConfigureAwait(false);
        if (!peek.TryGetValue(out var maybe))
        {
            return peek.Error!;
        }

        if (!maybe.TryGetValue(out var found))
        {
            return BookmarkNotFound(bookmarkId);
        }

        // 分区之后、取锁之前判种类：两种书签的身份校验（指派人、持锁的工作者）与完成事件在各自的服务里，直接消费会跳过它们；种类在书签的一生里不变，锁外判定即可
        if (!serviceOwned && IsServiceOwned(found.Kind))
        {
            return Error.Conflict(WorkflowErrors.BookmarkNotResumable, WorkflowMessages.BookmarkServiceOwned, MessageArguments.Of(("id", bookmarkId), ("kind", found.Kind)));
        }

        if (string.Equals(found.Kind, BookmarkKinds.DefinitionTimer, StringComparison.Ordinal))
        {
            return await ResumeDefinitionTimerAsync(found, cancellationToken).ConfigureAwait(false);
        }

        return await RunLockedAsync(found.InstanceId, async session =>
        {
            // 锁内重读：书签可能已被别的执行者消费
            var bookmark = session.Bookmark(bookmarkId);
            if (bookmark is null)
            {
                return BookmarkNotFound(bookmarkId);
            }

            if (expectedKey is not null && !string.Equals(expectedKey, bookmark.Key, StringComparison.Ordinal))
            {
                return Error.Conflict(WorkflowErrors.BookmarkNotResumable, WorkflowMessages.BookmarkKeyMismatch, MessageArguments.Of(("id", bookmarkId)));
            }

            if (string.Equals(bookmark.Kind, BookmarkKinds.InstanceTimeout, StringComparison.Ordinal))
            {
                return await TimeOutInstanceAsync(session, bookmark).ConfigureAwait(false);
            }

            if (session.Instance.Status != WorkflowInstanceStatus.Running)
            {
                return Error.Conflict(WorkflowErrors.BookmarkNotResumable, WorkflowMessages.BookmarkNotResumable, MessageArguments.Of(("id", bookmarkId)));
            }

            if (string.Equals(bookmark.Kind, BookmarkKinds.Reminder, StringComparison.Ordinal))
            {
                RemindTask(session, bookmark);
                return Result.Success();
            }

            var node = session.Graph.Node(bookmark.NodeId);
            var nodeInstance = session.NodeInstance(bookmark.NodeInstanceId);
            if (node is null || nodeInstance is null)
            {
                // 定义或节点实例对不上：书签是孤儿，消费掉
                session.RemoveBookmark(bookmarkId);
                return BookmarkNotFound(bookmarkId);
            }

            // 子流程回调只接受本轮启动的子实例，旧一轮（重试前）的回调忽略
            if (string.Equals(bookmark.Kind, BookmarkKinds.SubWorkflow, StringComparison.Ordinal)
                && inputs?[ChildInstanceIdInput] is JsonValue child
                && !WorkflowSession.ChildInstanceIds(nodeInstance).Contains(WorkflowValues.AsString(child), StringComparer.Ordinal))
            {
                return Result.Success();
            }

            session.RemoveBookmark(bookmarkId);
            session.Queue.Enqueue(string.Equals(bookmark.Kind, BookmarkKinds.Retry, StringComparison.Ordinal)
                ? new WorkItem(WorkItemKind.Retry, node, nodeInstance)
                : new WorkItem(WorkItemKind.Resume, node, nodeInstance, bookmark, inputs));
            await RunBurstAsync(session).ConfigureAwait(false);
            return Result.Success();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask<Result<int>> SignalAsync(string signalName, JsonObject? payload, string? correlationId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(signalName);

        // 与启动同一条：不消费书签也不启动实例，在事务之外返回
        if (CorrelationInvalid(correlationId) is { } correlationInvalid)
        {
            return ValueTask.FromResult<Result<int>>(correlationInvalid);
        }

        return _scope.RunAsync<IWorkflowEngine, int>(true, "workflow.signal", () => SignalCoreAsync(signalName, payload, correlationId, cancellationToken), engine => engine.SignalAsync(signalName, payload, correlationId, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 发信号（在事务里）：只消费调用方分区的信号书签、只启动调用方分区的定义
    /// </summary>
    private async ValueTask<Result<int>> SignalCoreAsync(string signalName, JsonObject? payload, string? correlationId, CancellationToken cancellationToken)
    {
        var found = await _bookmarks.BySignalAsync(Tenant, signalName, correlationId, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var bookmarks))
        {
            return found.Error!;
        }

        var consumed = 0;
        foreach (var bookmark in bookmarks)
        {
            var resumed = await ResumeAsync(bookmark.Id, payload, null, cancellationToken).ConfigureAwait(false);
            if (resumed.IsSuccess)
            {
                consumed++;
            }
            else if (resumed.Error!.Code is not (WorkflowErrors.BookmarkNotFound or WorkflowErrors.BookmarkNotResumable))
            {
                LogSignalFailed(_logger, signalName, bookmark.Id, resumed.Error.Code);
            }
        }

        // 信号启动：Start 节点声明了该信号名的已发布定义各启动一个实例
        var published = await _definitions.ListAsync(Tenant, null, WorkflowDefinitionStatus.Published, cancellationToken).ConfigureAwait(false);
        if (!published.TryGetValue(out var definitions))
        {
            return published.Error!;
        }

        foreach (var definition in definitions)
        {
            var start = definition.Nodes.FirstOrDefault(static node => string.Equals(node.ActivityType.Value, ActivityTypes.Start, StringComparison.Ordinal));
            var listens = start?.Properties.TryGetPropertyValue(StartActivity.SignalNameProperty, out var name) == true && name is JsonValue value && string.Equals(WorkflowValues.AsString(value), signalName, StringComparison.Ordinal);
            if (!listens)
            {
                continue;
            }

            var started = await StartAsync(new WorkflowStartRequest
            {
                DefinitionId = definition.Id,
                Variables = new JsonObject { [SignalVariable] = payload?.DeepClone() },
                CorrelationId = correlationId,
            }, cancellationToken).ConfigureAwait(false);
            if (started.IsSuccess)
            {
                consumed++;
            }
            else
            {
                LogSignalStartFailed(_logger, signalName, definition.Id, started.Error!.Code);
            }
        }

        return consumed;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> SuspendAsync(IReadOnlyList<string> instanceIds, string? reason, CancellationToken cancellationToken)
        => Batch(instanceIds, "workflow.suspend", engine => engine.SuspendAsync(instanceIds, reason, cancellationToken), session =>
        {
            if (session.Instance.Status != WorkflowInstanceStatus.Running)
            {
                return StatusConflict(session.Instance);
            }

            session.Instance.Status = WorkflowInstanceStatus.Suspended;
            session.Instance.CancellationReason = reason;
            session.Publish(WorkflowTopics.InstanceSuspended, session.EventData() with { Reason = reason });
            return Result.Success();
        }, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> ResumeInstancesAsync(IReadOnlyList<string> instanceIds, CancellationToken cancellationToken)
        => Batch(instanceIds, "workflow.resume-instances", engine => engine.ResumeInstancesAsync(instanceIds, cancellationToken), session =>
        {
            if (session.Instance.Status != WorkflowInstanceStatus.Suspended)
            {
                return StatusConflict(session.Instance);
            }

            session.Instance.Status = WorkflowInstanceStatus.Running;
            session.Instance.CancellationReason = null;
            session.Publish(WorkflowTopics.InstanceResumed, session.EventData());
            return Result.Success();
        }, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> CancelAsync(IReadOnlyList<string> instanceIds, string? reason, CancellationToken cancellationToken)
        => Batch(instanceIds, "workflow.cancel", engine => engine.CancelAsync(instanceIds, reason, cancellationToken), session => FinishForciblyAsync(session, WorkflowInstanceStatus.Canceled, reason), cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> TerminateAsync(IReadOnlyList<string> instanceIds, string? reason, CancellationToken cancellationToken)
        => Batch(instanceIds, "workflow.terminate", engine => engine.TerminateAsync(instanceIds, reason, cancellationToken), session => FinishForciblyAsync(session, WorkflowInstanceStatus.Terminated, reason), cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> RetryAsync(IReadOnlyList<string> instanceIds, CancellationToken cancellationToken)
        => Batch(instanceIds, "workflow.retry", engine => engine.RetryAsync(instanceIds, cancellationToken), async session =>
        {
            var instance = session.Instance;
            if (instance.Status != WorkflowInstanceStatus.Faulted || instance.FaultNodeInstanceId is null)
            {
                return StatusConflict(instance);
            }

            var nodeInstance = session.NodeInstance(instance.FaultNodeInstanceId);
            var node = nodeInstance is null ? null : session.Graph.Node(nodeInstance.NodeId);
            if (node is null || nodeInstance is null)
            {
                return StatusConflict(instance);
            }

            instance.Status = WorkflowInstanceStatus.Running;
            instance.EndedAt = null;
            instance.Fault = null;
            instance.FaultNodeId = null;
            instance.FaultNodeInstanceId = null;
            session.Publish(WorkflowTopics.InstanceResumed, session.EventData());
            session.Queue.Enqueue(new WorkItem(WorkItemKind.Retry, node, nodeInstance));
            await RunBurstAsync(session).ConfigureAwait(false);
            return Result.Success();
        }, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> SetVariablesAsync(IReadOnlyList<WorkflowVariableUpdate> updates, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updates);
        return _scope.RunBatchAsync<IWorkflowEngine, WorkflowInstance>(updates.Count, "workflow.set-variables", () => SetVariablesCoreAsync(updates, cancellationToken), engine => engine.SetVariablesAsync(updates, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 改变量（在事务里）
    /// </summary>
    private async ValueTask<IReadOnlyList<Result<WorkflowInstance>>> SetVariablesCoreAsync(IReadOnlyList<WorkflowVariableUpdate> updates, CancellationToken cancellationToken)
    {
        var results = new List<Result<WorkflowInstance>>(updates.Count);
        foreach (var update in updates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await RunLockedAsync(update.InstanceId, session =>
            {
                if (session.Instance.Status is not (WorkflowInstanceStatus.Running or WorkflowInstanceStatus.Suspended))
                {
                    return ValueTask.FromResult<Result>(StatusConflict(session.Instance));
                }

                session.Variables.Merge(update.Variables);
                foreach (var name in update.Remove ?? [])
                {
                    session.Variables.Remove(name);
                }

                // 超过上限即拒绝：操作失败不写回，会话里改过的变量随之作废
                return ValueTask.FromResult(WorkflowVariableLimit.Check(session.Instance.Variables, _options, input: true) is { } tooLarge ? Result.Failure(tooLarge) : Result.Success());
            }, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> JumpAsync(IReadOnlyList<WorkflowJump> jumps, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jumps);
        return _scope.RunBatchAsync<IWorkflowEngine, WorkflowInstance>(jumps.Count, "workflow.jump", () => JumpCoreAsync(jumps, cancellationToken), engine => engine.JumpAsync(jumps, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 跳转（在事务里）
    /// </summary>
    private async ValueTask<IReadOnlyList<Result<WorkflowInstance>>> JumpCoreAsync(IReadOnlyList<WorkflowJump> jumps, CancellationToken cancellationToken)
    {
        var results = new List<Result<WorkflowInstance>>(jumps.Count);
        foreach (var jump in jumps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await RunLockedAsync(jump.InstanceId, async session =>
            {
                var instance = session.Instance;
                if (instance.Status is not (WorkflowInstanceStatus.Running or WorkflowInstanceStatus.Suspended or WorkflowInstanceStatus.Faulted))
                {
                    return StatusConflict(instance);
                }

                var target = session.Graph.Node(jump.TargetNodeId);
                if (target is null)
                {
                    return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.NodeNotFound, MessageArguments.Of(("id", instance.Id), ("node", jump.TargetNodeId)));
                }

                // 未结束的节点与它们的书签全部作废，汇合计数清零，从目标节点重新开始；实例级超时书签保留
                var wasSuspended = instance.Status == WorkflowInstanceStatus.Suspended;
                session.CancelOpenNodeInstances();
                session.RemoveAllBookmarks(keepInstanceTimeout: true);
                instance.JoinStates.Clear();
                instance.Status = WorkflowInstanceStatus.Running;
                instance.EndedAt = null;
                instance.Fault = null;
                instance.FaultNodeId = null;
                instance.FaultNodeInstanceId = null;
                session.Variables.Merge(jump.Variables);
                if (WorkflowVariableLimit.Check(instance.Variables, _options, input: true) is { } tooLarge)
                {
                    // 操作失败不写回：上面作废的节点、书签与改过的变量都留在会话里，随之丢弃
                    return tooLarge;
                }

                session.Publish(WorkflowTopics.InstanceJumped, session.EventData() with { NodeId = target.Id, Reason = jump.Reason, ActorId = jump.ActorId });
                session.Queue.Enqueue(new WorkItem(WorkItemKind.Fresh, target));
                await RunBurstAsync(session).ConfigureAwait(false);
                if (wasSuspended && instance.Status == WorkflowInstanceStatus.Running)
                {
                    // 挂起的实例跳转后仍然挂起：目标节点执行到等待处为止
                    instance.Status = WorkflowInstanceStatus.Suspended;
                }

                return Result.Success();
            }, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    /// <summary>
    /// 退回发起人
    /// </summary>
    /// <remarks>
    /// 任务服务在校验操作者、写下退回历史之后调用。未结束的节点与它们的书签全部作废、汇合计数清零，在开始节点建一个挂起的节点实例，给发起人一个重新提交的任务；实例级超时书签保留
    /// </remarks>
    internal ValueTask<Result<WorkflowInstance>> ReturnToStarterAsync(string instanceId, string actorId, string? comment, CancellationToken cancellationToken)
        => _scope.RunAsync<WorkflowEngine, WorkflowInstance>(true, "workflow.return-to-starter", () => RunLockedAsync(instanceId, session => ValueTask.FromResult(ReturnToStarter(session, actorId, comment)), cancellationToken), engine => engine.ReturnToStarterAsync(instanceId, actorId, comment, cancellationToken), cancellationToken);

    /// <summary>
    /// 退回发起人（在实例锁内）
    /// </summary>
    private static Result ReturnToStarter(WorkflowSession session, string actorId, string? comment)
    {
        var instance = session.Instance;
        if (instance.Status != WorkflowInstanceStatus.Running)
        {
            return StatusConflict(instance);
        }

        if (session.Graph.StartNode is not { } start)
        {
            return Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.DefinitionStartMissing);
        }

        if (string.IsNullOrEmpty(instance.StarterId))
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskNoStarter, MessageArguments.Of(("task", instance.Id)));
        }

        session.CancelOpenNodeInstances();
        session.RemoveAllBookmarks(keepInstanceTimeout: true);
        instance.JoinStates.Clear();
        var nodeInstance = session.AddNodeInstance(start);
        nodeInstance.Status = WorkflowNodeInstanceStatus.Suspended;
        nodeInstance.State[UserTaskPayloadKeys.Title] = instance.Title;
        nodeInstance.State[UserTaskPayloadKeys.History] = new JsonArray();
        session.Touch(nodeInstance);
        var bookmark = session.AddBookmark(nodeInstance, new BookmarkRequest
        {
            Kind = BookmarkKinds.UserTask,
            Key = instance.StarterId,
            Payload = new JsonObject
            {
                [UserTaskPayloadKeys.Title] = instance.Title,
                [UserTaskPayloadKeys.Resubmit] = true,
            },
            CorrelationId = instance.CorrelationId,
        });
        session.Publish(WorkflowTopics.InstanceJumped, session.EventData() with { NodeId = start.Id, Reason = comment, ActorId = actorId });
        PublishTaskCreated(session, nodeInstance, bookmark);
        return Result.Success();
    }

    /// <summary>
    /// 重新提交
    /// </summary>
    /// <remarks>
    /// 任务服务在校验发起人之后调用。变量合并进实例、开始节点实例记 <c>resubmitted</c> 并完成，沿开始节点的出边再走
    /// </remarks>
    internal ValueTask<Result<WorkflowInstance>> ResubmitAsync(string instanceId, string bookmarkId, string actorId, JsonObject? variables, string? comment, CancellationToken cancellationToken)
        => _scope.RunAsync<WorkflowEngine, WorkflowInstance>(true, "workflow.resubmit", () => RunLockedAsync(instanceId, session => ResubmitCoreAsync(session, bookmarkId, actorId, variables, comment), cancellationToken), engine => engine.ResubmitAsync(instanceId, bookmarkId, actorId, variables, comment, cancellationToken), cancellationToken);

    /// <summary>
    /// 重新提交（在实例锁内）
    /// </summary>
    private async ValueTask<Result> ResubmitCoreAsync(WorkflowSession session, string bookmarkId, string actorId, JsonObject? variables, string? comment)
    {
        var instance = session.Instance;
        if (instance.Status != WorkflowInstanceStatus.Running)
        {
            return StatusConflict(instance);
        }

        // 锁内重读：任务可能已被重新提交，或实例已被跳转、退回
        if (session.Bookmark(bookmarkId) is not { } bookmark || !string.Equals(bookmark.Key, actorId, StringComparison.Ordinal) || !UserTask.IsResubmit(bookmark)
            || session.NodeInstance(bookmark.NodeInstanceId) is not { } nodeInstance || session.Graph.Node(nodeInstance.NodeId) is not { } node)
        {
            return BookmarkNotFound(bookmarkId);
        }

        session.Variables.Merge(variables);
        if (WorkflowVariableLimit.Check(instance.Variables, _options, input: true) is { } tooLarge)
        {
            // 操作失败不写回：合并过的变量留在会话里，随之丢弃
            return tooLarge;
        }

        AppendHistory(nodeInstance, actorId, UserTaskOutcomes.Resubmitted, comment, session.Now);
        nodeInstance.Status = WorkflowNodeInstanceStatus.Completed;
        nodeInstance.EndedAt = session.Now;
        session.RemoveBookmarksOf(nodeInstance.Id);
        session.Touch(nodeInstance);
        session.Publish(WorkflowTopics.NodeExecuted, session.EventData(nodeInstance));
        FlowOutgoing(session, node, null);
        await RunBurstAsync(session).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// 撤销一票
    /// </summary>
    /// <remarks>
    /// 任务服务在核对节点实例属于调用方分区之后调用；规则见 <see cref="IWorkflowTaskService.RevokeAsync"/>
    /// </remarks>
    internal ValueTask<Result<WorkflowInstance>> RevokeAsync(string instanceId, string nodeInstanceId, string actorId, string? comment, CancellationToken cancellationToken)
        => _scope.RunAsync<WorkflowEngine, WorkflowInstance>(true, "workflow.revoke", () => RunLockedAsync(instanceId, session => ValueTask.FromResult(Revoke(session, nodeInstanceId, actorId, comment)), cancellationToken), engine => engine.RevokeAsync(instanceId, nodeInstanceId, actorId, comment, cancellationToken), cancellationToken);

    /// <summary>
    /// 撤销一票（在实例锁内）
    /// </summary>
    /// <remarks>
    /// 节点还在等待时只收回这一票；节点已经完成时要求之后的路径还没人办理，作废之后到达的任务、把节点重新打开。别人的票都保留
    /// </remarks>
    private static Result Revoke(WorkflowSession session, string nodeInstanceId, string actorId, string? comment)
    {
        var instance = session.Instance;
        if (instance.Status != WorkflowInstanceStatus.Running)
        {
            return StatusConflict(instance);
        }

        // 没有这个节点实例、不是用户任务、操作者在上面没有一票都按没有可撤销的处理：不区分是否存在
        var nothing = Error.NotFound(WorkflowErrors.BookmarkNotFound, WorkflowMessages.TaskNothingToRevoke, MessageArguments.Of(("id", nodeInstanceId), ("actor", actorId)));
        if (session.NodeInstance(nodeInstanceId) is not { } nodeInstance
            || !string.Equals(nodeInstance.ActivityType.Value, ActivityTypes.UserTask, StringComparison.Ordinal)
            || session.Graph.Node(nodeInstance.NodeId) is not { } node)
        {
            return nothing;
        }

        var state = nodeInstance.State;
        var history = state[UserTaskPayloadKeys.History] as JsonArray ?? [];
        if (LastVote(history, actorId) is null)
        {
            return nothing;
        }

        var blocked = Error.Conflict(WorkflowErrors.RevokeBlocked, WorkflowMessages.TaskRevokeBlocked, MessageArguments.Of(("id", nodeInstanceId)));
        var policy = WorkflowValues.ConvertOr(state[UserTaskPayloadKeys.Policy], UserTaskCompletionPolicy.Any);
        var assignees = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Assignees]);
        var approved = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Approved]).ToList();
        var rejected = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Rejected]).ToList();
        var reopened = nodeInstance.Status == WorkflowNodeInstanceStatus.Completed;
        List<string> owners;
        switch (nodeInstance.Status)
        {
            case WorkflowNodeInstanceStatus.Suspended when policy == UserTaskCompletionPolicy.All:
                owners = [actorId];
                break;
            case WorkflowNodeInstanceStatus.Suspended when policy == UserTaskCompletionPolicy.Sequential:
                // 顺序会签只能收回最后一个通过的人：正轮到的下一位的任务作废，轮回到他
                if (approved.Count == 0 || !string.Equals(approved[^1], actorId, StringComparison.Ordinal))
                {
                    return blocked;
                }

                foreach (var next in session.BookmarksOf(nodeInstance.Id).Where(static bookmark => string.Equals(bookmark.Kind, BookmarkKinds.UserTask, StringComparison.Ordinal)).ToList())
                {
                    PublishTaskRemoved(session, nodeInstance, next, actorId, comment);
                    session.RemoveBookmark(next.Id);
                }

                owners = [actorId];
                break;
            case WorkflowNodeInstanceStatus.Completed:
                // 节点由最后一票定下：只有投这一票的人能撤销，之后的路径还没人办理才能重新打开
                if (LastVote(history, null) is not { } decisive || !string.Equals(decisive, actorId, StringComparison.Ordinal)
                    || (policy == UserTaskCompletionPolicy.Sequential && (approved.Count == 0 || !string.Equals(approved[^1], actorId, StringComparison.Ordinal)))
                    || Downstream(session, nodeInstance) is not { } downstream)
                {
                    return blocked;
                }

                foreach (var later in downstream)
                {
                    foreach (var bookmark in session.BookmarksOf(later.Id))
                    {
                        if (string.Equals(bookmark.Kind, BookmarkKinds.UserTask, StringComparison.Ordinal))
                        {
                            PublishTaskRemoved(session, later, bookmark, actorId, comment);
                        }

                        session.RemoveBookmark(bookmark.Id);
                    }

                    later.Status = WorkflowNodeInstanceStatus.Canceled;
                    later.EndedAt = session.Now;
                    session.Touch(later);
                }

                owners = policy switch
                {
                    UserTaskCompletionPolicy.Sequential => [actorId],
                    UserTaskCompletionPolicy.All => [.. assignees.Where(assignee => string.Equals(assignee, actorId, StringComparison.Ordinal) || (!approved.Contains(assignee, StringComparer.Ordinal) && !rejected.Contains(assignee, StringComparer.Ordinal)))],
                    _ => string.Equals(ClaimedByOf(state), actorId, StringComparison.Ordinal) ? [actorId] : [.. assignees],
                };
                break;
            default:
                // 已被退回、跳过（取消）或故障的节点，以及其他策略下还在等待的节点
                return blocked;
        }

        approved.RemoveAll(assignee => string.Equals(assignee, actorId, StringComparison.Ordinal));
        rejected.RemoveAll(assignee => string.Equals(assignee, actorId, StringComparison.Ordinal));
        if (policy == UserTaskCompletionPolicy.All)
        {
            // 收回之后节点仍然是定局（加签、转办改过人数时可能）就不必撤销
            var threshold = UserTaskActivity.RequiredApprovals(node.Properties.TryGetPropertyValue(UserTaskActivity.ApprovalThresholdProperty, out var property) ? property : null, assignees.Count);
            if (!threshold.TryGetValue(out var required) || approved.Count >= required || assignees.Count - rejected.Count < required)
            {
                return blocked;
            }
        }

        state[UserTaskPayloadKeys.Approved] = new JsonArray(approved.Select(static assignee => (JsonNode?)JsonValue.Create(assignee)).ToArray());
        state[UserTaskPayloadKeys.Rejected] = new JsonArray(rejected.Select(static assignee => (JsonNode?)JsonValue.Create(assignee)).ToArray());
        AppendHistory(nodeInstance, actorId, UserTaskOutcomes.Revoked, comment, session.Now);
        if (reopened)
        {
            nodeInstance.Status = WorkflowNodeInstanceStatus.Suspended;
            nodeInstance.EndedAt = null;
            nodeInstance.Outputs = [];
            if (node.Properties.TryGetPropertyValue(UserTaskActivity.ReminderAfterSecondsProperty, out var reminder) && UserTaskActivity.TryParseSeconds(reminder, out var seconds))
            {
                session.AddBookmark(nodeInstance, UserTaskActivity.ReminderBookmark(seconds, session.Now));
            }

            if (node.Timeout is { } timeout)
            {
                session.AddBookmark(nodeInstance, new BookmarkRequest { Kind = BookmarkKinds.NodeTimeout, DueAt = session.Now + timeout });
            }
        }

        session.Touch(nodeInstance);
        WorkflowBookmark? own = null;
        foreach (var owner in owners)
        {
            var bookmark = session.AddBookmark(nodeInstance, UserTaskActivity.Bookmark(state, owner, instance.CorrelationId));
            if (string.Equals(owner, actorId, StringComparison.Ordinal))
            {
                own = bookmark;
                if (string.Equals(ClaimedByOf(state), actorId, StringComparison.Ordinal))
                {
                    bookmark.Payload[UserTaskPayloadKeys.ClaimedBy] = actorId;
                }
            }

            PublishTaskCreated(session, nodeInstance, bookmark);
        }

        session.Publish(WorkflowTopics.TaskRevoked, session.EventData(nodeInstance) with { TaskId = own?.Id, AssigneeId = actorId, ActorId = actorId, Reason = comment });
        return Result.Success();
    }

    /// <summary>
    /// 已完成节点之后的路径
    /// </summary>
    /// <remarks>
    /// 节点完成之后建的节点实例只能是走过的判断，或还没人办理的用户任务；没结束的节点都得是这样建出来的（没有别的分支在走），汇合不能有计数。不满足返回空，满足返回要作废的节点实例
    /// </remarks>
    private static List<WorkflowNodeInstance>? Downstream(WorkflowSession session, WorkflowNodeInstance completed)
    {
        if (session.Instance.JoinStates.Count > 0)
        {
            return null;
        }

        // 后继与节点的完成在同一个波次里建出，开始时刻不早于节点的结束时刻；再早结束的节点实例（以前的轮次）与此无关
        var completedAt = completed.EndedAt ?? DateTimeOffset.MinValue;
        var open = new List<WorkflowNodeInstance>();
        foreach (var candidate in session.NodeInstances)
        {
            if (ReferenceEquals(candidate, completed))
            {
                continue;
            }

            var later = candidate.StartedAt >= completedAt;
            if (candidate.Status is WorkflowNodeInstanceStatus.Running or WorkflowNodeInstanceStatus.Suspended)
            {
                if (!later || !string.Equals(candidate.ActivityType.Value, ActivityTypes.UserTask, StringComparison.Ordinal) || !Untouched(candidate.State))
                {
                    return null;
                }

                open.Add(candidate);
                continue;
            }

            if (later && !(candidate.Status == WorkflowNodeInstanceStatus.Completed && string.Equals(candidate.ActivityType.Value, ActivityTypes.Decision, StringComparison.Ordinal)))
            {
                return null;
            }
        }

        return open;
    }

    /// <summary>
    /// 用户任务节点还没有任何办理、认领与表态
    /// </summary>
    private static bool Untouched(JsonObject state)
        => (state[UserTaskPayloadKeys.History] as JsonArray ?? []).Count == 0
            && WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Approved]).Count == 0
            && WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Rejected]).Count == 0
            && string.IsNullOrEmpty(ClaimedByOf(state));

    /// <summary>
    /// 节点历史里的最后一票
    /// </summary>
    /// <remarks>
    /// <paramref name="actorId"/> 给了只看这个人的条目；最后一条是退回、撤销、超时或重新提交时没有一票，返回空，否则返回投票人
    /// </remarks>
    private static string? LastVote(JsonArray history, string? actorId)
    {
        for (var index = history.Count - 1; index >= 0; index--)
        {
            if (history[index] is not JsonObject entry)
            {
                continue;
            }

            var actor = entry[UserTaskPayloadKeys.ActorId] is JsonValue actorValue ? WorkflowValues.AsString(actorValue) : null;
            if (actorId is not null && !string.Equals(actor, actorId, StringComparison.Ordinal))
            {
                continue;
            }

            var outcome = entry[UserTaskPayloadKeys.Outcome] is JsonValue outcomeValue ? WorkflowValues.AsString(outcomeValue) : null;
            return string.IsNullOrEmpty(actor) || outcome is null or UserTaskOutcomes.Returned or UserTaskOutcomes.Revoked or UserTaskOutcomes.Timeout or UserTaskOutcomes.Resubmitted ? null : actor;
        }

        return null;
    }

    /// <summary>
    /// 往节点历史追加一条
    /// </summary>
    private static void AppendHistory(WorkflowNodeInstance nodeInstance, string actorId, string outcome, string? comment, DateTimeOffset at)
    {
        var history = (nodeInstance.State[UserTaskPayloadKeys.History] as JsonArray)?.DeepClone() as JsonArray ?? [];
        history.Add((JsonNode?)new JsonObject
        {
            [UserTaskPayloadKeys.ActorId] = actorId,
            [UserTaskPayloadKeys.Outcome] = outcome,
            [UserTaskPayloadKeys.Comment] = comment,
            ["at"] = at,
        });
        nodeInstance.State[UserTaskPayloadKeys.History] = history;
    }

    /// <summary>
    /// 节点状态里的认领人
    /// </summary>
    private static string? ClaimedByOf(JsonObject state)
        => state[UserTaskPayloadKeys.ClaimedBy] is JsonValue value ? WorkflowValues.AsString(value) : null;

    /// <summary>
    /// 发任务撤下事件
    /// </summary>
    private static void PublishTaskRemoved(WorkflowSession session, WorkflowNodeInstance nodeInstance, WorkflowBookmark bookmark, string actorId, string? comment)
        => session.Publish(WorkflowTopics.TaskRemoved, session.EventData(nodeInstance) with
        {
            TaskId = bookmark.Id,
            AssigneeId = bookmark.Key,
            ActorId = actorId,
            Reason = comment,
            CcUserIds = WorkflowValues.ToStringList(bookmark.Payload.TryGetPropertyValue(UserTaskPayloadKeys.CcUserIds, out var cc) ? cc : null),
        });

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> MigrateAsync(IReadOnlyList<WorkflowMigration> migrations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(migrations);
        return _scope.RunBatchAsync<IWorkflowEngine, WorkflowInstance>(migrations.Count, "workflow.migrate", () => MigrateCoreAsync(migrations, cancellationToken), engine => engine.MigrateAsync(migrations, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 迁移（在事务里）
    /// </summary>
    private async ValueTask<IReadOnlyList<Result<WorkflowInstance>>> MigrateCoreAsync(IReadOnlyList<WorkflowMigration> migrations, CancellationToken cancellationToken)
    {
        var results = new List<Result<WorkflowInstance>>(migrations.Count);
        foreach (var migration in migrations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetFound = await _definitions.FindAsync(Tenant, migration.TargetDefinitionId, cancellationToken).ConfigureAwait(false);
            if (!targetFound.TryGetValue(out var targetMaybe))
            {
                results.Add(targetFound.Error!);
                continue;
            }

            if (!targetMaybe.TryGetValue(out var target) || target.Status != WorkflowDefinitionStatus.Published)
            {
                results.Add(Error.NotFound(WorkflowErrors.DefinitionNotFound, WorkflowMessages.DefinitionNotFound, MessageArguments.Of(("name", migration.TargetDefinitionId))));
                continue;
            }

            results.Add(await RunLockedAsync(migration.InstanceId, session =>
            {
                var instance = session.Instance;
                if (instance.Status is not (WorkflowInstanceStatus.Running or WorkflowInstanceStatus.Suspended))
                {
                    return ValueTask.FromResult<Result>(StatusConflict(instance));
                }

                // 迁到同一分区里同名的另一个版本（存储只返回调用方分区的定义）
                if (target.Name != instance.DefinitionName)
                {
                    return ValueTask.FromResult<Result>(Error.NotFound(WorkflowErrors.DefinitionNotFound, WorkflowMessages.DefinitionNotFound, MessageArguments.Of(("name", migration.TargetDefinitionId))));
                }

                // 每个未结束的节点在目标定义里必须存在且活动类型相同，书签才还能对上
                foreach (var nodeInstance in session.NodeInstances)
                {
                    if (nodeInstance.Status is not (WorkflowNodeInstanceStatus.Running or WorkflowNodeInstanceStatus.Suspended))
                    {
                        continue;
                    }

                    if (!target.FindNode(nodeInstance.NodeId).TryGetValue(out var node) || node.ActivityType != nodeInstance.ActivityType)
                    {
                        return ValueTask.FromResult<Result>(Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.MigrationIncompatible, MessageArguments.Of(("id", instance.Id), ("node", nodeInstance.NodeId))));
                    }
                }

                instance.DefinitionId = target.Id;
                instance.DefinitionVersion = target.Version;
                session.Publish(WorkflowTopics.InstanceMigrated, session.EventData() with { DefinitionId = target.Id, DefinitionVersion = target.Version });
                return ValueTask.FromResult(Result.Success());
            }, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    /// <inheritdoc />
    public ValueTask<Result<int>> PurgeAsync(WorkflowPurgeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // 条数越界是调用方可以改正的输入（请求常由绑定而来）：以校验错误返回而不是抛出，也不开事务
        if (request.Limit is < 1 or > WorkflowInstanceQuery.MaxTake)
        {
            return ValueTask.FromResult<Result<int>>(Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.PurgeLimitInvalid, MessageArguments.Of(("limit", request.Limit), ("max", WorkflowInstanceQuery.MaxTake))));
        }

        return _scope.RunAsync<IWorkflowEngine, int>(true, "workflow.purge", () => PurgeCoreAsync(request, cancellationToken), engine => engine.PurgeAsync(request, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 在事务里清理调用方分区的已结束实例
    /// </summary>
    /// <remarks>
    /// 只清调用方的分区；轮询器的保留期清理逐个分区调用
    /// </remarks>
    private async ValueTask<Result<int>> PurgeCoreAsync(WorkflowPurgeRequest request, CancellationToken cancellationToken)
    {
        var query = new WorkflowInstanceQuery
        {
            EndedBefore = request.EndedBefore,
            Statuses = request.Statuses is { Count: > 0 } ? request.Statuses : [WorkflowInstanceStatus.Completed, WorkflowInstanceStatus.Canceled, WorkflowInstanceStatus.Faulted, WorkflowInstanceStatus.Terminated],
            DefinitionName = request.DefinitionName,
            Take = request.Limit,
        };
        var listed = await _instances.ListAsync(Tenant, query, cancellationToken).ConfigureAwait(false);
        if (!listed.TryGetValue(out var instances))
        {
            return listed.Error!;
        }

        if (instances.Count == 0)
        {
            return 0;
        }

        var ids = instances.Select(static instance => instance.Id).ToList();
        var deletedBookmarks = await _bookmarks.DeleteByInstanceAsync(Tenant, ids, cancellationToken).ConfigureAwait(false);
        if (deletedBookmarks.IsFailure)
        {
            return deletedBookmarks.Error!;
        }

        var deleted = await _instances.DeleteAsync(Tenant, ids, cancellationToken).ConfigureAwait(false);
        return deleted.IsSuccess ? ids.Count : deleted.Error!;
    }

    /// <summary>
    /// 定时启动：在定义 ID 的锁内消费书签、推算并写入下一次，锁外启动实例
    /// </summary>
    private async ValueTask<Result<WorkflowInstance>> ResumeDefinitionTimerAsync(WorkflowBookmark bookmark, CancellationToken cancellationToken)
    {
        var acquired = await _scope.LockAsync(bookmark.InstanceId, cancellationToken).ConfigureAwait(false);
        if (!acquired.TryGetValue(out var handle))
        {
            return acquired.Error!;
        }

        WorkflowDefinition? definition;
        await using (handle.ConfigureAwait(false))
        {
            // 锁内重读：别的节点可能已消费
            var current = await _bookmarks.FindAsync(Tenant, bookmark.Id, cancellationToken).ConfigureAwait(false);
            if (!current.TryGetValue(out var maybe))
            {
                return current.Error!;
            }

            if (!maybe.HasValue)
            {
                return BookmarkNotFound(bookmark.Id);
            }

            var deleted = await _bookmarks.DeleteAsync(Tenant, [bookmark.Id], cancellationToken).ConfigureAwait(false);
            if (deleted.IsFailure)
            {
                return deleted.Error!;
            }

            var found = await _definitions.FindAsync(Tenant, bookmark.InstanceId, cancellationToken).ConfigureAwait(false);
            if (!found.TryGetValue(out var definitionMaybe))
            {
                return found.Error!;
            }

            // 定义不再发布：不再排期，也不启动
            if (!definitionMaybe.TryGetValue(out definition) || definition.Status != WorkflowDefinitionStatus.Published)
            {
                return Error.NotFound(WorkflowErrors.DefinitionNotFound, WorkflowMessages.DefinitionNotFound, MessageArguments.Of(("name", bookmark.InstanceId)));
            }

            if (DefinitionTimerBookmark(definition, _clock.GetUtcNow()) is { } next)
            {
                var saved = await _bookmarks.SaveAsync(Tenant, [next], cancellationToken).ConfigureAwait(false);
                if (saved.IsFailure)
                {
                    return saved.Error!;
                }
            }
        }

        return await StartAsync(new WorkflowStartRequest { DefinitionId = definition.Id }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 已发布定义的下一次定时启动书签
    /// </summary>
    /// <remarks>
    /// 没有 <c>Start.Cron</c> 或没有下一次为空
    /// </remarks>
    public static WorkflowBookmark? DefinitionTimerBookmark(WorkflowDefinition definition, DateTimeOffset after)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var start = definition.Nodes.FirstOrDefault(static node => string.Equals(node.ActivityType.Value, ActivityTypes.Start, StringComparison.Ordinal));
        if (start is null || !start.Properties.TryGetPropertyValue(StartActivity.CronProperty, out var cronNode) || cronNode is not JsonValue cronValue || !CronExpression.TryParse(WorkflowValues.AsString(cronValue), out var cron))
        {
            return null;
        }

        var zoneId = start.Properties.TryGetPropertyValue(StartActivity.TimeZoneProperty, out var zoneNode) && zoneNode is JsonValue zoneValue ? WorkflowValues.AsString(zoneValue) : null;
        var next = !string.IsNullOrWhiteSpace(zoneId) && TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone) ? cron.Next(after, zone) : cron.Next(after);
        if (!next.TryGetValue(out var dueAt))
        {
            return null;
        }

        return new WorkflowBookmark
        {
            Id = WorkflowIdentifiers.NewId(),
            InstanceId = definition.Id,
            NodeId = start.Id,
            NodeInstanceId = definition.Id,
            Kind = BookmarkKinds.DefinitionTimer,
            Key = definition.Name.Value,
            DueAt = dueAt,
            CreatedAt = after,
            TenantId = definition.TenantId,
        };
    }

    /// <summary>
    /// 实例级超时到期
    /// </summary>
    /// <remarks>
    /// 按定义的超时动作故障或终止；已结束的实例只消费书签
    /// </remarks>
    private async ValueTask<Result> TimeOutInstanceAsync(WorkflowSession session, WorkflowBookmark bookmark)
    {
        session.RemoveBookmark(bookmark.Id);
        var instance = session.Instance;
        if (instance.IsFinal)
        {
            return Result.Success();
        }

        session.Publish(WorkflowTopics.InstanceTimedOut, session.EventData());
        if (session.Definition.TimeoutAction == WorkflowTimeoutAction.Terminate)
        {
            return await FinishForciblyAsync(session, WorkflowInstanceStatus.Terminated, "timeout").ConfigureAwait(false);
        }

        session.CancelOpenNodeInstances();
        session.RemoveAllBookmarks();
        instance.Status = WorkflowInstanceStatus.Running;
        FaultInstance(session, Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.InstanceTimedOut, details: MessageArguments.Of(("id", instance.Id))), null, null);
        if (session.CompensationRequested)
        {
            await CompensateAsync(session, null).ConfigureAwait(false);
        }

        return Result.Success();
    }

    /// <summary>
    /// 提醒到期：对该节点实例的每个用户任务书签发布提醒事件，再按间隔排下一次
    /// </summary>
    private static void RemindTask(WorkflowSession session, WorkflowBookmark bookmark)
    {
        session.RemoveBookmark(bookmark.Id);
        var nodeInstance = session.NodeInstance(bookmark.NodeInstanceId);
        if (nodeInstance is null || nodeInstance.Status != WorkflowNodeInstanceStatus.Suspended)
        {
            return;
        }

        var tasks = session.BookmarksOf(nodeInstance.Id).Where(static candidate => string.Equals(candidate.Kind, BookmarkKinds.UserTask, StringComparison.Ordinal)).ToList();
        if (tasks.Count == 0)
        {
            return;
        }

        foreach (var task in tasks)
        {
            session.Publish(WorkflowTopics.TaskReminder, session.EventData(nodeInstance) with { TaskId = task.Id, AssigneeId = task.Key, Payload = WorkflowJson.CloneObject(task.Payload) });
        }

        if (bookmark.Payload.TryGetPropertyValue(UserTaskPayloadKeys.ReminderIntervalSeconds, out var intervalNode) && WorkflowValues.TryConvert<double>(intervalNode, out var seconds) && seconds > 0)
        {
            session.AddBookmark(nodeInstance, new BookmarkRequest { Kind = BookmarkKinds.Reminder, DueAt = session.Now + TimeSpan.FromSeconds(seconds), Payload = WorkflowJson.CloneObject(bookmark.Payload) });
        }
    }

    /// <summary>
    /// 按实例 ID 的批量控制（同步版）：在调用方事务里，或自己开一次调用
    /// </summary>
    private ValueTask<IReadOnlyList<Result<WorkflowInstance>>> Batch(IReadOnlyList<string> instanceIds, string target, Func<IWorkflowEngine, ValueTask<IReadOnlyList<Result<WorkflowInstance>>>> nested, Func<WorkflowSession, Result> action, CancellationToken cancellationToken)
        => Batch(instanceIds, target, nested, session => ValueTask.FromResult(action(session)), cancellationToken);

    /// <summary>
    /// 按实例 ID 的批量控制：在调用方事务里，或自己开一次调用
    /// </summary>
    private ValueTask<IReadOnlyList<Result<WorkflowInstance>>> Batch(IReadOnlyList<string> instanceIds, string target, Func<IWorkflowEngine, ValueTask<IReadOnlyList<Result<WorkflowInstance>>>> nested, Func<WorkflowSession, ValueTask<Result>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instanceIds);
        return _scope.RunBatchAsync(instanceIds.Count, target, () => ForEachAsync(instanceIds, action, cancellationToken), nested, cancellationToken);
    }

    /// <summary>
    /// 在实例锁内对一组实例逐个执行 <paramref name="action"/>，逐项结果
    /// </summary>
    private async ValueTask<IReadOnlyList<Result<WorkflowInstance>>> ForEachAsync(IReadOnlyList<string> instanceIds, Func<WorkflowSession, ValueTask<Result>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instanceIds);
        var results = new List<Result<WorkflowInstance>>(instanceIds.Count);
        foreach (var id in instanceIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await RunLockedAsync(id, action, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    /// <summary>
    /// 加锁 → 加载会话 → 执行 → 写回 → 发事件 → 交还锁 → 锁外动作
    /// </summary>
    /// <remarks>
    /// 返回写回后的实例。写回与事件都在调用方的事务里；交还锁只把它标为空闲，作用域结束（事务提交或回滚之后）才真正释放
    /// </remarks>
    private async ValueTask<Result<WorkflowInstance>> RunLockedAsync(string instanceId, Func<WorkflowSession, ValueTask<Result>> action, CancellationToken cancellationToken)
    {
        var acquired = await _scope.LockAsync(instanceId, cancellationToken).ConfigureAwait(false);
        if (!acquired.TryGetValue(out var handle))
        {
            return acquired.Error!;
        }

        WorkflowSession session;
        await using (handle.ConfigureAwait(false))
        {
            var loaded = await LoadAsync(instanceId, cancellationToken).ConfigureAwait(false);
            if (!loaded.TryGetValue(out session!))
            {
                return loaded.Error!;
            }

            var result = await action(session).ConfigureAwait(false);
            if (result.IsFailure)
            {
                return result.Error!;
            }

            // 波次里改的状态一次写回：实例、节点实例、书签；写回失败就是本次操作失败（锁内没有别人改过）
            var flushed = await FlushAsync(session, cancellationToken).ConfigureAwait(false);
            if (flushed.IsFailure)
            {
                return flushed.Error!;
            }

            await _events.FlushAsync(session.Events, cancellationToken).ConfigureAwait(false);
        }

        await RunPostActionsAsync(session, cancellationToken).ConfigureAwait(false);
        return session.Instance;
    }

    /// <summary>
    /// 加载实例、定义、节点实例与书签
    /// </summary>
    private async ValueTask<Result<WorkflowSession>> LoadAsync(string instanceId, CancellationToken cancellationToken)
    {
        var found = await _instances.FindAsync(Tenant, instanceId, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        // 按实例 ID 的控制都经这里：存储只返回调用方分区的实例，别的分区的按不存在处理
        if (!maybe.TryGetValue(out var instance))
        {
            return Error.NotFound(WorkflowErrors.InstanceNotFound, WorkflowMessages.InstanceNotFound, MessageArguments.Of(("id", instanceId)));
        }

        var definitionFound = await _definitions.FindAsync(Tenant, instance.DefinitionId, cancellationToken).ConfigureAwait(false);
        if (!definitionFound.TryGetValue(out var definitionMaybe))
        {
            return definitionFound.Error!;
        }

        if (!definitionMaybe.TryGetValue(out var definition))
        {
            return Error.NotFound(WorkflowErrors.DefinitionNotFound, WorkflowMessages.DefinitionNotFound, MessageArguments.Of(("name", instance.DefinitionName.Value)));
        }

        var nodeInstances = await _instances.NodeInstancesAsync(Tenant, instanceId, cancellationToken).ConfigureAwait(false);
        if (!nodeInstances.TryGetValue(out var nodes))
        {
            return nodeInstances.Error!;
        }

        var bookmarks = await _bookmarks.ByInstanceAsync(Tenant, instanceId, cancellationToken).ConfigureAwait(false);
        if (!bookmarks.TryGetValue(out var marks))
        {
            return bookmarks.Error!;
        }

        return new WorkflowSession(definition, instance, nodes, marks, _clock.GetUtcNow());
    }

    /// <summary>
    /// 写回会话里的改动
    /// </summary>
    private async ValueTask<Result> FlushAsync(WorkflowSession session, CancellationToken cancellationToken)
    {
        var saved = await _instances.SaveAsync(Tenant, [session.Instance], cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved;
        }

        var dirtyNodes = session.DirtyNodeInstances();
        if (dirtyNodes.Count > 0)
        {
            saved = await _instances.SaveNodeInstancesAsync(Tenant, dirtyNodes, cancellationToken).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                return saved;
            }
        }

        var deleted = session.DeletedBookmarkIds();
        if (deleted.Count > 0)
        {
            saved = await _bookmarks.DeleteAsync(Tenant, deleted, cancellationToken).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                return saved;
            }
        }

        var dirtyBookmarks = session.DirtyBookmarks();
        if (dirtyBookmarks.Count > 0)
        {
            saved = await _bookmarks.SaveAsync(Tenant, dirtyBookmarks, cancellationToken).ConfigureAwait(false);
        }

        return saved;
    }

    /// <summary>
    /// 锁外动作：启动子流程、通知父实例、级联子实例
    /// </summary>
    private async ValueTask RunPostActionsAsync(WorkflowSession session, CancellationToken cancellationToken)
    {
        var instance = session.Instance;
        foreach (var child in session.ChildStarts)
        {
            var started = await StartAsync(child, cancellationToken).ConfigureAwait(false);
            if (started.IsFailure && child.ParentNodeInstanceId is not null)
            {
                // 子流程没起来：以故障回调父节点，父节点决定是否故障
                var inputs = new JsonObject
                {
                    [ChildInstanceIdInput] = child.InstanceId,
                    [ChildStatusInput] = WorkflowInstanceStatus.Faulted.ToString(),
                    [ChildFaultInput] = WorkflowJson.SerializeFault(WorkflowFault.From(started.Error!)),
                };
                await NotifyParentAsync(instance.Id, child.ParentNodeInstanceId, inputs, cancellationToken).ConfigureAwait(false);
            }
        }

        if (session.NotifyParent && instance.ParentInstanceId is not null && instance.ParentNodeInstanceId is not null)
        {
            var inputs = new JsonObject
            {
                [ChildInstanceIdInput] = instance.Id,
                [ChildStatusInput] = instance.Status.ToString(),
                [ChildVariablesInput] = WorkflowJson.CloneObject(instance.Variables),
                [ChildFaultInput] = instance.Fault is null ? null : WorkflowJson.SerializeFault(instance.Fault),
            };
            await NotifyParentAsync(instance.ParentInstanceId, instance.ParentNodeInstanceId, inputs, cancellationToken).ConfigureAwait(false);
        }

        if (session.CascadeToChildren is { } cascade)
        {
            // 逐页处理全部子实例：查询不按状态过滤，取消只改状态、不改创建时间，按缺省排序（创建时间加次序键）分页不重不漏（ADR-0182）
            for (var skip = 0; ; skip += WorkflowInstanceQuery.MaxTake)
            {
                var children = await _instances.ListAsync(Tenant, new WorkflowInstanceQuery { ParentInstanceId = instance.Id, Skip = skip, Take = WorkflowInstanceQuery.MaxTake }, cancellationToken).ConfigureAwait(false);
                if (!children.TryGetValue(out var list))
                {
                    break;
                }

                var open = list.Where(static child => !child.IsFinal).Select(static child => child.Id).ToList();
                if (open.Count > 0)
                {
                    _ = cascade == WorkflowInstanceStatus.Canceled
                        ? await CancelAsync(open, instance.CancellationReason, cancellationToken).ConfigureAwait(false)
                        : await TerminateAsync(open, instance.CancellationReason, cancellationToken).ConfigureAwait(false);
                }

                if (list.Count < WorkflowInstanceQuery.MaxTake)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// 以子流程书签回调父实例
    /// </summary>
    /// <remarks>
    /// 等锁超时重试几次
    /// </remarks>
    private async ValueTask NotifyParentAsync(string parentInstanceId, string parentNodeInstanceId, JsonObject inputs, CancellationToken cancellationToken)
    {
        var found = await _bookmarks.ByKindAndKeyAsync(Tenant, BookmarkKinds.SubWorkflow, parentNodeInstanceId, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var bookmarks))
        {
            return;
        }

        var bookmark = bookmarks.FirstOrDefault(candidate => string.Equals(candidate.InstanceId, parentInstanceId, StringComparison.Ordinal));
        if (bookmark is null)
        {
            return;
        }

        for (var attempt = 1; attempt <= ParentNotifyAttempts; attempt++)
        {
            var resumed = await ResumeAsync(bookmark.Id, inputs, null, cancellationToken).ConfigureAwait(false);
            if (resumed.IsSuccess || resumed.Error!.Code != WorkflowErrors.LockTimeout)
            {
                if (resumed.IsFailure && resumed.Error!.Code is not (WorkflowErrors.BookmarkNotFound or WorkflowErrors.BookmarkNotResumable))
                {
                    LogParentNotifyFailed(_logger, parentInstanceId, resumed.Error.Code);
                }

                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), _clock, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 波次
    /// </summary>
    /// <remarks>
    /// 在锁内逐个执行队列里的节点直到队列空或实例不再运行，然后收尾；故障要求了补偿就在收尾后补偿
    /// </remarks>
    private async ValueTask RunBurstAsync(WorkflowSession session)
    {
        while (session.Queue.Count > 0 && session.Instance.Status == WorkflowInstanceStatus.Running)
        {
            var item = session.Queue.Dequeue();
            // 死循环保护：一个波次执行的节点数有上限
            if (++session.Executed > _options.MaxNodeExecutionsPerBurst)
            {
                FaultInstance(session, Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.InstanceRunaway, details: MessageArguments.Of(("id", session.Instance.Id), ("limit", _options.MaxNodeExecutionsPerBurst))), null, null);
                break;
            }

            await ExecuteNodeAsync(session, item).ConfigureAwait(false);
        }

        FinalizeBurst(session);
        if (session.CompensationRequested)
        {
            session.CompensationRequested = false;
            await CompensateAsync(session, null).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 执行一项工作
    /// </summary>
    private async ValueTask ExecuteNodeAsync(WorkflowSession session, WorkItem item)
    {
        var node = item.Node;
        WorkflowNodeInstance nodeInstance;
        switch (item.Kind)
        {
            case WorkItemKind.Fresh:
                nodeInstance = session.AddNodeInstance(node);
                break;
            case WorkItemKind.Resume:
                nodeInstance = item.NodeInstance!;
                nodeInstance.Status = WorkflowNodeInstanceStatus.Running;
                nodeInstance.Inputs = WorkflowJson.CloneObject(item.Inputs);
                session.Touch(nodeInstance);
                break;
            default:
                nodeInstance = item.NodeInstance!;
                nodeInstance.Status = WorkflowNodeInstanceStatus.Running;
                nodeInstance.Attempt++;
                nodeInstance.Fault = null;
                nodeInstance.EndedAt = null;
                nodeInstance.State.Remove(WorkflowSession.ChildInstanceIdsKey);
                session.RemoveBookmarksOf(nodeInstance.Id);
                session.Touch(nodeInstance);
                break;
        }

        session.Publish(WorkflowTopics.NodeExecuting, session.EventData(nodeInstance));
        if (item.Kind == WorkItemKind.Fresh && string.Equals(node.ActivityType.Value, ActivityTypes.Compensate, StringComparison.Ordinal))
        {
            // 补偿节点：先对已完成的节点逆序补偿，再执行它自己（只是流出）
            var targets = WorkflowValues.ToStringList(node.Properties.TryGetPropertyValue(CompensateActivity.NodeIdsProperty, out var ids) ? ids : null);
            var compensated = await CompensateAsync(session, targets.Count == 0 ? null : targets).ConfigureAwait(false);
            nodeInstance.State[CompensateActivity.CompensatedState] = new JsonArray(compensated.Select(static id => (JsonNode?)JsonValue.Create(id)).ToArray());
            session.Touch(nodeInstance);
        }

        var result = await _executor.RunAsync(session, node, nodeInstance, item.Bookmark, item.Inputs).ConfigureAwait(false);
        if (!result.TryGetValue(out var outcome))
        {
            HandleFault(session, node, nodeInstance, result.Error!);
            return;
        }

        switch (outcome.Kind)
        {
            case ActivityOutcomeKind.Completed:
            case ActivityOutcomeKind.EndInstance:
                if (CompleteNode(session, node, nodeInstance, outcome) is { } mappingError)
                {
                    HandleFault(session, node, nodeInstance, mappingError);
                    return;
                }

                if (outcome.Kind == ActivityOutcomeKind.EndInstance)
                {
                    session.Instance.Outcome = outcome.Label ?? session.Instance.Outcome;
                    session.EndRequested = true;
                    session.Queue.Clear();
                    return;
                }

                FlowOutgoing(session, node, outcome.Label);
                return;
            case ActivityOutcomeKind.Terminated:
                CompleteNode(session, node, nodeInstance, outcome);
                session.Instance.Status = WorkflowInstanceStatus.Terminated;
                session.Instance.CancellationReason = outcome.Reason;
                session.Queue.Clear();
                return;
            default:
                if (SuspendNode(session, node, nodeInstance, outcome, item.Kind == WorkItemKind.Resume) is { } suspendError)
                {
                    HandleFault(session, node, nodeInstance, suspendError);
                }

                return;
        }
    }

    /// <summary>
    /// 节点完成
    /// </summary>
    /// <remarks>
    /// 记输出与结果标签、合并变量、套用输出映射、登记子流程、清掉剩余书签；输出映射求值失败返回错误。合并之后变量超过上限时放回写入之前的值、不留输出，返回错误（ADR-0182）
    /// </remarks>
    private Error? CompleteNode(WorkflowSession session, WorkflowNode node, WorkflowNodeInstance nodeInstance, ActivityOutcome outcome)
    {
        nodeInstance.Status = WorkflowNodeInstanceStatus.Completed;
        nodeInstance.EndedAt = session.Now;
        var outputs = WorkflowJson.CloneObject(outcome.Outputs);
        if (outcome.Label is not null)
        {
            outputs[UserTaskPayloadKeys.Outcome] = outcome.Label;
        }

        nodeInstance.Outputs = outputs;
        var previous = CaptureVariables(session.Instance.Variables, outcome.Outputs, node.OutputMappings);
        session.Variables.Merge(outcome.Outputs);
        if (node.OutputMappings is { Count: > 0 } mappings)
        {
            // 输出映射：以本节点输出为 outputs 求值，写进实例变量
            var scope = new ExpressionScope(session.Instance.Variables, _clock).With(OutputsScopeName, WorkflowJson.CloneObject(outputs));
            foreach (var (variable, expression) in mappings)
            {
                var evaluated = _evaluator.Evaluate(expression, scope);
                if (!evaluated.TryGetValue(out var value))
                {
                    return evaluated.Error!;
                }

                session.Variables.Set(variable, value.OrNull()?.DeepClone());
            }
        }

        if (WorkflowVariableLimit.Check(session.Instance.Variables, _options, input: false) is { } tooLarge)
        {
            // 节点故障之后可能重试或继续出错：变量放回写入之前，节点实例也不留这份超限的输出
            RestoreVariables(session.Instance.Variables, previous);
            nodeInstance.Outputs = [];
            return tooLarge;
        }

        session.ScheduleChildren(nodeInstance, outcome.Children);
        session.RemoveBookmarksOf(nodeInstance.Id);
        session.Touch(nodeInstance);
        session.Publish(WorkflowTopics.NodeExecuted, session.EventData(nodeInstance) with { Outcome = outcome.Label });
        return null;
    }

    /// <summary>
    /// 节点挂起
    /// </summary>
    /// <remarks>
    /// 建书签（用户任务发创建事件、外部任务发创建事件）、首次挂起且有超时时加超时书签。合并输出之后变量超过上限时放回写入之前的值，不建书签，返回错误（ADR-0182）
    /// </remarks>
    private Error? SuspendNode(WorkflowSession session, WorkflowNode node, WorkflowNodeInstance nodeInstance, ActivityOutcome outcome, bool resumed)
    {
        nodeInstance.Status = WorkflowNodeInstanceStatus.Suspended;
        var previous = CaptureVariables(session.Instance.Variables, outcome.Outputs, null);
        session.Variables.Merge(outcome.Outputs);
        if (WorkflowVariableLimit.Check(session.Instance.Variables, _options, input: false) is { } tooLarge)
        {
            RestoreVariables(session.Instance.Variables, previous);
            return tooLarge;
        }

        session.ScheduleChildren(nodeInstance, outcome.Children);
        session.Touch(nodeInstance);
        foreach (var request in outcome.Bookmarks)
        {
            var bookmark = session.AddBookmark(nodeInstance, request);
            if (string.Equals(bookmark.Kind, BookmarkKinds.UserTask, StringComparison.Ordinal))
            {
                PublishTaskCreated(session, nodeInstance, bookmark);
            }
            else if (string.Equals(bookmark.Kind, BookmarkKinds.External, StringComparison.Ordinal) && !resumed)
            {
                session.Publish(WorkflowTopics.ExternalCreated, session.EventData(nodeInstance) with { TaskId = bookmark.Id, Payload = WorkflowJson.CloneObject(bookmark.Payload) });
            }
        }

        // 超时书签只在首次挂起（含重试后的首次）时加一次；恢复后再次挂起时沿用原来的
        if (!resumed && node.Timeout is { } timeout)
        {
            session.AddBookmark(nodeInstance, new BookmarkRequest { Kind = BookmarkKinds.NodeTimeout, DueAt = session.Now + timeout });
        }

        session.Publish(WorkflowTopics.NodeExecuted, session.EventData(nodeInstance));
        return null;
    }

    /// <summary>
    /// 记下将被节点输出或输出映射覆盖的变量
    /// </summary>
    /// <remarks>
    /// 每项是名字、原来有没有、原来的值。覆盖时旧值脱离父节点、引用仍然有效，放回不用再拷贝
    /// </remarks>
    private static List<(string Name, bool Existed, JsonNode? Value)> CaptureVariables(JsonObject variables, JsonObject? outputs, IReadOnlyDictionary<string, string>? mappings)
    {
        var captured = new List<(string Name, bool Existed, JsonNode? Value)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in (outputs?.Select(static pair => pair.Key) ?? []).Concat(mappings?.Keys ?? []))
        {
            if (seen.Add(name))
            {
                captured.Add((name, variables.TryGetPropertyValue(name, out var value), value));
            }
        }

        return captured;
    }

    /// <summary>
    /// 把 <see cref="CaptureVariables"/> 记下的变量放回
    /// </summary>
    private static void RestoreVariables(JsonObject variables, List<(string Name, bool Existed, JsonNode? Value)> captured)
    {
        foreach (var (name, existed, value) in captured)
        {
            if (existed)
            {
                variables[name] = value;
            }
            else
            {
                variables.Remove(name);
            }
        }
    }

    /// <summary>
    /// 发用户任务创建事件（抄送人来自载荷）
    /// </summary>
    internal static void PublishTaskCreated(WorkflowSession session, WorkflowNodeInstance nodeInstance, WorkflowBookmark bookmark)
        => session.Publish(WorkflowTopics.TaskCreated, session.EventData(nodeInstance) with
        {
            TaskId = bookmark.Id,
            AssigneeId = bookmark.Key,
            CcUserIds = WorkflowValues.ToStringList(bookmark.Payload.TryGetPropertyValue(UserTaskPayloadKeys.CcUserIds, out var cc) ? cc : null),
            Payload = WorkflowJson.CloneObject(bookmark.Payload),
        });

    /// <summary>
    /// 节点失败：重试策略 → 继续出错 → 实例故障
    /// </summary>
    private void HandleFault(WorkflowSession session, WorkflowNode node, WorkflowNodeInstance nodeInstance, Error error)
    {
        nodeInstance.Fault = WorkflowFault.From(error);
        nodeInstance.Status = WorkflowNodeInstanceStatus.Faulted;
        session.Touch(nodeInstance);
        if (node.RetryPolicy is { } policy && policy.CanRetry(nodeInstance.Attempt))
        {
            session.AddBookmark(nodeInstance, new BookmarkRequest { Kind = BookmarkKinds.Retry, DueAt = session.Now + policy.DelayAfter(nodeInstance.Attempt) });
            session.Publish(WorkflowTopics.NodeFaulted, session.EventData(nodeInstance) with { WillRetry = true });
            return;
        }

        session.Publish(WorkflowTopics.NodeFaulted, session.EventData(nodeInstance) with { WillRetry = false });
        if (node.ContinueOnError)
        {
            nodeInstance.EndedAt = session.Now;
            session.RemoveBookmarksOf(nodeInstance.Id);
            // 表达式照旧读 code 与 message（message 是按进程默认区域渲染的文本）；展示用 messageKey 与 arguments 按调用方的区域渲染
            session.Variables.Set(LastErrorVariable, WorkflowJson.SerializeFault(WorkflowFault.From(error)));
            FlowOutgoing(session, node, ErrorOutcome);
            return;
        }

        FaultInstance(session, error, node.Id, nodeInstance.Id);
    }

    /// <summary>
    /// 实例故障
    /// </summary>
    /// <remarks>
    /// 记录故障与位置，清空队列，发事件，通知父实例；定义要求故障补偿时记下，波次结束后补偿
    /// </remarks>
    private static void FaultInstance(WorkflowSession session, Error error, string? nodeId, string? nodeInstanceId)
    {
        var instance = session.Instance;
        instance.Status = WorkflowInstanceStatus.Faulted;
        instance.Fault = WorkflowFault.From(error);
        instance.FaultNodeId = nodeId;
        instance.FaultNodeInstanceId = nodeInstanceId;
        instance.EndedAt = session.Now;
        session.Queue.Clear();
        session.Publish(WorkflowTopics.InstanceFaulted, session.EventData());
        session.NotifyParent = true;
        session.CompensationRequested = session.Definition.CompensateOnFault;
    }

    /// <summary>
    /// 按出边选择方式把后继节点入队
    /// </summary>
    private void FlowOutgoing(WorkflowSession session, WorkflowNode node, string? label)
    {
        // 结果标签写进实例变量 outcome：后继的决策节点也能按上一节点的结果选边；没有标签的节点不覆盖
        if (label is not null)
        {
            session.Variables.Set(UserTaskPayloadKeys.Outcome, JsonValue.Create(label));
        }

        var outgoing = _registry.Find(node.ActivityType).Map(static definition => definition.Outgoing).ValueOr(ActivityOutgoing.AllMatched);
        if (outgoing == ActivityOutgoing.None)
        {
            return;
        }

        var transitions = session.Graph.Outgoing(node.Id);
        if (transitions.Count == 0)
        {
            return;
        }

        var selected = WorkflowTransitionSelector.Select(node, transitions, outgoing, _evaluator, new ExpressionScope(session.Instance.Variables, _clock));
        if (!selected.TryGetValue(out var chosen))
        {
            FaultInstance(session, selected.Error!, node.Id, null);
            return;
        }

        foreach (var transition in chosen)
        {
            if (!EnqueueTarget(session, transition))
            {
                return;
            }
        }
    }

    /// <summary>
    /// 把转移的目标入队
    /// </summary>
    /// <remarks>
    /// 目标是汇合节点时按模式计数。返回 <see langword="false"/> 表示实例已故障
    /// </remarks>
    private static bool EnqueueTarget(WorkflowSession session, WorkflowTransition transition)
    {
        var target = session.Graph.Node(transition.TargetNodeId);
        if (target is null)
        {
            FaultInstance(session, Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.InstanceNoTransition, MessageArguments.Of(("node", transition.TargetNodeId))), null, null);
            return false;
        }

        if (!string.Equals(target.ActivityType.Value, ActivityTypes.Join, StringComparison.Ordinal))
        {
            session.Queue.Enqueue(new WorkItem(WorkItemKind.Fresh, target));
            return true;
        }

        var mode = target.Properties.TryGetPropertyValue(JoinActivity.ModeProperty, out var modeNode) && modeNode is JsonValue modeValue ? WorkflowValues.AsString(modeValue) : JoinActivity.WaitAll;
        var waitAny = string.Equals(mode, JoinActivity.WaitAny, StringComparison.OrdinalIgnoreCase);
        if (!waitAny && !string.Equals(mode, JoinActivity.WaitAll, StringComparison.OrdinalIgnoreCase))
        {
            FaultInstance(session, ActivityFailures.UnknownValue(JoinActivity.ModeProperty, mode), target.Id, null);
            return false;
        }

        if (!session.Instance.JoinStates.TryGetValue(target.Id, out var state))
        {
            state = new WorkflowJoinState();
            session.Instance.JoinStates[target.Id] = state;
        }

        if (!state.Arrived.Contains(transition.Id, StringComparer.Ordinal))
        {
            state.Arrived.Add(transition.Id);
        }

        var incoming = session.Graph.IncomingCount(target.Id);
        if (waitAny)
        {
            // WaitAny：首个到达触发，其余到达忽略；全部到齐后清状态开始下一轮
            if (!state.Fired)
            {
                state.Fired = true;
                session.Queue.Enqueue(new WorkItem(WorkItemKind.Fresh, target));
            }

            if (state.Arrived.Count >= incoming)
            {
                session.Instance.JoinStates.Remove(target.Id);
            }

            return true;
        }

        if (state.Arrived.Count >= incoming)
        {
            session.Instance.JoinStates.Remove(target.Id);
            session.Queue.Enqueue(new WorkItem(WorkItemKind.Fresh, target));
        }

        return true;
    }

    /// <summary>
    /// 波次收尾
    /// </summary>
    /// <remarks>
    /// 结束请求或没有节点在等待时完成（有未凑齐的汇合则故障）；终止活动置的状态在这里清理
    /// </remarks>
    private static void FinalizeBurst(WorkflowSession session)
    {
        var instance = session.Instance;
        if (instance.Status == WorkflowInstanceStatus.Running && session.EndRequested)
        {
            session.CancelOpenNodeInstances();
            session.RemoveAllBookmarks();
            instance.JoinStates.Clear();
            Complete(session);
            session.CascadeToChildren = WorkflowInstanceStatus.Terminated;
            return;
        }

        if (instance.Status == WorkflowInstanceStatus.Running && !session.HasActivityBookmarks)
        {
            if (instance.JoinStates.Count > 0)
            {
                FaultInstance(session, Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.InstanceJoinDead, MessageArguments.Of(("id", instance.Id))), null, null);
                return;
            }

            session.RemoveAllBookmarks();
            Complete(session);
            return;
        }

        if (instance.Status == WorkflowInstanceStatus.Terminated && instance.EndedAt is null)
        {
            instance.EndedAt = session.Now;
            session.CancelOpenNodeInstances();
            session.RemoveAllBookmarks();
            session.Publish(WorkflowTopics.InstanceTerminated, session.EventData());
            session.NotifyParent = true;
            session.CascadeToChildren = WorkflowInstanceStatus.Terminated;
        }

        if (instance.Status == WorkflowInstanceStatus.Faulted)
        {
            // 故障：节点的书签已无意义（重试从故障节点重新开始），实例级超时也不再计
            session.RemoveAllBookmarks();
        }
    }

    /// <summary>
    /// 实例完成
    /// </summary>
    private static void Complete(WorkflowSession session)
    {
        session.Instance.Status = WorkflowInstanceStatus.Completed;
        session.Instance.EndedAt = session.Now;
        session.Publish(WorkflowTopics.InstanceCompleted, session.EventData());
        session.NotifyParent = true;
    }

    /// <summary>
    /// 强制结束（取消或终止）
    /// </summary>
    /// <remarks>
    /// 已结束的幂等返回，故障的允许；清非终态节点与全部书签；取消且启用补偿时补偿；级联子实例
    /// </remarks>
    private async ValueTask<Result> FinishForciblyAsync(WorkflowSession session, WorkflowInstanceStatus status, string? reason)
    {
        var instance = session.Instance;
        if (instance.Status is WorkflowInstanceStatus.Completed or WorkflowInstanceStatus.Canceled or WorkflowInstanceStatus.Terminated)
        {
            return Result.Success();
        }

        instance.Status = status;
        instance.CancellationReason = reason;
        instance.EndedAt = session.Now;
        session.CancelOpenNodeInstances();
        session.RemoveAllBookmarks();
        if (status == WorkflowInstanceStatus.Canceled && session.Definition.EnableCompensation)
        {
            await CompensateAsync(session, null).ConfigureAwait(false);
        }

        session.Publish(status == WorkflowInstanceStatus.Canceled ? WorkflowTopics.InstanceCanceled : WorkflowTopics.InstanceTerminated, session.EventData() with { Reason = reason });
        session.NotifyParent = true;
        session.CascadeToChildren = status;
        return Result.Success();
    }

    /// <summary>
    /// 按完成顺序逆序补偿已完成的节点（<paramref name="nodeIds"/> 为空取全部）
    /// </summary>
    /// <remarks>
    /// 单个补偿失败只记日志、继续。返回被补偿的节点实例 ID
    /// </remarks>
    private async ValueTask<IReadOnlyList<string>> CompensateAsync(WorkflowSession session, IReadOnlyList<string>? nodeIds)
    {
        var compensated = new List<string>();
        foreach (var nodeInstance in session.NodeInstances.Reverse())
        {
            if (nodeInstance.Status != WorkflowNodeInstanceStatus.Completed || (nodeIds is not null && !nodeIds.Contains(nodeInstance.NodeId, StringComparer.Ordinal)))
            {
                continue;
            }

            var node = session.Graph.Node(nodeInstance.NodeId);
            if (node is null)
            {
                continue;
            }

            var result = await _executor.CompensateAsync(session, node, nodeInstance).ConfigureAwait(false);
            if (result.IsFailure)
            {
                LogCompensationFailed(_logger, session.Instance.Id, nodeInstance.Id, result.Error!.Code);
                continue;
            }

            nodeInstance.Status = WorkflowNodeInstanceStatus.Compensated;
            nodeInstance.CompensatedAt = session.Now;
            session.Touch(nodeInstance);
            compensated.Add(nodeInstance.Id);
        }

        return compensated;
    }

    /// <summary>
    /// 按重用策略查重并写入新实例
    /// </summary>
    /// <remarks>
    /// 要查重时（有关联 ID 且策略不是 <see cref="WorkflowReusePolicy.AllowDuplicate"/>），查重与写入在同一把实例锁里完成，锁键由分区、定义名与关联 ID 推出：并发的同键启动串行化；锁持有到调用方的事务结束，后到者一定看得到先到者提交的实例。查重只看同一分区的实例。返回新写入的实例（<c>Created</c> 为真），或 <see cref="WorkflowReusePolicy.ReturnActive"/> 命中的已有实例
    /// </remarks>
    private async ValueTask<Result<(WorkflowInstance Instance, bool Created)>> CreateInstanceAsync(WorkflowStartRequest request, WorkflowDefinition definition, CancellationToken cancellationToken)
    {
        if (request.CorrelationId is not { Length: > 0 } correlation || request.ReusePolicy == WorkflowReusePolicy.AllowDuplicate)
        {
            return await SaveNewInstanceAsync(request, definition, cancellationToken).ConfigureAwait(false);
        }

        var acquired = await _scope.LockAsync(ReuseLockKey(Tenant, definition.Name, correlation), cancellationToken).ConfigureAwait(false);
        if (!acquired.TryGetValue(out var handle))
        {
            return acquired.Error!;
        }

        await using (handle.ConfigureAwait(false))
        {
            // 重用策略：同一分区里同名定义在同一关联 ID 下已有未结束的实例
            var active = await _instances.ListAsync(Tenant, new WorkflowInstanceQuery { DefinitionName = definition.Name, CorrelationIds = [correlation], Statuses = [WorkflowInstanceStatus.Running, WorkflowInstanceStatus.Suspended], Take = 1 }, cancellationToken).ConfigureAwait(false);
            if (!active.TryGetValue(out var activeList))
            {
                return active.Error!;
            }

            var existing = activeList.Count > 0 ? activeList[0] : null;
            if (existing is not null)
            {
                if (request.ReusePolicy == WorkflowReusePolicy.ReturnActive)
                {
                    return (existing, false);
                }

                return Error.Conflict(WorkflowErrors.ActiveInstanceExists, WorkflowMessages.ActiveInstanceExists, MessageArguments.Of(("name", definition.Name.Value), ("correlation", correlation)));
            }

            // 锁持有到事务结束：下一个同键启动查重时这个实例已提交
            return await SaveNewInstanceAsync(request, definition, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 补全变量、构造并写入新实例
    /// </summary>
    /// <remarks>
    /// 声明的变量缺省补默认值，必填缺失返回 <c>WORKFLOW_VALIDATION_002</c>
    /// </remarks>
    private async ValueTask<Result<(WorkflowInstance Instance, bool Created)>> SaveNewInstanceAsync(WorkflowStartRequest request, WorkflowDefinition definition, CancellationToken cancellationToken)
    {
        // 变量：声明的缺省补默认值，必填缺失即失败
        var variables = WorkflowJson.CloneObject(request.Variables);
        foreach (var declared in definition.Variables)
        {
            if (variables.ContainsKey(declared.Name))
            {
                continue;
            }

            if (declared.DefaultValue is not null)
            {
                variables[declared.Name] = declared.DefaultValue.DeepClone();
            }
            else if (declared.Required)
            {
                return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.VariableRequired, MessageArguments.Of(("name", declared.Name)));
            }
        }

        // 写入之前核对：子流程的起始变量超限时启动失败，父节点照「子流程没起来」收到故障回调
        if (WorkflowVariableLimit.Check(variables, _options, input: true) is { } tooLarge)
        {
            return tooLarge;
        }

        var now = _clock.GetUtcNow();
        var instance = new WorkflowInstance
        {
            Id = string.IsNullOrWhiteSpace(request.InstanceId) ? WorkflowIdentifiers.NewId() : request.InstanceId,
            DefinitionId = definition.Id,
            DefinitionName = definition.Name,
            DefinitionVersion = definition.Version,
            DisplayName = request.DisplayName ?? definition.DisplayName,
            Status = WorkflowInstanceStatus.Running,
            Variables = variables,
            CorrelationId = request.CorrelationId,
            StarterId = request.StarterId,
            ParentInstanceId = request.ParentInstanceId,
            ParentNodeInstanceId = request.ParentNodeInstanceId,
            Depth = request.Depth,
            TenantId = Tenant,
            CreatedAt = now,
            StartedAt = now,
        };
        // 先写入再加锁执行：实例从此可被查到、可被锁住
        var saved = await _instances.SaveAsync(Tenant, [instance], cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        return (instance, true);
    }

    /// <summary>
    /// 重用策略查重时的锁键
    /// </summary>
    /// <remarks>
    /// <c>start.</c> 加上分区（租户）、定义名与关联 ID 的 SHA-256 十六进制：与实例 ID、定义 ID 不相交，长度固定。租户与定义名都不含换行、合法租户不为空串，以换行拼接不会有歧义
    /// </remarks>
    private static string ReuseLockKey(string? tenantId, WorkflowName name, string correlation)
        => "start." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(tenantId, "\n", name.Value, "\n", correlation))));

    /// <summary>
    /// 找请求指向的已发布定义
    /// </summary>
    /// <remarks>
    /// 只在调用方的分区里找：按 ID 指向别的分区的定义、按名字只有别的分区有的定义，都按不存在处理（<c>WORKFLOW_NOTFOUND_001</c>），不暴露别的分区有什么定义
    /// </remarks>
    private async ValueTask<Result<WorkflowDefinition>> FindPublishedDefinitionAsync(WorkflowStartRequest request, CancellationToken cancellationToken)
    {
        Result<Maybe<WorkflowDefinition>> found;
        string name;
        if (!string.IsNullOrWhiteSpace(request.DefinitionId))
        {
            name = request.DefinitionId;
            found = await _definitions.FindAsync(Tenant, request.DefinitionId, cancellationToken).ConfigureAwait(false);
        }
        else if (request.Name is { } workflowName)
        {
            name = workflowName.Value;
            found = await WorkflowDefinitionNamespace.FindPublishedAsync(_definitions, Tenant, workflowName, request.Version, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.DefinitionNotFound, MessageArguments.Of(("name", string.Empty)));
        }

        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        if (!maybe.TryGetValue(out var definition) || definition.Status != WorkflowDefinitionStatus.Published)
        {
            return Error.NotFound(WorkflowErrors.DefinitionNotFound, WorkflowMessages.DefinitionNotFound, MessageArguments.Of(("name", name)));
        }

        return definition;
    }

    /// <inheritdoc />
    public ValueTask<Result<Maybe<WorkflowInstance>>> FindInstanceAsync(string instanceId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return _scope.RunAsync<IWorkflowEngine, Maybe<WorkflowInstance>>(false, "workflow.find-instance", () => _instances.FindAsync(Tenant, instanceId, cancellationToken), engine => engine.FindInstanceAsync(instanceId, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowInstance>>> ListInstancesAsync(WorkflowInstanceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 分页越界是调用方可以改正的输入（查询常由请求绑定）：以校验错误返回而不是抛出，也不进存储；上限与持久化的查询条数上限一致
        if (query.Skip < 0 || query.Take is < 1 or > WorkflowInstanceQuery.MaxTake)
        {
            return ValueTask.FromResult<Result<IReadOnlyList<WorkflowInstance>>>(Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.InstanceQueryPageInvalid, MessageArguments.Of(("skip", query.Skip), ("take", query.Take), ("max", WorkflowInstanceQuery.MaxTake))));
        }

        if (CorrelationsInvalid(query) is { } invalid)
        {
            return ValueTask.FromResult<Result<IReadOnlyList<WorkflowInstance>>>(invalid);
        }

        if (StarterInvalid(query.StarterId) is { } starterInvalid)
        {
            return ValueTask.FromResult<Result<IReadOnlyList<WorkflowInstance>>>(starterInvalid);
        }

        // 排序项只能是白名单里不重复的字段、不超过上限（越界来自请求）：可以改正的输入，以校验错误返回、不进存储；计数不排序，不校验
        if (query.SortsError() is { } sortsError)
        {
            return ValueTask.FromResult<Result<IReadOnlyList<WorkflowInstance>>>(sortsError);
        }

        // 关联 ID 的空集合不匹配任何实例：直接返回空页，不进存储（存储也按同一语义处理，这里省一次调用）
        if (query.CorrelationIds is { Count: 0 })
        {
            return ValueTask.FromResult(Result.Success<IReadOnlyList<WorkflowInstance>>([]));
        }

        return _scope.RunAsync<IWorkflowEngine, IReadOnlyList<WorkflowInstance>>(false, "workflow.list-instances", () => _instances.ListAsync(Tenant, query, cancellationToken), engine => engine.ListInstancesAsync(query, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<Result<long>> CountInstancesAsync(WorkflowInstanceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (CorrelationsInvalid(query) is { } invalid)
        {
            return ValueTask.FromResult<Result<long>>(invalid);
        }

        if (StarterInvalid(query.StarterId) is { } starterInvalid)
        {
            return ValueTask.FromResult<Result<long>>(starterInvalid);
        }

        if (query.CorrelationIds is { Count: 0 })
        {
            return ValueTask.FromResult(Result.Success(0L));
        }

        return _scope.RunAsync<IWorkflowEngine, long>(false, "workflow.count-instances", () => _instances.CountAsync(Tenant, query, cancellationToken), engine => engine.CountInstancesAsync(query, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 启动或信号的关联 ID 有孤立的代理项时的校验错误
    /// </summary>
    /// <remarks>
    /// <c>WORKFLOW_VALIDATION_002</c> + <see cref="WorkflowMessages.InstanceCorrelationInvalid"/>（RFC-0021「实例与执行」，ADR-0321）；没给关联 ID 或关联 ID 合法为 <see langword="null"/>。空白的关联 ID 照旧当作没有（不查重）
    /// </remarks>
    private static Error? CorrelationInvalid(string? correlationId)
        => correlationId is not null && UnicodeText.HasLoneSurrogate(correlationId)
            ? Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.InstanceCorrelationInvalid)
            : null;

    /// <summary>
    /// 启动或实例查询的发起人有孤立的代理项时的校验错误
    /// </summary>
    /// <remarks>
    /// <c>WORKFLOW_VALIDATION_002</c> + <see cref="WorkflowMessages.InstanceStarterInvalid"/>（RFC-0021「实例与执行」，ADR-0334）；没给发起人或发起人合法为 <see langword="null"/>
    /// </remarks>
    private static Error? StarterInvalid(string? starterId)
        => starterId is not null && UnicodeText.HasLoneSurrogate(starterId)
            ? Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.InstanceStarterInvalid)
            : null;

    /// <summary>
    /// 关联 ID 集合越界时的校验错误
    /// </summary>
    /// <remarks>
    /// 超过 <see cref="WorkflowInstanceQuery.MaxCorrelationIds"/> 个、有空白或有孤立代理项的 ID（ADR-0321）是调用方可以改正的输入，以校验错误返回（不进存储）；没给集合或集合合法为 <see langword="null"/>
    /// </remarks>
    private static Error? CorrelationsInvalid(WorkflowInstanceQuery query)
        => query.CorrelationIds is { } ids && (ids.Count > WorkflowInstanceQuery.MaxCorrelationIds || ids.Any(static id => string.IsNullOrWhiteSpace(id) || UnicodeText.HasLoneSurrogate(id)))
            ? Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.InstanceQueryCorrelationsInvalid, MessageArguments.Of(("count", ids.Count), ("max", WorkflowInstanceQuery.MaxCorrelationIds)))
            : null;

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowNodeInstance>>> NodeInstancesAsync(string instanceId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return _scope.RunAsync<IWorkflowEngine, IReadOnlyList<WorkflowNodeInstance>>(false, "workflow.node-instances", async () =>
        {
            var found = await _instances.FindAsync(Tenant, instanceId, cancellationToken).ConfigureAwait(false);
            if (!found.TryGetValue(out var maybe))
            {
                return found.Error!;
            }

            if (!maybe.HasValue)
            {
                return Error.NotFound(WorkflowErrors.InstanceNotFound, WorkflowMessages.InstanceNotFound, MessageArguments.Of(("id", instanceId)));
            }

            return await _instances.NodeInstancesAsync(Tenant, instanceId, cancellationToken).ConfigureAwait(false);
        }, engine => engine.NodeInstancesAsync(instanceId, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<WorkflowBookmarkSummary>>> BookmarksAsync(string instanceId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return _scope.RunAsync<IWorkflowEngine, IReadOnlyList<WorkflowBookmarkSummary>>(false, "workflow.bookmarks", async () =>
        {
            // 先确认实例在调用方的分区里：别的分区的实例按不存在处理（不暴露它是否存在），也挡住拿定义 ID 来列定义级定时书签
            var found = await _instances.FindAsync(Tenant, instanceId, cancellationToken).ConfigureAwait(false);
            if (!found.TryGetValue(out var maybe))
            {
                return found.Error!;
            }

            if (!maybe.HasValue)
            {
                return Error.NotFound(WorkflowErrors.InstanceNotFound, WorkflowMessages.InstanceNotFound, MessageArguments.Of(("id", instanceId)));
            }

            var listed = await _bookmarks.ByInstanceAsync(Tenant, instanceId, cancellationToken).ConfigureAwait(false);
            return listed.TryGetValue(out var bookmarks)
                ? Result.Success<IReadOnlyList<WorkflowBookmarkSummary>>(bookmarks.Select(WorkflowBookmarkSummary.From).ToList())
                : listed.Error!;
        }, engine => engine.BookmarksAsync(instanceId, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 调用方的分区：调用的租户，空为平台
    /// </summary>
    private string? Tenant => _scope.TenantId;

    /// <summary>
    /// 实例状态不允许该操作
    /// </summary>
    private static Error StatusConflict(WorkflowInstance instance)
        => WorkflowStatusConflicts.Of(instance);

    /// <summary>
    /// 书签不存在
    /// </summary>
    private static Error BookmarkNotFound(string id)
        => Error.NotFound(WorkflowErrors.BookmarkNotFound, WorkflowMessages.BookmarkNotFound, MessageArguments.Of(("id", id)));

    /// <summary>
    /// 是否只能经所属服务消费的书签种类
    /// </summary>
    /// <remarks>
    /// 用户任务（任务服务校验指派人）与外部任务（外部任务服务校验持锁的工作者）
    /// </remarks>
    private static bool IsServiceOwned(string kind)
        => string.Equals(kind, BookmarkKinds.UserTask, StringComparison.Ordinal) || string.Equals(kind, BookmarkKinds.External, StringComparison.Ordinal);

    /// <summary>
    /// 信号恢复失败
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Resuming bookmark '{BookmarkId}' for signal '{Signal}' failed with '{ErrorCode}'.")]
    private static partial void LogSignalFailed(ILogger logger, string signal, string bookmarkId, string errorCode);

    /// <summary>
    /// 信号启动失败
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Starting definition '{DefinitionId}' for signal '{Signal}' failed with '{ErrorCode}'.")]
    private static partial void LogSignalStartFailed(ILogger logger, string signal, string definitionId, string errorCode);

    /// <summary>
    /// 通知父实例失败
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Notifying parent instance '{ParentInstanceId}' failed with '{ErrorCode}'.")]
    private static partial void LogParentNotifyFailed(ILogger logger, string parentInstanceId, string errorCode);

    /// <summary>
    /// 补偿失败
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Compensating node instance '{NodeInstanceId}' of instance '{InstanceId}' failed with '{ErrorCode}'.")]
    private static partial void LogCompensationFailed(ILogger logger, string instanceId, string nodeInstanceId, string errorCode);
}
