// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Tasks;

/// <summary>
/// 撤销请求：收回本人在一个用户任务节点上投下的一票
/// </summary>
/// <remarks>
/// 以节点实例定位（办理之后任务已经消费，节点实例还在）。以后加字段只加初始化器属性、不改构造签名（ADR-0142）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record UserTaskRevocation
{
    /// <summary>
    /// 创建撤销请求
    /// </summary>
    /// <param name="nodeInstanceId">办理过的节点实例 ID</param>
    /// <param name="actorId">操作者（投票的人）</param>
    public UserTaskRevocation(string nodeInstanceId, string actorId)
    {
        NodeInstanceId = nodeInstanceId;
        ActorId = actorId;
    }

    /// <summary>
    /// 办理过的节点实例 ID
    /// </summary>
    public string NodeInstanceId { get; }

    /// <summary>
    /// 操作者（投票的人）
    /// </summary>
    public string ActorId { get; }

    /// <summary>
    /// 意见（写进节点历史与事件）
    /// </summary>
    public string? Comment { get; init; }
}
