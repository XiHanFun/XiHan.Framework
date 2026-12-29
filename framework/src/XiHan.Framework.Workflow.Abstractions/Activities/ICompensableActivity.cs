// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 可补偿的活动：实例被取消且定义启用补偿时，按完成顺序逆序调用
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public interface ICompensableActivity : IActivity
{
    /// <summary>
    /// 补偿已完成的执行
    /// </summary>
    /// <param name="context">活动执行的上下文，节点实例是当初完成的那一个</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>补偿成功为成功；失败只记日志，不影响其他节点的补偿</returns>
    ValueTask<Result> CompensateAsync(ActivityContext context, CancellationToken cancellationToken);
}
