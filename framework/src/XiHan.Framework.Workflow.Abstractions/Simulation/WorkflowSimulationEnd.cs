// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Simulation;

/// <summary>
/// 推演怎样结束
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public enum WorkflowSimulationEnd
{
    /// <summary>
    /// 走到结束节点，或所有路径都走完
    /// </summary>
    Completed = 0,

    /// <summary>
    /// 走到终止节点
    /// </summary>
    Terminated = 1,

    /// <summary>
    /// 出错或走到故障节点
    /// </summary>
    Faulted = 2,

    /// <summary>
    /// 绕回自己上游的节点（按假定的结果会循环）
    /// </summary>
    /// <remarks>
    /// 没有路径走到结束、终止或故障节点时才报告；几条并行路径汇到同一个节点不算循环，那个节点只走一次
    /// </remarks>
    Looped = 3,

    /// <summary>
    /// 汇合没有等齐，流程停在那里
    /// </summary>
    Stalled = 4,
}
