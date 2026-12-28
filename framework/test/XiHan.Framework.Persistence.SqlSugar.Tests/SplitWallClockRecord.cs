// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
