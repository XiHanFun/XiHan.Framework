// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 外部 MCP 服务报的一个工具
/// </summary>
/// <param name="Name">对方的工具名，文法由对方定</param>
/// <param name="Description">说明；没有时为 <see langword="null"/></param>
/// <param name="InputSchema">输入 Schema</param>
/// <param name="IsReadOnly">对方是否声明它只读，只是声明，不保证属实</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record McpRemoteTool(string Name, string? Description, JsonElement InputSchema, bool IsReadOnly);
