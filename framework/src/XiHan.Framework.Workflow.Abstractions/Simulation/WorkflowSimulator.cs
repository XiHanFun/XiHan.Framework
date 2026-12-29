// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Expressions;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Tasks;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Simulation;

/// <summary>
/// 流程推演
/// </summary>
/// <remarks>
/// 在内存里的实例上从开始节点逐个走：用户任务按节点属性解析指派人、取假定的结果，判断与汇合按引擎的规则选边与计数，有外部作用的节点不执行、只按出边走过。每个节点只走一次，再次到达就跳过；全部走完仍没有结局时，有路径绕回了自己的上游就是循环。作用域服务
/// </remarks>
internal sealed class WorkflowSimulator : IWorkflowSimulator
{
    /// <summary>
    /// 服务容器（活动上下文与指派规则用）
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 执行范围：调用的加入或自开、调用方租户
    /// </summary>
    private readonly WorkflowScope _scope;

    /// <summary>
    /// 定义校验器
    /// </summary>
    private readonly WorkflowDefinitionValidator _validator;

    /// <summary>
    /// 活动登记表（出边选择方式）
    /// </summary>
    private readonly ActivityRegistry _registry;

    /// <summary>
    /// 表达式求值器
    /// </summary>
    private readonly IWorkflowExpressionEvaluator _evaluator;

    /// <summary>
    /// 引擎选项（变量上限）
    /// </summary>
    private readonly WorkflowOptions _options;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 创建（作用域服务）
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="validator">定义校验器</param>
    /// <param name="registry">活动登记表，从它得知每种活动怎样选出边</param>
    /// <param name="evaluator">表达式求值器</param>
    /// <param name="options">引擎选项，用它的变量上限</param>
    /// <param name="clock">时钟</param>
    public WorkflowSimulator(IServiceProvider services, WorkflowDefinitionValidator validator, ActivityRegistry registry, IWorkflowExpressionEvaluator evaluator, WorkflowOptions options, TimeProvider clock)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _scope = services.GetRequiredService<WorkflowScope>();
    }

    /// <inheritdoc />
    public ValueTask<Result<WorkflowSimulation>> SimulateAsync(WorkflowSimulationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _scope.RunAsync<IWorkflowSimulator, WorkflowSimulation>(false, "workflow.simulate", () => SimulateCoreAsync(request, cancellationToken), simulator => simulator.SimulateAsync(request, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 推演（在调用里）
    /// </summary>
    /// <param name="request">要推演的定义、起始变量、发起人与各用户任务假定的结果</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>走过的各步与结局；定义或入参不合法为校验错误</returns>
    private async ValueTask<Result<WorkflowSimulation>> SimulateCoreAsync(WorkflowSimulationRequest request, CancellationToken cancellationToken)
    {
        var definition = request.Definition;
        ArgumentNullException.ThrowIfNull(definition);
        // 第一步：与发布时同一套校验，定义不合法就没有可推演的路径
        var valid = _validator.Validate(definition);
        if (valid.IsFailure)
        {
            return valid.Error!;
        }

        // 第二步：备好起始变量
        var prepared = Variables(definition, request.Variables);
        // 必填变量缺失或变量超过上限
        if (!prepared.TryGetValue(out var variables))
        {
            return prepared.Error!;
        }

        // 活动上下文沿用这次调用：指派规则在调用方的作用域、租户里解析
        if (!_scope.Invocation.TryGetValue(out var invocation))
        {
            return Error.Unexpected(WorkflowErrors.ActivityFailed, WorkflowMessages.ActivityNoInvocation, details: MessageArguments.Of(("type", ActivityTypes.UserTask)));
        }

        var graph = new WorkflowDefinitionGraph(definition);
        // 没有开始节点：不知道从哪里走起
        if (graph.StartNode is not { } start)
        {
            return Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.DefinitionStartMissing);
        }

        // 第三步：造一个只在内存里的实例给活动上下文读，不写存储
        var now = _clock.GetUtcNow();
        var instance = new WorkflowInstance
        {
            Id = WorkflowIdentifiers.NewId(),
            DefinitionId = definition.Id,
            DefinitionName = definition.Name,
            DefinitionVersion = definition.Version,
            DisplayName = definition.DisplayName,
            Status = WorkflowInstanceStatus.Running,
            Variables = variables,
            StarterId = string.IsNullOrWhiteSpace(request.StarterId) ? null : request.StarterId.Trim(),
            TenantId = _scope.TenantId,
            CreatedAt = now,
            StartedAt = now,
        };
        var values = new WorkflowVariables(instance.Variables);
        var steps = new List<WorkflowSimulationStep>();
        // 第四步：准备走图用的账本：走过的节点、走过的转移、每个汇合到达过的转移、已触发的汇合
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var walked = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var arrivals = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var fired = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<WorkflowNode>();
        queue.Enqueue(start);
        WorkflowSimulationEnd? end = null;
        string? outcome = null;
        string? stoppedAt = null;
        // 从开始节点起逐个取出节点，直到有了结局或没有节点可走
        while (end is null && queue.TryDequeue(out var node))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 又到了走过的节点：不重复走，是汇合还是循环等全部走完再分
            if (!visited.Add(node.Id))
            {
                continue;
            }

            var context = new ActivityContext(definition, instance, node, NodeInstance(instance, node, now), values, _services, invocation, _evaluator, _clock);
            var step = new WorkflowSimulationStep { NodeId = node.Id, Title = node.Title, ActivityType = node.ActivityType, Simulated = true };
            switch (node.ActivityType.Value)
            {
                case ActivityTypes.Start:
                case ActivityTypes.Decision:
                case ActivityTypes.Parallel:
                case ActivityTypes.Join:
                    // 网关与开始节点没有自己的动作，只看出边
                    break;
                case ActivityTypes.UserTask:
                    // 用户任务按执行时同一份规则解析指派人，但不建任务
                    var planned = await UserTaskActivity.PlanAssigneesAsync(context, cancellationToken).ConfigureAwait(false);
                    // 指派人解析失败：记在这一步上，推演到此为止
                    if (!planned.TryGetValue(out var plan))
                    {
                        step = step with { Fault = WorkflowFault.From(planned.Error!) };
                        break;
                    }

                    var assumed = Assumed(context, request.Outcomes, plan.AutoOutcome);
                    // 假定的结果不在节点允许的范围：是入参的错，不算推演中的故障
                    if (!assumed.TryGetValue(out var label))
                    {
                        return assumed.Error!;
                    }

                    step = step with { Assignees = plan.Assignees, Outcome = label };
                    break;
                case ActivityTypes.End:
                    var rendered = context.RenderProperty(EndActivity.OutcomeProperty);
                    // 结果标签渲染失败：记在这一步上
                    if (!rendered.TryGetValue(out var endOutcome))
                    {
                        step = step with { Fault = WorkflowFault.From(rendered.Error!) };
                        break;
                    }

                    // 结束节点：标签作为整个流程的结果，其余排队的节点不再走
                    outcome = string.IsNullOrWhiteSpace(endOutcome) ? null : endOutcome;
                    end = WorkflowSimulationEnd.Completed;
                    break;
                case ActivityTypes.Terminate:
                    // 终止节点：流程就此终止
                    end = WorkflowSimulationEnd.Terminated;
                    break;
                case ActivityTypes.Fault:
                    // 故障节点：流程在这里故障
                    end = WorkflowSimulationEnd.Faulted;
                    stoppedAt = node.Id;
                    break;
                default:
                    // 有外部作用的活动不执行：只按出边走过
                    step = step with { Simulated = false };
                    break;
            }

            // 这一步出错：整个流程按故障收场
            if (step.Fault is not null)
            {
                steps.Add(step);
                end = WorkflowSimulationEnd.Faulted;
                stoppedAt = node.Id;
                break;
            }

            // 走到了结束、终止或故障节点
            if (end is not null)
            {
                steps.Add(step);
                break;
            }

            // 结果标签写进变量 outcome，与引擎相同：后继的判断按它选边
            if (step.Outcome is { } stepOutcome)
            {
                values.Set(UserTaskPayloadKeys.Outcome, JsonValue.Create(stepOutcome));
            }

            var outgoing = _registry.Find(node.ActivityType).Map(static activity => activity.Outgoing).ValueOr(ActivityOutgoing.AllMatched);
            var transitions = graph.Outgoing(node.Id);
            // 这条路径到头；别的并行路径可能还在走
            if (outgoing == ActivityOutgoing.None || transitions.Count == 0)
            {
                steps.Add(step);
                continue;
            }

            var selected = WorkflowTransitionSelector.Select(node, transitions, outgoing, _evaluator, new ExpressionScope(instance.Variables, _clock));
            // 条件求值失败，或一条出边都不成立
            if (!selected.TryGetValue(out var chosen))
            {
                steps.Add(step with { Fault = WorkflowFault.From(selected.Error!) });
                end = WorkflowSimulationEnd.Faulted;
                stoppedAt = node.Id;
                break;
            }

            steps.Add(step);
            // 把选中的出边的目标排进队列
            foreach (var transition in chosen)
            {
                // 转移指向的节点不在图里：没有可走的
                if (graph.Node(transition.TargetNodeId) is not { } target)
                {
                    continue;
                }

                // 已触发的汇合会吸收后到的分支，不再往下走：这条转移不算走过
                if (!fired.Contains(target.Id))
                {
                    Walk(walked, node.Id, target.Id);
                }

                // 汇合没等齐时先不排，等其余分支到达
                if (Arrive(graph, target, transition, arrivals, fired))
                {
                    queue.Enqueue(target);
                }
            }
        }

        // 都走完了仍没有结局，而有路径绕回了自己的上游：按假定的结果会一直循环
        if (end is null && FindLoop(start.Id, walked) is { } loopedAt)
        {
            end = WorkflowSimulationEnd.Looped;
            stoppedAt = loopedAt;
        }

        // 走完了还有汇合没等齐：引擎会以汇合不全让实例故障，推演如实报告停在那里
        if (end is null)
        {
            var waiting = arrivals.Keys.FirstOrDefault(join => !fired.Contains(join));
            end = waiting is null ? WorkflowSimulationEnd.Completed : WorkflowSimulationEnd.Stalled;
            stoppedAt = waiting;
        }

        return new WorkflowSimulation { Steps = steps, End = end.Value, Outcome = outcome, StoppedAtNodeId = stoppedAt };
    }

    /// <summary>
    /// 起始变量：补声明的缺省值，必填缺失或超过上限是校验错误
    /// </summary>
    /// <param name="definition">流程定义</param>
    /// <param name="given">调用方给的变量；没给为 <see langword="null"/></param>
    /// <returns>补齐的变量；必填缺失或超过上限为校验错误</returns>
    private Result<JsonObject> Variables(WorkflowDefinition definition, JsonObject? given)
    {
        var variables = WorkflowJson.CloneObject(given);
        // 给了值的不动；没给的先取缺省值，没有缺省值而又必填即失败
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

        return WorkflowVariableLimit.Check(variables, _options, input: true) is { } tooLarge ? tooLarge : variables;
    }

    /// <summary>
    /// 用户任务的结果
    /// </summary>
    /// <remarks>
    /// 自动完成的取策略的结果；否则取假定的（缺省 <c>approved</c>），须在节点允许的范围里，非 <c>approved</c> 的与引擎一样按小写记
    /// </remarks>
    /// <param name="context">用户任务的活动上下文</param>
    /// <param name="outcomes">假定的结果：节点 ID → 结果标签；没给为 <see langword="null"/></param>
    /// <param name="autoOutcome">没有指派人、按策略自动完成时的结果；有指派人时为 <see langword="null"/></param>
    /// <returns>结果标签；假定的结果不被节点允许为校验错误</returns>
    private static Result<string> Assumed(ActivityContext context, IReadOnlyDictionary<string, string>? outcomes, string? autoOutcome)
    {
        // 没有指派人、由策略自动完成：不看假定的结果
        if (autoOutcome is not null)
        {
            return autoOutcome;
        }

        var assumed = outcomes is not null && outcomes.TryGetValue(context.Node.Id, out var given) && !string.IsNullOrWhiteSpace(given) ? given.Trim() : UserTaskOutcomes.Approved;
        var allowed = WorkflowValues.ToStringList(context.Property(UserTaskActivity.AllowedOutcomesProperty));
        // 节点没限定结果：只允许通过与拒绝
        if (allowed.Count == 0)
        {
            allowed = [UserTaskOutcomes.Approved, UserTaskOutcomes.Rejected];
        }

        return allowed.Contains(assumed, StringComparer.OrdinalIgnoreCase)
            ? assumed.ToLowerInvariant()
            : Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskOutcomeInvalid, MessageArguments.Of(("outcome", assumed)));
    }

    /// <summary>
    /// 记下走过的一条转移
    /// </summary>
    /// <param name="walked">走过的转移：来源节点 ID → 目标节点 ID</param>
    /// <param name="sourceId">来源节点 ID</param>
    /// <param name="targetId">目标节点 ID</param>
    private static void Walk(Dictionary<string, List<string>> walked, string sourceId, string targetId)
    {
        // 这个节点第一次走出去
        if (!walked.TryGetValue(sourceId, out var targets))
        {
            targets = [];
            walked[sourceId] = targets;
        }

        targets.Add(targetId);
    }

    /// <summary>
    /// 沿走过的转移找绕回自己上游的地方
    /// </summary>
    /// <remarks>
    /// 几条并行路径汇到同一个节点不是绕回。每个节点与每条转移只看一遍
    /// </remarks>
    /// <param name="startId">开始节点 ID</param>
    /// <param name="walked">走过的转移：来源节点 ID → 目标节点 ID</param>
    /// <returns>被绕回的节点 ID；没有循环为 <see langword="null"/></returns>
    private static string? FindLoop(string startId, Dictionary<string, List<string>> walked)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { startId };
        // 从开始节点到当前节点的这条路径，每项带着下一个要看的后继
        var onPath = new HashSet<string>(StringComparer.Ordinal) { startId };
        var path = new Stack<(string NodeId, int Next)>();
        path.Push((startId, 0));
        // 深度优先：走到头就退回上一个节点，接着看它的下一个后继
        while (path.TryPop(out var current))
        {
            // 后继都看过了：这个节点离开当前路径
            if (!walked.TryGetValue(current.NodeId, out var targets) || current.Next >= targets.Count)
            {
                onPath.Remove(current.NodeId);
                continue;
            }

            path.Push(current with { Next = current.Next + 1 });
            var target = targets[current.Next];
            // 指回了当前路径上的节点：绕回了自己的上游
            if (onPath.Contains(target))
            {
                return target;
            }

            // 第一次见到才往下看；看过的节点之下没有循环
            if (seen.Add(target))
            {
                onPath.Add(target);
                path.Push((target, 0));
            }
        }

        return null;
    }

    /// <summary>
    /// 到达一个节点：汇合按模式计数，返回这次到达是否让它执行
    /// </summary>
    /// <param name="graph">定义图</param>
    /// <param name="target">到达的节点</param>
    /// <param name="transition">经过的转移</param>
    /// <param name="arrivals">汇合节点 ID → 到达过的转移 ID</param>
    /// <param name="fired">已经触发过的汇合节点 ID</param>
    /// <returns>节点该执行为真；汇合还没等齐或早已触发为假</returns>
    private static bool Arrive(WorkflowDefinitionGraph graph, WorkflowNode target, WorkflowTransition transition, Dictionary<string, HashSet<string>> arrivals, HashSet<string> fired)
    {
        // 不是汇合：到了就执行
        if (!string.Equals(target.ActivityType.Value, ActivityTypes.Join, StringComparison.Ordinal))
        {
            return true;
        }

        // 这个汇合第一次有分支到达
        if (!arrivals.TryGetValue(target.Id, out var arrived))
        {
            arrived = new HashSet<string>(StringComparer.Ordinal);
            arrivals[target.Id] = arrived;
        }

        // 同一条转移只算一次；等任一的来一个就触发，等全部的要各条入边到齐；每个汇合只触发一次
        arrived.Add(transition.Id);
        var waitAny = target.Properties.TryGetPropertyValue(JoinActivity.ModeProperty, out var mode) && mode is JsonValue value
            && string.Equals(WorkflowValues.AsString(value), JoinActivity.WaitAny, StringComparison.OrdinalIgnoreCase);
        return (waitAny || arrived.Count >= graph.IncomingCount(target.Id)) && fired.Add(target.Id);
    }

    /// <summary>
    /// 推演里的节点实例（只给活动上下文读）
    /// </summary>
    /// <param name="instance">流程实例</param>
    /// <param name="node">流程节点</param>
    /// <param name="now">当前时刻</param>
    /// <returns>节点实例，不写存储</returns>
    private static WorkflowNodeInstance NodeInstance(WorkflowInstance instance, WorkflowNode node, DateTimeOffset now) => new()
    {
        Id = WorkflowIdentifiers.NewId(),
        InstanceId = instance.Id,
        NodeId = node.Id,
        ActivityType = node.ActivityType,
        StartedAt = now,
    };
}
