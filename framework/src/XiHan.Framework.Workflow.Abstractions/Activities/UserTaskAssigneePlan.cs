// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 用户任务节点定下的指派人
/// </summary>
/// <param name="Assignees">指派人（去重、保序）</param>
/// <param name="AutoOutcome">没有指派人、按策略自动完成时的结果；有指派人时为空</param>
internal sealed record UserTaskAssigneePlan(IReadOnlyList<string> Assignees, string? AutoOutcome);
