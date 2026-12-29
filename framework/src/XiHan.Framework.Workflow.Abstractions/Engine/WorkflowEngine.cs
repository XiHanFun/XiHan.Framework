// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
    /// <param name="definitions">定义存储</param>
    /// <param name="instances">实例存储</param>
    /// <param name="bookmarks">书签存储</param>
    /// <param name="registry">活动登记表</param>
    /// <param name="evaluator">表达式求值器</param>
    /// <param name="options">引擎选项</param>
    /// <param name="clock">时钟</param>
    /// <param name="services">服务提供者</param>
    /// <param name="loggerFactory">日志工厂</param>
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
    /// <param name="request">启动请求：定义、初始变量、关联 ID 与发起人等</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>执行完第一个波次的实例；重用策略命中时为已有的实例；请求不合法、找不到定义时为错误</returns>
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

        // 子流程一层层嵌套有上限，挡住自己启动自己的定义
        if (request.Depth > _options.MaxSubWorkflowDepth)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.InstanceDepth, MessageArguments.Of(("depth", request.Depth), ("max", _options.MaxSubWorkflowDepth)));
        }

        // 第一步：找到要执行的已发布定义
        var found = await FindPublishedDefinitionAsync(request, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var definition))
        {
            return found.Error!;
        }

        // 第二步：按重用策略查重，再写入新实例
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

        // 第三步：在实例锁里执行第一个波次
        return await RunLockedAsync(outcome.Instance.Id, async session =>
        {
            session.Publish(WorkflowTopics.InstanceStarted, session.EventData());
            // 定义没有开始节点：无从执行，实例直接故障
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

            // 从开始节点起执行，直到全部走完或停在等待处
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
    /// <param name="bookmarkId">书签 ID</param>
    /// <param name="inputs">恢复输入；为 <see langword="null"/> 时没有</param>
    /// <param name="expectedKey">书签应有的键；为 <see langword="null"/> 时不核对</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>恢复并执行后的实例；书签不存在、键不符、实例不在运行中时为错误</returns>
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
    /// <param name="bookmarkId">书签 ID</param>
    /// <param name="inputs">恢复输入；为 <see langword="null"/> 时没有</param>
    /// <param name="expectedKey">书签应有的键；为 <see langword="null"/> 时不核对</param>
    /// <param name="serviceOwned">由所属服务或轮询器调用为真，公开入口为假</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>恢复并执行后的实例；书签不存在、键不符、实例不在运行中时为错误</returns>
    private async ValueTask<Result<WorkflowInstance>> ResumeCoreAsync(string bookmarkId, JsonObject? inputs, string? expectedKey, bool serviceOwned, CancellationToken cancellationToken)
    {
        // 存储只返回调用方分区的书签：别的租户（含平台与租户之间）的书签按不存在处理
        var peek = await _bookmarks.FindAsync(Tenant, bookmarkId, cancellationToken).ConfigureAwait(false);
        if (!peek.TryGetValue(out var maybe))
        {
            return peek.Error!;
        }

        // 书签不存在，或已被消费
        if (!maybe.TryGetValue(out var found))
        {
            return BookmarkNotFound(bookmarkId);
        }

        // 分区之后、取锁之前判种类：两种书签的身份校验（指派人、持锁的工作者）与完成事件在各自的服务里，直接消费会跳过它们；种类在书签的一生里不变，锁外判定即可
        if (!serviceOwned && IsServiceOwned(found.Kind))
        {
            return Error.Conflict(WorkflowErrors.BookmarkNotResumable, WorkflowMessages.BookmarkServiceOwned, MessageArguments.Of(("id", bookmarkId), ("kind", found.Kind)));
        }

        // 定时启动的书签属于定义而不是实例：走启动新实例的路径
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

            // 调用方指定了键而书签不是这个键：不消费
            if (expectedKey is not null && !string.Equals(expectedKey, bookmark.Key, StringComparison.Ordinal))
            {
                return Error.Conflict(WorkflowErrors.BookmarkNotResumable, WorkflowMessages.BookmarkKeyMismatch, MessageArguments.Of(("id", bookmarkId)));
            }

            // 实例级超时不属于任何节点，直接处理整个实例；已挂起的实例也会超时
            if (string.Equals(bookmark.Kind, BookmarkKinds.InstanceTimeout, StringComparison.Ordinal))
            {
                return await TimeOutInstanceAsync(session, bookmark).ConfigureAwait(false);
            }

            // 当时没送到的子流程回调：按当场回调的规则收下，挂起与已结束的实例由那边分清
            if (string.Equals(bookmark.Kind, BookmarkKinds.ChildCallback, StringComparison.Ordinal))
            {
                return await DeliverChildCallbackAsync(session, bookmark).ConfigureAwait(false);
            }

            // 实例已挂起或已结束：书签留着，不消费
            if (session.Instance.Status != WorkflowInstanceStatus.Running)
            {
                return Error.Conflict(WorkflowErrors.BookmarkNotResumable, WorkflowMessages.BookmarkNotResumable, MessageArguments.Of(("id", bookmarkId)));
            }

            // 提醒只发事件，不推进节点
            if (string.Equals(bookmark.Kind, BookmarkKinds.Reminder, StringComparison.Ordinal))
            {
                RemindTask(session, bookmark);
                return Result.Success();
            }

            // 找到书签所属的节点与节点实例
            var node = session.Graph.Node(bookmark.NodeId);
            var nodeInstance = session.NodeInstance(bookmark.NodeInstanceId);
            if (node is null || nodeInstance is null)
            {
                // 定义或节点实例对不上：可能是更新的版本写的种类，留着不删，轮询器把它后推
                LogBookmarkOrphaned(_logger, bookmarkId, bookmark.Kind, bookmark.InstanceId);
                return Error.Conflict(WorkflowErrors.BookmarkNotResumable, WorkflowMessages.BookmarkNotResumable, MessageArguments.Of(("id", bookmarkId)));
            }

            // 子流程回调只接受本轮启动的子实例，旧一轮（重试前）的回调忽略
            if (string.Equals(bookmark.Kind, BookmarkKinds.SubWorkflow, StringComparison.Ordinal)
                && inputs?[ChildInstanceIdInput] is JsonValue child
                && !WorkflowSession.ChildInstanceIds(nodeInstance).Contains(WorkflowValues.AsString(child), StringComparer.Ordinal))
            {
                return Result.Success();
            }

            // 消费书签：重试书签让节点重新执行，其他书签带着输入恢复节点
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
    /// <param name="signalName">信号名，区分大小写</param>
    /// <param name="payload">信号载荷，作为恢复输入；为 <see langword="null"/> 时没有</param>
    /// <param name="correlationId">关联 ID，限定唤醒哪些实例；为 <see langword="null"/> 时不限</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功恢复的书签数加上由信号启动的实例数</returns>
    private async ValueTask<Result<int>> SignalCoreAsync(string signalName, JsonObject? payload, string? correlationId, CancellationToken cancellationToken)
    {
        // 第一步：恢复正在等这个信号的节点
        var found = await _bookmarks.BySignalAsync(Tenant, signalName, correlationId, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var bookmarks))
        {
            return found.Error!;
        }

        var consumed = 0;
        // 逐个恢复，一个失败不影响别的
        foreach (var bookmark in bookmarks)
        {
            var resumed = await ResumeAsync(bookmark.Id, payload, null, cancellationToken).ConfigureAwait(false);
            // 只数真正恢复成功的
            if (resumed.IsSuccess)
            {
                consumed++;
            }
            else if (resumed.Error!.Code is not (WorkflowErrors.BookmarkNotFound or WorkflowErrors.BookmarkNotResumable))
            {
                // 书签刚被别人消费或实例不在运行中属于正常竞争，不记日志；其他失败才记
                LogSignalFailed(_logger, signalName, bookmark.Id, resumed.Error.Code);
            }
        }

        // 信号启动：Start 节点声明了该信号名的已发布定义各启动一个实例
        var published = await _definitions.ListAsync(Tenant, null, WorkflowDefinitionStatus.Published, cancellationToken).ConfigureAwait(false);
        if (!published.TryGetValue(out var definitions))
        {
            return published.Error!;
        }

        // 第二步：逐个定义看它的开始节点是否监听这个信号
        foreach (var definition in definitions)
        {
            var start = definition.Nodes.FirstOrDefault(static node => string.Equals(node.ActivityType.Value, ActivityTypes.Start, StringComparison.Ordinal));
            var listens = start?.Properties.TryGetPropertyValue(StartActivity.SignalNameProperty, out var name) == true && name is JsonValue value && string.Equals(WorkflowValues.AsString(value), signalName, StringComparison.Ordinal);
            // 不监听这个信号
            if (!listens)
            {
                continue;
            }

            // 载荷放进变量 signal，供新实例读取
            var started = await StartAsync(new WorkflowStartRequest
            {
                DefinitionId = definition.Id,
                Variables = new JsonObject { [SignalVariable] = payload?.DeepClone() },
                CorrelationId = correlationId,
            }, cancellationToken).ConfigureAwait(false);
            // 启动成功计入总数，失败只记日志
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
            // 只有运行中的能挂起
            if (session.Instance.Status != WorkflowInstanceStatus.Running)
            {
                return StatusConflict(session.Instance);
            }

            // 运行中 → 已挂起：节点与书签原样保留，挂起期间不推进节点
            session.Instance.Status = WorkflowInstanceStatus.Suspended;
            session.Instance.CancellationReason = reason;
            session.Publish(WorkflowTopics.InstanceSuspended, session.EventData() with { Reason = reason });
            return Result.Success();
        }, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> ResumeInstancesAsync(IReadOnlyList<string> instanceIds, CancellationToken cancellationToken)
        => Batch(instanceIds, "workflow.resume-instances", engine => engine.ResumeInstancesAsync(instanceIds, cancellationToken), async session =>
        {
            // 只有已挂起的能恢复
            if (session.Instance.Status != WorkflowInstanceStatus.Suspended)
            {
                return StatusConflict(session.Instance);
            }

            // 已挂起 → 运行中：没有补送的回调就不立即执行节点，等书签被恢复或到期
            session.Instance.Status = WorkflowInstanceStatus.Running;
            session.Instance.CancellationReason = null;
            session.Publish(WorkflowTopics.InstanceResumed, session.EventData());
            // 挂起期间结束的子实例只通知过一次：按到达次序逐个补送，补送途中实例结束或故障就不再继续
            while (session.Instance.Status == WorkflowInstanceStatus.Running && session.TakeDeferredChildCallback() is { } deferred)
            {
                // 每个回调是自己的一个波次，执行数不与前一个累计
                session.Executed = 0;
                await ContinueWithChildAsync(session, deferred.NodeInstance, deferred.Bookmark, deferred.Inputs).ConfigureAwait(false);
            }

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
            // 只有因某个节点而故障的实例能重试；引擎级故障没有故障节点
            if (instance.Status != WorkflowInstanceStatus.Faulted || instance.FaultNodeInstanceId is null)
            {
                return StatusConflict(instance);
            }

            var nodeInstance = session.NodeInstance(instance.FaultNodeInstanceId);
            var node = nodeInstance is null ? null : session.Graph.Node(nodeInstance.NodeId);
            // 故障节点在定义里已经找不到：无从重试
            if (node is null || nodeInstance is null)
            {
                return StatusConflict(instance);
            }

            // 已故障 → 运行中：清掉故障记录，从故障节点重新执行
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
    /// <param name="updates">每项是一个实例要合并与要删除的变量</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="updates"/> 逐项对应：操作后的实例，或这一项的错误</returns>
    private async ValueTask<IReadOnlyList<Result<WorkflowInstance>>> SetVariablesCoreAsync(IReadOnlyList<WorkflowVariableUpdate> updates, CancellationToken cancellationToken)
    {
        var results = new List<Result<WorkflowInstance>>(updates.Count);
        // 逐项处理，一项失败不影响别的
        foreach (var update in updates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await RunLockedAsync(update.InstanceId, session =>
            {
                // 已结束或已故障的实例不能再改变量
                if (session.Instance.Status is not (WorkflowInstanceStatus.Running or WorkflowInstanceStatus.Suspended))
                {
                    return ValueTask.FromResult<Result>(StatusConflict(session.Instance));
                }

                // 先合并再删除：同一个名字两边都有时以删除为准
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
    /// <param name="jumps">每项是一个实例与它的目标节点</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="jumps"/> 逐项对应：跳转并执行后的实例，或这一项的错误</returns>
    private async ValueTask<IReadOnlyList<Result<WorkflowInstance>>> JumpCoreAsync(IReadOnlyList<WorkflowJump> jumps, CancellationToken cancellationToken)
    {
        var results = new List<Result<WorkflowInstance>>(jumps.Count);
        // 逐项处理，一项失败不影响别的
        foreach (var jump in jumps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await RunLockedAsync(jump.InstanceId, async session =>
            {
                var instance = session.Instance;
                // 已完成、已取消、已终止的实例不能再跳转
                if (instance.Status is not (WorkflowInstanceStatus.Running or WorkflowInstanceStatus.Suspended or WorkflowInstanceStatus.Faulted))
                {
                    return StatusConflict(instance);
                }

                var target = session.Graph.Node(jump.TargetNodeId);
                // 定义里没有目标节点
                if (target is null)
                {
                    return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.NodeNotFound, MessageArguments.Of(("id", instance.Id), ("node", jump.TargetNodeId)));
                }

                // 未结束的节点与它们的书签全部作废，汇合计数清零，从目标节点重新开始；实例级超时书签保留
                var wasSuspended = instance.Status == WorkflowInstanceStatus.Suspended;
                session.CancelOpenNodeInstances();
                session.RemoveAllBookmarks(keepInstanceTimeout: true);
                instance.JoinStates.Clear();
                // 已挂起或已故障 → 运行中：清掉故障记录，让目标节点能执行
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
    /// <param name="instanceId">实例 ID</param>
    /// <param name="actorId">操作者的用户 ID</param>
    /// <param name="comment">退回的意见；为 <see langword="null"/> 时没有</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>退回后的实例；实例不在运行中、没有发起人时为错误</returns>
    internal ValueTask<Result<WorkflowInstance>> ReturnToStarterAsync(string instanceId, string actorId, string? comment, CancellationToken cancellationToken)
        => _scope.RunAsync<WorkflowEngine, WorkflowInstance>(true, "workflow.return-to-starter", () => RunLockedAsync(instanceId, session => ValueTask.FromResult(ReturnToStarter(session, actorId, comment)), cancellationToken), engine => engine.ReturnToStarterAsync(instanceId, actorId, comment, cancellationToken), cancellationToken);

    /// <summary>
    /// 退回发起人（在实例锁内）
    /// </summary>
    /// <param name="session">工作流会话</param>
    /// <param name="actorId">操作者的用户 ID</param>
    /// <param name="comment">退回的意见；为 <see langword="null"/> 时没有</param>
    /// <returns>成功；实例不在运行中、没有发起人或定义没有开始节点时为错误</returns>
    private static Result ReturnToStarter(WorkflowSession session, string actorId, string? comment)
    {
        var instance = session.Instance;
        // 只有运行中的实例能退回
        if (instance.Status != WorkflowInstanceStatus.Running)
        {
            return StatusConflict(instance);
        }

        // 定义没有开始节点：没有地方安放重新提交的任务
        if (session.Graph.StartNode is not { } start)
        {
            return Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.DefinitionStartMissing);
        }

        // 启动时没记发起人：不知道退回给谁
        if (string.IsNullOrEmpty(instance.StarterId))
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskNoStarter, MessageArguments.Of(("task", instance.Id)));
        }

        // 第一步：作废当前走到的位置，包括还在等待的并行分支
        session.CancelOpenNodeInstances();
        session.RemoveAllBookmarks(keepInstanceTimeout: true);
        instance.JoinStates.Clear();
        // 第二步：在开始节点建一个挂起的节点实例，办理历史从空开始
        var nodeInstance = session.AddNodeInstance(start);
        nodeInstance.Status = WorkflowNodeInstanceStatus.Suspended;
        nodeInstance.State[UserTaskPayloadKeys.Title] = instance.Title;
        nodeInstance.State[UserTaskPayloadKeys.History] = new JsonArray();
        session.Touch(nodeInstance);
        // 第三步：给发起人建任务，并标明它是重新提交而不是审批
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
    /// <param name="instanceId">实例 ID</param>
    /// <param name="bookmarkId">重新提交任务的书签 ID</param>
    /// <param name="actorId">操作者的用户 ID，须是任务的指派人</param>
    /// <param name="variables">要合并进实例的变量；为 <see langword="null"/> 时不改</param>
    /// <param name="comment">提交的意见；为 <see langword="null"/> 时没有</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>执行后的实例；任务已不存在、实例不在运行中或变量超限时为错误</returns>
    internal ValueTask<Result<WorkflowInstance>> ResubmitAsync(string instanceId, string bookmarkId, string actorId, JsonObject? variables, string? comment, CancellationToken cancellationToken)
        => _scope.RunAsync<WorkflowEngine, WorkflowInstance>(true, "workflow.resubmit", () => RunLockedAsync(instanceId, session => ResubmitCoreAsync(session, bookmarkId, actorId, variables, comment), cancellationToken), engine => engine.ResubmitAsync(instanceId, bookmarkId, actorId, variables, comment, cancellationToken), cancellationToken);

    /// <summary>
    /// 重新提交（在实例锁内）
    /// </summary>
    /// <param name="session">工作流会话</param>
    /// <param name="bookmarkId">重新提交任务的书签 ID</param>
    /// <param name="actorId">操作者的用户 ID，须是任务的指派人</param>
    /// <param name="variables">要合并进实例的变量；为 <see langword="null"/> 时不改</param>
    /// <param name="comment">提交的意见；为 <see langword="null"/> 时没有</param>
    /// <returns>成功；任务已不存在、实例不在运行中或变量超限时为错误</returns>
    private async ValueTask<Result> ResubmitCoreAsync(WorkflowSession session, string bookmarkId, string actorId, JsonObject? variables, string? comment)
    {
        var instance = session.Instance;
        // 只有运行中的实例能重新提交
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

        // 记下这次提交，开始节点从挂起转为已完成
        AppendHistory(nodeInstance, actorId, UserTaskOutcomes.Resubmitted, comment, session.Now);
        nodeInstance.Status = WorkflowNodeInstanceStatus.Completed;
        nodeInstance.EndedAt = session.Now;
        session.RemoveBookmarksOf(nodeInstance.Id);
        session.Touch(nodeInstance);
        session.Publish(WorkflowTopics.NodeExecuted, session.EventData(nodeInstance));
        // 像刚启动时一样，沿开始节点的出边往下走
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
    /// <param name="instanceId">实例 ID</param>
    /// <param name="nodeInstanceId">投过票的节点实例 ID</param>
    /// <param name="actorId">撤销者的用户 ID，只能撤销自己的票</param>
    /// <param name="comment">撤销的说明；为 <see langword="null"/> 时没有</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>撤销后的实例；没有可撤销的票或不允许撤销时为错误</returns>
    internal ValueTask<Result<WorkflowInstance>> RevokeAsync(string instanceId, string nodeInstanceId, string actorId, string? comment, CancellationToken cancellationToken)
        => _scope.RunAsync<WorkflowEngine, WorkflowInstance>(true, "workflow.revoke", () => RunLockedAsync(instanceId, session => ValueTask.FromResult(Revoke(session, nodeInstanceId, actorId, comment)), cancellationToken), engine => engine.RevokeAsync(instanceId, nodeInstanceId, actorId, comment, cancellationToken), cancellationToken);

    /// <summary>
    /// 撤销一票（在实例锁内）
    /// </summary>
    /// <remarks>
    /// 节点还在等待时只收回这一票；节点已经完成时要求之后的路径还没人办理，作废之后到达的任务、把节点重新打开。别人的票都保留
    /// </remarks>
    /// <param name="session">工作流会话</param>
    /// <param name="nodeInstanceId">投过票的节点实例 ID</param>
    /// <param name="actorId">撤销者的用户 ID，只能撤销自己的票</param>
    /// <param name="comment">撤销的说明；为 <see langword="null"/> 时没有</param>
    /// <returns>成功；没有可撤销的票或不允许撤销时为错误</returns>
    private static Result Revoke(WorkflowSession session, string nodeInstanceId, string actorId, string? comment)
    {
        var instance = session.Instance;
        // 只有运行中的实例能撤销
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
        // 这个人没投过票，或投过的已经撤销
        if (LastVote(history, actorId) is null)
        {
            return nothing;
        }

        var blocked = Error.Conflict(WorkflowErrors.RevokeBlocked, WorkflowMessages.TaskRevokeBlocked, MessageArguments.Of(("id", nodeInstanceId)));
        // 读出节点的会签策略、指派人与已投的票
        var policy = WorkflowValues.ConvertOr(state[UserTaskPayloadKeys.Policy], UserTaskCompletionPolicy.Any);
        var assignees = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Assignees]);
        var approved = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Approved]).ToList();
        var rejected = WorkflowValues.ToStringList(state[UserTaskPayloadKeys.Rejected]).ToList();
        var reopened = nodeInstance.Status == WorkflowNodeInstanceStatus.Completed;
        List<string> owners;
        // 第一步：按节点是否已完成与策略，决定能不能撤销、要给哪些人重建任务
        switch (nodeInstance.Status)
        {
            // 全体会签还在等别人：只收回自己这一票，别人的任务不动
            case WorkflowNodeInstanceStatus.Suspended when policy == UserTaskCompletionPolicy.All:
                owners = [actorId];
                break;
            case WorkflowNodeInstanceStatus.Suspended when policy == UserTaskCompletionPolicy.Sequential:
                // 顺序会签只能收回最后一个通过的人：正轮到的下一位的任务作废，轮回到他
                if (approved.Count == 0 || !string.Equals(approved[^1], actorId, StringComparison.Ordinal))
                {
                    return blocked;
                }

                // 下一位的任务作废：逐个发移除事件并删掉书签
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

                // 作废之后到达的用户任务：撤下任务与书签，节点实例记为已取消
                foreach (var later in downstream)
                {
                    foreach (var bookmark in session.BookmarksOf(later.Id))
                    {
                        // 只有用户任务要通知撤下；提醒、超时等书签直接删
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

                // 重新打开后谁该有任务：顺序会签只有撤销者；全体会签是撤销者与还没表态的人；其他策略下撤销者认领过就只有他，否则全体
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

        // 第二步：从通过与拒绝两份名单里去掉这个人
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

        // 第三步：写回名单，并在历史里记一条撤销
        state[UserTaskPayloadKeys.Approved] = new JsonArray(approved.Select(static assignee => (JsonNode?)JsonValue.Create(assignee)).ToArray());
        state[UserTaskPayloadKeys.Rejected] = new JsonArray(rejected.Select(static assignee => (JsonNode?)JsonValue.Create(assignee)).ToArray());
        AppendHistory(nodeInstance, actorId, UserTaskOutcomes.Revoked, comment, session.Now);
        // 已完成的节点重新打开：已完成 → 挂起，清掉输出
        if (reopened)
        {
            nodeInstance.Status = WorkflowNodeInstanceStatus.Suspended;
            nodeInstance.EndedAt = null;
            nodeInstance.Outputs = [];
            // 提醒与超时的书签在节点完成时已删除，重新建，从现在起重新计时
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
        // 第四步：给该办理的人重新建任务
        foreach (var owner in owners)
        {
            var bookmark = session.AddBookmark(nodeInstance, UserTaskActivity.Bookmark(state, owner, instance.CorrelationId));
            if (string.Equals(owner, actorId, StringComparison.Ordinal))
            {
                own = bookmark;
                // 撤销者认领过这个任务：新任务仍算他认领的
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
    /// <param name="session">工作流会话</param>
    /// <param name="completed">要重新打开的已完成节点</param>
    /// <returns>要作废的节点实例，可以为空列表；之后的路径已有人办理或有别的分支在走时为 <see langword="null"/></returns>
    private static List<WorkflowNodeInstance>? Downstream(WorkflowSession session, WorkflowNodeInstance completed)
    {
        // 汇合已有分支到达：退回这一段会让计数对不上
        if (session.Instance.JoinStates.Count > 0)
        {
            return null;
        }

        // 后继与节点的完成在同一个波次里建出，开始时刻不早于节点的结束时刻；再早结束的节点实例（以前的轮次）与此无关
        var completedAt = completed.EndedAt ?? DateTimeOffset.MinValue;
        var open = new List<WorkflowNodeInstance>();
        foreach (var candidate in session.NodeInstances)
        {
            // 跳过要重新打开的节点自己
            if (ReferenceEquals(candidate, completed))
            {
                continue;
            }

            var later = candidate.StartedAt >= completedAt;
            // 还没结束的节点：必须是这个节点完成之后才建的用户任务，而且没人动过
            if (candidate.Status is WorkflowNodeInstanceStatus.Running or WorkflowNodeInstanceStatus.Suspended)
            {
                if (!later || !string.Equals(candidate.ActivityType.Value, ActivityTypes.UserTask, StringComparison.Ordinal) || !Untouched(candidate.State))
                {
                    return null;
                }

                open.Add(candidate);
                continue;
            }

            // 已经结束的节点：在它之后的只能是走过的判断，其他活动做过的事收不回来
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
    /// <param name="state">节点状态</param>
    /// <returns>没有任何人动过为真</returns>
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
    /// <param name="history">节点的办理历史，旧的在前</param>
    /// <param name="actorId">只看这个人的条目；为 <see langword="null"/> 时看所有人的</param>
    /// <returns>投票人的用户 ID；没有有效的一票为 <see langword="null"/></returns>
    private static string? LastVote(JsonArray history, string? actorId)
    {
        // 从最近的一条往前找
        for (var index = history.Count - 1; index >= 0; index--)
        {
            // 不是对象的条目认不出内容，跳过
            if (history[index] is not JsonObject entry)
            {
                continue;
            }

            var actor = entry[UserTaskPayloadKeys.ActorId] is JsonValue actorValue ? WorkflowValues.AsString(actorValue) : null;
            // 别人的条目
            if (actorId is not null && !string.Equals(actor, actorId, StringComparison.Ordinal))
            {
                continue;
            }

            // 找到的第一条就是最近的动作：是投票则返回投票人，不是则说明没有有效的票
            var outcome = entry[UserTaskPayloadKeys.Outcome] is JsonValue outcomeValue ? WorkflowValues.AsString(outcomeValue) : null;
            return string.IsNullOrEmpty(actor) || outcome is null or UserTaskOutcomes.Returned or UserTaskOutcomes.Revoked or UserTaskOutcomes.Timeout or UserTaskOutcomes.Resubmitted ? null : actor;
        }

        return null;
    }

    /// <summary>
    /// 往节点历史追加一条
    /// </summary>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="actorId">操作者的用户 ID</param>
    /// <param name="outcome">这次操作的结果标签</param>
    /// <param name="comment">意见；为 <see langword="null"/> 时没有</param>
    /// <param name="at">操作的时刻</param>
    private static void AppendHistory(WorkflowNodeInstance nodeInstance, string actorId, string outcome, string? comment, DateTimeOffset at)
    {
        // 在拷贝上追加再整个换上，不改原来的数组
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
    /// <param name="state">节点状态</param>
    /// <returns>认领人的用户 ID；没人认领为 <see langword="null"/></returns>
    private static string? ClaimedByOf(JsonObject state)
        => state[UserTaskPayloadKeys.ClaimedBy] is JsonValue value ? WorkflowValues.AsString(value) : null;

    /// <summary>
    /// 发任务撤下事件
    /// </summary>
    /// <param name="session">工作流会话</param>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="bookmark">书签</param>
    /// <param name="actorId">操作者的用户 ID</param>
    /// <param name="comment">操作的说明；为 <see langword="null"/> 时没有</param>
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
    /// <param name="migrations">每项是一个实例与它的目标定义</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="migrations"/> 逐项对应：迁移后的实例，或这一项的错误</returns>
    private async ValueTask<IReadOnlyList<Result<WorkflowInstance>>> MigrateCoreAsync(IReadOnlyList<WorkflowMigration> migrations, CancellationToken cancellationToken)
    {
        var results = new List<Result<WorkflowInstance>>(migrations.Count);
        // 逐项处理，一项失败不影响别的
        foreach (var migration in migrations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetFound = await _definitions.FindAsync(Tenant, migration.TargetDefinitionId, cancellationToken).ConfigureAwait(false);
            // 读存储失败：只算这一项失败
            if (!targetFound.TryGetValue(out var targetMaybe))
            {
                results.Add(targetFound.Error!);
                continue;
            }

            // 目标定义不存在或没有发布
            if (!targetMaybe.TryGetValue(out var target) || target.Status != WorkflowDefinitionStatus.Published)
            {
                results.Add(Error.NotFound(WorkflowErrors.DefinitionNotFound, WorkflowMessages.DefinitionNotFound, MessageArguments.Of(("name", migration.TargetDefinitionId))));
                continue;
            }

            results.Add(await RunLockedAsync(migration.InstanceId, session =>
            {
                var instance = session.Instance;
                // 已结束或已故障的实例不能迁移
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
                    // 已结束的节点只是历史，不必对得上
                    if (nodeInstance.Status is not (WorkflowNodeInstanceStatus.Running or WorkflowNodeInstanceStatus.Suspended))
                    {
                        continue;
                    }

                    if (!target.FindNode(nodeInstance.NodeId).TryGetValue(out var node) || node.ActivityType != nodeInstance.ActivityType)
                    {
                        return ValueTask.FromResult<Result>(Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.MigrationIncompatible, MessageArguments.Of(("id", instance.Id), ("node", nodeInstance.NodeId))));
                    }
                }

                // 只换实例指向的定义：节点实例与书签不动，之后按新定义的出边走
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
    /// <param name="request">清理条件与一次最多删除的条数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除的实例数；没有可删的为 0</returns>
    private async ValueTask<Result<int>> PurgeCoreAsync(WorkflowPurgeRequest request, CancellationToken cancellationToken)
    {
        // 没指定状态时清理全部四种终态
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

        // 没有符合条件的实例：清理了 0 个
        if (instances.Count == 0)
        {
            return 0;
        }

        // 先删书签再删实例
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
    /// <param name="bookmark">书签</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>新启动的实例；书签已被消费、定义不再发布时为错误</returns>
    private async ValueTask<Result<WorkflowInstance>> ResumeDefinitionTimerAsync(WorkflowBookmark bookmark, CancellationToken cancellationToken)
    {
        // 第一步：锁住定义，多个节点同时到期时只有一个能消费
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

            // 别的节点已经消费过这一次
            if (!maybe.HasValue)
            {
                return BookmarkNotFound(bookmark.Id);
            }

            // 第二步：消费这一次的书签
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

            // 第三步：推算现在之后的下一次并写回书签；停机期间错过的不补
            if (DefinitionTimerBookmark(definition, _clock.GetUtcNow()) is { } next)
            {
                var saved = await _bookmarks.SaveAsync(Tenant, [next], cancellationToken).ConfigureAwait(false);
                if (saved.IsFailure)
                {
                    return saved.Error!;
                }
            }
        }

        // 第四步：交还定义的锁之后启动实例
        return await StartAsync(new WorkflowStartRequest { DefinitionId = definition.Id }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 已发布定义的下一次定时启动书签
    /// </summary>
    /// <remarks>
    /// 没有 <c>Start.Cron</c> 或没有下一次为空
    /// </remarks>
    /// <param name="definition">流程定义</param>
    /// <param name="after">从这个时刻之后开始推算，同时作书签的创建时间</param>
    /// <returns>到期时刻为下一次启动的书签；没有为 <see langword="null"/></returns>
    public static WorkflowBookmark? DefinitionTimerBookmark(WorkflowDefinition definition, DateTimeOffset after)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var start = definition.Nodes.FirstOrDefault(static node => string.Equals(node.ActivityType.Value, ActivityTypes.Start, StringComparison.Ordinal));
        // 没配 cron 或写得不合法：这个定义不定时启动
        if (start is null || !start.Properties.TryGetPropertyValue(StartActivity.CronProperty, out var cronNode) || cronNode is not JsonValue cronValue || !CronExpression.TryParse(WorkflowValues.AsString(cronValue), out var cron))
        {
            return null;
        }

        // 配了时区按当地的钟面时间推算，没配或不认得按 UTC
        var zoneId = start.Properties.TryGetPropertyValue(StartActivity.TimeZoneProperty, out var zoneNode) && zoneNode is JsonValue zoneValue ? WorkflowValues.AsString(zoneValue) : null;
        var next = !string.IsNullOrWhiteSpace(zoneId) && TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone) ? cron.Next(after, zone) : cron.Next(after);
        // 之后再没有符合的时刻
        if (!next.TryGetValue(out var dueAt))
        {
            return null;
        }

        // 定义级书签不属于实例：实例 ID 与节点实例 ID 都填定义 ID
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
    /// <param name="session">工作流会话</param>
    /// <param name="bookmark">书签</param>
    /// <returns>成功；实例已经结束时只消费书签，同样为成功</returns>
    private async ValueTask<Result> TimeOutInstanceAsync(WorkflowSession session, WorkflowBookmark bookmark)
    {
        session.RemoveBookmark(bookmark.Id);
        var instance = session.Instance;
        // 实例已经结束：超时不再有意义
        if (instance.IsFinal)
        {
            return Result.Success();
        }

        session.Publish(WorkflowTopics.InstanceTimedOut, session.EventData());
        // 超时动作为终止：实例 → 已终止
        if (session.Definition.TimeoutAction == WorkflowTimeoutAction.Terminate)
        {
            return await FinishForciblyAsync(session, WorkflowInstanceStatus.Terminated, "timeout").ConfigureAwait(false);
        }

        // 超时动作为故障：作废未结束的节点与书签，实例 → 已故障
        session.CancelOpenNodeInstances();
        session.RemoveAllBookmarks();
        instance.Status = WorkflowInstanceStatus.Running;
        FaultInstance(session, Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.InstanceTimedOut, details: MessageArguments.Of(("id", instance.Id))), null, null);
        // 定义要求故障时补偿
        if (session.CompensationRequested)
        {
            await CompensateAsync(session, null).ConfigureAwait(false);
        }

        return Result.Success();
    }

    /// <summary>
    /// 提醒到期：对该节点实例的每个用户任务书签发布提醒事件，再按间隔排下一次
    /// </summary>
    /// <param name="session">工作流会话</param>
    /// <param name="bookmark">书签</param>
    private static void RemindTask(WorkflowSession session, WorkflowBookmark bookmark)
    {
        session.RemoveBookmark(bookmark.Id);
        var nodeInstance = session.NodeInstance(bookmark.NodeInstanceId);
        // 节点已经不在等待：不再提醒
        if (nodeInstance is null || nodeInstance.Status != WorkflowNodeInstanceStatus.Suspended)
        {
            return;
        }

        var tasks = session.BookmarksOf(nodeInstance.Id).Where(static candidate => string.Equals(candidate.Kind, BookmarkKinds.UserTask, StringComparison.Ordinal)).ToList();
        // 没有待办的任务：不再提醒
        if (tasks.Count == 0)
        {
            return;
        }

        // 还没办理的人每人一条提醒
        foreach (var task in tasks)
        {
            session.Publish(WorkflowTopics.TaskReminder, session.EventData(nodeInstance) with { TaskId = task.Id, AssigneeId = task.Key, Payload = WorkflowJson.CloneObject(task.Payload) });
        }

        // 配了间隔就排下一次，没配只提醒这一次
        if (bookmark.Payload.TryGetPropertyValue(UserTaskPayloadKeys.ReminderIntervalSeconds, out var intervalNode) && WorkflowValues.TryConvert<double>(intervalNode, out var seconds) && seconds > 0)
        {
            session.AddBookmark(nodeInstance, new BookmarkRequest { Kind = BookmarkKinds.Reminder, DueAt = session.Now + TimeSpan.FromSeconds(seconds), Payload = WorkflowJson.CloneObject(bookmark.Payload) });
        }
    }

    /// <summary>
    /// 按实例 ID 的批量控制（同步版）：在调用方事务里，或自己开一次调用
    /// </summary>
    /// <param name="instanceIds">实例 ID</param>
    /// <param name="target">记进调用来源的操作名</param>
    /// <param name="nested">自己开调用时，在新作用域的引擎上再次执行整批操作</param>
    /// <param name="action">在实例锁内对会话执行的操作，返回失败即不写回</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="instanceIds"/> 逐项对应：操作后的实例，或这一项的错误</returns>
    private ValueTask<IReadOnlyList<Result<WorkflowInstance>>> Batch(IReadOnlyList<string> instanceIds, string target, Func<IWorkflowEngine, ValueTask<IReadOnlyList<Result<WorkflowInstance>>>> nested, Func<WorkflowSession, Result> action, CancellationToken cancellationToken)
        => Batch(instanceIds, target, nested, session => ValueTask.FromResult(action(session)), cancellationToken);

    /// <summary>
    /// 按实例 ID 的批量控制：在调用方事务里，或自己开一次调用
    /// </summary>
    /// <param name="instanceIds">实例 ID</param>
    /// <param name="target">记进调用来源的操作名</param>
    /// <param name="nested">自己开调用时，在新作用域的引擎上再次执行整批操作</param>
    /// <param name="action">在实例锁内对会话执行的操作，返回失败即不写回</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="instanceIds"/> 逐项对应：操作后的实例，或这一项的错误</returns>
    private ValueTask<IReadOnlyList<Result<WorkflowInstance>>> Batch(IReadOnlyList<string> instanceIds, string target, Func<IWorkflowEngine, ValueTask<IReadOnlyList<Result<WorkflowInstance>>>> nested, Func<WorkflowSession, ValueTask<Result>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instanceIds);
        return _scope.RunBatchAsync(instanceIds.Count, target, () => ForEachAsync(instanceIds, action, cancellationToken), nested, cancellationToken);
    }

    /// <summary>
    /// 在实例锁内对一组实例逐个执行 <paramref name="action"/>，逐项结果
    /// </summary>
    /// <param name="instanceIds">实例 ID</param>
    /// <param name="action">在实例锁内对会话执行的操作，返回失败即不写回</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="instanceIds"/> 逐项对应：操作后的实例，或这一项的错误</returns>
    private async ValueTask<IReadOnlyList<Result<WorkflowInstance>>> ForEachAsync(IReadOnlyList<string> instanceIds, Func<WorkflowSession, ValueTask<Result>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instanceIds);
        var results = new List<Result<WorkflowInstance>>(instanceIds.Count);
        // 逐项处理，一项失败不影响别的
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
    /// <param name="instanceId">实例 ID</param>
    /// <param name="action">在实例锁内对会话执行的操作，返回失败即不写回</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写回后的实例；等锁超时、实例不存在、操作或写回失败时为错误</returns>
    private async ValueTask<Result<WorkflowInstance>> RunLockedAsync(string instanceId, Func<WorkflowSession, ValueTask<Result>> action, CancellationToken cancellationToken)
    {
        // 第一步：取实例锁，同一个实例同一时刻只有一处在改
        var acquired = await _scope.LockAsync(instanceId, cancellationToken).ConfigureAwait(false);
        if (!acquired.TryGetValue(out var handle))
        {
            return acquired.Error!;
        }

        WorkflowSession session;
        await using (handle.ConfigureAwait(false))
        {
            // 第二步：在锁内读出实例的全部状态，此后到交还锁之前别人改不了它
            var loaded = await LoadAsync(instanceId, cancellationToken).ConfigureAwait(false);
            if (!loaded.TryGetValue(out session!))
            {
                return loaded.Error!;
            }

            // 第三步：在内存里的会话上执行操作
            var result = await action(session).ConfigureAwait(false);
            // 操作失败：什么也不写回，会话里的改动随之丢弃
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

            // 第五步：状态写回之后才发事件
            await _events.FlushAsync(session.Events, cancellationToken).ConfigureAwait(false);
        }

        // 第六步：交还锁之后再启动子流程、通知父实例与级联子实例，避免死锁
        await RunPostActionsAsync(session, cancellationToken).ConfigureAwait(false);
        return session.Instance;
    }

    /// <summary>
    /// 加载实例、定义、节点实例与书签
    /// </summary>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>会话；实例或它的定义不存在、读存储失败时为错误</returns>
    private async ValueTask<Result<WorkflowSession>> LoadAsync(string instanceId, CancellationToken cancellationToken)
    {
        // 第一步：读实例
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

        // 第二步：读实例指向的那个版本的定义
        var definitionFound = await _definitions.FindAsync(Tenant, instance.DefinitionId, cancellationToken).ConfigureAwait(false);
        if (!definitionFound.TryGetValue(out var definitionMaybe))
        {
            return definitionFound.Error!;
        }

        // 实例用的定义已不在存储里：无法继续运行
        if (!definitionMaybe.TryGetValue(out var definition))
        {
            return Error.NotFound(WorkflowErrors.DefinitionNotFound, WorkflowMessages.DefinitionNotFound, MessageArguments.Of(("name", instance.DefinitionName.Value)));
        }

        // 第三步：读节点实例与书签，拼成会话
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
    /// <param name="session">工作流会话</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部写入成功；有一步失败即返回它的错误，后面的不再写</returns>
    private async ValueTask<Result> FlushAsync(WorkflowSession session, CancellationToken cancellationToken)
    {
        // 依次写实例、改过的节点实例，再删书签、写书签；没改过的节点实例与书签不写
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
    /// <param name="session">工作流会话</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask RunPostActionsAsync(WorkflowSession session, CancellationToken cancellationToken)
    {
        var instance = session.Instance;
        // 第一步：启动这个波次登记的子流程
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

        // 第二步：本实例到了终态而且是子流程，把状态、变量与故障交给父节点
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
                // 读不出子实例：停止级联，留下日志，剩下的子实例要另外取消
                if (!children.TryGetValue(out var list))
                {
                    LogCascadeFailed(_logger, instance.Id, children.Error!.Code);
                    break;
                }

                var open = list.Where(static child => !child.IsFinal).Select(static child => child.Id).ToList();
                // 只处理还没结束的子实例，动作与本实例一致：取消或终止
                if (open.Count > 0)
                {
                    var ended = cascade == WorkflowInstanceStatus.Canceled
                        ? await CancelAsync(open, instance.CancellationReason, cancellationToken).ConfigureAwait(false)
                        : await TerminateAsync(open, instance.CancellationReason, cancellationToken).ConfigureAwait(false);
                    // 没能结束的子实例（如等锁超时）逐个记下，它们还在运行
                    for (var index = 0; index < ended.Count; index++)
                    {
                        if (ended[index].IsFailure)
                        {
                            LogCascadeFailed(_logger, open[index], ended[index].Error!.Code);
                        }
                    }
                }

                // 这一页没满：已经是最后一页
                if (list.Count < WorkflowInstanceQuery.MaxTake)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// 把子实例的结局回调给父实例
    /// </summary>
    /// <remarks>
    /// 等锁超时重试几次，仍等不到就存成父实例上的书签，由轮询送达（ADR-0395）
    /// </remarks>
    /// <param name="parentInstanceId">父实例 ID</param>
    /// <param name="parentNodeInstanceId">启动子流程的节点实例 ID，是子流程书签的键</param>
    /// <param name="inputs">回调父节点的输入：子实例的 ID、状态、变量与故障</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask NotifyParentAsync(string parentInstanceId, string parentNodeInstanceId, JsonObject inputs, CancellationToken cancellationToken)
    {
        // 锁外先看一眼：父节点已经结束（不等待的子流程、父实例已取消）就不必去取父实例的锁
        // 看节点实例而不看书签：父节点每收一个回调就先删旧书签再存新的，锁外正好看在两步之间会误以为没人等
        var found = await _instances.FindNodeInstanceAsync(Tenant, parentNodeInstanceId, cancellationToken).ConfigureAwait(false);
        // 读失败不在这里放弃：照常去锁内处理，仍读不出由那边记日志
        if (found.TryGetValue(out var peeked) && (!peeked.TryGetValue(out var parentNode) || parentNode.EndedAt is not null))
        {
            return;
        }

        // 父实例可能正被别人锁住，等一会儿再试
        for (var attempt = 1; attempt <= ParentNotifyAttempts; attempt++)
        {
            var notified = await ChildEndedAsync(parentInstanceId, parentNodeInstanceId, inputs, cancellationToken).ConfigureAwait(false);
            // 除了等锁超时，其他结果重试也不会变
            if (notified.IsSuccess || notified.Error!.Code != WorkflowErrors.LockTimeout)
            {
                // 父节点已不再等待或父实例已结束不记日志，其他失败才记
                if (notified.IsFailure && notified.Error!.Code is not (WorkflowErrors.BookmarkNotFound or WorkflowErrors.BookmarkNotResumable))
                {
                    LogParentNotifyFailed(_logger, parentInstanceId, notified.Error.Code);
                }

                return;
            }

            // 每次比上一次多等 100 毫秒
            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), _clock, cancellationToken).ConfigureAwait(false);
        }

        // 几次都没等到锁：子实例只通知这一次，存下来由轮询补送
        await SaveChildCallbackAsync(parentInstanceId, parentNodeInstanceId, inputs, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 把没能当场送达的子流程回调存成父实例上的书签
    /// </summary>
    /// <remarks>
    /// 不取父实例的锁：新书签是单独的一条，不改别人正在改的状态；写入在子实例的事务里，与它的终态一起提交
    /// </remarks>
    /// <param name="parentInstanceId">父实例 ID</param>
    /// <param name="parentNodeInstanceId">启动子流程的节点实例 ID</param>
    /// <param name="inputs">回调父节点的输入：子实例的 ID、状态、变量与故障</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask SaveChildCallbackAsync(string parentInstanceId, string parentNodeInstanceId, JsonObject inputs, CancellationToken cancellationToken)
    {
        var found = await _instances.FindNodeInstanceAsync(Tenant, parentNodeInstanceId, cancellationToken).ConfigureAwait(false);
        // 读存储失败：连父节点都看不到，书签也写不成，留下日志供排查
        if (!found.TryGetValue(out var maybe))
        {
            LogParentNotifyFailed(_logger, parentInstanceId, found.Error!.Code);
            return;
        }

        // 等锁期间父节点可能已经结束：没有人等，不留书签
        if (!maybe.TryGetValue(out var parentNode) || parentNode.EndedAt is not null)
        {
            return;
        }

        // 与实例级超时一样不归某个节点实例：节点实例 ID 填父实例 ID，要恢复的节点实例记在键里
        // 没升级的节点不认得这个种类，因对不上节点实例而原样留着，不会拿空输入去恢复父节点
        var now = _clock.GetUtcNow();
        var saved = await _bookmarks.SaveAsync(Tenant, [new WorkflowBookmark
        {
            Id = WorkflowIdentifiers.NewId(),
            InstanceId = parentInstanceId,
            NodeId = parentNode.NodeId,
            NodeInstanceId = parentInstanceId,
            Kind = BookmarkKinds.ChildCallback,
            Key = parentNodeInstanceId,
            Payload = WorkflowJson.CloneObject(inputs),
            DueAt = now,
            CreatedAt = now,
            TenantId = Tenant,
        }], cancellationToken).ConfigureAwait(false);
        // 存不下来：这次回调就丢了，留下日志供排查
        if (saved.IsFailure)
        {
            LogParentNotifyFailed(_logger, parentInstanceId, saved.Error!.Code);
            return;
        }

        LogChildCallbackSaved(_logger, parentInstanceId);
    }

    /// <summary>
    /// 送达存下来的子流程回调（在父实例锁内）
    /// </summary>
    /// <param name="session">父实例的会话</param>
    /// <param name="bookmark">存下回调的书签</param>
    /// <returns>总是成功；没有人等它时只消费书签</returns>
    private async ValueTask<Result> DeliverChildCallbackAsync(WorkflowSession session, WorkflowBookmark bookmark)
    {
        // 先消费再收下：收下时波次可能让实例结束，那时书签已不在
        session.RemoveBookmark(bookmark.Id);
        // 键是父节点实例 ID，存的时候总带着；没有键就不知道是谁在等，只消费书签
        if (bookmark.Key is { } parentNodeInstanceId)
        {
            // 失败只有父节点不再等待、父实例已结束或故障这几种：与当场回调一样丢掉，书签照样消费
            await ChildEndedCoreAsync(session, parentNodeInstanceId, bookmark.Payload).ConfigureAwait(false);
        }

        return Result.Success();
    }

    /// <summary>
    /// 父实例收下一个子实例的结局
    /// </summary>
    /// <param name="parentInstanceId">父实例 ID</param>
    /// <param name="parentNodeInstanceId">启动子流程的节点实例 ID</param>
    /// <param name="inputs">回调输入：子实例的 ID、状态、变量与故障</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>收下后的父实例；父节点不再等待、父实例已结束或等锁超时时为错误</returns>
    internal ValueTask<Result<WorkflowInstance>> ChildEndedAsync(string parentInstanceId, string parentNodeInstanceId, JsonObject inputs, CancellationToken cancellationToken)
        => _scope.RunAsync<WorkflowEngine, WorkflowInstance>(true, "workflow.resume", () => RunLockedAsync(parentInstanceId, session => ChildEndedCoreAsync(session, parentNodeInstanceId, inputs), cancellationToken), engine => engine.ChildEndedAsync(parentInstanceId, parentNodeInstanceId, inputs, cancellationToken), cancellationToken);

    /// <summary>
    /// 父实例收下一个子实例的结局（在父实例锁内）
    /// </summary>
    /// <param name="session">父实例的会话</param>
    /// <param name="nodeInstanceId">启动子流程的节点实例 ID</param>
    /// <param name="inputs">回调输入：子实例的 ID、状态、变量与故障</param>
    /// <returns>成功；父节点不再等待或父实例已结束时为错误</returns>
    private async ValueTask<Result> ChildEndedCoreAsync(WorkflowSession session, string nodeInstanceId, JsonObject inputs)
    {
        // 书签在锁内按节点取：ForEach 每收一个回调就换一个书签，拿着锁外看到的那个会错过刚换上的
        var nodeInstance = session.NodeInstance(nodeInstanceId);
        var bookmark = session.ChildCallbackBookmark(nodeInstanceId);
        // 父节点已经结束，或这是重试之前那一轮启动的子实例：没有人等它
        if (nodeInstance is null || bookmark is null || inputs[ChildInstanceIdInput] is not JsonValue child
            || !WorkflowSession.ChildInstanceIds(nodeInstance).Contains(WorkflowValues.AsString(child), StringComparer.Ordinal))
        {
            return BookmarkNotFound(nodeInstanceId);
        }

        // 父实例挂起中：子实例只通知这一次，先记进节点状态，恢复实例时再送达
        if (session.Instance.Status == WorkflowInstanceStatus.Suspended)
        {
            session.DeferChildCallback(nodeInstance, inputs);
            return Result.Success();
        }

        // 父实例已结束或故障：不再推进
        if (session.Instance.Status != WorkflowInstanceStatus.Running)
        {
            return Error.Conflict(WorkflowErrors.BookmarkNotResumable, WorkflowMessages.BookmarkNotResumable, MessageArguments.Of(("id", bookmark.Id)));
        }

        await ContinueWithChildAsync(session, nodeInstance, bookmark, inputs).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// 消费子流程书签，带着子实例的结局恢复父节点
    /// </summary>
    /// <param name="session">父实例的会话，实例在运行中</param>
    /// <param name="nodeInstance">启动子流程的节点实例</param>
    /// <param name="bookmark">它正在等的子流程书签</param>
    /// <param name="inputs">回调输入：子实例的 ID、状态、变量与故障</param>
    private async ValueTask ContinueWithChildAsync(WorkflowSession session, WorkflowNodeInstance nodeInstance, WorkflowBookmark bookmark, JsonObject inputs)
    {
        session.RemoveBookmark(bookmark.Id);
        // 定义里已经没有这个节点：书签是孤儿，只消费不执行
        if (session.Graph.Node(nodeInstance.NodeId) is { } node)
        {
            session.Queue.Enqueue(new WorkItem(WorkItemKind.Resume, node, nodeInstance, bookmark, inputs));
        }

        await RunBurstAsync(session).ConfigureAwait(false);
    }

    /// <summary>
    /// 波次
    /// </summary>
    /// <remarks>
    /// 在锁内逐个执行队列里的节点直到队列空或实例不再运行，然后收尾；故障要求了补偿就在收尾后补偿
    /// </remarks>
    /// <param name="session">工作流会话</param>
    private async ValueTask RunBurstAsync(WorkflowSession session)
    {
        // 一项一项执行：节点完成时把后继节点入队，挂起时不入队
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

        // 队列空了或实例不再运行：判断实例是完成、故障还是继续等待
        FinalizeBurst(session);
        // 故障且定义要求补偿：先清标记再做，只补偿一次
        if (session.CompensationRequested)
        {
            session.CompensationRequested = false;
            await CompensateAsync(session, null).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 执行一项工作
    /// </summary>
    /// <param name="session">工作流会话</param>
    /// <param name="item">要执行的节点与执行方式：首次、恢复或重试</param>
    private async ValueTask ExecuteNodeAsync(WorkflowSession session, WorkItem item)
    {
        var node = item.Node;
        WorkflowNodeInstance nodeInstance;
        // 第一步：按执行方式准备节点实例
        switch (item.Kind)
        {
            // 首次到达：新建节点实例
            case WorkItemKind.Fresh:
                nodeInstance = session.AddNodeInstance(node);
                break;
            // 从书签恢复：挂起 → 运行中，沿用原来的节点实例，记下恢复输入
            case WorkItemKind.Resume:
                nodeInstance = item.NodeInstance!;
                nodeInstance.Status = WorkflowNodeInstanceStatus.Running;
                nodeInstance.Inputs = WorkflowJson.CloneObject(item.Inputs);
                session.Touch(nodeInstance);
                break;
            // 重试：故障 → 运行中，尝试次数加一，清掉上一轮的故障、子流程记录与书签
            default:
                nodeInstance = item.NodeInstance!;
                nodeInstance.Status = WorkflowNodeInstanceStatus.Running;
                nodeInstance.Attempt++;
                nodeInstance.Fault = null;
                nodeInstance.EndedAt = null;
                nodeInstance.State.Remove(WorkflowSession.ChildInstanceIdsKey);
                nodeInstance.State.Remove(WorkflowSession.DeferredChildCallbacksKey);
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

        // 第二步：执行活动
        var result = await _executor.RunAsync(session, node, nodeInstance, item.Bookmark, item.Inputs).ConfigureAwait(false);
        // 活动失败：按重试、继续出错、实例故障的顺序处理
        if (!result.TryGetValue(out var outcome))
        {
            HandleFault(session, node, nodeInstance, result.Error!);
            return;
        }

        // 第三步：按活动的结果推进
        switch (outcome.Kind)
        {
            case ActivityOutcomeKind.Completed:
            case ActivityOutcomeKind.EndInstance:
                // 输出映射求值失败或变量超限：按节点故障处理
                if (CompleteNode(session, node, nodeInstance, outcome) is { } mappingError)
                {
                    HandleFault(session, node, nodeInstance, mappingError);
                    return;
                }

                // 结束活动：记下结果标签，丢掉还没执行的节点，由波次收尾完成实例
                if (outcome.Kind == ActivityOutcomeKind.EndInstance)
                {
                    session.Instance.Outcome = outcome.Label ?? session.Instance.Outcome;
                    session.EndRequested = true;
                    session.Queue.Clear();
                    return;
                }

                // 普通完成：沿出边走向后继节点
                FlowOutgoing(session, node, outcome.Label);
                return;
            // 终止活动：实例 → 已终止，由波次收尾清理
            case ActivityOutcomeKind.Terminated:
                // 输出映射失败只是不写变量，不妨碍终止：流程已经决定到此为止
                CompleteNode(session, node, nodeInstance, outcome);
                session.Instance.Status = WorkflowInstanceStatus.Terminated;
                session.Instance.CancellationReason = outcome.Reason;
                session.Queue.Clear();
                return;
            // 活动要等待：建书签，等恢复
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
    /// 记输出与结果标签、合并变量、套用输出映射、登记子流程、清掉剩余书签。输出映射求值失败、合并之后变量超过上限时都放回写入之前的值、不留输出，返回错误（ADR-0182）
    /// </remarks>
    /// <param name="session">工作流会话</param>
    /// <param name="node">流程节点</param>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="outcome">活动的结果</param>
    /// <returns>没有问题为 <see langword="null"/>；否则为节点应当故障的错误</returns>
    private Error? CompleteNode(WorkflowSession session, WorkflowNode node, WorkflowNodeInstance nodeInstance, ActivityOutcome outcome)
    {
        nodeInstance.Status = WorkflowNodeInstanceStatus.Completed;
        nodeInstance.EndedAt = session.Now;
        var outputs = WorkflowJson.CloneObject(outcome.Outputs);
        // 结果标签也放进输出，输出映射能读到
        if (outcome.Label is not null)
        {
            outputs[UserTaskPayloadKeys.Outcome] = outcome.Label;
        }

        nodeInstance.Outputs = outputs;
        // 先记下将被覆盖的变量，映射失败或超限时放回
        var previous = CaptureVariables(session.Instance.Variables, outcome.Outputs, node.OutputMappings);
        session.Variables.Merge(outcome.Outputs);
        if (node.OutputMappings is { Count: > 0 } mappings)
        {
            // 输出映射：以本节点输出为 outputs 求值，写进实例变量
            var scope = new ExpressionScope(session.Instance.Variables, _clock).With(OutputsScopeName, WorkflowJson.CloneObject(outputs));
            foreach (var (variable, expression) in mappings)
            {
                var evaluated = _evaluator.Evaluate(expression, scope);
                // 映射求值失败：返回错误，前面已写的变量一并放回，重试时从写入之前的值算起
                if (!evaluated.TryGetValue(out var value))
                {
                    RestoreVariables(session.Instance.Variables, previous);
                    nodeInstance.Outputs = [];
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

        // 输出已确认可用：登记子流程、删掉节点的全部书签、发布完成事件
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
    /// <param name="session">工作流会话</param>
    /// <param name="node">流程节点</param>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="outcome">活动的结果</param>
    /// <param name="resumed">从书签恢复后再次挂起为真，首次或重试后挂起为假</param>
    /// <returns>没有问题为 <see langword="null"/>；否则为节点应当故障的错误</returns>
    private Error? SuspendNode(WorkflowSession session, WorkflowNode node, WorkflowNodeInstance nodeInstance, ActivityOutcome outcome, bool resumed)
    {
        nodeInstance.Status = WorkflowNodeInstanceStatus.Suspended;
        var previous = CaptureVariables(session.Instance.Variables, outcome.Outputs, null);
        session.Variables.Merge(outcome.Outputs);
        // 变量超限：放回写入之前的值，节点随后按故障处理
        if (WorkflowVariableLimit.Check(session.Instance.Variables, _options, input: false) is { } tooLarge)
        {
            RestoreVariables(session.Instance.Variables, previous);
            return tooLarge;
        }

        session.ScheduleChildren(nodeInstance, outcome.Children);
        session.Touch(nodeInstance);
        // 按活动的要求逐个建书签，等待中的节点靠它们恢复
        foreach (var request in outcome.Bookmarks)
        {
            var bookmark = session.AddBookmark(nodeInstance, request);
            // 用户任务：通知指派人有新任务
            if (string.Equals(bookmark.Kind, BookmarkKinds.UserTask, StringComparison.Ordinal))
            {
                PublishTaskCreated(session, nodeInstance, bookmark);
            }
            else if (string.Equals(bookmark.Kind, BookmarkKinds.External, StringComparison.Ordinal) && !resumed)
            {
                // 外部任务只在首次挂起时通知；锁到期后重新挂起的不是新任务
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
    /// <param name="variables">实例变量</param>
    /// <param name="outputs">节点输出；为 <see langword="null"/> 时没有</param>
    /// <param name="mappings">输出映射，变量名到表达式；为 <see langword="null"/> 时没有</param>
    /// <returns>每个将被覆盖的变量原来的情况</returns>
    private static List<(string Name, bool Existed, JsonNode? Value)> CaptureVariables(JsonObject variables, JsonObject? outputs, IReadOnlyDictionary<string, string>? mappings)
    {
        var captured = new List<(string Name, bool Existed, JsonNode? Value)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in (outputs?.Select(static pair => pair.Key) ?? []).Concat(mappings?.Keys ?? []))
        {
            // 同一个名字只记一次：两处都会写时也只有一个原值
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
    /// <param name="variables">实例变量</param>
    /// <param name="captured">写入之前记下的变量</param>
    private static void RestoreVariables(JsonObject variables, List<(string Name, bool Existed, JsonNode? Value)> captured)
    {
        foreach (var (name, existed, value) in captured)
        {
            // 原来有的放回旧值，原来没有的删掉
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
    /// <param name="session">工作流会话</param>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="bookmark">书签</param>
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
    /// <param name="session">工作流会话</param>
    /// <param name="node">流程节点</param>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="error">节点失败的错误</param>
    private void HandleFault(WorkflowSession session, WorkflowNode node, WorkflowNodeInstance nodeInstance, Error error)
    {
        // 节点 → 已故障，先记下原因
        nodeInstance.Fault = WorkflowFault.From(error);
        nodeInstance.Status = WorkflowNodeInstanceStatus.Faulted;
        session.Touch(nodeInstance);
        // 还能重试：建一个到期后重新执行的书签，实例保持运行中
        if (node.RetryPolicy is { } policy && policy.CanRetry(nodeInstance.Attempt))
        {
            session.AddBookmark(nodeInstance, new BookmarkRequest { Kind = BookmarkKinds.Retry, DueAt = session.Now + policy.DelayAfter(nodeInstance.Attempt) });
            session.Publish(WorkflowTopics.NodeFaulted, session.EventData(nodeInstance) with { WillRetry = true });
            return;
        }

        session.Publish(WorkflowTopics.NodeFaulted, session.EventData(nodeInstance) with { WillRetry = false });
        // 不能重试但允许继续：故障记进变量 lastError，沿结果为 error 的出边往下走
        if (node.ContinueOnError)
        {
            nodeInstance.EndedAt = session.Now;
            session.RemoveBookmarksOf(nodeInstance.Id);
            // 表达式照旧读 code 与 message（message 是按进程默认区域渲染的文本）；展示用 messageKey 与 arguments 按调用方的区域渲染
            session.Variables.Set(LastErrorVariable, WorkflowJson.SerializeFault(WorkflowFault.From(error)));
            FlowOutgoing(session, node, ErrorOutcome);
            return;
        }

        // 都不行：整个实例故障
        FaultInstance(session, error, node.Id, nodeInstance.Id);
    }

    /// <summary>
    /// 实例故障
    /// </summary>
    /// <remarks>
    /// 记录故障与位置，清空队列，发事件，通知父实例；定义要求故障补偿时记下，波次结束后补偿
    /// </remarks>
    /// <param name="session">工作流会话</param>
    /// <param name="error">故障的错误</param>
    /// <param name="nodeId">出错的节点 ID；引擎级故障为 <see langword="null"/></param>
    /// <param name="nodeInstanceId">出错的节点实例 ID，重试从它开始；为 <see langword="null"/> 时不能重试</param>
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
    /// <param name="session">工作流会话</param>
    /// <param name="node">流程节点</param>
    /// <param name="label">节点的结果标签；为 <see langword="null"/> 时没有</param>
    private void FlowOutgoing(WorkflowSession session, WorkflowNode node, string? label)
    {
        // 结果标签写进实例变量 outcome：后继的决策节点也能按上一节点的结果选边；没有标签的节点不覆盖
        if (label is not null)
        {
            session.Variables.Set(UserTaskPayloadKeys.Outcome, JsonValue.Create(label));
        }

        var outgoing = _registry.Find(node.ActivityType).Map(static definition => definition.Outgoing).ValueOr(ActivityOutgoing.AllMatched);
        // 这种活动不往后流出
        if (outgoing == ActivityOutgoing.None)
        {
            return;
        }

        var transitions = session.Graph.Outgoing(node.Id);
        // 没有出边：这条分支走到头了
        if (transitions.Count == 0)
        {
            return;
        }

        // 按活动的出边方式核对条件，选出要走的转移
        var selected = WorkflowTransitionSelector.Select(node, transitions, outgoing, _evaluator, new ExpressionScope(session.Instance.Variables, _clock));
        // 没有一条能走，或条件求值失败：实例故障
        if (!selected.TryGetValue(out var chosen))
        {
            FaultInstance(session, selected.Error!, node.Id, null);
            return;
        }

        // 选中几条就走几条，多于一条即并行分支
        foreach (var transition in chosen)
        {
            // 入队时实例已故障：其余的不再走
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
    /// <param name="session">工作流会话</param>
    /// <param name="transition">要走的转移</param>
    /// <returns>已处理为真；实例已故障为假</returns>
    private static bool EnqueueTarget(WorkflowSession session, WorkflowTransition transition)
    {
        var target = session.Graph.Node(transition.TargetNodeId);
        // 定义里没有目标节点：定义有错，实例故障
        if (target is null)
        {
            FaultInstance(session, Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.InstanceNoTransition, MessageArguments.Of(("node", transition.TargetNodeId))), null, null);
            return false;
        }

        // 普通节点：到达一次就执行一次
        if (!string.Equals(target.ActivityType.Value, ActivityTypes.Join, StringComparison.Ordinal))
        {
            session.Queue.Enqueue(new WorkItem(WorkItemKind.Fresh, target));
            return true;
        }

        // 汇合节点：没写模式按等全部到齐
        var mode = target.Properties.TryGetPropertyValue(JoinActivity.ModeProperty, out var modeNode) && modeNode is JsonValue modeValue ? WorkflowValues.AsString(modeValue) : JoinActivity.WaitAll;
        var waitAny = string.Equals(mode, JoinActivity.WaitAny, StringComparison.OrdinalIgnoreCase);
        // 模式不认得：定义有错，实例故障
        if (!waitAny && !string.Equals(mode, JoinActivity.WaitAll, StringComparison.OrdinalIgnoreCase))
        {
            FaultInstance(session, ActivityFailures.UnknownValue(JoinActivity.ModeProperty, mode), target.Id, null);
            return false;
        }

        // 这一轮的第一个到达：开始计数
        if (!session.Instance.JoinStates.TryGetValue(target.Id, out var state))
        {
            state = new WorkflowJoinState();
            session.Instance.JoinStates[target.Id] = state;
        }

        // 同一条转移重复到达只算一次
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

            // 入边全部到过：这一轮结束
            if (state.Arrived.Count >= incoming)
            {
                session.Instance.JoinStates.Remove(target.Id);
            }

            return true;
        }

        // WaitAll：全部到齐才执行汇合节点并清掉计数，没到齐就继续等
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
    /// <param name="session">工作流会话</param>
    private static void FinalizeBurst(WorkflowSession session)
    {
        var instance = session.Instance;
        // 执行到结束活动：不等别的分支，作废它们，实例 → 已完成
        if (instance.Status == WorkflowInstanceStatus.Running && session.EndRequested)
        {
            session.CancelOpenNodeInstances();
            session.RemoveAllBookmarks();
            instance.JoinStates.Clear();
            Complete(session);
            session.CascadeToChildren = WorkflowInstanceStatus.Terminated;
            return;
        }

        // 没有活动在等待：要么走完了，要么卡住了
        if (instance.Status == WorkflowInstanceStatus.Running && !session.HasActivityBookmarks)
        {
            // 汇合还没到齐，又没有别的分支会再来：永远等不到，实例故障
            if (instance.JoinStates.Count > 0)
            {
                FaultInstance(session, Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.InstanceJoinDead, MessageArguments.Of(("id", instance.Id))), null, null);
                return;
            }

            // 正常走完：只剩实例级超时书签，删掉，实例 → 已完成
            session.RemoveAllBookmarks();
            Complete(session);
            return;
        }

        // 终止活动只改了状态：在这里补齐结束时刻、清理与通知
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
    /// <param name="session">工作流会话</param>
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
    /// <param name="session">工作流会话</param>
    /// <param name="status">要进入的终态：已取消或已终止</param>
    /// <param name="reason">取消或终止的原因；为 <see langword="null"/> 时没有</param>
    /// <returns>总是成功；实例已经结束时什么也不做</returns>
    private async ValueTask<Result> FinishForciblyAsync(WorkflowSession session, WorkflowInstanceStatus status, string? reason)
    {
        var instance = session.Instance;
        // 已经结束：不改状态，也不重复发事件
        if (instance.Status is WorkflowInstanceStatus.Completed or WorkflowInstanceStatus.Canceled or WorkflowInstanceStatus.Terminated)
        {
            return Result.Success();
        }

        // 运行中、已挂起或已故障 → 已取消或已终止
        instance.Status = status;
        instance.CancellationReason = reason;
        instance.EndedAt = session.Now;
        session.CancelOpenNodeInstances();
        session.RemoveAllBookmarks();
        // 终止不补偿，只有取消且定义启用补偿时才做
        if (status == WorkflowInstanceStatus.Canceled && session.Definition.EnableCompensation)
        {
            await CompensateAsync(session, null).ConfigureAwait(false);
        }

        // 发布事件；通知父实例与级联子实例先记下，交还锁之后再做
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
    /// <param name="session">工作流会话</param>
    /// <param name="nodeIds">只补偿这些节点；为 <see langword="null"/> 时补偿全部</param>
    /// <returns>补偿成功的节点实例 ID，按补偿的次序</returns>
    private async ValueTask<IReadOnlyList<string>> CompensateAsync(WorkflowSession session, IReadOnlyList<string>? nodeIds)
    {
        var compensated = new List<string>();
        // 从后往前：后做的先撤销
        foreach (var nodeInstance in session.NodeInstances.Reverse())
        {
            // 没有完成过、已经补偿过或不在指定范围里的跳过
            if (nodeInstance.Status != WorkflowNodeInstanceStatus.Completed || (nodeIds is not null && !nodeIds.Contains(nodeInstance.NodeId, StringComparer.Ordinal)))
            {
                continue;
            }

            var node = session.Graph.Node(nodeInstance.NodeId);
            // 定义里已没有这个节点：不知道怎么补偿
            if (node is null)
            {
                continue;
            }

            var result = await _executor.CompensateAsync(session, node, nodeInstance).ConfigureAwait(false);
            // 补偿失败：记日志，继续补偿前面的节点
            if (result.IsFailure)
            {
                LogCompensationFailed(_logger, session.Instance.Id, nodeInstance.Id, result.Error!.Code);
                continue;
            }

            // 已完成 → 已补偿，不会再补偿第二次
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
    /// <param name="request">启动请求</param>
    /// <param name="definition">流程定义</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>实例与它是不是新建的；已有未结束的实例且策略不允许重复时为错误</returns>
    private async ValueTask<Result<(WorkflowInstance Instance, bool Created)>> CreateInstanceAsync(WorkflowStartRequest request, WorkflowDefinition definition, CancellationToken cancellationToken)
    {
        // 没有关联 ID 或允许重复：不必查重，也不取锁
        if (request.CorrelationId is not { Length: > 0 } correlation || request.ReusePolicy == WorkflowReusePolicy.AllowDuplicate)
        {
            return await SaveNewInstanceAsync(request, definition, cancellationToken).ConfigureAwait(false);
        }

        // 先锁住这一组分区、定义名与关联 ID，再查重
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
            // 已有未结束的实例：按策略返回它，或报冲突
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
    /// <param name="request">启动请求</param>
    /// <param name="definition">流程定义</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>新实例，<c>Created</c> 总是为真；必填变量缺失、变量超限或写入失败时为错误</returns>
    private async ValueTask<Result<(WorkflowInstance Instance, bool Created)>> SaveNewInstanceAsync(WorkflowStartRequest request, WorkflowDefinition definition, CancellationToken cancellationToken)
    {
        // 变量：声明的缺省补默认值，必填缺失即失败
        var variables = WorkflowJson.CloneObject(request.Variables);
        foreach (var declared in definition.Variables)
        {
            // 调用方给了值：不用默认值
            if (variables.ContainsKey(declared.Name))
            {
                continue;
            }

            // 有默认值就用默认值；没有默认值又必填才算缺失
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

        // 请求带了实例 ID 就用它（子流程由父实例预先定好），没带就新生成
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
    /// <param name="tenantId">分区：租户 ID，为 <see langword="null"/> 表示平台</param>
    /// <param name="name">定义名</param>
    /// <param name="correlation">关联 ID</param>
    /// <returns>锁键</returns>
    private static string ReuseLockKey(string? tenantId, WorkflowName name, string correlation)
        => "start." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(tenantId, "\n", name.Value, "\n", correlation))));

    /// <summary>
    /// 找请求指向的已发布定义
    /// </summary>
    /// <remarks>
    /// 只在调用方的分区里找：按 ID 指向别的分区的定义、按名字只有别的分区有的定义，都按不存在处理（<c>WORKFLOW_NOTFOUND_001</c>），不暴露别的分区有什么定义
    /// </remarks>
    /// <param name="request">启动请求</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已发布的定义；没指定定义、定义不存在或没有发布时为错误</returns>
    private async ValueTask<Result<WorkflowDefinition>> FindPublishedDefinitionAsync(WorkflowStartRequest request, CancellationToken cancellationToken)
    {
        Result<Maybe<WorkflowDefinition>> found;
        string name;
        // 给了定义 ID 就以它为准，忽略名字与版本
        if (!string.IsNullOrWhiteSpace(request.DefinitionId))
        {
            name = request.DefinitionId;
            found = await _definitions.FindAsync(Tenant, request.DefinitionId, cancellationToken).ConfigureAwait(false);
        }
        else if (request.Name is { } workflowName)
        {
            // 给了名字：按版本号找，没给版本取最新已发布的
            name = workflowName.Value;
            found = await WorkflowDefinitionNamespace.FindPublishedAsync(_definitions, Tenant, workflowName, request.Version, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // 两样都没给：不知道启动哪个定义
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.DefinitionNotFound, MessageArguments.Of(("name", string.Empty)));
        }

        if (!found.TryGetValue(out var maybe))
        {
            return found.Error!;
        }

        // 不存在，或存在但没有发布：对调用方是同一个错误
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

        // 关联 ID 与发起人同样先核对，不合法的不进存储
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
        // 与列实例同样的核对，但不看分页与排序
        if (CorrelationsInvalid(query) is { } invalid)
        {
            return ValueTask.FromResult<Result<long>>(invalid);
        }

        if (StarterInvalid(query.StarterId) is { } starterInvalid)
        {
            return ValueTask.FromResult<Result<long>>(starterInvalid);
        }

        // 空集合不匹配任何实例：不进存储直接为 0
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
    /// <param name="correlationId">关联 ID；为 <see langword="null"/> 时没有</param>
    /// <returns>校验错误；合法为 <see langword="null"/></returns>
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
    /// <param name="starterId">发起人的用户 ID；为 <see langword="null"/> 时没有</param>
    /// <returns>校验错误；合法为 <see langword="null"/></returns>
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
    /// <param name="query">实例查询</param>
    /// <returns>校验错误；合法为 <see langword="null"/></returns>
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
            // 先确认实例在调用方的分区里，不在的按不存在处理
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

            // 只返回摘要，不暴露书签的载荷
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
    /// <param name="instance">流程实例</param>
    /// <returns>带实例当前状态的冲突错误</returns>
    private static Error StatusConflict(WorkflowInstance instance)
        => WorkflowStatusConflicts.Of(instance);

    /// <summary>
    /// 书签不存在
    /// </summary>
    /// <param name="id">书签 ID</param>
    /// <returns>找不到书签的错误</returns>
    private static Error BookmarkNotFound(string id)
        => Error.NotFound(WorkflowErrors.BookmarkNotFound, WorkflowMessages.BookmarkNotFound, MessageArguments.Of(("id", id)));

    /// <summary>
    /// 是否只能经所属服务消费的书签种类
    /// </summary>
    /// <remarks>
    /// 用户任务（任务服务校验指派人）与外部任务（外部任务服务校验持锁的工作者）
    /// </remarks>
    /// <param name="kind">书签种类</param>
    /// <returns>只能经所属服务消费为真</returns>
    private static bool IsServiceOwned(string kind)
        => string.Equals(kind, BookmarkKinds.UserTask, StringComparison.Ordinal) || string.Equals(kind, BookmarkKinds.External, StringComparison.Ordinal);

    /// <summary>
    /// 信号恢复失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="signal">信号名</param>
    /// <param name="bookmarkId">恢复失败的书签 ID</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Resuming bookmark '{BookmarkId}' for signal '{Signal}' failed with '{ErrorCode}'.")]
    private static partial void LogSignalFailed(ILogger logger, string signal, string bookmarkId, string errorCode);

    /// <summary>
    /// 信号启动失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="signal">信号名</param>
    /// <param name="definitionId">启动失败的定义 ID</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Starting definition '{DefinitionId}' for signal '{Signal}' failed with '{ErrorCode}'.")]
    private static partial void LogSignalStartFailed(ILogger logger, string signal, string definitionId, string errorCode);

    /// <summary>
    /// 通知父实例失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="parentInstanceId">父实例 ID</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Notifying parent instance '{ParentInstanceId}' failed with '{ErrorCode}'.")]
    private static partial void LogParentNotifyFailed(ILogger logger, string parentInstanceId, string errorCode);

    /// <summary>
    /// 父实例的锁几次都等不到，子流程回调存成了书签
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="parentInstanceId">父实例 ID</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Parent instance '{ParentInstanceId}' stayed locked; its child workflow callback was saved and will be delivered by the bookmark poller.")]
    private static partial void LogChildCallbackSaved(ILogger logger, string parentInstanceId);

    /// <summary>
    /// 父实例取消或终止时没能一并结束子实例
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="instanceId">读不出子实例的父实例 ID，或没能结束的子实例 ID</param>
    /// <param name="errorCode">失败的错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Cascading the end of a parent workflow stopped at instance '{InstanceId}' with '{ErrorCode}'; child instances may still be running.")]
    private static partial void LogCascadeFailed(ILogger logger, string instanceId, string errorCode);

    /// <summary>
    /// 书签指向的节点或节点实例不存在
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="bookmarkId">书签 ID</param>
    /// <param name="kind">书签种类</param>
    /// <param name="instanceId">实例 ID</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Bookmark '{BookmarkId}' of kind '{Kind}' points to a node that instance '{InstanceId}' does not have; it was left in place.")]
    private static partial void LogBookmarkOrphaned(ILogger logger, string bookmarkId, string kind, string instanceId);

    /// <summary>
    /// 补偿失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="nodeInstanceId">补偿失败的节点实例 ID</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Compensating node instance '{NodeInstanceId}' of instance '{InstanceId}' failed with '{ErrorCode}'.")]
    private static partial void LogCompensationFailed(ILogger logger, string instanceId, string nodeInstanceId, string errorCode);
}
