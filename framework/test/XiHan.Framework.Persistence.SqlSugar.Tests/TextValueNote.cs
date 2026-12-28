// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 存成 JSON 的附注
/// </summary>
public sealed record TextValueNote
{
    /// <summary>
    /// 附注的文字
    /// </summary>
    public string Text { get; init; } = string.Empty;
}
