// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Instances;

namespace XiHan.Framework.Workflow.Abstractions.Tasks;

/// <summary>
/// 单个任务的操作：批量方法的特例
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class WorkflowTaskServiceExtensions
{
    /// <summary>
    /// 完成一个任务
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="completion">任务 ID、操作者、结果、意见与变量</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例执行后的状态；操作者不是指派人或结果不被允许等为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> CompleteAsync(this IWorkflowTaskService service, UserTaskCompletion completion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.CompleteAsync([completion], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 转办一个任务
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="transfer">任务 ID、操作者、新的指派人与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>转办完成为成功；操作者不是指派人或目标已是指派人等为错误</returns>
    public static async ValueTask<Result> TransferAsync(this IWorkflowTaskService service, UserTaskTransfer transfer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.TransferAsync([transfer], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 给一个任务加签
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="addition">任务 ID、操作者、增加的指派人与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>加签完成为成功；操作者不是指派人或没有新的指派人等为错误</returns>
    public static async ValueTask<Result> AddAssigneesAsync(this IWorkflowTaskService service, UserTaskAddition addition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.AddAssigneesAsync([addition], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 认领一个任务
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="claim">任务 ID 与认领人</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>认领完成为成功；已被别人认领或策略不支持等为错误</returns>
    public static async ValueTask<Result> ClaimAsync(this IWorkflowTaskService service, UserTaskClaim claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.ClaimAsync([claim], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 释放一个任务的认领
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="release">任务 ID 与操作者</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>释放完成为成功；操作者不是认领人等为错误</returns>
    public static async ValueTask<Result> ReleaseAsync(this IWorkflowTaskService service, UserTaskRelease release, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.ReleaseAsync([release], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 退回一个任务
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="request">任务 ID、操作者、目标与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例退回后的状态；操作者不是指派人或定不出目标等为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> ReturnAsync(this IWorkflowTaskService service, UserTaskReturn request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.ReturnAsync([request], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 催办一个任务
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="urge">任务 ID、催办人与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>催办完成为成功；任务不存在或实例不在运行中为错误</returns>
    public static async ValueTask<Result> UrgeAsync(this IWorkflowTaskService service, UserTaskUrge urge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.UrgeAsync([urge], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 给一个任务减签
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="removal">任务 ID、操作者、撤下的指派人与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>减签完成为成功；有人不能减或减完会直接得出结论等为错误</returns>
    public static async ValueTask<Result> RemoveAssigneesAsync(this IWorkflowTaskService service, UserTaskRemoval removal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.RemoveAssigneesAsync([removal], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 撤销一票
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="revocation">节点实例 ID、操作者与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例撤销后的状态；没有可撤销的一票或下一步已办理为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> RevokeAsync(this IWorkflowTaskService service, UserTaskRevocation revocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.RevokeAsync([revocation], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// 重新提交一个任务
    /// </summary>
    /// <param name="service">用户任务服务</param>
    /// <param name="resubmission">任务 ID、操作者、变量与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>所属实例执行后的状态；操作者不是发起人或不是重新提交任务等为错误</returns>
    public static async ValueTask<Result<WorkflowInstance>> ResubmitAsync(this IWorkflowTaskService service, UserTaskResubmission resubmission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return (await service.ResubmitAsync([resubmission], cancellationToken).ConfigureAwait(false))[0];
    }
}
