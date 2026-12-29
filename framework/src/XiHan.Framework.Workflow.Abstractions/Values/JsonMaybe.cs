// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Values;

/// <summary>
/// 求值结果与 JSON 值之间的换算
/// </summary>
/// <remarks>
/// 求值得到的无值写回变量、输出与 JSON 时就是 JSON 的 null（ADR-0059）
/// </remarks>
internal static class JsonMaybe
{
    /// <summary>
    /// 无值换成 <see langword="null"/>
    /// </summary>
    /// <param name="value">求值结果</param>
    /// <returns>JSON 值；无值为 <see langword="null"/></returns>
    public static JsonNode? OrNull(this Maybe<JsonNode> value) => value.TryGetValue(out var node) ? node : null;
}
