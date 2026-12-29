// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 主键里带时间的实体
/// </summary>
/// <remarks>
/// 除标识外另标两列主键：SqlSugar 按主键查写前写后的行时，<see cref="DateTime"/> 只留到毫秒，<see cref="DateTimeOffset"/> 转不回来
/// </remarks>
[SugarTable("timed_key_record")]
public sealed class TimedKeyRecord : ICompositeKeyRecord
{
    /// <inheritdoc />
    public Guid Id { get; set; }

    /// <summary>
    /// 记录时刻（UTC），主键的一列
    /// </summary>
    [SugarColumn(IsPrimaryKey = true)]
    public DateTime RecordedAt { get; set; }

    /// <summary>
    /// 发生时刻，主键的一列
    /// </summary>
    [SugarColumn(IsPrimaryKey = true)]
    public DateTimeOffset OccurredAt { get; set; }

    /// <inheritdoc />
    [StringLength(64)]
    public string Name { get; set; } = string.Empty;
}
