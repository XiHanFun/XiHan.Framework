// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Expressions;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 在引擎所在的调用里执行一个活动（执行、恢复或补偿）
/// </summary>
/// <remarks>
/// 活动与引擎同一服务作用域、同一调用上下文、同一事务：活动与结果处理器的写入随引擎的写入一起提交或回滚。抛出的异常翻译为 <see cref="WorkflowErrors.ActivityFailed"/>；取消以调用的取消令牌为准，原样抛出
/// </remarks>
internal sealed partial class ActivityExecutor
{
    /// <summary>
    /// 执行范围：取当前调用
    /// </summary>
    private readonly WorkflowScope _scope;

    /// <summary>
    /// 引擎所在的服务作用域：活动从这里解析
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 活动登记表
    /// </summary>
    private readonly ActivityRegistry _registry;

    /// <summary>
    /// 求值器
    /// </summary>
    private readonly IWorkflowExpressionEvaluator _evaluator;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="scope">执行范围，从中取引擎所在的调用</param>
    /// <param name="services">服务提供者</param>
    /// <param name="registry">活动登记表</param>
    /// <param name="evaluator">表达式求值器</param>
    /// <param name="clock">时钟</param>
    /// <param name="logger">日志</param>
    public ActivityExecutor(WorkflowScope scope, IServiceProvider services, ActivityRegistry registry, IWorkflowExpressionEvaluator evaluator, TimeProvider clock, ILogger logger)
    {
        _logger = logger;
        _scope = scope;
        _services = services;
        _registry = registry;
        _evaluator = evaluator;
        _clock = clock;
    }

    /// <summary>
    /// 执行或恢复（给了书签即恢复）
    /// </summary>
    /// <remarks>
    /// 不实现 <see cref="IResumableActivity"/> 的活动：超时书签即故障，其他书签以输入作输出完成
    /// </remarks>
    /// <param name="session">工作流会话</param>
    /// <param name="node">流程节点</param>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="bookmark">书签</param>
    /// <param name="inputs">恢复输入；为 <see langword="null"/> 时按空对象处理，首次执行与重试不使用它</param>
    /// <returns>活动的结果；活动没登记、返回失败或抛出异常时为错误，引擎按节点故障处理</returns>
    public ValueTask<Result<ActivityOutcome>> RunAsync(WorkflowSession session, WorkflowNode node, WorkflowNodeInstance nodeInstance, WorkflowBookmark? bookmark, JsonObject? inputs)
        => InvokeAsync(session, node, nodeInstance, async (activity, context) =>
        {
            // 没有书签：首次执行或重试，走活动的 ExecuteAsync
            if (bookmark is null)
            {
                return await activity.ExecuteAsync(context, context.Invocation.CancellationToken).ConfigureAwait(false);
            }

            // 恢复：上下文比执行时多了被消费的书签与恢复输入
            var resume = new ActivityResumeContext(context.Definition, context.InstanceRecord, context.Node, context.NodeInstanceRecord, context.Variables, context.Services, context.Invocation, context.Evaluator, context.Clock, bookmark, inputs ?? []);
            // 活动自己实现了恢复：由它解读书签与输入
            if (activity is IResumableActivity resumable)
            {
                return await resumable.ResumeAsync(resume, context.Invocation.CancellationToken).ConfigureAwait(false);
            }

            // 活动不会恢复而等来的是节点超时：按超时故障
            if (resume.IsTimeout)
            {
                return ActivityFailures.TimedOut(node);
            }

            // 其余书签：恢复输入就是节点的输出，节点完成
            return ActivityOutcome.Complete(WorkflowJson.CloneObject(resume.Inputs));
        });

    /// <summary>
    /// 补偿
    /// </summary>
    /// <remarks>
    /// 活动不可补偿时返回成功（不做事）
    /// </remarks>
    /// <param name="session">工作流会话</param>
    /// <param name="node">流程节点</param>
    /// <param name="nodeInstance">节点实例</param>
    /// <returns>补偿成功或活动不可补偿为成功；活动没登记、补偿失败或抛出时为错误</returns>
    public async ValueTask<Result> CompensateAsync(WorkflowSession session, WorkflowNode node, WorkflowNodeInstance nodeInstance)
    {
        var result = await InvokeAsync(session, node, nodeInstance, async (activity, context) =>
        {
            // 活动可补偿：执行补偿，失败时原样返回它的错误
            if (activity is ICompensableActivity compensable)
            {
                var compensated = await compensable.CompensateAsync(context, context.Invocation.CancellationToken).ConfigureAwait(false);
                return compensated.IsSuccess ? ActivityOutcome.Complete() : compensated.Error!;
            }

            // 活动没实现补偿：没有要撤销的，视为成功
            return ActivityOutcome.Complete();
        }).ConfigureAwait(false);
        return result.ToResult();
    }

    /// <summary>
    /// 解析活动、建上下文、调用 <paramref name="body"/>
    /// </summary>
    /// <param name="session">工作流会话</param>
    /// <param name="node">流程节点</param>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="body">拿到活动与上下文后要做的事：执行、恢复或补偿</param>
    /// <returns><paramref name="body"/> 的结果；活动没登记、不在调用里或抛出异常时为错误</returns>
    private async ValueTask<Result<ActivityOutcome>> InvokeAsync(WorkflowSession session, WorkflowNode node, WorkflowNodeInstance nodeInstance, Func<IActivity, ActivityContext, ValueTask<Result<ActivityOutcome>>> body)
    {
        // 登记表里没有这个活动类型：没有实现可执行
        if (!_registry.Find(node.ActivityType).TryGetValue(out var definition))
        {
            return Error.NotFound(WorkflowErrors.TypeNotRegistered, WorkflowMessages.ActivityNotRegistered, MessageArguments.Of(("type", node.ActivityType.Value)));
        }

        // 引擎的每个操作都在一次调用里执行（调用方的，或引擎自己开的），活动沿用它：同一作用域、同一事务、同一租户
        if (!_scope.Invocation.TryGetValue(out var invocation))
        {
            return Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.ActivityNoInvocation, details: MessageArguments.Of(("type", node.ActivityType.Value)));
        }

        try
        {
            // 活动从引擎所在的作用域解析，与引擎共用同一批作用域服务
            var activity = (IActivity)_services.GetRequiredService(definition.ActivityClass);
            var context = new ActivityContext(session.Definition, session.Instance, node, nodeInstance, session.Variables, _services, invocation, _evaluator, _clock);
            return await body(activity, context).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (invocation.CancellationToken.IsCancellationRequested)
        {
            // 调用被取消：整个操作随调用回滚，不把取消记成节点故障
            throw;
        }
        catch (Exception exception)
        {
            // 活动抛出即节点故障；它在抛出之前做的写入留在同一事务里，不单独回滚
            // 故障存进实例、经接口返回，异常消息可能带内部地址：reason 只写类型，完整异常只进日志
            LogActivityThrew(_logger, node.ActivityType.Value, exception);
            var type = exception.GetType();
            return Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.ActivityFailed, details: MessageArguments.Of(("type", node.ActivityType.Value), ("reason", type.FullName ?? type.Name)));
        }
    }

    /// <summary>
    /// 活动抛出
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="activityType">抛出异常的活动类型名</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Activity '{ActivityType}' threw.")]
    private static partial void LogActivityThrew(ILogger logger, string activityType, Exception exception);
}
