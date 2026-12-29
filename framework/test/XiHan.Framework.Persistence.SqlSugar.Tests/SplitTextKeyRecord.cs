// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 按月分表的字符串主键实体
/// </summary>
[SugarTable("split_text_keys_{year}{month}{day}")]
[SplitTable(SplitType.Month)]
public sealed class SplitTextKeyRecord : IEntity<string>
{
    /// <inheritdoc />
    [StringLength(64)]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// 记录时刻（UTC），决定落在哪张分表
    /// </summary>
    [SplitField]
    public DateTime RecordedAt { get; set; }

    /// <summary>
    /// 名字
    /// </summary>
    [StringLength(64)]
    public string Name { get; set; } = string.Empty;
}
