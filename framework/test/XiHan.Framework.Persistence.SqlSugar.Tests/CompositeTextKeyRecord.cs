// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 主键由两列组成、其中一列是字符串的实体
/// </summary>
/// <remarks>
/// 除标识外自己另标一列主键：按实体删除要比对两列
/// </remarks>
[SugarTable("composite_text_key_record")]
public sealed class CompositeTextKeyRecord : ICompositeKeyRecord
{
    /// <inheritdoc />
    public Guid Id { get; set; }

    /// <summary>
    /// 归属，主键的另一列
    /// </summary>
    [SugarColumn(IsPrimaryKey = true)]
    [StringLength(64)]
    public string Scope { get; set; } = string.Empty;

    /// <inheritdoc />
    [StringLength(64)]
    public string Name { get; set; } = "old";
}
