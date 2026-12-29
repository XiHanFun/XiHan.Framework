// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 活动
/// </summary>
/// <remarks>
/// 节点的执行逻辑。作用域服务，每次节点执行在新作用域、新上下文里经完整内核管道调用；返回失败的结果即节点故障
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IActivity
{
    /// <summary>
    /// 执行
    /// </summary>
    /// <param name="context">活动执行的上下文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>活动的结果：完成、挂起、结束或终止实例；失败即节点故障</returns>
    ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken);
}
