// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Abstractions.Schedulers;

/// <summary>
/// <see cref="IJobScheduler"/> 的单项便利写法：单项是批量的特例
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class JobSchedulerExtensions
{
    /// <summary>
    /// 立即运行一个作业并等待结果
    /// </summary>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="name">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>作业的结果，或没能开始的原因</returns>
    public static async ValueTask<Result> TriggerAsync(this IJobScheduler scheduler, JobName name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        var results = await scheduler.TriggerAsync([new JobTriggerRequest(name)], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 带数据立即运行一个作业并等待结果
    /// </summary>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="name">作业名</param>
    /// <param name="data">覆盖作业数据的数据；不覆盖为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>作业的结果，或没能开始的原因</returns>
    public static async ValueTask<Result> TriggerAsync(this IJobScheduler scheduler, JobName name, JsonObject? data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        var results = await scheduler.TriggerAsync([new JobTriggerRequest(name) { Data = data }], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 按名字批量立即运行并等待结果
    /// </summary>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="names">要运行的作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的运行结果</returns>
    public static ValueTask<IReadOnlyList<Result>> TriggerAsync(this IJobScheduler scheduler, IReadOnlyList<JobName> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(names);
        return scheduler.TriggerAsync(names.Select(static name => new JobTriggerRequest(name)).ToList(), cancellationToken);
    }

    /// <summary>
    /// 取一个作业的状态
    /// </summary>
    /// <remarks>
    /// 未登记为无值；存储读不到时失败
    /// </remarks>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="name">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>作业的状态；未登记为无值，存储读不到时为失败</returns>
    public static async ValueTask<Result<Maybe<JobStatus>>> FindStatusAsync(this IJobScheduler scheduler, JobName name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        var statuses = await scheduler.FindStatusesAsync([name], cancellationToken).ConfigureAwait(false);
        // 批量查询整批失败时没有逐项结果，直接把那个失败还给调用方
        return statuses.TryGetValue(out var items) ? items[0] : statuses.Error!;
    }

    /// <summary>
    /// 登记一个作业
    /// </summary>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="definition">作业定义</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>登记成功；类型未登记、定义不合法或存储失败时为对应的错误</returns>
    public static async ValueTask<Result> ScheduleAsync(this IJobScheduler scheduler, JobDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        var results = await scheduler.ScheduleAsync([definition], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 删除一个作业
    /// </summary>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="name">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除成功；未登记或存储失败时为对应的错误</returns>
    public static async ValueTask<Result> UnscheduleAsync(this IJobScheduler scheduler, JobName name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        var results = await scheduler.UnscheduleAsync([name], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 暂停一个作业
    /// </summary>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="name">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>暂停成功；未登记或存储失败时为对应的错误</returns>
    public static async ValueTask<Result> PauseAsync(this IJobScheduler scheduler, JobName name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        var results = await scheduler.PauseAsync([name], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 恢复一个作业
    /// </summary>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="name">作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>恢复成功；未登记或存储失败时为对应的错误</returns>
    public static async ValueTask<Result> ResumeAsync(this IJobScheduler scheduler, JobName name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        var results = await scheduler.ResumeAsync([name], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 入队一次运行
    /// </summary>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="name">作业名</param>
    /// <param name="data">覆盖作业数据的数据；不覆盖为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>一次性触发器的名字；没能入队时为对应的错误</returns>
    public static async ValueTask<Result<string>> EnqueueAsync(this IJobScheduler scheduler, JobName name, JsonObject? data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        var results = await scheduler.EnqueueAsync([new JobTriggerRequest(name) { Data = data }], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 请求取消一次运行
    /// </summary>
    /// <param name="scheduler">作业调度器</param>
    /// <param name="runId">运行 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>请求已受理为成功，不代表运行已经停下；不在运行中时为找不到</returns>
    public static async ValueTask<Result> CancelRunAsync(this IJobScheduler scheduler, string runId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        var results = await scheduler.CancelRunsAsync([runId], cancellationToken).ConfigureAwait(false);
        return results[0];
    }
}
