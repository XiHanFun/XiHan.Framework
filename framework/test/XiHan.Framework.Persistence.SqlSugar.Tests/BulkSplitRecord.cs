// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 大批量写入用的按月分表实体
/// </summary>
/// <remarks>
/// 两个 <see cref="DateTimeOffset"/> 列经约定的转换器写入，SqlSugar 的多行写入给这种列每行生成一个参数；<c>[SplitField]</c> 是 UTC 的 <see cref="DateTime"/> 列
/// </remarks>
[SugarTable("bulk_split_{year}{month}{day}")]
[SplitTable(SplitType.Month)]
public sealed class BulkSplitRecord : IEntity<Guid>, IHasCreationTime, IHasConcurrencyStamp
{
    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 记录时刻（UTC）
    /// </summary>
    /// <remarks>
    /// SqlSugar 据此决定落在哪张分表
    /// </remarks>
    [SplitField]
    public DateTime RecordedAt { get; set; }

    /// <summary>
    /// 内容
    /// </summary>
    [StringLength(64)]
    public string Text { get; set; } = string.Empty;

    /// <summary>
    /// 到期时刻
    /// </summary>
    public DateTimeOffset Due { get; set; }

    /// <inheritdoc />
    public DateTimeOffset CreatedAt { get; set; }

    /// <inheritdoc />
    public string ConcurrencyStamp { get; set; } = string.Empty;
}
