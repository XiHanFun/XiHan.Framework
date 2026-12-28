// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
