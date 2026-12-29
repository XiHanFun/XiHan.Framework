// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Instances;

namespace XiHan.Framework.Workflow.Abstractions.Simulation;

/// <summary>
/// 推演经过的一个节点
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WorkflowSimulationStep
{
    /// <summary>
    /// 节点 ID
    /// </summary>
    public required string NodeId { get; init; }

    /// <summary>
    /// 节点标题
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// 活动类型
    /// </summary>
    public required ActivityType ActivityType { get; init; }

    /// <summary>
    /// 用户任务解析出的指派人
    /// </summary>
    /// <remarks>
    /// 别的节点为空；没有指派人、按策略自动完成时也为空
    /// </remarks>
    public IReadOnlyList<string> Assignees { get; init; } = [];

    /// <summary>
    /// 走出这个节点的结果标签
    /// </summary>
    /// <remarks>
    /// 用户任务是假定的结果或自动完成的结果，别的节点为空
    /// </remarks>
    public string? Outcome { get; init; }

    /// <summary>
    /// 是否按规则推演过
    /// </summary>
    /// <remarks>
    /// 开始、结束、用户任务、判断、并行与汇合会推演；有外部作用的节点（HTTP、外部任务、子流程、延时、等待信号等）不执行，只按出边走过，为 <see langword="false"/>
    /// </remarks>
    public bool Simulated { get; init; }

    /// <summary>
    /// 在这一步出的错
    /// </summary>
    public WorkflowFault? Fault { get; init; }
}
