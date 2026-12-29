// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
