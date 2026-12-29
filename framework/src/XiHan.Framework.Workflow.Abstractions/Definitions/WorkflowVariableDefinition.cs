// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Definitions;

/// <summary>
/// 定义声明的变量：启动时缺省补默认值，必填且没给值则启动失败
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record WorkflowVariableDefinition
{
    /// <summary>
    /// 变量名
    /// </summary>
    public required string Name
    {
        get => field;
        init => field = WorkflowDefinitionRules.IsValidVariableName(value) ? value : throw new ArgumentException("The variable name must not be empty.", nameof(value));
    }

    /// <summary>
    /// 是否必填
    /// </summary>
    public bool Required { get; init; }

    /// <summary>
    /// 默认值
    /// </summary>
    /// <remarks>
    /// 没有为 <see langword="null"/>
    /// </remarks>
    public JsonNode? DefaultValue { get; init; }

    /// <summary>
    /// 说明
    /// </summary>
    public string? Description { get; init; }
}
