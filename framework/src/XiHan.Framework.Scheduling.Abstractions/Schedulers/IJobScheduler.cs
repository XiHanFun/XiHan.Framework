// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Abstractions.Schedulers;

/// <summary>
/// 作业调度器（RFC-0013）
/// </summary>
/// <remarks>
/// 登记、暂停、触发、状态与历史。写入与按标识的操作都是批量、逐项结果（ADR-0148）：
/// <list type="bullet">
/// <item>结果与入参等长、同序；空集合不访问存储，返回空结果</item>
/// <item>重复项按入参顺序逐项施加，后一项看见前一项的效果</item>
/// <item>取消在开始前检查，已取消时抛出 <see cref="OperationCanceledException"/>；开始之后取消，已开始的项照常给出结果，尚未开始的项以 <c>KERNEL_CANCELLED_001</c> 结束，方法不抛出</item>
/// <item>存储不可达是该项的 <see cref="SchedulingErrors.StoreUnavailable"/>，不伪装成成功</item>
/// </list>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IJobScheduler
{
    /// <summary>
    /// 新增或整体替换作业与触发器（来源 Runtime）
    /// </summary>
    /// <remarks>
    /// 立即生效。作业类型未登记 → <see cref="SchedulingErrors.JobTypeNotRegistered"/>，定义不合法 → <see cref="SchedulingErrors.DefinitionInvalid"/>；作业或触发器的说明与数据（成员名与字符串值）有孤立的代理项也是定义不合法（ADR-0321）
    /// </remarks>
    /// <param name="definitions">要写入的作业定义</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果，一项失败不影响其他项</returns>
    ValueTask<IReadOnlyList<Result>> ScheduleAsync(IReadOnlyList<JobDefinition> definitions, CancellationToken cancellationToken);

    /// <summary>
    /// 删除作业与触发器
    /// </summary>
    /// <remarks>
    /// 进行中的运行照常结束。未登记 → <see cref="SchedulingErrors.JobNotFound"/>
    /// </remarks>
    /// <param name="names">要删除的作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果，一项失败不影响其他项</returns>
    ValueTask<IReadOnlyList<Result>> UnscheduleAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken);

    /// <summary>
    /// 暂停作业的全部触发器
    /// </summary>
    /// <remarks>
    /// 手动触发仍可用
    /// </remarks>
    /// <param name="names">要暂停的作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果，一项失败不影响其他项</returns>
    ValueTask<IReadOnlyList<Result>> PauseAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken);

    /// <summary>
    /// 恢复作业的全部触发器
    /// </summary>
    /// <remarks>
    /// 暂停期间错过的按 misfire 策略处理
    /// </remarks>
    /// <param name="names">要恢复的作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果，一项失败不影响其他项</returns>
    ValueTask<IReadOnlyList<Result>> ResumeAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken);

    /// <summary>
    /// 暂停单个触发器
    /// </summary>
    /// <remarks>
    /// 不存在 → <see cref="SchedulingErrors.TriggerNotFound"/>
    /// </remarks>
    /// <param name="keys">要暂停的触发器键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果，一项失败不影响其他项</returns>
    ValueTask<IReadOnlyList<Result>> PauseTriggersAsync(IReadOnlyList<TriggerKey> keys, CancellationToken cancellationToken);

    /// <summary>
    /// 恢复单个触发器
    /// </summary>
    /// <remarks>
    /// 不存在 → <see cref="SchedulingErrors.TriggerNotFound"/>
    /// </remarks>
    /// <param name="keys">要恢复的触发器键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果，一项失败不影响其他项</returns>
    ValueTask<IReadOnlyList<Result>> ResumeTriggersAsync(IReadOnlyList<TriggerKey> keys, CancellationToken cancellationToken);

    /// <summary>
    /// 在本实例立即运行并等待结果，按顺序逐项
    /// </summary>
    /// <remarks>
    /// 不受暂停与领导限制。未登记 → <see cref="SchedulingErrors.JobNotFound"/>，正在运行且不允许并发 → <see cref="SchedulingErrors.JobRunning"/>，本实例的调度器尚未启动或已开始停止 → <see cref="SchedulingErrors.SchedulerUnavailable"/>
    /// </remarks>
    /// <param name="requests">要运行的作业与各自的数据</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的运行结果：作业自己的结果，或没能开始的原因</returns>
    ValueTask<IReadOnlyList<Result>> TriggerAsync(IReadOnlyList<JobTriggerRequest> requests, CancellationToken cancellationToken);

    /// <summary>
    /// 入队一次立即到期的运行，由集群中任一节点运行，不等待
    /// </summary>
    /// <remarks>
    /// 返回一次性触发器的名字
    /// </remarks>
    /// <param name="requests">要入队的作业与各自的数据</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果：成功给一次性触发器的名字，失败给原因</returns>
    ValueTask<IReadOnlyList<Result<string>>> EnqueueAsync(IReadOnlyList<JobTriggerRequest> requests, CancellationToken cancellationToken);

    /// <summary>
    /// 请求取消运行
    /// </summary>
    /// <remarks>
    /// 本实例的运行立即取消其令牌，其他节点的在下一个轮询周期取消。不在运行中 → <see cref="SchedulingErrors.RunNotFound"/>
    /// </remarks>
    /// <param name="runIds">要取消的运行 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果；成功表示请求已受理，不代表运行已经停下</returns>
    ValueTask<IReadOnlyList<Result>> CancelRunsAsync(IReadOnlyList<string> runIds, CancellationToken cancellationToken);

    /// <summary>
    /// 按名取作业的状态
    /// </summary>
    /// <remarks>
    /// 与入参等长、同序，未登记的为无值，重复的名字各得一份；空集合不访问存储。存储读不到时整批失败（<see cref="SchedulingErrors.StoreUnavailable"/>），不当作未登记。单个作业用扩展方法 <c>FindStatusAsync(name)</c>
    /// </remarks>
    /// <param name="names">要查询的作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的状态，未登记的为无值；存储读不到时整批失败</returns>
    ValueTask<Result<IReadOnlyList<Maybe<JobStatus>>>> FindStatusesAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken);

    /// <summary>
    /// 分页列出作业的状态，按作业名的序数升序
    /// </summary>
    /// <remarks>
    /// 读到 <see cref="JobStatusPage.ContinuationToken"/> 为 <see langword="null"/> 为止；查询不合法 → <see cref="SchedulingErrors.StatusQueryInvalid"/>（HTTP 400），不进存储
    /// </remarks>
    /// <param name="query">分页条件</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>一页状态；查询不合法或存储读不到时为失败</returns>
    ValueTask<Result<JobStatusPage>> ListStatusesAsync(JobStatusQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 运行历史
    /// </summary>
    /// <remarks>
    /// 返回只读视图，不是存储记录。<see cref="JobRunQuery.Skip"/> 为负或 <see cref="JobRunQuery.Take"/> 不在 1 到 <see cref="JobRunQuery.MaxTake"/> 之间 → <see cref="SchedulingErrors.RunQueryInvalid"/>（HTTP 400），不进存储
    /// </remarks>
    /// <param name="query">过滤条件与分页</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>符合条件的运行；查询不合法或存储读不到时为失败</returns>
    ValueTask<Result<IReadOnlyList<JobRunView>>> ListRunsAsync(JobRunQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 运行历史的总数
    /// </summary>
    /// <remarks>
    /// 与 <see cref="ListRunsAsync"/> 同一组过滤项，不看分页（ADR-0053）
    /// </remarks>
    /// <param name="query">过滤条件；分页不参与计数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>符合条件的总数；存储读不到时为失败</returns>
    ValueTask<Result<long>> CountRunsAsync(JobRunQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 把运行时改过的代码作业恢复为代码定义
    /// </summary>
    /// <remarks>
    /// 来源回到 <see cref="JobSource.Code"/>，保留暂停状态与同名触发器的进度；作业没有代码定义 → <see cref="SchedulingErrors.CodeDefinitionNotFound"/>（ADR-0053）
    /// </remarks>
    /// <param name="names">要恢复为代码定义的作业名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、同序的逐项结果，一项失败不影响其他项</returns>
    ValueTask<IReadOnlyList<Result>> RestoreAsync(IReadOnlyList<JobName> names, CancellationToken cancellationToken);
}
