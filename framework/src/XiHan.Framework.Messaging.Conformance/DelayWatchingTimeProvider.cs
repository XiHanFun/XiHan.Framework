// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Time.Testing;

namespace XiHan.Framework.Messaging.Conformance;

/// <summary>
/// 能等到后台循环开始等下一轮的测试时钟
/// </summary>
/// <remarks>
/// 后台循环跑完一轮后以 <c>Task.Delay(间隔, 时钟)</c> 等下一轮，它在时钟上建一个给定间隔、不重复的计时器。
/// 这样的计时器第一次出现时 <see cref="Waiting"/> 完成，用例等它就知道循环的第一轮已经跑完，再推进时钟不会被晚到的这一轮抢先。
/// 超时（如周期探测的单次超时）也建同样形状的计时器，用例给循环配一个别处不用的间隔
/// </remarks>
/// <param name="start">时钟起点</param>
/// <param name="interval">循环两轮之间的间隔</param>
internal sealed class DelayWatchingTimeProvider(DateTimeOffset start, TimeSpan interval) : FakeTimeProvider(start)
{
    /// <summary>
    /// 循环开始等下一轮时完成
    /// </summary>
    private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 循环跑完第一轮、开始等下一轮时完成的任务
    /// </summary>
    public Task Waiting => _waiting.Task;

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        // 先建好计时器再放行用例：用例随后推进时钟，这个计时器照常按时钟到点
        if (dueTime == interval && period == Timeout.InfiniteTimeSpan)
        {
            _waiting.TrySetResult();
        }

        return timer;
    }
}
