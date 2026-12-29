// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Instances;

namespace XiHan.Framework.Workflow.Abstractions.ExternalTasks;

/// <summary>
/// 单个外部任务的操作：批量方法的特例
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class WorkflowExternalTaskServiceExtensions
{
    /// <summary>
    /// 完成一个外部任务
    /// </summary>
    /// <param name="service">外部任务服务</param>
    /// <param name="completion">任务 ID、工作者与输出</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例执行后的状态；任务不存在或没有持锁为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> CompleteAsync(this IWorkflowExternalTaskService service, ExternalTaskCompletion completion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.CompleteAsync([completion], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 报告一个外部任务失败
    /// </summary>
    /// <param name="service">外部任务服务</param>
    /// <param name="failure">任务 ID、工作者、错误说明与多久后重试</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>记下失败为成功；任务不存在或没有持锁为错误</returns>
    public static async ValueTask<Result> FailAsync(this IWorkflowExternalTaskService service, ExternalTaskFailure failure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.FailAsync([failure], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 延长一个外部任务的锁
    /// </summary>
    /// <param name="service">外部任务服务</param>
    /// <param name="extension">任务 ID、工作者与新的时长</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>延长成功为成功；任务不存在或没有持锁为错误</returns>
    public static async ValueTask<Result> ExtendLockAsync(this IWorkflowExternalTaskService service, ExternalTaskLockExtension extension, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.ExtendLockAsync([extension], cancellationToken).ConfigureAwait(false))[0];
    }
}
