// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Expressions;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Assignees;

/// <summary>
/// 规则 <c>Expression</c>：恰好一个表达式，求值为列表或逗号分隔字符串
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ExpressionAssigneeProvider : IAssigneeProvider
{
    /// <summary>
    /// 求值器
    /// </summary>
    private readonly IWorkflowExpressionEvaluator _evaluator;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="evaluator">表达式求值器</param>
    public ExpressionAssigneeProvider(IWorkflowExpressionEvaluator evaluator)
    {
        _evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
    }

    /// <inheritdoc />
    public string RuleType => AssigneeRuleTypes.Expression;

    /// <inheritdoc />
    public Result Validate(AssigneeRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        // 必须正好一个表达式
        if (rule.Values.Count != 1)
        {
            return Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.AssigneeExpressionCount, MessageArguments.Of(("type", RuleType)));
        }

        return _evaluator.Validate(rule.Values[0]);
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<string>>> ResolveAsync(AssigneeResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        // 定义可能没经过校验就执行：执行前再核对一次个数
        if (resolution.Rule.Values.Count != 1)
        {
            return ValueTask.FromResult(Result.Failure<IReadOnlyList<string>>(Error.Validation(WorkflowErrors.InputInvalid, WorkflowMessages.AssigneeExpressionCount, MessageArguments.Of(("type", RuleType)))));
        }

        var evaluated = _evaluator.Evaluate(resolution.Rule.Values[0], resolution.Activity.Scope());
        // 求值结果为列表或逗号分隔的文本；没有值为空名单
        return ValueTask.FromResult(evaluated.TryGetValue(out var value)
            ? Result.Success(WorkflowValues.ToStringList(value.OrNull()))
            : Result.Failure<IReadOnlyList<string>>(evaluated.Error!));
    }
}
