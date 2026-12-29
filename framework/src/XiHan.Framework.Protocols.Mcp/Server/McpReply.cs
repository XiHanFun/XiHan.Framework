// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Protocols.Mcp.Server;

/// <summary>
/// 对一条 JSON-RPC 消息的答复
/// </summary>
/// <param name="Body">JSON-RPC 响应对象的 UTF-8 JSON</param>
/// <param name="IsMalformed">消息本身不合法（非 JSON 或非 JSON-RPC 2.0 请求）；HTTP 传输据此回 400</param>
internal sealed record McpReply(ReadOnlyMemory<byte> Body, bool IsMalformed);
