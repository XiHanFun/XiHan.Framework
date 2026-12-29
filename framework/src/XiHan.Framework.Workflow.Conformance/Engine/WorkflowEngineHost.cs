// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Messaging.Abstractions.Outbox;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Storage;
using XiHan.Framework.Workflow.Abstractions.Tasks;
using Xunit;

namespace XiHan.Framework.Workflow.Conformance.Engine;

/// <summary>
/// 引擎套件的夹具
/// </summary>
/// <remarks>
/// 装配了被测 Provider 的宿主，以及"轮询一次到期书签"的入口。两种用法：<see cref="InScopeAsync{T}"/> 在没有调用的新作用域里解析服务（引擎自己开调用，平台分区），<see cref="AsTenantAsync{T}"/> 在以给定租户开的一次调用里解析（加入这次调用的事务）。读存储的辅助方法都在调用里、按给定分区读。宿主装了发件箱（<see cref="OutboxFeature"/>）时，这两个入口与 <see cref="PollAsync"/> 在操作结束（提交或回滚）之后都调 <see cref="DrainOutboxAsync"/>，把已提交的事件立即送到套件的记录器，用例读事件不必等投递循环（ADR-0096 第六节）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class WorkflowEngineHost : IAsyncDisposable
{
    /// <summary>
    /// 释放句柄
    /// </summary>
    private readonly IAsyncDisposable _host;

    /// <summary>
    /// 轮询一次
    /// </summary>
    private readonly Func<CancellationToken, ValueTask<int>> _poll;

    /// <summary>
    /// 一次 <see cref="DrainOutboxAsync"/> 至多投递的轮数
    /// </summary>
    private const int MaxDrainRounds = 100;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="services">已启动的宿主的根服务提供者</param>
    /// <param name="poll">轮询一次到期书签</param>
    /// <param name="host">释放宿主的句柄。释放时先停宿主（应用排空：轮询器释放领导权、后台循环退出），再删库或删库文件；先删库再停，还在服务的宿主会如实报存储不可达（<c>WORKFLOW_UNAVAILABLE_001</c>）</param>
    public WorkflowEngineHost(IServiceProvider services, Func<CancellationToken, ValueTask<int>> poll, IAsyncDisposable host)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        _poll = poll ?? throw new ArgumentNullException(nameof(poll));
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>
    /// 根服务提供者
    /// </summary>
    public IServiceProvider Services { get; }

    /// <summary>
    /// 轮询一次到期书签
    /// </summary>
    /// <remarks>
    /// 返回恢复的书签数
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>恢复的书签数</returns>
    public async ValueTask<int> PollAsync(CancellationToken cancellationToken = default)
    {
        var resumed = await _poll(cancellationToken).ConfigureAwait(false);
        // 恢复过程发出的事件也投递掉，用例随后就能核对
        await DrainOutboxAsync(cancellationToken).ConfigureAwait(false);
        return resumed;
    }

    /// <summary>
    /// 宿主装了发件箱时，把已提交、待投递的事件立即投递到代理
    /// </summary>
    /// <remarks>
    /// 没装发件箱时什么也不做。逐轮调用 <see cref="OutboxDispatcher.RunOnceAsync"/> 直到一轮没有可投递的，至多 <see cref="MaxDrainRounds"/> 轮。只投递已提交的行：回滚的事件从没进过发件箱，也就不会送到记录器。发件箱自己的投递循环可能同时投递同一批，记录器按信封 ID 去重
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async ValueTask DrainOutboxAsync(CancellationToken cancellationToken = default)
    {
        // 没装发件箱：事件已直接发布，没有可投递的
        if (Services.GetService<OutboxDispatcher>() is not { } dispatcher)
        {
            return;
        }

        // 一轮最多投递一批（发件箱的 BatchSize），有剩余就再来一轮；轮数有上限，投递一直失败时不会在这里打转
        for (var round = 0; round < MaxDrainRounds; round++)
        {
            if (await dispatcher.RunOnceAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                return;
            }
        }
    }

    /// <summary>
    /// 在没有调用的新作用域里执行：引擎、目录与任务服务自己开调用（平台分区）
    /// </summary>
    /// <typeparam name="T">动作返回值的类型</typeparam>
    /// <param name="action">在新作用域里执行的动作</param>
    /// <returns>动作的返回值</returns>
    public async ValueTask<T> InScopeAsync<T>(Func<IServiceProvider, ValueTask<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        T outcome;
        await using (var scope = Services.CreateAsyncScope())
        {
            outcome = await action(scope.ServiceProvider).ConfigureAwait(false);
        }

        // 作用域结束之后（引擎自己开的调用已提交，持有的实例锁已释放）再投递发件箱
        await DrainOutboxAsync().ConfigureAwait(false);
        return outcome;
    }

    /// <summary>
    /// 以给定租户（空为平台）在一次经管道的调用里执行，处理器返回后调用提交
    /// </summary>
    /// <remarks>
    /// 租户预先写进调用的安全上下文，Transaction 阶段按它开工作单元；宿主不必装配多租户。断言失败不交给管道翻译成意外错误：记下来在调用之外原样抛出。<paramref name="rollback"/> 为真时处理器之后让调用以失败结束（业务回滚）；<paramref name="readOnly"/> 为真时调用带一个动词为 <c>get</c> 的操作描述，Transaction 阶段开只读工作单元
    /// </remarks>
    /// <typeparam name="T">动作返回值的类型</typeparam>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <param name="action">在调用里执行的动作，收到调用的服务容器</param>
    /// <param name="rollback">为真时动作成功之后让调用以失败结束，写入随之回滚</param>
    /// <param name="readOnly">为真时以只读操作的身份调用</param>
    /// <returns>动作的返回值；回滚的调用也照样返回</returns>
    public async ValueTask<T> AsTenantAsync<T>(string? tenantId, Func<IServiceProvider, ValueTask<T>> action, bool rollback = false, bool readOnly = false)
    {
        ArgumentNullException.ThrowIfNull(action);
        await using var scope = Services.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, CancellationToken.None);
        // 给了租户：写进调用的上下文，之后的存取都落在它的分区
        if (tenantId is not null)
        {
            context.SetTenant(new TenantContext { Id = tenantId });
        }

        // 只读：挂上只读操作的描述，Transaction 阶段据此开只读工作单元
        if (readOnly)
        {
            context.SetOperation(new ReadOnlyProbeOperation());
        }

        var outcome = default(T);
        ExceptionDispatchInfo? failure = null;
        var invoked = await Services.GetRequiredService<App>().InvokeAsync(context, async invocation =>
        {
            try
            {
                outcome = await action(invocation.Services).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // 动作里的异常（含断言失败）先记下，离开管道后再抛
                failure = ExceptionDispatchInfo.Capture(exception);
            }

            // 动作已经失败就不再另抛，免得盖住真正的原因
            if (rollback && failure is null)
            {
                // 业务在流程操作之后失败：抛出让 Transaction 阶段回滚这次调用里的全部写入
                throw new InvalidOperationException("The business operation failed after the workflow operation; the invocation rolls back.");
            }
        }).ConfigureAwait(false);
        // 先抛出动作里的失败，再核对调用的结果是否与预期一致
        failure?.Throw();
        Assert.Equal(rollback, invoked.IsFailure);
        // 调用已提交或回滚：只有提交了的事件在发件箱里
        await DrainOutboxAsync().ConfigureAwait(false);
        return outcome!;
    }

    /// <summary>
    /// 创建并发布定义，返回发布后的定义
    /// </summary>
    /// <param name="definition">流程定义</param>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <returns>发布后的定义</returns>
    public async ValueTask<WorkflowDefinition> PublishAsync(WorkflowDefinition definition, string? tenantId = null)
        => (await PublishManyAsync(tenantId, definition).ConfigureAwait(false))[0];

    /// <summary>
    /// 在一个分区里批量创建并发布定义，按入参顺序返回发布后的定义
    /// </summary>
    /// <remarks>
    /// 以该分区的租户开一次调用：逐个创建，再一次批量发布
    /// </remarks>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <param name="definitions">要创建并发布的定义</param>
    /// <returns>发布后的定义，次序与入参一致</returns>
    public ValueTask<IReadOnlyList<WorkflowDefinition>> PublishManyAsync(string? tenantId, params IReadOnlyList<WorkflowDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        return AsTenantAsync<IReadOnlyList<WorkflowDefinition>>(tenantId, async sp =>
        {
            var catalog = sp.GetRequiredService<IWorkflowDefinitionCatalog>();
            var ids = new List<string>(definitions.Count);
            foreach (var definition in definitions)
            {
                ids.Add((await catalog.CreateAsync(definition, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Id);
            }

            return [.. (await catalog.PublishAsync(ids, CancellationToken.None).ConfigureAwait(false)).Select(static published => published.ValueOrThrow())];
        });
    }

    /// <summary>
    /// 启动实例
    /// </summary>
    /// <remarks>
    /// 没给租户时在没有调用的作用域里启动（引擎自己开调用，平台分区），给了租户时以该租户开一次调用启动
    /// </remarks>
    /// <param name="name">流程定义的名字</param>
    /// <param name="variables">启动变量；为 <see langword="null"/> 时不带</param>
    /// <param name="starterId">发起人 ID；为 <see langword="null"/> 时没有发起人</param>
    /// <param name="correlationId">业务关联 ID；为 <see langword="null"/> 时不关联</param>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <returns>启动的实例；启动被拒绝时为错误</returns>
    public ValueTask<Result<WorkflowInstance>> StartAsync(WorkflowName name, JsonObject? variables = null, string? starterId = null, string? correlationId = null, string? tenantId = null)
    {
        var request = new WorkflowStartRequest { Name = name, Variables = variables, StarterId = starterId, CorrelationId = correlationId };
        return tenantId is null
            ? InScopeAsync(sp => sp.GetRequiredService<IWorkflowEngine>().StartAsync(request, CancellationToken.None))
            : AsTenantAsync(tenantId, sp => sp.GetRequiredService<IWorkflowEngine>().StartAsync(request, CancellationToken.None));
    }

    /// <summary>
    /// 读实例（存储里已提交的当前状态）
    /// </summary>
    /// <param name="id">实例 ID，必须存在</param>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <returns>存储里的实例</returns>
    public ValueTask<WorkflowInstance> InstanceAsync(string id, string? tenantId = null)
        => AsTenantAsync(tenantId, async sp => (await sp.GetRequiredService<IWorkflowInstanceStore>().FindAsync(tenantId, id, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().ValueOrThrow());

    /// <summary>
    /// 实例在不在存储里
    /// </summary>
    /// <param name="id">实例 ID</param>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <returns>实例在该分区里存在为真</returns>
    public ValueTask<bool> InstanceExistsAsync(string id, string? tenantId = null)
        => AsTenantAsync(tenantId, async sp => (await sp.GetRequiredService<IWorkflowInstanceStore>().FindAsync(tenantId, id, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().HasValue);

    /// <summary>
    /// 读实例的节点实例
    /// </summary>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <returns>该实例的全部节点实例</returns>
    public ValueTask<IReadOnlyList<WorkflowNodeInstance>> NodeInstancesAsync(string instanceId, string? tenantId = null)
        => AsTenantAsync(tenantId, async sp => (await sp.GetRequiredService<IWorkflowInstanceStore>().NodeInstancesAsync(tenantId, instanceId, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());

    /// <summary>
    /// 读实例的书签
    /// </summary>
    /// <param name="instanceId">实例 ID</param>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <returns>该实例的全部书签</returns>
    public ValueTask<IReadOnlyList<WorkflowBookmark>> BookmarksAsync(string instanceId, string? tenantId = null)
        => AsTenantAsync(tenantId, async sp => (await sp.GetRequiredService<IWorkflowBookmarkStore>().ByInstanceAsync(tenantId, instanceId, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());

    /// <summary>
    /// 按条件列实例
    /// </summary>
    /// <param name="query">过滤与分页条件</param>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <returns>符合条件的实例</returns>
    public ValueTask<IReadOnlyList<WorkflowInstance>> ListInstancesAsync(WorkflowInstanceQuery query, string? tenantId = null)
        => AsTenantAsync(tenantId, async sp => (await sp.GetRequiredService<IWorkflowInstanceStore>().ListAsync(tenantId, query, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());

    /// <summary>
    /// 某人的待办
    /// </summary>
    /// <remarks>
    /// 套件里的待办远少于一页上限，取第一页即是全部
    /// </remarks>
    /// <param name="assigneeId">指派人 ID</param>
    /// <param name="tenantId">租户 ID；为 <see langword="null"/> 时为平台</param>
    /// <returns>该指派人的待办</returns>
    public ValueTask<IReadOnlyList<UserTask>> PendingAsync(string assigneeId, string? tenantId = null)
        => AsTenantAsync(tenantId, async sp => (await sp.GetRequiredService<IWorkflowTaskService>().QueryAsync(new UserTaskQuery { AssigneeId = assigneeId, Take = UserTaskQuery.MaxTake }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Items);

    /// <summary>
    /// 完成任务
    /// </summary>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者 ID，必须是任务的指派人</param>
    /// <param name="outcome">办理结果，须在节点允许的范围内</param>
    /// <param name="variables">随任务写入实例的变量；为 <see langword="null"/> 时不写</param>
    /// <param name="comment">办理意见；为 <see langword="null"/> 时没有</param>
    /// <returns>办理之后的实例；被拒绝时为错误</returns>
    public ValueTask<Result<WorkflowInstance>> CompleteAsync(string taskId, string actorId, string outcome, JsonObject? variables = null, string? comment = null)
        => InScopeAsync(sp => sp.GetRequiredService<IWorkflowTaskService>().CompleteAsync(new UserTaskCompletion(taskId, actorId)
        {
            Outcome = outcome,
            Comment = comment,
            Variables = variables,
        }, CancellationToken.None));

    /// <summary>
    /// 转办任务
    /// </summary>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者 ID</param>
    /// <param name="target">接手的指派人 ID</param>
    /// <returns>成功，或被拒绝的错误</returns>
    public ValueTask<Result> TransferAsync(string taskId, string actorId, string target)
        => InScopeAsync(sp => sp.GetRequiredService<IWorkflowTaskService>().TransferAsync(new UserTaskTransfer(taskId, actorId)
        {
            TargetAssigneeId = target,
        }, CancellationToken.None));

    /// <summary>
    /// 加签
    /// </summary>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者 ID</param>
    /// <param name="assignees">要加入的指派人 ID</param>
    /// <returns>成功，或被拒绝的错误</returns>
    public ValueTask<Result> AddAssigneesAsync(string taskId, string actorId, params IReadOnlyList<string> assignees)
        => InScopeAsync(sp => sp.GetRequiredService<IWorkflowTaskService>().AddAssigneesAsync(new UserTaskAddition(taskId, actorId)
        {
            AssigneeIds = assignees,
        }, CancellationToken.None));

    /// <summary>
    /// 发信号
    /// </summary>
    /// <param name="name">信号名</param>
    /// <param name="payload">信号载荷；为 <see langword="null"/> 时不带</param>
    /// <param name="correlationId">只恢复该关联 ID 的等待者；为 <see langword="null"/> 时不限</param>
    /// <returns>信号恢复与启动的实例数；被拒绝时为错误</returns>
    public ValueTask<Result<int>> SignalAsync(string name, JsonObject? payload = null, string? correlationId = null)
        => InScopeAsync(sp => sp.GetRequiredService<IWorkflowEngine>().SignalAsync(name, payload, correlationId, CancellationToken.None));

    /// <summary>
    /// 对引擎执行一个操作
    /// </summary>
    /// <typeparam name="T">操作返回值的类型</typeparam>
    /// <param name="action">对引擎执行的操作</param>
    /// <returns>操作的返回值</returns>
    public ValueTask<T> EngineAsync<T>(Func<IWorkflowEngine, ValueTask<T>> action)
        => InScopeAsync(sp => action(sp.GetRequiredService<IWorkflowEngine>()));

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _host.DisposeAsync();
}
