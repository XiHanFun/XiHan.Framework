// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.AI;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Chat;

/// <summary>
/// 一次聊天请求：消息、Provider、提示词模板与参数、要带上的工具、模型选项
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record AIChatRequest
{
    /// <summary>
    /// 消息
    /// </summary>
    public required IReadOnlyList<ChatMessage> Messages { get; init; }

    /// <summary>
    /// Provider 名
    /// </summary>
    /// <remarks>
    /// 空取目录的默认聊天 Provider（<see cref="Providers.IAIProviderCatalog.DefaultProvider"/>），没有默认即 <c>AI_NOTFOUND_001</c>
    /// </remarks>
    public string? Provider { get; init; }

    /// <summary>
    /// 提示词模板名
    /// </summary>
    /// <remarks>
    /// 渲染结果作为首条 <c>System</c> 消息
    /// </remarks>
    public string? Prompt { get; init; }

    /// <summary>
    /// 提示词参数
    /// </summary>
    public IReadOnlyDictionary<string, object?>? PromptArguments { get; init; }

    /// <summary>
    /// 要带上的工具名（目录里的名字）
    /// </summary>
    /// <remarks>
    /// 空表示不带目录里的工具
    /// </remarks>
    public IReadOnlyList<string> Tools { get; init; } = [];

    /// <summary>
    /// 目录之外、只给这次请求用的工具
    /// </summary>
    /// <remarks>
    /// 接在 <see cref="Tools"/> 后面，原样交给模型，如连接外部 MCP 服务得来的工具；与已选的工具或彼此重名即 <c>AI_VALIDATION_001</c>
    /// </remarks>
    public IReadOnlyList<AITool> ExtraTools { get; init; } = [];

    /// <summary>
    /// 模型选项
    /// </summary>
    /// <remarks>
    /// <see cref="Tools"/> 与 <see cref="ExtraTools"/> 有一样不为空时，其 <c>Tools</c> 被选出的工具覆盖
    /// </remarks>
    public ChatOptions? Options { get; init; }

    /// <summary>
    /// 跳过护栏
    /// </summary>
    /// <remarks>
    /// 默认 false
    /// </remarks>
    public bool SkipGuardrails { get; init; }
}
