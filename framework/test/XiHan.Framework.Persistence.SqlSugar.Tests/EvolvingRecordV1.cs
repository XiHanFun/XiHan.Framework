// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 演进前的表结构：只有主键与名字
/// </summary>
[SugarTable("evolving_record")]
public sealed class EvolvingRecordV1
{
    /// <summary>
    /// 主键
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// 名字
    /// </summary>
    public string Name { get; set; } = string.Empty;
}
