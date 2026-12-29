// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Expressions;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 从书签恢复时的上下文：多了被消费的书签与恢复输入
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ActivityResumeContext : ActivityContext
{
    /// <summary>
    /// 由引擎创建
    /// </summary>
    /// <param name="definition">流程定义</param>
    /// <param name="instance">流程实例</param>
    /// <param name="node">流程节点</param>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="variables">实例变量的视图</param>
    /// <param name="services">服务提供者</param>
    /// <param name="invocation">本次执行的调用上下文</param>
    /// <param name="evaluator">表达式求值器</param>
    /// <param name="clock">时钟</param>
    /// <param name="bookmark">书签</param>
    /// <param name="inputs">恢复输入；没有输入时是空对象</param>
    internal ActivityResumeContext(WorkflowDefinition definition, WorkflowInstance instance, WorkflowNode node, WorkflowNodeInstance nodeInstance, WorkflowVariables variables, IServiceProvider services, InvocationContext invocation, IWorkflowExpressionEvaluator evaluator, TimeProvider clock, WorkflowBookmark bookmark, JsonObject inputs)
        : base(definition, instance, node, nodeInstance, variables, services, invocation, evaluator, clock)
    {
        Bookmark = bookmark;
        Inputs = inputs;
    }

    /// <summary>
    /// 被消费的书签
    /// </summary>
    public WorkflowBookmark Bookmark { get; }

    /// <summary>
    /// 恢复输入（信号载荷、任务完成输入、子流程回调等）
    /// </summary>
    public JsonObject Inputs { get; }

    /// <summary>
    /// 是否因节点超时恢复
    /// </summary>
    public bool IsTimeout => string.Equals(Bookmark.Kind, BookmarkKinds.NodeTimeout, StringComparison.Ordinal);
}
