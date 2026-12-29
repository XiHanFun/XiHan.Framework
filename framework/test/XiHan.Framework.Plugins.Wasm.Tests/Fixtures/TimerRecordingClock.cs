// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;

namespace XiHan.Framework.Plugins.Wasm.Tests.Fixtures;

/// <summary>
/// 记下建过哪些计时器的假时钟
/// </summary>
/// <remarks>
/// 用例据此知道后台循环走到了哪一步，再推进时钟
/// </remarks>
/// <param name="start">时钟的起点</param>
internal sealed class TimerRecordingClock(DateTimeOffset start) : FakeTimeProvider(start)
{
    /// <summary>
    /// 各计时器第一次触发要等多久
    /// </summary>
    private readonly ConcurrentQueue<TimeSpan> _timers = new();

    /// <summary>
    /// 建过多少个等待时长正好是 <paramref name="dueTime"/> 的计时器
    /// </summary>
    /// <param name="dueTime">第一次触发要等多久</param>
    public int CountTimers(TimeSpan dueTime) => _timers.Count(t => t == dueTime);

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        // 建好之后才记：看到记录就可以放心推进时钟
        _timers.Enqueue(dueTime);
        return timer;
    }
}
