// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 结果处理器
/// </summary>
/// <remarks>
/// 带 <c>Outcome</c> 的结束节点执行时在实例锁内依次调用（登记为可枚举的作用域服务）；必须幂等，失败即节点故障
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IWorkflowOutcomeHandler
{
    /// <summary>
    /// 处理结果
    /// </summary>
    /// <param name="context">结果处理器的上下文，带结束节点声明的结果</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>处理成功为成功；失败即节点故障，后面的处理器不再执行</returns>
    ValueTask<Result> HandleAsync(WorkflowOutcomeContext context, CancellationToken cancellationToken);
}
