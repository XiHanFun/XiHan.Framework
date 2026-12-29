// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using SqlSugar;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 各种文本列都有一个的实体
/// </summary>
/// <remarks>
/// 每种列在 SqlSugar 的多行写入里走不同的分支。实现软删除，删除时整行写回
/// </remarks>
[SugarTable("text_value_record")]
public sealed class TextValueRecord : IEntity<Guid>, ISoftDeletable
{
    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 定长文本
    /// </summary>
    [StringLength(200)]
    public string Text { get; set; } = string.Empty;

    /// <summary>
    /// 长文本
    /// </summary>
    [LongText]
    public string? Body { get; set; }

    /// <summary>
    /// 按非 Unicode 文本传的列，只放 ASCII
    /// </summary>
    [SugarColumn(ColumnDataType = "varchar", Length = 200, SqlParameterDbType = System.Data.DbType.AnsiString)]
    public string Ansi { get; set; } = string.Empty;

    /// <summary>
    /// 序列化成 JSON 的列
    /// </summary>
    [SugarColumn(IsJson = true, ColumnDataType = StaticConfig.CodeFirst_BigString)]
    public TextValueNote Note { get; set; } = new();

    /// <inheritdoc />
    public bool IsDeleted { get; set; }

    /// <inheritdoc />
    public DateTimeOffset? DeletedAt { get; set; }
}
