// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Mcp;

/// <summary>
/// MCP 协议适配器的消息键
/// </summary>
/// <remarks>
/// 各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>，特性装配时注册 <see cref="Catalog"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class McpMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "protocols.mcp";

    /// <summary>
    /// 请求体不是合法的 JSON
    /// </summary>
    public const string MessageNotJson = "protocols.mcp.message_not_json";

    /// <summary>
    /// 消息不是合法的 JSON-RPC 2.0 请求
    /// </summary>
    public const string MessageInvalid = "protocols.mcp.message_invalid";

    /// <summary>
    /// MCP 协议版本不受支持
    /// </summary>
    /// <remarks>
    /// 参数：<c>version</c>、<c>supported</c>
    /// </remarks>
    public const string VersionUnsupported = "protocols.mcp.version_unsupported";

    /// <summary>
    /// HTTP 请求的源不被允许
    /// </summary>
    /// <remarks>
    /// 参数：<c>origin</c>
    /// </remarks>
    public const string OriginDenied = "protocols.mcp.origin_denied";

    /// <summary>
    /// HTTP 请求的内容类型不是 JSON
    /// </summary>
    /// <remarks>
    /// 参数：<c>contentType</c>
    /// </remarks>
    public const string ContentTypeInvalid = "protocols.mcp.content_type_invalid";

    /// <summary>
    /// HTTP 请求体超过上限
    /// </summary>
    /// <remarks>
    /// 参数：<c>max</c>
    /// </remarks>
    public const string BodyTooLarge = "protocols.mcp.request_body_too_large";

    /// <summary>
    /// 方法不受支持
    /// </summary>
    /// <remarks>
    /// 参数：<c>method</c>
    /// </remarks>
    public const string MethodUnknown = "protocols.mcp.method_unknown";

    /// <summary>
    /// tool 未登记
    /// </summary>
    /// <remarks>
    /// 参数：<c>tool</c>
    /// </remarks>
    public const string ToolUnknown = "protocols.mcp.tool_unknown";

    /// <summary>
    /// 推导出的 tool 名不合法
    /// </summary>
    /// <remarks>
    /// 服务端建立之后登记的一组被拒时的文案（ADR-0251）。参数：<c>name</c>（tool 名）、<c>id</c>（操作 ID）
    /// </remarks>
    public const string ToolNameInvalid = "protocols.mcp.tool_name_invalid";

    /// <summary>
    /// 两个操作的 tool 名相同
    /// </summary>
    /// <remarks>
    /// 服务端建立之后登记的一组被拒时的文案（ADR-0251）。参数：<c>name</c>（tool 名）、<c>existing</c>（已占用这个名字的操作 ID）、<c>id</c>（新增的操作 ID）
    /// </remarks>
    public const string ToolNameDuplicate = "protocols.mcp.tool_name_duplicate";

    /// <summary>
    /// tool 的参数不是 JSON 对象
    /// </summary>
    /// <remarks>
    /// 参数：<c>tool</c>
    /// </remarks>
    public const string ArgumentsInvalid = "protocols.mcp.arguments_invalid";

    /// <summary>
    /// 命令行宿主里 <c>mcp</c> 命令（stdio 传输）的说明
    /// </summary>
    public const string StdioDescription = "protocols.mcp.stdio_description";

    /// <summary>
    /// 本包的消息目录
    /// </summary>
    public static MessageCatalog Catalog => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(McpMessages));
}
