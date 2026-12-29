// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.Abstractions.Jobs;

/// <summary>
/// 一个作业
/// </summary>
/// <remarks>
/// 以 <c>AddJob&lt;TJob&gt;(name, schedule)</c> 登记为作用域服务；每次运行在新作用域、新上下文里经完整内核管道执行。返回失败或抛出异常都算运行失败（异常翻译为 <see cref="SchedulingErrors.JobFailed"/>）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IJob
{
    /// <summary>
    /// 运行
    /// </summary>
    /// <remarks>
    /// 取消与超时在 <see cref="InvocationContext.CancellationToken"/> 上，与操作的处理器一样不另传令牌（ADR-0157）
    /// </remarks>
    /// <param name="run">本次运行：运行 ID、计划时刻、触发来源与合并后的数据</param>
    /// <param name="context">调用上下文</param>
    /// <returns>作业的结果；失败会记进运行历史，并按作业的重试策略重试</returns>
    ValueTask<Result> RunAsync(JobRun run, InvocationContext context);
}
