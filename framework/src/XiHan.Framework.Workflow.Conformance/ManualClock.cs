// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Workflow.Conformance;

/// <summary>
/// 只由用例推进的时钟
/// </summary>
/// <remarks>
/// 到期类用例据此判定时刻，不依赖墙钟与固定等待；只替换 <see cref="GetUtcNow"/>，计时器仍是系统的，锁的等待照常进行。
/// 起点截到整微秒：数据库实现的时间列只到微秒（RFC-0005，Oracle 是 <c>timestamp(6)</c> 且写入时四舍五入），带 100 纳秒的起点会让存下的到期时刻比时钟晚，时钟又不会自己走，用例便永远等不到到期
/// </remarks>
/// <param name="start">起点时刻，截到整微秒</param>
internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    /// <summary>
    /// 推进与读取的互斥
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 当前时刻
    /// </summary>
    private DateTimeOffset _now = start.AddTicks(-(start.Ticks % TimeSpan.TicksPerMicrosecond));

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    /// <summary>
    /// 往后推进
    /// </summary>
    /// <param name="by">推进的时长</param>
    public void Advance(TimeSpan by)
    {
        lock (_gate)
        {
            _now += by;
        }
    }
}
