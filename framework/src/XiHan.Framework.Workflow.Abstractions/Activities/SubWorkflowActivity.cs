// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 子流程
/// </summary>
/// <remarks>
/// 按 <c>DefinitionName</c> / <c>DefinitionVersion</c> 启动子实例（变量来自 <c>Variables</c> 字面量与 <c>VariableExpressions</c>），<c>WaitForCompletion</c>（默认真）时以 <c>SubWorkflow</c> 书签等待回调：子实例未完成且 <c>FailOnChildFault</c>（默认真）即故障，否则以子实例状态小写为结果完成，<c>ResultVariable</c> 接收子实例变量
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class SubWorkflowActivity : IResumableActivity
{
    /// <summary>
    /// 属性：子流程定义名
    /// </summary>
    public const string DefinitionNameProperty = "DefinitionName";

    /// <summary>
    /// 属性：子流程定义版本
    /// </summary>
    public const string DefinitionVersionProperty = "DefinitionVersion";

    /// <summary>
    /// 属性：传给子流程的变量（字面量）
    /// </summary>
    public const string VariablesProperty = "Variables";

    /// <summary>
    /// 属性：传给子流程的变量（表达式）
    /// </summary>
    public const string VariableExpressionsProperty = "VariableExpressions";

    /// <summary>
    /// 属性：是否等待子流程完成
    /// </summary>
    public const string WaitForCompletionProperty = "WaitForCompletion";

    /// <summary>
    /// 属性：接收子实例变量的变量名
    /// </summary>
    public const string ResultVariableProperty = "ResultVariable";

    /// <summary>
    /// 属性：子实例未完成是否故障
    /// </summary>
    public const string FailOnChildFaultProperty = "FailOnChildFault";

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = BuildStartRequest(context, context.Property(VariablesProperty) as JsonObject, null);
        // 启动请求组装失败（定义名不合法或变量表达式求值失败）：节点故障
        if (!request.TryGetValue(out var start))
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(request.Error!));
        }

        // 不等待：子流程照样启动，本节点立即完成
        if (!context.Property(WaitForCompletionProperty, true))
        {
            return ValueTask.FromResult(Result.Success(ActivityOutcome.CompleteWithChildren([start])));
        }

        // 等待：以回调书签挂起，子实例到终态时由引擎回调
        return ValueTask.FromResult(Result.Success(ActivityOutcome.SuspendWithChildren([start], CallbackBookmark(context))));
    }

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ResumeAsync(ActivityResumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 节点级超时先到：节点故障
        if (context.IsTimeout)
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.TimedOut(context.Node)));
        }

        // 子实例结束了：从回调输入取它的终态，没给时为空串
        var status = context.Inputs.TryGetPropertyValue(WorkflowReservedNames.ChildStatusInput, out var statusNode) && statusNode is JsonValue statusValue ? WorkflowValues.AsString(statusValue) : string.Empty;
        var completed = string.Equals(status, nameof(WorkflowInstanceStatus.Completed), StringComparison.OrdinalIgnoreCase);
        // 子实例没有正常完成且没有关掉 FailOnChildFault：节点故障
        if (!completed && context.Property(FailOnChildFaultProperty, true))
        {
            return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.ChildFailed(context.Inputs, status)));
        }

        var outputs = new JsonObject();
        var resultVariable = context.Property<string>(ResultVariableProperty);
        // 给了接收变量：子实例的全部变量放进它
        if (!string.IsNullOrWhiteSpace(resultVariable) && context.Inputs.TryGetPropertyValue(WorkflowReservedNames.ChildVariablesInput, out var variables))
        {
            outputs[resultVariable] = variables?.DeepClone();
        }

        // 正常完成的标签是 completed，否则是子实例状态的小写，出边可按它分流
        return ValueTask.FromResult(Result.Success(ActivityOutcome.Complete(outputs, completed ? "completed" : status.ToLowerInvariant())));
    }

    /// <summary>
    /// 组装子流程启动请求：名字（模板）、版本、字面量变量加表达式变量（再加 <paramref name="extra"/>）
    /// </summary>
    /// <param name="context">活动执行的上下文</param>
    /// <param name="literals">传给子流程的字面量变量；为 <see langword="null"/> 时没有</param>
    /// <param name="extra">额外放进去的变量，覆盖同名的；为 <see langword="null"/> 时没有</param>
    /// <returns>启动请求；定义名不合法或变量表达式求值失败时为错误</returns>
    internal static Result<WorkflowStartRequest> BuildStartRequest(ActivityContext context, JsonObject? literals, JsonObject? extra)
    {
        var rendered = context.RenderProperty(DefinitionNameProperty);
        // 定义名的模板渲染失败
        if (!rendered.TryGetValue(out var name))
        {
            return rendered.Error!;
        }

        // 渲染出的文本不是合法的工作流名称
        if (!WorkflowName.IsValid(name))
        {
            return ActivityFailures.NotWorkflowName(DefinitionNameProperty, name);
        }

        // 变量按字面量、表达式、额外变量的次序放，同名时后放的覆盖先放的
        var variables = WorkflowJson.CloneObject(literals);
        // 表达式在父实例的变量上求值
        if (context.Property(VariableExpressionsProperty) is JsonObject expressions)
        {
            var scope = context.Scope();
            foreach (var (variable, expression) in expressions)
            {
                // 表达式只能写成标量，对象与数组不是表达式
                if (expression is not JsonValue value)
                {
                    return ActivityFailures.NotExpression(VariableExpressionsProperty, variable);
                }

                var evaluated = context.Evaluator.Evaluate(WorkflowValues.AsString(value), scope);
                // 任一表达式求值失败：子流程不启动
                if (!evaluated.TryGetValue(out var result))
                {
                    return evaluated.Error!;
                }

                variables[variable] = result.OrNull()?.DeepClone();
            }
        }

        // 调用处指定的变量最后放，ForEach 的当前元素与下标由此传入
        if (extra is not null)
        {
            foreach (var (key, value) in extra)
            {
                variables[key] = value?.DeepClone();
            }
        }

        // 子流程沿用父实例的关联 ID 与发起人
        return new WorkflowStartRequest
        {
            Name = new WorkflowName(name),
            Version = context.Property<int?>(DefinitionVersionProperty),
            Variables = variables,
            CorrelationId = context.Instance.CorrelationId,
            StarterId = context.Instance.StarterId,
        };
    }

    /// <summary>
    /// 等待回调的书签：键是本节点实例 ID
    /// </summary>
    /// <param name="context">活动执行的上下文</param>
    /// <returns>子流程回调书签的请求</returns>
    internal static BookmarkRequest CallbackBookmark(ActivityContext context) => new() { Kind = BookmarkKinds.SubWorkflow, Key = context.NodeInstance.Id };
}
