// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Instances;

namespace XiHan.Framework.Workflow.Abstractions.Tasks;

/// <summary>
/// 用户任务
/// </summary>
/// <remarks>
/// 待办查询、完成、转办、加签与减签、撤销、退回与重新提交。查询只含当前调用租户下、实例运行中的任务，一律经 <see cref="QueryAsync"/> 分页（某人或某实例的待办给 <see cref="UserTaskQuery.AssigneeId"/> 或 <see cref="UserTaskQuery.InstanceId"/>，ADR-0149）；操作都是批量、逐项结果，语义见 <see cref="Engine.IWorkflowEngine"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IWorkflowTaskService
{
    /// <summary>
    /// 完成任务
    /// </summary>
    /// <remarks>
    /// 返回各任务所属实例执行后的状态。操作者不是指派人 → <see cref="WorkflowErrors.TaskDenied"/>，结果不在允许范围 → <see cref="WorkflowErrors.InputInvalid"/>
    /// </remarks>
    /// <param name="completions">要完成的任务：任务 ID、操作者、结果与意见等</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序；成功的是所属实例执行后的状态</returns>
    ValueTask<IReadOnlyList<Result<WorkflowInstance>>> CompleteAsync(IReadOnlyList<UserTaskCompletion> completions, CancellationToken cancellationToken);

    /// <summary>
    /// 转办
    /// </summary>
    /// <remarks>
    /// 目标已是指派人 → <see cref="WorkflowErrors.AssigneeExists"/>
    /// </remarks>
    /// <param name="transfers">要转办的任务：任务 ID、操作者与新的指派人</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> TransferAsync(IReadOnlyList<UserTaskTransfer> transfers, CancellationToken cancellationToken);

    /// <summary>
    /// 加签
    /// </summary>
    /// <remarks>
    /// 已是指派人的忽略，全部已是 → <see cref="WorkflowErrors.AssigneeExists"/>
    /// </remarks>
    /// <param name="additions">要加签的任务：任务 ID、操作者与增加的指派人</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> AddAssigneesAsync(IReadOnlyList<UserTaskAddition> additions, CancellationToken cancellationToken);

    /// <summary>
    /// 按条件查询待办，返回一页与总数
    /// </summary>
    /// <remarks>
    /// 只含调用方分区、实例 Running 的任务；过滤、排序与分页由存储执行，<see cref="UserTaskPage.Total"/> 是同条件的总数。指派人与实例都没给 → <see cref="WorkflowErrors.InputInvalid"/>（<see cref="WorkflowMessages.TaskQueryTargetMissing"/>）；<see cref="UserTaskQuery.Skip"/> 为负或 <see cref="UserTaskQuery.Take"/> 不在 1 到 <see cref="UserTaskQuery.MaxTake"/> 之间 → <see cref="WorkflowErrors.InputInvalid"/>（<see cref="WorkflowMessages.TaskQueryPageInvalid"/>）
    /// </remarks>
    /// <param name="query">过滤、排序与分页的条件，指派人与实例至少给一个</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>一页待办与总数；条件不合法为校验错误</returns>
    ValueTask<Result<UserTaskPage>> QueryAsync(UserTaskQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 认领（<c>Any</c> 策略）
    /// </summary>
    /// <remarks>
    /// 其他指派人的书签撤下；已被认领 → <see cref="WorkflowErrors.AssigneeExists"/>，策略不支持 → <see cref="WorkflowErrors.InputInvalid"/>
    /// </remarks>
    /// <param name="claims">要认领的任务与认领人</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> ClaimAsync(IReadOnlyList<UserTaskClaim> claims, CancellationToken cancellationToken);

    /// <summary>
    /// 释放认领：恢复其他指派人的书签
    /// </summary>
    /// <param name="releases">要释放认领的任务与操作者</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> ReleaseAsync(IReadOnlyList<UserTaskRelease> releases, CancellationToken cancellationToken);

    /// <summary>
    /// 退回到上游节点
    /// </summary>
    /// <remarks>
    /// 缺省为本节点之前最近完成的 <c>UserTask</c>，没有则 <c>Start</c> 之后的首个节点。以跳转实现。<see cref="UserTaskReturn.ToStarter"/> 退回发起人：未结束的节点全部作废，在开始节点给发起人一个重新提交的任务，实例不结束；实例没有发起人 → <see cref="WorkflowErrors.InputInvalid"/>（<see cref="WorkflowMessages.TaskNoStarter"/>），与目标节点同时给 → <see cref="WorkflowErrors.InputInvalid"/>（<see cref="WorkflowMessages.TaskReturnTargetConflict"/>）
    /// </remarks>
    /// <param name="returns">要退回的任务：任务 ID、操作者、目标与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序；成功的是所属实例退回后的状态</returns>
    ValueTask<IReadOnlyList<Result<WorkflowInstance>>> ReturnAsync(IReadOnlyList<UserTaskReturn> returns, CancellationToken cancellationToken);

    /// <summary>
    /// 催办：发布 <c>workflow.task.urged</c>，不改状态
    /// </summary>
    /// <param name="urges">要催办的任务与操作者</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> UrgeAsync(IReadOnlyList<UserTaskUrge> urges, CancellationToken cancellationToken);

    /// <summary>
    /// 减签：撤下还没办理的指派人
    /// </summary>
    /// <remarks>
    /// 操作者必须是该任务的指派人。<c>Any</c> / <c>All</c> 删掉他们的任务，<c>Sequential</c> 从队列里拿掉；已办理的、正轮到的与操作者自己不能减 → <see cref="WorkflowErrors.InputInvalid"/>（<see cref="WorkflowMessages.TaskNotRemovable"/>），减完节点会立即得出结论（<c>All</c> 的阈值按剩下的人数重算）→ <see cref="WorkflowErrors.InputInvalid"/>（<see cref="WorkflowMessages.TaskRemovalDecides"/>）。发布 <c>workflow.task.removed</c>
    /// </remarks>
    /// <param name="removals">要减签的任务：任务 ID、操作者与撤下的指派人</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> RemoveAssigneesAsync(IReadOnlyList<UserTaskRemoval> removals, CancellationToken cancellationToken);

    /// <summary>
    /// 撤销：收回本人在节点上的一票，节点重新等他办理
    /// </summary>
    /// <remarks>
    /// 别人的票保留。节点还在等待时（<c>All</c> 任一投票人、<c>Sequential</c> 最后一个通过的人）直接收回；节点已经完成时只有作出最后一票的人能撤销，且之后只走过判断与网关、到达的用户任务都还没人办理、没有别的分支在走，节点重新打开、那些任务作废。节点实例不存在或在别的分区、不是用户任务、操作者在上面没有可撤销的一票 → <see cref="WorkflowErrors.BookmarkNotFound"/>（<see cref="WorkflowMessages.TaskNothingToRevoke"/>），下一步已办理、节点已被退回或跳过 → <see cref="WorkflowErrors.RevokeBlocked"/>。发布 <c>workflow.task.revoked</c>，作废的任务发 <c>workflow.task.removed</c>
    /// </remarks>
    /// <param name="revocations">要撤销的一票：节点实例 ID、操作者与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序；成功的是所属实例撤销后的状态</returns>
    ValueTask<IReadOnlyList<Result<WorkflowInstance>>> RevokeAsync(IReadOnlyList<UserTaskRevocation> revocations, CancellationToken cancellationToken);

    /// <summary>
    /// 重新提交：发起人办理退回给他的任务，流程从开始节点再走
    /// </summary>
    /// <remarks>
    /// 变量先合并进实例。任务不是重新提交任务 → <see cref="WorkflowErrors.InputInvalid"/>（<see cref="WorkflowMessages.TaskNotResubmittable"/>）；重新提交任务经别的操作办理 → <see cref="WorkflowErrors.InputInvalid"/>（<see cref="WorkflowMessages.TaskResubmitOnly"/>）。发布 <c>workflow.task.completed</c>（结果 <c>resubmitted</c>）
    /// </remarks>
    /// <param name="resubmissions">要重新提交的任务：任务 ID、操作者、变量与意见</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长同序；成功的是所属实例执行后的状态</returns>
    ValueTask<IReadOnlyList<Result<WorkflowInstance>>> ResubmitAsync(IReadOnlyList<UserTaskResubmission> resubmissions, CancellationToken cancellationToken);
}
