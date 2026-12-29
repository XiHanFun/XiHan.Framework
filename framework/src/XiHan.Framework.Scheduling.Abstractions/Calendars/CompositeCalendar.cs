// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.Abstractions.Calendars;

/// <summary>
/// 组合日历：任一成员排除即排除
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class CompositeCalendar : IJobCalendar
{
    /// <summary>
    /// 成员
    /// </summary>
    private readonly IReadOnlyList<IJobCalendar> _calendars;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="calendars">成员日历；可以为空，此时不排除任何时刻</param>
    public CompositeCalendar(params IReadOnlyList<IJobCalendar> calendars)
    {
        ArgumentNullException.ThrowIfNull(calendars);
        // 拷贝一份：之后改动传入的集合不影响判断
        _calendars = [.. calendars];
    }

    /// <summary>
    /// 成员
    /// </summary>
    public IReadOnlyList<IJobCalendar> Calendars => _calendars;

    /// <inheritdoc />
    public bool IsExcluded(DateTimeOffset at)
    {
        // 逐个问成员，遇到第一个排除的就有结论，不再往下问
        foreach (var calendar in _calendars)
        {
            if (calendar.IsExcluded(at))
            {
                return true;
            }
        }

        // 没有成员排除它：这个时刻可以运行
        return false;
    }
}
