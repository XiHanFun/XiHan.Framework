// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 要交给模型的一个外部工具
/// </summary>
/// <remarks>
/// 名字、说明与输入 Schema 由应用给，不取对方现在的：对方改了说明不会绕过应用的审核
/// </remarks>
/// <param name="Name">交给模型的名字，文法 <c>^[A-Za-z0-9_-]{1,64}$</c></param>
/// <param name="RemoteName">对方的工具名</param>
/// <param name="Description">给模型看的说明；没有时为 <see langword="null"/></param>
/// <param name="InputSchema">输入 Schema，必须是 JSON 对象</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record McpToolBinding(string Name, string RemoteName, string? Description, JsonElement InputSchema);
