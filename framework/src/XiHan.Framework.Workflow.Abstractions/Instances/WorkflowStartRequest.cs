// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Instances;

/// <summary>
/// 启动请求：按定义 ID 或名字（可带版本，缺省最新已发布）启动
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WorkflowStartRequest
{
    /// <summary>
    /// 定义 ID
    /// </summary>
    /// <remarks>
    /// 给出时忽略名字与版本
    /// </remarks>
    public string? DefinitionId { get; init; }

    /// <summary>
    /// 定义名
    /// </summary>
    public WorkflowName? Name { get; init; }

    /// <summary>
    /// 版本
    /// </summary>
    /// <remarks>
    /// 空为最新已发布版本
    /// </remarks>
    public int? Version { get; init; }

    /// <summary>
    /// 实例显示名
    /// </summary>
    /// <remarks>
    /// 空取定义的
    /// </remarks>
    public string? DisplayName { get; init; }

    /// <summary>
    /// 初始变量
    /// </summary>
    public JsonObject? Variables { get; init; }

    /// <summary>
    /// 关联 ID（业务键）
    /// </summary>
    /// <remarks>
    /// 不能有孤立的代理项，否则启动返回 <c>WORKFLOW_VALIDATION_002</c>：查重的锁键与事件的 <c>correlation</c> 扩展属性都要把它编成 UTF-8（ADR-0321）
    /// </remarks>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// 发起人
    /// </summary>
    /// <remarks>
    /// 不能有孤立的代理项，否则启动返回 <c>WORKFLOW_VALIDATION_002</c>（消息键 <c>workflow.instance.starter_invalid</c>）：它写进实例、待办与事件，是「我发起的」的查询条件与 <c>Starter</c> 规则解析出的处理人，宽松编码之后两个不同的发起人是同一个人（ADR-0334）
    /// </remarks>
    public string? StarterId { get; init; }

    /// <summary>
    /// 指定实例 ID（子流程用）
    /// </summary>
    /// <remarks>
    /// 只由引擎为子流程设置；空由引擎生成
    /// </remarks>
    internal string? InstanceId { get; init; }

    /// <summary>
    /// 父实例 ID（子流程用）
    /// </summary>
    /// <remarks>
    /// 只由引擎为子流程设置：调用方能写的话，可以伪造父链接，子实例结束时恢复别人子流程的书签
    /// </remarks>
    internal string? ParentInstanceId { get; init; }

    /// <summary>
    /// 父节点实例 ID（子流程用）
    /// </summary>
    /// <remarks>
    /// 只由引擎为子流程设置
    /// </remarks>
    internal string? ParentNodeInstanceId { get; init; }

    /// <summary>
    /// 嵌套深度（子流程用）
    /// </summary>
    /// <remarks>
    /// 只由引擎为子流程设置：调用方能写的话，负值能绕过 <see cref="WorkflowOptions.MaxSubWorkflowDepth"/>
    /// </remarks>
    internal int Depth { get; init; }

    /// <summary>
    /// 延迟启动
    /// </summary>
    /// <remarks>
    /// 实例创建后在该时刻才执行 <c>Start</c> 之后的节点；空或已过去则立即执行
    /// </remarks>
    public DateTimeOffset? StartAt { get; init; }

    /// <summary>
    /// 同一定义名与关联 ID 下已有未结束实例时的策略
    /// </summary>
    public WorkflowReusePolicy ReusePolicy { get; init; }
}
