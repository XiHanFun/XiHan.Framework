// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 按月分表、支持软删除的实体
/// </summary>
[SugarTable("soft_split_records_{year}{month}{day}")]
[SplitTable(SplitType.Month)]
public sealed class SoftDeletedSplitRecord : IEntity<Guid>, ISoftDeletable
{
    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 记录时刻（UTC），SqlSugar 据此决定落在哪张分表
    /// </summary>
    [SplitField]
    public DateTime RecordedAt { get; set; }

    /// <summary>
    /// 内容
    /// </summary>
    public string Text { get; set; } = string.Empty;

    /// <inheritdoc />
    public bool IsDeleted { get; set; }

    /// <inheritdoc />
    public DateTimeOffset? DeletedAt { get; set; }
}
