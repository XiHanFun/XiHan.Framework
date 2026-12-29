// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.Abstractions.Calendars;

/// <summary>
/// 排除指定日期（整天）的日历
/// </summary>
/// <remarks>
/// 日期按给定时区的墙上日期判断，缺省 UTC
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class HolidayCalendar : IJobCalendar
{
    /// <summary>
    /// 被排除的日期
    /// </summary>
    private readonly HashSet<DateOnly> _dates;

    /// <summary>
    /// 判断日期用的时区
    /// </summary>
    private readonly TimeZoneInfo _timeZone;

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <c>timeZone</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="dates">要整天排除的日期</param>
    public HolidayCalendar(IEnumerable<DateOnly> dates)
        : this(dates, null)
    {
    }

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="dates">要整天排除的日期</param>
    /// <param name="timeZone">判断用的时区；为 <see langword="null"/> 时按 UTC</param>
    public HolidayCalendar(IEnumerable<DateOnly> dates, TimeZoneInfo? timeZone)
    {
        ArgumentNullException.ThrowIfNull(dates);
        _dates = [.. dates];
        _timeZone = timeZone ?? TimeZoneInfo.Utc;
    }

    /// <summary>
    /// 被排除的日期（升序）
    /// </summary>
    public IReadOnlyCollection<DateOnly> Dates => _dates.Order().ToList();

    /// <inheritdoc />
    public bool IsExcluded(DateTimeOffset at) => _dates.Contains(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, _timeZone).DateTime));
}
