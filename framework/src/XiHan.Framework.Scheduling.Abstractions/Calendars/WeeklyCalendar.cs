// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.Abstractions.Calendars;

/// <summary>
/// 排除每周指定星期几（整天）的日历
/// </summary>
/// <remarks>
/// 星期按给定时区的墙上日期判断，缺省 UTC。缺省排除周六与周日
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class WeeklyCalendar : IJobCalendar
{
    /// <summary>
    /// 被排除的星期
    /// </summary>
    private readonly HashSet<DayOfWeek> _days;

    /// <summary>
    /// 判断日期用的时区
    /// </summary>
    private readonly TimeZoneInfo _timeZone;

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <c>excludedDays</c> 为空时排除周六与周日
    /// <c>excludedDays</c> 取 <c>null</c>、<c>timeZone</c> 取 <c>null</c>
    /// </remarks>
    public WeeklyCalendar()
        : this(null, null)
    {
    }

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <c>excludedDays</c> 为空时排除周六与周日
    /// <c>timeZone</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="excludedDays">要整天排除的星期；为 <see langword="null"/> 时排除周六与周日</param>
    public WeeklyCalendar(IEnumerable<DayOfWeek>? excludedDays)
        : this(excludedDays, null)
    {
    }

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <paramref name="excludedDays"/> 为空时排除周六与周日
    /// </remarks>
    /// <param name="excludedDays">要整天排除的星期；为 <see langword="null"/> 时排除周六与周日</param>
    /// <param name="timeZone">判断用的时区；为 <see langword="null"/> 时按 UTC</param>
    public WeeklyCalendar(IEnumerable<DayOfWeek>? excludedDays, TimeZoneInfo? timeZone)
    {
        // 只有没给集合才用周末作缺省；给了空集合就是哪天都不排除
        _days = excludedDays is null ? [DayOfWeek.Saturday, DayOfWeek.Sunday] : [.. excludedDays];
        _timeZone = timeZone ?? TimeZoneInfo.Utc;
    }

    /// <summary>
    /// 被排除的星期
    /// </summary>
    public IReadOnlyCollection<DayOfWeek> ExcludedDays => _days.Order().ToList();

    /// <inheritdoc />
    public bool IsExcluded(DateTimeOffset at) => _days.Contains(TimeZoneInfo.ConvertTime(at, _timeZone).DayOfWeek);
}
