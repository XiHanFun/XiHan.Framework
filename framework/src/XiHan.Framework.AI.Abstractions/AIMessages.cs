// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions;

/// <summary>
/// AI 子系统的消息键
/// </summary>
/// <remarks>
/// 各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>（RFC-0010）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class AIMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "ai";

    /// <summary>
    /// Provider 未配置
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>
    /// </remarks>
    public const string ProviderNotFound = "ai.provider.not_found";

    /// <summary>
    /// Provider 种类没有登记工厂
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>、<c>kind</c>
    /// </remarks>
    public const string ProviderKindUnknown = "ai.provider.kind_unknown";

    /// <summary>
    /// 没给 Provider 名而目录没有默认聊天 Provider
    /// </summary>
    /// <remarks>
    /// 不带参数；错误码 <see cref="AIErrors.ProviderNotFound"/>
    /// </remarks>
    public const string DefaultProviderMissing = "ai.provider.default_missing";

    /// <summary>
    /// 没给 Provider 名而目录没有默认嵌入 Provider
    /// </summary>
    /// <remarks>
    /// 不带参数；错误码 <see cref="AIErrors.ProviderNotFound"/>
    /// </remarks>
    public const string DefaultEmbeddingProviderMissing = "ai.provider.embedding_default_missing";

    /// <summary>
    /// Provider 配置不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>、<c>reason</c>
    /// </remarks>
    public const string ProviderInvalid = "ai.provider.invalid";

    /// <summary>
    /// 提示词模板不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>
    /// </remarks>
    public const string PromptNotFound = "ai.prompt.not_found";

    /// <summary>
    /// 提示词参数缺失
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>、<c>argument</c>
    /// </remarks>
    public const string PromptArgumentMissing = "ai.prompt.argument_missing";

    /// <summary>
    /// 工具不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>
    /// </remarks>
    public const string ToolNotFound = "ai.tool.not_found";

    /// <summary>
    /// 工具名重复
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>、<c>first</c>、<c>second</c>
    /// </remarks>
    public const string ToolDuplicate = "ai.tool.duplicate";

    /// <summary>
    /// 工具参数无法序列化
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>、<c>argument</c>
    /// </remarks>
    public const string ToolArgumentInvalid = "ai.tool.argument_invalid";

    /// <summary>
    /// 请求被护栏拦截
    /// </summary>
    /// <remarks>
    /// 参数：<c>guardrail</c>、<c>reason</c>
    /// </remarks>
    public const string GuardrailBlocked = "ai.guardrail.blocked";

    /// <summary>
    /// 护栏检查失败
    /// </summary>
    /// <remarks>
    /// 参数：<c>guardrail</c>、<c>reason</c>
    /// </remarks>
    public const string GuardrailFailed = "ai.guardrail.failed";

    /// <summary>
    /// 命中敏感词
    /// </summary>
    /// <remarks>
    /// 参数：<c>keyword</c>
    /// </remarks>
    public const string GuardrailKeyword = "ai.guardrail.keyword";

    /// <summary>
    /// 疑似提示注入
    /// </summary>
    public const string GuardrailInjection = "ai.guardrail.injection";

    /// <summary>
    /// 模型端点不可达或返回错误
    /// </summary>
    /// <remarks>
    /// 参数：<c>provider</c>、<c>reason</c>
    /// </remarks>
    public const string ModelUnavailable = "ai.model.unavailable";

    /// <summary>
    /// 模型调用超时
    /// </summary>
    /// <remarks>
    /// 参数：<c>provider</c>
    /// </remarks>
    public const string ModelTimeout = "ai.model.timeout";

    /// <summary>
    /// 嵌入维度不一致
    /// </summary>
    /// <remarks>
    /// 参数：<c>actual</c>、<c>expected</c>
    /// </remarks>
    public const string KnowledgeDimensions = "ai.knowledge.dimensions";

    /// <summary>
    /// 知识库存储未装配或不可达
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string KnowledgeUnavailable = "ai.knowledge.unavailable";

    /// <summary>
    /// 请求不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string RequestInvalid = "ai.request.invalid";

    /// <summary>
    /// 外部 MCP 服务在时限内没有应答
    /// </summary>
    /// <remarks>
    /// 参数：<c>seconds</c>；读取工具清单超时的原因
    /// </remarks>
    public const string McpTimeout = "ai.mcp.timeout";

    /// <summary>
    /// 外部 MCP 工具没有调成
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>（对方的工具名）
    /// </remarks>
    public const string McpCallFailed = "ai.mcp.call_failed";

    /// <summary>
    /// 外部 MCP 工具在时限内没有应答
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>（对方的工具名）、<c>seconds</c>
    /// </remarks>
    public const string McpCallTimeout = "ai.mcp.call_timeout";

    /// <summary>
    /// 外部 MCP 工具的返回过长，后面的截掉了
    /// </summary>
    /// <remarks>
    /// 不带参数；接在截断处后面
    /// </remarks>
    public const string McpResultTruncated = "ai.mcp.result_truncated";

    /// <summary>
    /// 外部 MCP 工具没有返回文字
    /// </summary>
    public const string McpResultEmpty = "ai.mcp.result_empty";

    /// <summary>
    /// 本包的消息目录
    /// </summary>
    public static MessageCatalog Catalog => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(AIMessages));
}
