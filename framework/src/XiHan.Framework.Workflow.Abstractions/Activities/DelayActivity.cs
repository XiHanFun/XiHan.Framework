// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Schedules;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 延时
/// </summary>
/// <remarks>
/// <c>Duration</c>（秒，或求值为秒数的表达式）、<c>Until</c>（求值为时刻的表达式，时刻按 RFC-0021「表达式」的「时间」文法读，ADR-0296）、<c>Cron</c>（+ <c>TimeZone</c>，下一次匹配时刻）三选一，以 Timer 书签挂起到该时刻
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class DelayActivity : IResumableActivity
{
    /// <summary>
    /// 属性：秒数或表达式
    /// </summary>
    public const string DurationProperty = "Duration";

    /// <summary>
    /// 属性：时刻或表达式
    /// </summary>
    public const string UntilProperty = "Until";

    /// <summary>
    /// 属性：cron 表达式
    /// </summary>
    public const string CronProperty = "Cron";

    /// <summary>
    /// 属性：cron 的时区 ID
    /// </summary>
    public const string TimeZoneProperty = "TimeZone";

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var due = DueAt(context);
        return ValueTask.FromResult(due.TryGetValue(out var at)
            ? Result.Success(ActivityOutcome.Suspend(new BookmarkRequest { Kind = BookmarkKinds.Timer, DueAt = at }))
            : Result.Failure<ActivityOutcome>(due.Error!));
    }

    /// <inheritdoc />
    public ValueTask<Result<ActivityOutcome>> ResumeAsync(ActivityResumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ValueTask.FromResult(context.IsTimeout
            ? Result.Failure<ActivityOutcome>(ActivityFailures.TimedOut(context.Node))
            : Result.Success(ActivityOutcome.Complete()));
    }

    /// <summary>
    /// 按属性算出到期时刻
    /// </summary>
    /// <param name="context">活动执行的上下文</param>
    /// <returns>到期时刻；属性不合法、求值失败或 cron 没有下一次时为错误</returns>
    private static Result<DateTimeOffset> DueAt(ActivityContext context)
    {
        var now = context.Clock.GetUtcNow();
        // 三种写法按 Cron、Until、Duration 的次序取第一个：有 Cron 就等到它的下一次匹配
        if (context.Property(CronProperty) is not null)
        {
            var rendered = context.RenderProperty(CronProperty);
            // Cron 是模板，渲染失败即返回该错误
            if (!rendered.TryGetValue(out var cronText))
            {
                return rendered.Error!;
            }

            // 渲染出的文本不是合法的 cron 表达式
            if (!CronExpression.TryParse(cronText, out var cron))
            {
                return ActivityFailures.NotCron(CronProperty, cronText);
            }

            var zoneId = context.Property<string>(TimeZoneProperty);
            Maybe<DateTimeOffset> next;
            // 没给时区：按 UTC 匹配
            if (string.IsNullOrWhiteSpace(zoneId))
            {
                next = cron.Next(now);
            }
            else if (TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone))
            {
                // 给了时区：按该时区的墙上时间匹配
                next = cron.Next(now, zone);
            }
            else
            {
                // 系统里没有这个时区 ID：报属性错误，不退回 UTC
                return ActivityFailures.NotTimeZone(TimeZoneProperty, zoneId);
            }

            // cron 在五年内没有下一次匹配时报属性错误
            return next.TryGetValue(out var at) ? at : ActivityFailures.CronExhausted(CronProperty, cronText);
        }

        // Until：直接给出到期时刻，或是求值为时刻的表达式
        if (context.Property(UntilProperty) is not null)
        {
            var evaluated = context.EvaluateProperty(UntilProperty);
            // 表达式语法或求值失败
            if (!evaluated.TryGetValue(out var value))
            {
                return evaluated.Error!;
            }

            // 时刻只认时间文法：平台的日期解析会给只有时间的文本补上机器当天的日期，到期时刻随日子与时区变（ADR-0296）
            if (WorkflowTimeText.TryRead(value.OrNull(), out var until))
            {
                return until;
            }

            return ActivityFailures.NotDateTime(UntilProperty);
        }

        // 都没给时用 Duration：从现在起等这么多秒
        var duration = context.EvaluateProperty(DurationProperty);
        // 表达式语法或求值失败
        if (!duration.TryGetValue(out var seconds))
        {
            return duration.Error!;
        }

        // 没给、不是数字、不为正或不是有限值，都不能当秒数
        if (!WorkflowValues.TryConvert<double>(seconds.OrNull(), out var total) || total <= 0 || !double.IsFinite(total))
        {
            return ActivityFailures.NotSeconds(DurationProperty);
        }

        // 到期时刻超出日历的上限：属性错误
        return UserTaskActivity.TryAfter(now, total, DurationProperty, out var dueAt) is { } overLimit ? overLimit : dueAt;
    }
}
