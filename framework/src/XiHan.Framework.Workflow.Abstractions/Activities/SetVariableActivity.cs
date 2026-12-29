// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 设变量：<c>Values</c>（名 → 字面量）与 <c>Expressions</c>（名 → 表达式）都成为输出
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class SetVariableActivity : IActivity
{
    /// <summary>
    /// 属性：字面量
    /// </summary>
    public const string ValuesProperty = "Values";

    /// <summary>
    /// 属性：表达式
    /// </summary>
    public const string ExpressionsProperty = "Expressions";

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var outputs = WorkflowJson.CloneObject(context.Property(ValuesProperty) as JsonObject);
        // 表达式的结果与字面量合成一份输出，同名时以表达式为准
        if (context.Property(ExpressionsProperty) is JsonObject expressions)
        {
            var scope = context.Scope();
            foreach (var (name, expression) in expressions)
            {
                // 表达式只能写成标量，对象与数组不是表达式
                if (expression is not JsonValue value)
                {
                    return ValueTask.FromResult(Result.Failure<ActivityOutcome>(ActivityFailures.NotExpression(ExpressionsProperty, name)));
                }

                var evaluated = context.Evaluator.Evaluate(WorkflowValues.AsString(value), scope);
                // 任一表达式求值失败：节点故障，一个变量也不写
                if (!evaluated.TryGetValue(out var result))
                {
                    return ValueTask.FromResult(Result.Failure<ActivityOutcome>(evaluated.Error!));
                }

                // 求值为 null 时变量写成 null，而不是不写
                outputs[name] = result.OrNull()?.DeepClone();
            }
        }

        return ValueTask.FromResult(Result.Success(ActivityOutcome.Complete(outputs)));
    }
}
