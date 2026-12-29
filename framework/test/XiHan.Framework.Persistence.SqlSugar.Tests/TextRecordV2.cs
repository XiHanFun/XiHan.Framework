// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 带定长字符串列的实体（第二版：多一列，<c>InitTables</c> 加列）
/// </summary>
[SugarTable("text_record")]
public sealed class TextRecordV2
{
    /// <summary>
    /// 标识
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// 名字
    /// </summary>
    [StringLength(10)]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 备注
    /// </summary>
    [StringLength(10)]
    public string? Note { get; set; }
}
