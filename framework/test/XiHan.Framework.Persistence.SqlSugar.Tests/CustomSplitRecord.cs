// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 按自定义规则分表的实体
/// </summary>
[SugarTable("custom_split_records")]
[SplitTable(SplitType._Custom01, typeof(RegionSplitTableService))]
public sealed class CustomSplitRecord : IEntity<Guid>
{
    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 区域，决定落在哪张分表
    /// </summary>
    [SplitField]
    public string Region { get; set; } = string.Empty;

    /// <summary>
    /// 内容
    /// </summary>
    public string Text { get; set; } = string.Empty;
}
