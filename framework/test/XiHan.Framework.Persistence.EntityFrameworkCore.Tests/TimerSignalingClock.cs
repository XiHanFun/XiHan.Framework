// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Persistence.EntityFrameworkCore.Tests;

/// <summary>
/// 建出指定时长的定时器时发信号的系统时钟
/// </summary>
/// <remarks>
/// 后台循环跑完一轮才向时钟要等下一轮的定时器：时长等于它的轮询间隔的定时器一建出来，这一轮就已经结束。同一宿主里健康项的周期探测等也经这个时钟建定时器，所以按时长认，轮询间隔要配成别处不用的值
/// </remarks>
/// <param name="awaited">要等的定时器的时长</param>
internal sealed class TimerSignalingClock(TimeSpan awaited) : TimeProvider
{
    /// <summary>
    /// 等定时器建出的上限，循环没有跑起来时用例失败而不是挂死
    /// </summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 指定时长的定时器第一次建出时完成
    /// </summary>
    private readonly TaskCompletionSource _created = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        // 只认指定的时长：别的组件的定时器与这一轮结束没有关系
        if (dueTime == awaited)
        {
            _created.TrySetResult();
        }

        return timer;
    }

    /// <summary>
    /// 等指定时长的定时器建出
    /// </summary>
    /// <remarks>
    /// 已经建出过时立即返回
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public Task TimerCreatedAsync(CancellationToken cancellationToken) => _created.Task.WaitAsync(_patience, cancellationToken);
}
