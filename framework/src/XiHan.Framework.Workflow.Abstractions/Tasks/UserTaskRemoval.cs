// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Tasks;

/// <summary>
/// 给一个用户任务减签：撤下还没表态的指派人
/// </summary>
/// <remarks>
/// <c>Any</c> / <c>All</c> 删掉他们的任务，<c>Sequential</c> 从队列里拿掉。以后加字段只加初始化器属性、不改构造签名（ADR-0142）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record UserTaskRemoval
{
    /// <summary>
    /// 创建给一个用户任务减签
    /// </summary>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者（当前指派人）</param>
    public UserTaskRemoval(string taskId, string actorId)
    {
        TaskId = taskId;
        ActorId = actorId;
    }

    /// <summary>
    /// 任务 ID
    /// </summary>
    public string TaskId { get; }

    /// <summary>
    /// 操作者（当前指派人）
    /// </summary>
    public string ActorId { get; }

    /// <summary>
    /// 要撤下的指派人
    /// </summary>
    public required IReadOnlyList<string> AssigneeIds { get; init; }

    /// <summary>
    /// 意见（写进事件）
    /// </summary>
    public string? Comment { get; init; }
}
