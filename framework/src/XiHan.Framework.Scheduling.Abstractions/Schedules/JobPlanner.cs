// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Calendars;

namespace XiHan.Framework.Scheduling.Abstractions.Schedules;

/// <summary>
/// 计划推算：在 <see cref="JobSchedule.NextRun"/> 之上套用排除日历与次数上限
/// </summary>
internal static class JobPlanner
{
    /// <summary>
    /// 跳过被排除时刻的最大尝试次数：防止日历排除一切时无限循环
    /// </summary>
    private const int MaxCalendarSkips = 10_000;

    /// <summary>
    /// <paramref name="after"/> 之后首个未被 <paramref name="calendar"/> 排除的运行时刻
    /// </summary>
    /// <remarks>
    /// 已运行 <paramref name="fireCount"/> 次且计划限次用尽时无值
    /// </remarks>
    /// <param name="schedule">计划</param>
    /// <param name="after">从这个时刻之后开始找</param>
    /// <param name="calendar">排除日历；为 <see langword="null"/> 时不排除</param>
    /// <param name="fireCount">已运行次数</param>
    /// <returns>下一次运行时刻；没有为无值</returns>
    public static Maybe<DateTimeOffset> NextFire(JobSchedule schedule, DateTimeOffset after, IJobCalendar? calendar, long fireCount = 0)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        // 限次计划已经运行够了：不再有下一次
        if (schedule.RepeatCount is { } repeat && fireCount >= repeat)
        {
            return default;
        }

        var cursor = after;
        // 逐个候选往后找，直到有一个没被日历排除
        for (var attempt = 0; attempt < MaxCalendarSkips; attempt++)
        {
            var next = schedule.NextRun(cursor);
            // 计划本身没有更晚的时刻了
            if (!next.TryGetValue(out var candidate))
            {
                return default;
            }

            // 没有日历，或日历不排除它：就是下一次
            if (calendar is null || !calendar.IsExcluded(candidate))
            {
                return candidate;
            }

            // 被排除：一次性计划没有别的时刻；其他计划从该时刻往后找
            if (schedule.Kind == JobScheduleKind.Once)
            {
                return default;
            }

            cursor = candidate;
        }

        // 连续排除太多次仍没找到：当作没有下一次
        return default;
    }
}
