// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Definitions;

namespace XiHan.Framework.Workflow.Abstractions.Simulation;

/// <summary>
/// 推演请求
/// </summary>
/// <remarks>
/// 以后加字段只加初始化器属性、不改构造签名（ADR-0142）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WorkflowSimulationRequest
{
    /// <summary>
    /// 创建推演请求
    /// </summary>
    /// <param name="definition">要推演的定义（草稿或已发布的都可以）</param>
    public WorkflowSimulationRequest(WorkflowDefinition definition)
    {
        Definition = definition;
    }

    /// <summary>
    /// 要推演的定义
    /// </summary>
    public WorkflowDefinition Definition { get; }

    /// <summary>
    /// 起始变量
    /// </summary>
    /// <remarks>
    /// 与启动一样补声明的缺省值、核对必填
    /// </remarks>
    public JsonObject? Variables { get; init; }

    /// <summary>
    /// 发起人
    /// </summary>
    public string? StarterId { get; init; }

    /// <summary>
    /// 假定的用户任务结果
    /// </summary>
    /// <remarks>
    /// 键是节点 ID；没给的节点按 <c>approved</c>
    /// </remarks>
    public IReadOnlyDictionary<string, string>? Outcomes { get; init; }
}
