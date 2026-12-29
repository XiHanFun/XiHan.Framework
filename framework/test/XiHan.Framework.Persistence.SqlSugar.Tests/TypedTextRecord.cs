// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 字符串属性对应 PostgreSQL 非文本列的实体
/// </summary>
/// <remarks>
/// 这些列不收 <c>text</c> 类型的参数
/// </remarks>
[SugarTable("typed_text_record")]
public sealed class TypedTextRecord : IEntity<Guid>
{
    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 存成 <c>jsonb</c> 的文本
    /// </summary>
    [SugarColumn(ColumnDataType = "jsonb")]
    public string Payload { get; set; } = "{}";

    /// <summary>
    /// 存成 <c>uuid</c> 的文本
    /// </summary>
    [SugarColumn(ColumnDataType = "uuid")]
    public string Reference { get; set; } = string.Empty;
}
