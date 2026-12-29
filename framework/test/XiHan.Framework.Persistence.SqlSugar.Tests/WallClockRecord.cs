// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 带 <see cref="DateTime"/> 列的实体
/// </summary>
[SugarTable("wall_clock_record")]
public sealed class WallClockRecord : IWallClockRecord
{
    /// <inheritdoc />
    public Guid Id { get; set; }

    /// <inheritdoc />
    public DateTime RecordedAt { get; set; }

    /// <inheritdoc />
    public DateTime? ClosedAt { get; set; }
}
