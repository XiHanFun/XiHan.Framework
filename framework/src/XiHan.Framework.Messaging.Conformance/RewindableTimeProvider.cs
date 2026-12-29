// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Conformance;

/// <summary>
/// 墙上时钟可以回拨的测试时钟
/// </summary>
/// <remarks>
/// 照真实系统的两种时间：墙上时钟（<see cref="GetUtcNow"/>）可以被 <see cref="Rewind"/> 往回拨，计时器与 <see cref="GetTimestamp"/> 按单调时间走，只随 <see cref="Advance"/> 前进。<c>FakeTimeProvider.SetUtcNow</c> 不能往回拨，时钟回拨的用例用它（ADR-0366）。
/// <see cref="Advance"/> 在调用线程上依次触发到点的计时器回调，回调里重新定时、到点的同样在这次调用里触发
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class RewindableTimeProvider : TimeProvider
{
    /// <summary>
    /// 保护时钟与计时器表的锁
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 活动的计时器
    /// </summary>
    private readonly List<ManualTimer> _timers = [];

    /// <summary>
    /// 墙上时钟
    /// </summary>
    private DateTimeOffset _now;

    /// <summary>
    /// 单调时间（刻）
    /// </summary>
    private long _elapsed;

    /// <summary>
    /// 从给定的墙上时刻开始
    /// </summary>
    /// <param name="start">墙上时钟的起点</param>
    public RewindableTimeProvider(DateTimeOffset start) => _now = start;

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    /// <inheritdoc />
    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _elapsed;
        }
    }

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new ManualTimer(this, callback, state);
        lock (_gate)
        {
            _timers.Add(timer);
        }

        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>
    /// 墙上时钟与单调时间一起前进
    /// </summary>
    /// <remarks>
    /// 前进之后触发到点的计时器，直到没有到点的
    /// </remarks>
    /// <param name="delta">前进多久，不能为负</param>
    public void Advance(TimeSpan delta)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delta, TimeSpan.Zero);
        // 两个时钟在同一把锁内一起前进，读时钟的一方看不到只走了一半
        lock (_gate)
        {
            _now += delta;
            _elapsed += delta.Ticks;
        }

        // 回调在锁外执行：回调里会读时钟、重新定时
        while (NextDue() is { } timer)
        {
            timer.Fire();
        }
    }

    /// <summary>
    /// 墙上时钟往回拨
    /// </summary>
    /// <remarks>
    /// 单调时间与计时器不动：已经定好的计时器照原来的间隔到点
    /// </remarks>
    /// <param name="delta">回拨多久，不能为负</param>
    public void Rewind(TimeSpan delta)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delta, TimeSpan.Zero);
        lock (_gate)
        {
            _now -= delta;
        }
    }

    /// <summary>
    /// 取一个已到点的计时器并让它离开到点状态
    /// </summary>
    /// <returns>已到点的计时器；一个都没有时为 <see langword="null"/></returns>
    private ManualTimer? NextDue()
    {
        // 锁内找到点的计时器并改掉它的到点时刻，同一次到点不会取出两次
        lock (_gate)
        {
            foreach (var timer in _timers)
            {
                if (timer.DueAt is { } due && due <= _elapsed)
                {
                    // 周期计时器排到下一个周期，一次性的解除；回调里重新定时会覆盖这里的结果
                    timer.DueAt = timer.Period is { } period ? due + Math.Max(period.Ticks, 1) : null;
                    return timer;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 计时器的定时
    /// </summary>
    /// <remarks>
    /// 由计时器在 <see cref="ITimer.Change"/> 时调用
    /// </remarks>
    /// <param name="timer">要定时的计时器</param>
    /// <param name="dueTime">多久之后到点；无限长表示不再到点</param>
    /// <param name="period">到点之后的周期；无限长或零表示只到点一次</param>
    private void Schedule(ManualTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        // 到点时刻按单调时间算，之后回拨墙上时钟不影响它
        lock (_gate)
        {
            timer.DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _elapsed + Math.Max(dueTime.Ticks, 0);
            timer.Period = period == Timeout.InfiniteTimeSpan || period == TimeSpan.Zero ? null : period;
        }
    }

    /// <summary>
    /// 移除计时器
    /// </summary>
    /// <param name="timer">要移除的计时器</param>
    private void Remove(ManualTimer timer)
    {
        lock (_gate)
        {
            _timers.Remove(timer);
        }
    }

    /// <summary>
    /// 按单调时间到点的计时器
    /// </summary>
    /// <param name="owner">所属时钟</param>
    /// <param name="callback">到点时的回调</param>
    /// <param name="state">回调的状态</param>
    private sealed class ManualTimer(RewindableTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        /// <summary>
        /// 到点的单调时间
        /// </summary>
        /// <remarks>
        /// 为空表示没有定时；只在所属时钟的锁内读写
        /// </remarks>
        public long? DueAt { get; set; }

        /// <summary>
        /// 周期
        /// </summary>
        /// <remarks>
        /// 为空表示一次性；只在所属时钟的锁内读写
        /// </remarks>
        public TimeSpan? Period { get; set; }

        /// <inheritdoc />
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            owner.Schedule(this, dueTime, period);
            return true;
        }

        /// <summary>
        /// 执行回调
        /// </summary>
        public void Fire() => callback(state);

        /// <inheritdoc />
        public void Dispose() => owner.Remove(this);

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            owner.Remove(this);
            return ValueTask.CompletedTask;
        }
    }
}
