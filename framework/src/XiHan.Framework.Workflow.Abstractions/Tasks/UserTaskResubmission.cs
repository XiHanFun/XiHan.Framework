// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Tasks;

/// <summary>
/// 重新提交请求：发起人办理退回给他的任务，流程从开始节点再走
/// </summary>
/// <remarks>
/// 以后加字段只加初始化器属性、不改构造签名（ADR-0142）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record UserTaskResubmission
{
    /// <summary>
    /// 创建重新提交请求
    /// </summary>
    /// <param name="taskId">重新提交的任务 ID</param>
    /// <param name="actorId">操作者（发起人）</param>
    public UserTaskResubmission(string taskId, string actorId)
    {
        TaskId = taskId;
        ActorId = actorId;
    }

    /// <summary>
    /// 重新提交的任务 ID
    /// </summary>
    public string TaskId { get; }

    /// <summary>
    /// 操作者（发起人）
    /// </summary>
    public string ActorId { get; }

    /// <summary>
    /// 合并进实例变量的值（改过的表单）
    /// </summary>
    public JsonObject? Variables { get; init; }

    /// <summary>
    /// 意见（写进节点历史与事件）
    /// </summary>
    public string? Comment { get; init; }
}
