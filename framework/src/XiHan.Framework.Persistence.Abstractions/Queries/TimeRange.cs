// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Queries;

/// <summary>
/// 查询的时间范围提示（两端都含）
/// </summary>
/// <remarks>
/// 按时间分表 / 分区的 Provider 据此只扫描范围内的表。它不是过滤条件，见 <see cref="EntityQuery{T}.TimeRange"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record TimeRange
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <paramref name="from"/> 不能晚于 <paramref name="to"/>
    /// </remarks>
    /// <param name="from">起始时刻（含）</param>
    /// <param name="to">结束时刻（含）</param>
    public TimeRange(DateTimeOffset from, DateTimeOffset to)
    {
        if (from > to)
        {
            throw new ArgumentOutOfRangeException(nameof(to), to, $"'To' ({to:O}) must not be earlier than 'From' ({from:O}).");
        }

        From = from;
        To = to;
    }

    /// <summary>
    /// 起点（含）
    /// </summary>
    public DateTimeOffset From { get; }

    /// <summary>
    /// 终点（含）
    /// </summary>
    public DateTimeOffset To { get; }
}
