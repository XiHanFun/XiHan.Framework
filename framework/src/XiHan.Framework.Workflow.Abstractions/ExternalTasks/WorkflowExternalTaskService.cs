// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Events;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Storage;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.ExternalTasks;

/// <summary>
/// 外部任务服务（RFC-0021）
/// </summary>
/// <remarks>
/// 领取在实例锁内把锁写进 <c>External</c> 书签载荷并把书签 <c>DueAt</c> 设为锁到期时刻（到期由轮询恢复、活动原样重新挂起即自动解锁）；完成与无重试的失败先在锁内校验工作者持锁，交还锁后经引擎消费书签（引擎复用本作用域空闲的锁）；带重试的失败与延长锁只改书签。作用域服务：每个操作在调用方的事务里执行（没有可加入的事务时自己开一次调用），只读写调用方租户的分区
/// </remarks>
internal sealed class WorkflowExternalTaskService : IWorkflowExternalTaskService
{
    /// <summary>
    /// 引擎
    /// </summary>
    private readonly WorkflowEngine _engine;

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
    /// 本次调用的上下文访问器
    /// </summary>
    private readonly WorkflowScope _scope;

    /// <summary>
    /// 创建（作用域服务）
    /// </summary>
    /// <param name="engine">引擎</param>
    /// <param name="instances">实例存储</param>
    /// <param name="bookmarks">书签存储</param>
    /// <param name="clock">时钟</param>
    /// <param name="services">服务提供者</param>
    /// <param name="loggerFactory">日志工厂</param>
    public WorkflowExternalTaskService(WorkflowEngine engine, IWorkflowInstanceStore instances, IWorkflowBookmarkStore bookmarks, TimeProvider clock, IServiceProvider services, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _bookmarks = bookmarks ?? throw new ArgumentNullException(nameof(bookmarks));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _events = new WorkflowEventPublisher(services, loggerFactory.CreateLogger<WorkflowExternalTaskService>());
        _scope = services.GetRequiredService<WorkflowScope>();
    }

    /// <summary>
    /// 调用方的分区：调用的租户，空为平台
    /// </summary>
    private string? Tenant => _scope.TenantId;

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<ExternalTask>>> FetchAsync(string topic, string workerId, TimeSpan lockDuration, int maxTasks, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);
        return _scope.RunAsync<IWorkflowExternalTaskService, IReadOnlyList<ExternalTask>>(true, "workflow.external.fetch", () => FetchCoreAsync(topic, workerId, lockDuration, maxTasks, cancellationToken), service => service.FetchAsync(topic, workerId, lockDuration, maxTasks, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 领取（在事务里）
    /// </summary>
    /// <param name="topic">主题</param>
    /// <param name="workerId">工作者标识</param>
    /// <param name="lockDuration">锁的时长，必须为正</param>
    /// <param name="maxTasks">最多领取几条</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>领到并已上锁的任务；入参不合法或存储失败为错误</returns>
    private async ValueTask<Result<IReadOnlyList<ExternalTask>>> FetchCoreAsync(string topic, string workerId, TimeSpan lockDuration, int maxTasks, CancellationToken cancellationToken)
    {
        // 锁时长与条数不合法是调用方可以改正的输入：不查存储，直接返回校验错误
        if (lockDuration <= TimeSpan.Zero)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.ExternalTaskLockDurationInvalid);
        }

        if (maxTasks is < 1 or > IWorkflowExternalTaskService.MaxTasksPerFetch)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.ExternalTaskMaxTasksInvalid, MessageArguments.Of(("count", maxTasks), ("max", IWorkflowExternalTaskService.MaxTasksPerFetch)));
        }

        // 调用方分区、此刻可领取（书签到期时刻为空或已过：未锁定、锁已过期或已到 notBefore）与条数都下推到存储查询，不读回该主题的全部书签；
        // 实例是否运行中、锁与 notBefore 的精确判定在锁内重读后再确认
        var now = _clock.GetUtcNow();
        var found = await _bookmarks.AvailableAsync(Tenant, BookmarkKinds.External, topic, now, maxTasks, cancellationToken).ConfigureAwait(false);
        if (!found.TryGetValue(out var candidates))
        {
            return found.Error!;
        }

        var fetched = new List<ExternalTask>();
        // 候选只是线索：逐条取实例锁、重读之后才真正领取
        foreach (var peek in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExternalTask? task = null;
            var locked = await WithLockedBookmarkAsync(peek, async (bookmark, instance) =>
            {
                // 锁内重读后仍可领取才上锁：两个工作者同时领同一条时只有先拿到实例锁的成功
                var at = _clock.GetUtcNow();
                if (!IsFetchable(bookmark, at))
                {
                    return Result.Success();
                }

                // 上锁：记下工作者与到期时刻，书签也在那时到期，工作者失联时由轮询解锁
                var until = at + lockDuration;
                bookmark.Payload[ExternalTaskPayloadKeys.LockedBy] = workerId;
                bookmark.Payload[ExternalTaskPayloadKeys.LockedUntil] = Stamp(until);
                bookmark.Payload.Remove(ExternalTaskPayloadKeys.NotBefore);
                bookmark.DueAt = until;
                var saved = await _bookmarks.SaveAsync(Tenant, [bookmark], cancellationToken).ConfigureAwait(false);
                // 没写进存储就不算领到
                if (saved.IsFailure)
                {
                    return saved;
                }

                task = View(bookmark, instance, until);
                return Result.Success();
            }, cancellationToken).ConfigureAwait(false);
            if (locked.IsFailure)
            {
                // 书签在锁内已消失或实例已不在运行中：跳过这条；存储错误则整体失败
                if (locked.Error!.Code is WorkflowErrors.BookmarkNotFound or WorkflowErrors.InstanceNotFound or WorkflowErrors.InstanceStatus)
                {
                    continue;
                }

                return locked.Error!;
            }

            // 锁内判定可领取并已写回的才交给工作者
            if (task is not null)
            {
                fetched.Add(task);
            }
        }

        return fetched;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> CompleteAsync(IReadOnlyList<ExternalTaskCompletion> completions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completions);
        return _scope.RunBatchAsync<IWorkflowExternalTaskService, WorkflowInstance>(completions.Count, "workflow.external.complete", async () =>
        {
            var results = new List<Result<WorkflowInstance>>(completions.Count);
            foreach (var completion in completions)
            {
                results.Add(await CompleteOneAsync(completion, cancellationToken).ConfigureAwait(false));
            }

            return results;
        }, service => service.CompleteAsync(completions, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> FailAsync(IReadOnlyList<ExternalTaskFailure> failures, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(failures);
        return _scope.RunBatchAsync<IWorkflowExternalTaskService>(failures.Count, "workflow.external.fail", async () =>
        {
            var results = new List<Result>(failures.Count);
            foreach (var failure in failures)
            {
                results.Add(await FailOneAsync(failure, cancellationToken).ConfigureAwait(false));
            }

            return results;
        }, service => service.FailAsync(failures, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> ExtendLockAsync(IReadOnlyList<ExternalTaskLockExtension> extensions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(extensions);
        return _scope.RunBatchAsync<IWorkflowExternalTaskService>(extensions.Count, "workflow.external.extend-lock", async () =>
        {
            var results = new List<Result>(extensions.Count);
            foreach (var extension in extensions)
            {
                results.Add(await ExtendOneAsync(extension, cancellationToken).ConfigureAwait(false));
            }

            return results;
        }, service => service.ExtendLockAsync(extensions, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 完成一项
    /// </summary>
    /// <remarks>
    /// 锁内校验工作者持锁，释放锁后经引擎以 <c>outputs</c> 恢复节点（输出合并进实例变量），再发完成事件
    /// </remarks>
    /// <param name="completion">任务 ID、工作者与输出</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例执行后的状态；任务不存在、没有持锁或恢复失败为错误</returns>
    private async ValueTask<Result<WorkflowInstance>> CompleteOneAsync(ExternalTaskCompletion completion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completion);
        // 第一步：核对工作者持锁，锁已过期或不是它的不能完成
        var verified = await VerifyLockAsync(completion.TaskId, completion.WorkerId, cancellationToken).ConfigureAwait(false);
        if (!verified.TryGetValue(out var bookmark))
        {
            return verified.Error!;
        }

        // 第二步：输出作为恢复的输入交给活动，节点完成后继续往下走
        var inputs = new JsonObject
        {
            [ExternalTaskPayloadKeys.Outputs] = WorkflowJson.CloneObject(completion.Outputs),
            [ExternalTaskPayloadKeys.WorkerId] = completion.WorkerId,
        };
        var resumed = await _engine.ResumeOwnedAsync(bookmark.Id, inputs, null, cancellationToken).ConfigureAwait(false);
        // 书签被抢先消费，或实例恢复失败：不发完成事件
        if (!resumed.TryGetValue(out var instance))
        {
            return resumed.Error!;
        }

        // 第三步：恢复成功才发完成事件
        await _events.FlushAsync([new PendingEvent(WorkflowTopics.ExternalCompleted, EventData(instance, bookmark) with { ActorId = completion.WorkerId, Payload = WorkflowJson.CloneObject(completion.Outputs) })], cancellationToken).ConfigureAwait(false);
        return instance;
    }

    /// <summary>
    /// 失败一项
    /// </summary>
    /// <remarks>
    /// 有 <c>RetryAfter</c> 时在锁内解锁、尝试次数加一、后推可领取时刻并把书签到期设到那时；没有时释放锁后经引擎以 <c>error</c> 恢复节点使其故障
    /// </remarks>
    /// <param name="failure">任务 ID、工作者、错误说明与多久后重试</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>记下失败为成功；入参不合法、任务不存在或没有持锁为错误</returns>
    private async ValueTask<Result> FailOneAsync(ExternalTaskFailure failure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(failure);
        // 给了重试等待：任务留着，等一段时间后重新可领取
        if (failure.RetryAfter is { } retryAfter)
        {
            // 等待为负：校验错误
            if (retryAfter < TimeSpan.Zero)
            {
                return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.ExternalTaskRetryAfterNegative);
            }

            var peekFound = await FindExternalBookmarkAsync(failure.TaskId, cancellationToken).ConfigureAwait(false);
            // 任务不存在，或在别的分区
            if (!peekFound.TryGetValue(out var peek))
            {
                return peekFound.Error!;
            }

            return await WithLockedBookmarkAsync(peek, async (bookmark, instance) =>
            {
                var now = _clock.GetUtcNow();
                // 锁已过期或在别的工作者手里：不能由它报告失败
                if (!HoldsLock(bookmark, failure.WorkerId, now))
                {
                    return Denied(bookmark.Id, failure.WorkerId);
                }

                // 解锁并后推：到期由轮询恢复，活动去掉 notBefore 原样重新挂起，之后任何工作者都可再领
                var notBefore = now + retryAfter;
                bookmark.Payload[ExternalTaskPayloadKeys.Attempt] = Attempt(bookmark) + 1;
                bookmark.Payload.Remove(ExternalTaskPayloadKeys.LockedBy);
                bookmark.Payload.Remove(ExternalTaskPayloadKeys.LockedUntil);
                bookmark.Payload[ExternalTaskPayloadKeys.NotBefore] = Stamp(notBefore);
                bookmark.DueAt = notBefore;
                var saved = await _bookmarks.SaveAsync(Tenant, [bookmark], cancellationToken).ConfigureAwait(false);
                if (saved.IsFailure)
                {
                    return saved;
                }

                await _events.FlushAsync([new PendingEvent(WorkflowTopics.ExternalFailed, EventData(instance, bookmark) with { ActorId = failure.WorkerId, Reason = failure.Error, WillRetry = true })], cancellationToken).ConfigureAwait(false);
                return Result.Success();
            }, cancellationToken).ConfigureAwait(false);
        }

        // 没给重试等待：交给节点自己的重试策略，先核对工作者持锁
        var verified = await VerifyLockAsync(failure.TaskId, failure.WorkerId, cancellationToken).ConfigureAwait(false);
        // 任务不存在，或它没有持锁
        if (!verified.TryGetValue(out var held))
        {
            return verified.Error!;
        }

        // 以错误说明为输入恢复节点，活动据此使节点故障
        var inputs = new JsonObject
        {
            [ExternalTaskPayloadKeys.Error] = failure.Error,
            [ExternalTaskPayloadKeys.WorkerId] = failure.WorkerId,
        };
        var resumed = await _engine.ResumeOwnedAsync(held.Id, inputs, null, cancellationToken).ConfigureAwait(false);
        // 恢复失败：不发失败事件
        if (!resumed.TryGetValue(out var instance))
        {
            return resumed.Error!;
        }

        await _events.FlushAsync([new PendingEvent(WorkflowTopics.ExternalFailed, EventData(instance, held) with { ActorId = failure.WorkerId, Reason = failure.Error, WillRetry = false })], cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// 延长一项的锁：锁内校验工作者持锁后把锁到期与书签到期都设为现在加时长
    /// </summary>
    /// <param name="extension">任务 ID、工作者与新的时长</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>延长成功为成功；入参不合法、任务不存在或没有持锁为错误</returns>
    private async ValueTask<Result> ExtendOneAsync(ExternalTaskLockExtension extension, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(extension);
        // 时长必须为正，否则锁立刻过期
        if (extension.LockDuration <= TimeSpan.Zero)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.ExternalTaskLockDurationInvalid);
        }

        var peekFound = await FindExternalBookmarkAsync(extension.TaskId, cancellationToken).ConfigureAwait(false);
        // 任务不存在，或在别的分区
        if (!peekFound.TryGetValue(out var peek))
        {
            return peekFound.Error!;
        }

        return await WithLockedBookmarkAsync(peek, async (bookmark, _) =>
        {
            var now = _clock.GetUtcNow();
            // 只有仍持有未过期锁的工作者能延长
            if (!HoldsLock(bookmark, extension.WorkerId, now))
            {
                return Denied(bookmark.Id, extension.WorkerId);
            }

            // 从现在重新起算，不在原来的到期时刻上累加；书签的到期跟着后移
            var until = now + extension.LockDuration;
            bookmark.Payload[ExternalTaskPayloadKeys.LockedUntil] = Stamp(until);
            bookmark.DueAt = until;
            return await _bookmarks.SaveAsync(Tenant, [bookmark], cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在实例锁内确认工作者持有未过期的锁
    /// </summary>
    /// <remarks>
    /// 返回锁内重读的书签。锁在返回前释放：随后的引擎调用自己加锁
    /// </remarks>
    /// <param name="taskId">任务 ID</param>
    /// <param name="workerId">工作者标识</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>锁内重读的书签；任务不存在或没有持锁为错误</returns>
    private async ValueTask<Result<WorkflowBookmark>> VerifyLockAsync(string taskId, string workerId, CancellationToken cancellationToken)
    {
        var peekFound = await FindExternalBookmarkAsync(taskId, cancellationToken).ConfigureAwait(false);
        // 任务不存在，或在别的分区
        if (!peekFound.TryGetValue(out var peek))
        {
            return peekFound.Error!;
        }

        WorkflowBookmark? held = null;
        var verified = await WithLockedBookmarkAsync(peek, (bookmark, _) =>
        {
            // 核对在实例锁内进行：看到的是没有别人正在改的锁状态
            if (!HoldsLock(bookmark, workerId, _clock.GetUtcNow()))
            {
                return ValueTask.FromResult<Result>(Denied(bookmark.Id, workerId));
            }

            held = bookmark;
            return ValueTask.FromResult(Result.Success());
        }, cancellationToken).ConfigureAwait(false);
        // 没有持锁、书签已被消费，或实例不在运行中
        if (verified.IsFailure)
        {
            return verified.Error!;
        }

        return held!;
    }

    /// <summary>
    /// 在实例锁内重读书签与实例（要求实例运行中）后执行 <paramref name="action"/>
    /// </summary>
    /// <param name="peek">锁外读到的书签，只用它的实例 ID 与书签 ID</param>
    /// <param name="action">在锁内对重读的书签与实例执行的操作</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>操作自己的结果；取锁、重读失败或实例不在运行中为错误</returns>
    private async ValueTask<Result> WithLockedBookmarkAsync(WorkflowBookmark peek, Func<WorkflowBookmark, WorkflowInstance, ValueTask<Result>> action, CancellationToken cancellationToken)
    {
        var acquired = await _scope.LockAsync(peek.InstanceId, cancellationToken).ConfigureAwait(false);
        // 等锁超时
        if (!acquired.TryGetValue(out var handle))
        {
            return acquired.Error!;
        }

        await using (handle.ConfigureAwait(false))
        {
            // 锁内重读：书签可能已被消费（完成、锁到期重建）或被别的工作者上锁
            var refreshed = await FindExternalBookmarkAsync(peek.Id, cancellationToken).ConfigureAwait(false);
            if (!refreshed.TryGetValue(out var bookmark))
            {
                return refreshed.Error!;
            }

            var instanceFound = await _instances.FindAsync(Tenant, bookmark.InstanceId, cancellationToken).ConfigureAwait(false);
            // 存储失败
            if (!instanceFound.TryGetValue(out var instanceMaybe))
            {
                return instanceFound.Error!;
            }

            // 书签还在而实例没有了：按实例不存在报告
            if (!instanceMaybe.TryGetValue(out var instance))
            {
                return Error.NotFound(WorkflowErrors.InstanceNotFound, WorkflowMessages.InstanceNotFound, MessageArguments.Of(("id", bookmark.InstanceId)));
            }

            // 挂起、故障或已结束的实例不办理外部任务
            if (instance.Status != WorkflowInstanceStatus.Running)
            {
                return WorkflowStatusConflicts.Of(instance);
            }

            return await action(bookmark, instance).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 找本租户的外部任务书签
    /// </summary>
    /// <remarks>
    /// 不存在、种类不对或不是本租户的都按不存在处理（不泄露别的租户的任务）
    /// </remarks>
    /// <param name="taskId">任务 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>书签；找不到为不存在错误</returns>
    private async ValueTask<Result<WorkflowBookmark>> FindExternalBookmarkAsync(string taskId, CancellationToken cancellationToken)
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
        if (!maybe.TryGetValue(out var bookmark) || !string.Equals(bookmark.Kind, BookmarkKinds.External, StringComparison.Ordinal))
        {
            return Error.NotFound(WorkflowErrors.BookmarkNotFound, WorkflowMessages.BookmarkNotFound, MessageArguments.Of(("id", taskId)));
        }

        return bookmark;
    }

    /// <summary>
    /// 可领取：未锁定或锁已过期，且没有 <c>notBefore</c> 或已到
    /// </summary>
    /// <param name="bookmark">书签</param>
    /// <param name="now">当前时刻</param>
    /// <returns>可以领取为真</returns>
    private static bool IsFetchable(WorkflowBookmark bookmark, DateTimeOffset now)
        => (Time(bookmark, ExternalTaskPayloadKeys.LockedUntil) is not { } until || until < now)
           && (Time(bookmark, ExternalTaskPayloadKeys.NotBefore) is not { } notBefore || notBefore <= now);

    /// <summary>
    /// 工作者持有未过期的锁
    /// </summary>
    /// <param name="bookmark">书签</param>
    /// <param name="workerId">工作者标识</param>
    /// <param name="now">当前时刻</param>
    /// <returns>持有未过期的锁为真</returns>
    private static bool HoldsLock(WorkflowBookmark bookmark, string workerId, DateTimeOffset now)
        => !string.IsNullOrWhiteSpace(workerId)
           && string.Equals(Text(bookmark.Payload, ExternalTaskPayloadKeys.LockedBy), workerId, StringComparison.Ordinal)
           && Time(bookmark, ExternalTaskPayloadKeys.LockedUntil) is { } until && until >= now;

    /// <summary>
    /// 工作者没有持锁的错误
    /// </summary>
    /// <param name="taskId">任务 ID</param>
    /// <param name="workerId">工作者标识</param>
    /// <returns>拒绝错误</returns>
    private static Error Denied(string taskId, string workerId)
        => Error.Denied(WorkflowErrors.ExternalTaskDenied, WorkflowMessages.ExternalTaskDenied, MessageArguments.Of(("task", taskId), ("worker", workerId)));

    /// <summary>
    /// 外部任务视图
    /// </summary>
    /// <param name="bookmark">书签</param>
    /// <param name="instance">流程实例</param>
    /// <param name="lockedUntil">锁的到期时刻</param>
    /// <returns>交给工作者的视图，载荷与变量都是副本</returns>
    private static ExternalTask View(WorkflowBookmark bookmark, WorkflowInstance instance, DateTimeOffset lockedUntil) => new()
    {
        Id = bookmark.Id,
        InstanceId = instance.Id,
        NodeId = bookmark.NodeId,
        Topic = bookmark.Key ?? Text(bookmark.Payload, ExternalTaskPayloadKeys.Topic) ?? string.Empty,
        Payload = bookmark.Payload.TryGetPropertyValue(ExternalTaskPayloadKeys.Payload, out var payload) && payload is JsonObject declared ? WorkflowJson.CloneObject(declared) : null,
        Variables = WorkflowJson.CloneObject(instance.Variables),
        LockedUntil = lockedUntil,
        Attempt = Attempt(bookmark),
        CorrelationId = bookmark.CorrelationId ?? instance.CorrelationId,
        TenantId = bookmark.TenantId,
    };

    /// <summary>
    /// 载荷里的尝试次数
    /// </summary>
    /// <remarks>
    /// 没有为 1
    /// </remarks>
    /// <param name="bookmark">书签</param>
    /// <returns>尝试次数，从 1 起</returns>
    private static int Attempt(WorkflowBookmark bookmark)
        => bookmark.Payload.TryGetPropertyValue(ExternalTaskPayloadKeys.Attempt, out var value) && WorkflowValues.TryConvert<int>(value, out var attempt) && attempt >= 1 ? attempt : 1;

    /// <summary>
    /// 载荷里的时刻
    /// </summary>
    /// <remarks>
    /// 没有或不是时刻为空
    /// </remarks>
    /// <param name="bookmark">书签</param>
    /// <param name="key">载荷里的键</param>
    /// <returns>时刻；没有为 <see langword="null"/></returns>
    private static DateTimeOffset? Time(WorkflowBookmark bookmark, string key)
        => bookmark.Payload.TryGetPropertyValue(key, out var value) && WorkflowValues.TryConvert<DateTimeOffset>(value, out var at) ? at : null;

    /// <summary>
    /// 载荷里的字符串
    /// </summary>
    /// <remarks>
    /// 没有或不是标量为空
    /// </remarks>
    /// <param name="payload">书签载荷</param>
    /// <param name="key">载荷里的键</param>
    /// <returns>文本；没有为 <see langword="null"/></returns>
    private static string? Text(JsonObject payload, string key)
        => payload.TryGetPropertyValue(key, out var value) && value is JsonValue scalar ? WorkflowValues.AsString(scalar) : null;

    /// <summary>
    /// 时刻的 ISO-8601 往返形式（存储往返后仍可解析）
    /// </summary>
    /// <param name="at">时刻</param>
    /// <returns>时刻的文本</returns>
    private static string Stamp(DateTimeOffset at) => at.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// 外部任务事件的数据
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
        CorrelationId = instance.CorrelationId,
        StarterId = instance.StarterId,
        ParentInstanceId = instance.ParentInstanceId,
        TenantId = instance.TenantId,
        At = _clock.GetUtcNow(),
    };

}
