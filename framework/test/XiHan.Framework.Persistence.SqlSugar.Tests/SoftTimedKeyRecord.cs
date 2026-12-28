// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.ComponentModel.DataAnnotations;
using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 主键里带时刻、支持软删除的实体
/// </summary>
[SugarTable("soft_timed_key_record")]
public sealed class SoftTimedKeyRecord : ICompositeKeyRecord, ISoftDeletable
{
    /// <inheritdoc />
    public Guid Id { get; set; }

    /// <summary>
    /// 发生时刻，主键的一列
    /// </summary>
    [SugarColumn(IsPrimaryKey = true)]
    public DateTimeOffset OccurredAt { get; set; }

    /// <inheritdoc />
    [StringLength(64)]
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc />
    public bool IsDeleted { get; set; }

    /// <inheritdoc />
    public DateTimeOffset? DeletedAt { get; set; }
}
