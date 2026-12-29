// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 主键里带枚举、数字与日期的实体
/// </summary>
[SugarTable("numbered_key_record")]
public sealed class NumberedKeyRecord : ICompositeKeyRecord
{
    /// <inheritdoc />
    public Guid Id { get; set; }

    /// <summary>
    /// 类别，主键的一列
    /// </summary>
    [SugarColumn(IsPrimaryKey = true)]
    public ConditionalKind Kind { get; set; }

    /// <summary>
    /// 序号，主键的一列
    /// </summary>
    [SugarColumn(IsPrimaryKey = true)]
    public long Serial { get; set; }

    /// <summary>
    /// 日期，主键的一列
    /// </summary>
    [SugarColumn(IsPrimaryKey = true)]
    public DateOnly Day { get; set; }

    /// <inheritdoc />
    [StringLength(64)]
    public string Name { get; set; } = string.Empty;
}
