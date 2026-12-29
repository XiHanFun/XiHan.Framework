// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 大批量写入用的实体
/// </summary>
/// <remarks>
/// 三个 <see cref="DateTimeOffset"/> 列经约定的转换器写入，SqlSugar 的多行写入给这种列每行生成一个参数；不实现软删除，删除即物理删除
/// </remarks>
[SugarTable("bulk_record")]
public sealed class BulkRecord : IEntity<Guid>, IHasCreationTime, IHasModificationTime, IHasConcurrencyStamp
{
    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 内容
    /// </summary>
    [StringLength(64)]
    public string Text { get; set; } = string.Empty;

    /// <summary>
    /// 序号
    /// </summary>
    public int Amount { get; set; }

    /// <summary>
    /// 到期时刻
    /// </summary>
    public DateTimeOffset Due { get; set; }

    /// <inheritdoc />
    public DateTimeOffset CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTimeOffset? ModifiedAt { get; set; }

    /// <inheritdoc />
    public string ConcurrencyStamp { get; set; } = string.Empty;
}
