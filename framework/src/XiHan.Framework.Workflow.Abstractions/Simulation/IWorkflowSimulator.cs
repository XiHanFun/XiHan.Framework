// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Simulation;

/// <summary>
/// 流程推演：按给定的变量与假定的结果走一遍定义，不建实例、不写存储
/// </summary>
/// <remarks>
/// 用于发布前核对流程会经过哪些节点、每个用户任务会派给谁。在调用方的调用里执行，指派人按调用方的租户解析
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IWorkflowSimulator
{
    /// <summary>
    /// 推演一个定义
    /// </summary>
    /// <remarks>
    /// 定义不合法 → <see cref="WorkflowErrors.DefinitionInvalid"/>；缺必填变量、变量超限、假定的结果不在节点允许的范围 → <see cref="WorkflowErrors.InputInvalid"/>。推演中途的失败（解析不出指派人、条件求值失败、没有可走的出边）不作为错误返回，记在出错的那一步上
    /// </remarks>
    /// <param name="request">要推演的定义、起始变量、发起人与各用户任务假定的结果</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>走过的各步与结局；定义或入参不合法为校验错误</returns>
    ValueTask<Result<WorkflowSimulation>> SimulateAsync(WorkflowSimulationRequest request, CancellationToken cancellationToken);
}
