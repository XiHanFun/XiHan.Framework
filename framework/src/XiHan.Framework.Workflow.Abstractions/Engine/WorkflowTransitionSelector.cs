// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Expressions;

namespace XiHan.Framework.Workflow.Abstractions.Engine;

/// <summary>
/// 按节点的出边选择方式选出要走的出边
/// </summary>
/// <remarks>
/// 引擎执行与推演同一份规则
/// </remarks>
internal static class WorkflowTransitionSelector
{
    /// <summary>
    /// 选出要走的出边
    /// </summary>
    /// <remarks>
    /// 全部出边、首个成立或全部成立；默认出边只在条件边一条都没选中时兜底。条件求值失败返回该错误，一条都没选中返回 <see cref="WorkflowErrors.DefinitionInvalid"/>（<see cref="WorkflowMessages.InstanceNoTransition"/>）
    /// </remarks>
    public static Result<IReadOnlyList<WorkflowTransition>> Select(WorkflowNode node, IReadOnlyList<WorkflowTransition> transitions, ActivityOutgoing outgoing, IWorkflowExpressionEvaluator evaluator, ExpressionScope scope)
    {
        var selected = new List<WorkflowTransition>();
        WorkflowTransition? fallback = null;
        foreach (var transition in transitions)
        {
            if (outgoing == ActivityOutgoing.All)
            {
                selected.Add(transition);
                continue;
            }

            if (transition.IsDefault)
            {
                fallback ??= transition;
                continue;
            }

            if (string.IsNullOrWhiteSpace(transition.Condition))
            {
                selected.Add(transition);
            }
            else
            {
                var evaluated = evaluator.EvaluateCondition(transition.Condition, scope);
                if (!evaluated.TryGetValue(out var holds))
                {
                    return evaluated.Error!;
                }

                if (holds)
                {
                    selected.Add(transition);
                }
            }

            if (outgoing == ActivityOutgoing.Exclusive && selected.Count > 0)
            {
                break;
            }
        }

        // 默认出边只作兜底：条件边一条都没选中时才走
        if (selected.Count == 0 && fallback is not null)
        {
            selected.Add(fallback);
        }

        return selected.Count == 0
            ? Error.Validation(WorkflowErrors.DefinitionInvalid, WorkflowMessages.InstanceNoTransition, MessageArguments.Of(("node", node.Id)))
            : selected;
    }
}
