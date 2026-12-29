// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.Abstractions.Calendars;

/// <summary>
/// 排除日历
/// </summary>
/// <remarks>
/// 判断某个时刻是否不允许运行；推算下一次运行时跳过被排除的时刻。按名登记（<c>services.AddJobCalendar</c>），计划以 <c>Calendar</c> 引用
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IJobCalendar
{
    /// <summary>
    /// <paramref name="at"/> 是否被排除
    /// </summary>
    /// <param name="at">要判断的时刻</param>
    /// <returns>被排除（这个时刻不运行）为真</returns>
    bool IsExcluded(DateTimeOffset at);
}
