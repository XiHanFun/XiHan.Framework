// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
    /// 再次到达走过的节点（按假定的结果会循环）
    /// </summary>
    Looped = 3,

    /// <summary>
    /// 汇合没有等齐，流程停在那里
    /// </summary>
    Stalled = 4,
}
