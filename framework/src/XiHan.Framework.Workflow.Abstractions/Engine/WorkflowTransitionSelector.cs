// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
    /// <param name="node">流程节点</param>
    /// <param name="transitions">节点的出边，按优先级排好</param>
    /// <param name="outgoing">出边选择方式</param>
    /// <param name="evaluator">条件的求值器</param>
    /// <param name="scope">条件求值的作用域：实例变量</param>
    /// <returns>要走的出边，至少一条；条件求值失败或一条都没选中为错误</returns>
    public static Result<IReadOnlyList<WorkflowTransition>> Select(WorkflowNode node, IReadOnlyList<WorkflowTransition> transitions, ActivityOutgoing outgoing, IWorkflowExpressionEvaluator evaluator, ExpressionScope scope)
    {
        var selected = new List<WorkflowTransition>();
        WorkflowTransition? fallback = null;
        // 按顺序逐条看出边，决定要不要走
        foreach (var transition in transitions)
        {
            // 并行网关：不看条件，全部都走
            if (outgoing == ActivityOutgoing.All)
            {
                selected.Add(transition);
                continue;
            }

            // 默认出边先记着不走，只记第一条
            if (transition.IsDefault)
            {
                fallback ??= transition;
                continue;
            }

            // 没写条件：视为成立
            if (string.IsNullOrWhiteSpace(transition.Condition))
            {
                selected.Add(transition);
            }
            else
            {
                var evaluated = evaluator.EvaluateCondition(transition.Condition, scope);
                // 条件求值出错：整次选择失败，不当作不成立
                if (!evaluated.TryGetValue(out var holds))
                {
                    return evaluated.Error!;
                }

                // 条件成立才选中
                if (holds)
                {
                    selected.Add(transition);
                }
            }

            // 独占：选中第一条就够了，后面的不再求值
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
