// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
/// 在内存里的实例上从开始节点逐个走：用户任务按节点属性解析指派人、取假定的结果，判断与汇合按引擎的规则选边与计数，有外部作用的节点不执行、只按出边走过。每个节点只走一次，再次到达即停下。作用域服务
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
    private async ValueTask<Result<WorkflowSimulation>> SimulateCoreAsync(WorkflowSimulationRequest request, CancellationToken cancellationToken)
    {
        var definition = request.Definition;
        ArgumentNullException.ThrowIfNull(definition);
        var valid = _validator.Validate(definition);
        if (valid.IsFailure)
        {
            return valid.Error!;
        }

        var prepared = Variables(definition, request.Variables);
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
        if (graph.StartNode is not { } start)
        {
            return Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.DefinitionStartMissing);
        }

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
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var arrivals = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var fired = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<WorkflowNode>();
        queue.Enqueue(start);
        WorkflowSimulationEnd? end = null;
        string? outcome = null;
        string? stoppedAt = null;
        while (end is null && queue.TryDequeue(out var node))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(node.Id))
            {
                end = WorkflowSimulationEnd.Looped;
                stoppedAt = node.Id;
                break;
            }

            var context = new ActivityContext(definition, instance, node, NodeInstance(instance, node, now), values, _services, invocation, _evaluator, _clock);
            var step = new WorkflowSimulationStep { NodeId = node.Id, Title = node.Title, ActivityType = node.ActivityType, Simulated = true };
            switch (node.ActivityType.Value)
            {
                case ActivityTypes.Start:
                case ActivityTypes.Decision:
                case ActivityTypes.Parallel:
                case ActivityTypes.Join:
                    break;
                case ActivityTypes.UserTask:
                    var planned = await UserTaskActivity.PlanAssigneesAsync(context, cancellationToken).ConfigureAwait(false);
                    if (!planned.TryGetValue(out var plan))
                    {
                        step = step with { Fault = WorkflowFault.From(planned.Error!) };
                        break;
                    }

                    var assumed = Assumed(context, request.Outcomes, plan.AutoOutcome);
                    if (!assumed.TryGetValue(out var label))
                    {
                        return assumed.Error!;
                    }

                    step = step with { Assignees = plan.Assignees, Outcome = label };
                    break;
                case ActivityTypes.End:
                    var rendered = context.RenderProperty(EndActivity.OutcomeProperty);
                    if (!rendered.TryGetValue(out var endOutcome))
                    {
                        step = step with { Fault = WorkflowFault.From(rendered.Error!) };
                        break;
                    }

                    outcome = string.IsNullOrWhiteSpace(endOutcome) ? null : endOutcome;
                    end = WorkflowSimulationEnd.Completed;
                    break;
                case ActivityTypes.Terminate:
                    end = WorkflowSimulationEnd.Terminated;
                    break;
                case ActivityTypes.Fault:
                    end = WorkflowSimulationEnd.Faulted;
                    stoppedAt = node.Id;
                    break;
                default:
                    // 有外部作用的活动不执行：只按出边走过
                    step = step with { Simulated = false };
                    break;
            }

            if (step.Fault is not null)
            {
                steps.Add(step);
                end = WorkflowSimulationEnd.Faulted;
                stoppedAt = node.Id;
                break;
            }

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
            if (outgoing == ActivityOutgoing.None || transitions.Count == 0)
            {
                steps.Add(step);
                continue;
            }

            var selected = WorkflowTransitionSelector.Select(node, transitions, outgoing, _evaluator, new ExpressionScope(instance.Variables, _clock));
            if (!selected.TryGetValue(out var chosen))
            {
                steps.Add(step with { Fault = WorkflowFault.From(selected.Error!) });
                end = WorkflowSimulationEnd.Faulted;
                stoppedAt = node.Id;
                break;
            }

            steps.Add(step);
            foreach (var transition in chosen)
            {
                if (graph.Node(transition.TargetNodeId) is { } target && Arrive(graph, target, transition, arrivals, fired))
                {
                    queue.Enqueue(target);
                }
            }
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
    private Result<JsonObject> Variables(WorkflowDefinition definition, JsonObject? given)
    {
        var variables = WorkflowJson.CloneObject(given);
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
    private static Result<string> Assumed(ActivityContext context, IReadOnlyDictionary<string, string>? outcomes, string? autoOutcome)
    {
        if (autoOutcome is not null)
        {
            return autoOutcome;
        }

        var assumed = outcomes is not null && outcomes.TryGetValue(context.Node.Id, out var given) && !string.IsNullOrWhiteSpace(given) ? given.Trim() : UserTaskOutcomes.Approved;
        var allowed = WorkflowValues.ToStringList(context.Property(UserTaskActivity.AllowedOutcomesProperty));
        if (allowed.Count == 0)
        {
            allowed = [UserTaskOutcomes.Approved, UserTaskOutcomes.Rejected];
        }

        return allowed.Contains(assumed, StringComparer.OrdinalIgnoreCase)
            ? assumed.ToLowerInvariant()
            : Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.TaskOutcomeInvalid, MessageArguments.Of(("outcome", assumed)));
    }

    /// <summary>
    /// 到达一个节点：汇合按模式计数，返回这次到达是否让它执行
    /// </summary>
    private static bool Arrive(WorkflowDefinitionGraph graph, WorkflowNode target, WorkflowTransition transition, Dictionary<string, HashSet<string>> arrivals, HashSet<string> fired)
    {
        if (!string.Equals(target.ActivityType.Value, ActivityTypes.Join, StringComparison.Ordinal))
        {
            return true;
        }

        if (!arrivals.TryGetValue(target.Id, out var arrived))
        {
            arrived = new HashSet<string>(StringComparer.Ordinal);
            arrivals[target.Id] = arrived;
        }

        arrived.Add(transition.Id);
        var waitAny = target.Properties.TryGetPropertyValue(JoinActivity.ModeProperty, out var mode) && mode is JsonValue value
            && string.Equals(WorkflowValues.AsString(value), JoinActivity.WaitAny, StringComparison.OrdinalIgnoreCase);
        return (waitAny || arrived.Count >= graph.IncomingCount(target.Id)) && fired.Add(target.Id);
    }

    /// <summary>
    /// 推演里的节点实例（只给活动上下文读）
    /// </summary>
    private static WorkflowNodeInstance NodeInstance(WorkflowInstance instance, WorkflowNode node, DateTimeOffset now) => new()
    {
        Id = WorkflowIdentifiers.NewId(),
        InstanceId = instance.Id,
        NodeId = node.Id,
        ActivityType = node.ActivityType,
        StartedAt = now,
    };
}
