// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 按月分表、带 <see cref="DateTime"/> 列的实体
/// </summary>
[SugarTable("split_wall_clocks_{year}{month}{day}")]
[SplitTable(SplitType.Month)]
public sealed class SplitWallClockRecord : IWallClockRecord
{
    /// <inheritdoc />
    public Guid Id { get; set; }

    /// <inheritdoc />
    [SplitField]
    public DateTime RecordedAt { get; set; }

    /// <inheritdoc />
    public DateTime? ClosedAt { get; set; }
}
