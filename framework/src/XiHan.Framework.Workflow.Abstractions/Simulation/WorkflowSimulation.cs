// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Simulation;

/// <summary>
/// 推演结果
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WorkflowSimulation
{
    /// <summary>
    /// 按到达先后排列的步骤
    /// </summary>
    public required IReadOnlyList<WorkflowSimulationStep> Steps { get; init; }

    /// <summary>
    /// 推演怎样结束
    /// </summary>
    public required WorkflowSimulationEnd End { get; init; }

    /// <summary>
    /// 实例的结果
    /// </summary>
    /// <remarks>
    /// 走到带结果的结束节点时有值
    /// </remarks>
    public string? Outcome { get; init; }

    /// <summary>
    /// 停下的节点
    /// </summary>
    /// <remarks>
    /// <see cref="WorkflowSimulationEnd.Looped"/> 时是被绕回的节点，<see cref="WorkflowSimulationEnd.Faulted"/> 时是出错的节点
    /// </remarks>
    public string? StoppedAtNodeId { get; init; }
}
