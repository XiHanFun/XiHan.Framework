// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 建表用例的分表实体，带一个按表命名的索引
/// </summary>
[SugarTable("split_creation_{year}{month}{day}")]
[SplitTable(SplitType.Month)]
[SugarIndex("ix_{split_table}_text", nameof(Text), OrderByType.Asc)]
public sealed class SplitCreationRecord : IEntity<Guid>
{
    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 分表字段
    /// </summary>
    [SplitField]
    public DateTime RecordedAt { get; set; }

    /// <summary>
    /// 内容
    /// </summary>
    public string Text { get; set; } = string.Empty;
}
