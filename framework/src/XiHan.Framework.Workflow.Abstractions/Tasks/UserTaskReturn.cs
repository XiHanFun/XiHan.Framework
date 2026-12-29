// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Tasks;

/// <summary>
/// 退回请求：从本任务所在节点跳回上游节点
/// </summary>
/// <remarks>
/// 以后加字段只加初始化器属性、不改构造签名（ADR-0142）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record UserTaskReturn
{
    /// <summary>
    /// 创建退回请求
    /// </summary>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者（必须是指派人）</param>
    public UserTaskReturn(string taskId, string actorId)
    {
        TaskId = taskId;
        ActorId = actorId;
    }

    /// <summary>
    /// 任务 ID
    /// </summary>
    public string TaskId { get; }

    /// <summary>
    /// 操作者（必须是指派人）
    /// </summary>
    public string ActorId { get; }

    /// <summary>
    /// 目标节点
    /// </summary>
    /// <remarks>
    /// 空为本节点之前最近完成的 <c>UserTask</c> 节点，没有则 <c>Start</c> 之后的首个节点
    /// </remarks>
    public string? TargetNodeId { get; init; }

    /// <summary>
    /// 退回发起人
    /// </summary>
    /// <remarks>
    /// 在开始节点给发起人一个重新提交的任务（<see cref="UserTask.Resubmit"/>），实例不结束；与 <see cref="TargetNodeId"/> 只能给一个
    /// </remarks>
    public bool ToStarter { get; init; }

    /// <summary>
    /// 意见（写进节点历史与事件）
    /// </summary>
    public string? Comment { get; init; }
}
