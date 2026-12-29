// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;

namespace XiHan.Framework.Caching.Abstractions.Locking;

/// <summary>
/// 带选项获取的锁句柄的失锁通知、本地到期与自动续期
/// </summary>
/// <remarks>
/// 本地到期由按时钟计时的看门狗守着，到了还没续上即让句柄失锁；给了续期间隔时另有一个 <see cref="BackgroundLoop"/> 按间隔调用句柄的 <see cref="LockHandle.TryExtendAsync"/>。
/// 关闭（失锁或释放）之后看门狗与续期都不再动作；同一个句柄的续约经 <see cref="EnterAsync"/> 排队串行，本地到期按完成的先后更新。
/// 不带选项获取的句柄没有守护者，续约照 Stable 的约定，不会失锁（ADR-0369）
/// </remarks>
internal sealed partial class LockKeeper
{
    /// <summary>
    /// 看门狗一次计时的上限（毫秒）
    /// </summary>
    /// <remarks>
    /// 计时器接受的最长间隔；存活时间更长时分几次计时，响了再按到期时刻重新计时
    /// </remarks>
    private const double MaxDueMilliseconds = 0xFFFFFFFE;

    /// <summary>
    /// 被守着的句柄
    /// </summary>
    private readonly LockHandle _handle;

    /// <summary>
    /// 时钟：本地到期、看门狗与续期都按它计时
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 每次自动续期设置的存活时间
    /// </summary>
    private readonly TimeSpan _timeToLive;

    /// <summary>
    /// 保护 <see cref="_expiresAt"/>、<see cref="_closed"/> 与看门狗的重新计时
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 本地到期的看门狗
    /// </summary>
    /// <remarks>
    /// 建出时不计时，<see cref="Start"/> 才开始：句柄登记好守护者之前响了也找不到它
    /// </remarks>
    private readonly ITimer _watchdog;

    /// <summary>
    /// 自动续期的循环
    /// </summary>
    /// <remarks>
    /// 没给续期间隔时为 <see langword="null"/>
    /// </remarks>
    private readonly BackgroundLoop? _renewal;

    /// <summary>
    /// 最近排上的一次续约的结束信号
    /// </summary>
    /// <remarks>
    /// 续约按排队的先后串行：自动与手动的续约并发时，后完成的未必是存储后处理的，本地到期就可能晚于存储侧。只换引用不需要释放，句柄释放之后仍在进行的手动续约照样能结束
    /// </remarks>
    private Task _extending = Task.CompletedTask;

    /// <summary>
    /// 本地到期时刻
    /// </summary>
    private DateTimeOffset _expiresAt;

    /// <summary>
    /// 是否已关闭（失锁或释放）
    /// </summary>
    private bool _closed;

    /// <summary>
    /// 是否已经失锁
    /// </summary>
    /// <remarks>
    /// 0 持有、1 已失锁；原子交换保证失锁通知只触发一次
    /// </remarks>
    private int _lost;

    /// <summary>
    /// 失锁通知的来源
    /// </summary>
    /// <remarks>
    /// 归句柄所有，本守护者只负责取消它
    /// </remarks>
    private readonly CancellationTokenSource _lostSignal;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="handle">被守着的句柄</param>
    /// <param name="lostSignal">句柄的失锁通知来源</param>
    /// <param name="options">获取选项；取存活时间与续期间隔</param>
    /// <param name="expiresAt">本地到期时刻：取得锁的那次尝试发出请求之前的时刻加存活时间</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    public LockKeeper(LockHandle handle, CancellationTokenSource lostSignal, LockOptions options, DateTimeOffset expiresAt, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        _handle = handle;
        _lostSignal = lostSignal;
        _clock = clock;
        _logger = loggerFactory.CreateLogger<LockKeeper>();
        _timeToLive = options.TimeToLive;
        _expiresAt = expiresAt;
        _watchdog = clock.CreateTimer(static state => ((LockKeeper)state!).OnWatchdog(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        // 没给续期间隔就不建续期循环，只有看门狗守着本地到期
        if (options.RenewInterval is { } interval)
        {
            _renewal = BackgroundLoop.Periodic("caching.lock.renewal", interval, RenewAsync, clock, loggerFactory);
        }
    }

    /// <summary>
    /// 时钟的当前时刻
    /// </summary>
    public DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>
    /// 本地到期时刻
    /// </summary>
    /// <remarks>
    /// 关闭之后不再更新
    /// </remarks>
    public DateTimeOffset ExpiresAt
    {
        get
        {
            lock (_gate)
            {
                return _expiresAt;
            }
        }
    }

    /// <summary>
    /// 失锁通知
    /// </summary>
    public CancellationToken Lost => _lostSignal.Token;

    /// <summary>
    /// 是否已经失锁
    /// </summary>
    public bool IsLost => Volatile.Read(ref _lost) == 1;

    /// <summary>
    /// 失锁
    /// </summary>
    /// <remarks>
    /// 句柄已开始释放或已失锁时什么也不做、返回 <see langword="false"/>；否则关闭本守护者，触发 <see cref="Lost"/>，返回 <see langword="true"/>
    /// </remarks>
    /// <returns>由这次调用触发了失锁为真；已经失锁或句柄已开始释放为假</returns>
    public bool TrySignalLost()
    {
        // 释放是持有方主动放手，不算失锁
        if (_handle.IsReleased || Interlocked.Exchange(ref _lost, 1) == 1)
        {
            return false;
        }

        Close();
        // 回调放到线程池上：回调里释放句柄会等续期循环退出，而失锁可能就发生在续期的周期里
        var cancelled = _lostSignal.CancelAsync();
        if (!cancelled.IsCompletedSuccessfully)
        {
            _ = cancelled.ContinueWith(
                static (task, state) =>
                {
                    // OnlyOnFaulted 保证有异常；读出它即算观察过，不留给终结器报未观察的异常
                    ((LockKeeper)state!).LogCallbackFailed(task.Exception!);
                },
                this,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return true;
    }

    /// <summary>
    /// 开始计时本地到期，并起自动续期
    /// </summary>
    /// <remarks>
    /// 由句柄登记好守护者之后调用一次。续期循环的计时器在这里同步建好，假时钟紧接着推进也不会丢掉第一次续期
    /// </remarks>
    public void Start()
    {
        // 与关闭用同一把锁：关闭之后不会再把计时器启动起来
        lock (_gate)
        {
            // 已经失锁或释放：不再开始计时
            if (_closed)
            {
                return;
            }

            // 都在锁里：到期时刻已过时看门狗立即响、随即关闭，关闭要等这里退出，不会先释放了续期循环再启动它
            _renewal?.Start();
            _watchdog.Change(DueIn(_expiresAt), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// 排队，等前一次续约结束
    /// </summary>
    /// <remarks>
    /// 返回本次续约的结束信号，调用方续约结束后必须 <see cref="Exit"/>。等待被取消时抛出，本次的位置在前一次结束时自动让出
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>本次续约的结束信号，续约结束后交给 <c>Exit</c></returns>
    public async Task<TaskCompletionSource> EnterAsync(CancellationToken cancellationToken)
    {
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        // 取前一个与把自己排到队尾在同一把锁内，排队的先后不会错乱
        lock (_gate)
        {
            previous = _extending;
            _extending = turn.Task;
        }

        try
        {
            await previous.WaitAsync(cancellationToken).ConfigureAwait(false);
            return turn;
        }
        catch (OperationCanceledException)
        {
            // 不等了也要排在前一次之后才放行后来者，否则后来者会与前一次并发
            _ = previous.ContinueWith(static (_, state) => ((TaskCompletionSource)state!).TrySetResult(), turn, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>
    /// 结束本次续约，放行排在后面的一次
    /// </summary>
    /// <param name="turn"><c>EnterAsync</c> 返回的结束信号</param>
    public static void Exit(TaskCompletionSource turn) => turn.TrySetResult();

    /// <summary>
    /// 记下一次成功的续约
    /// </summary>
    /// <remarks>
    /// <paramref name="expiresAt"/> 是这次续约发出请求之前的时刻加它的存活时间；关闭之后忽略
    /// </remarks>
    /// <param name="expiresAt">新的本地到期时刻</param>
    public void Extended(DateTimeOffset expiresAt)
    {
        // 改到期时刻与重新计时在同一把锁内，看门狗看到的两者总是一致
        lock (_gate)
        {
            // 已经失锁或释放：存储里续上了也不再算数
            if (_closed)
            {
                return;
            }

            _expiresAt = expiresAt;
            _watchdog.Change(DueIn(expiresAt), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// 关闭：停掉看门狗，向续期循环发停止信号
    /// </summary>
    /// <remarks>
    /// 不等续期循环退出：失锁可能就发生在续期的周期里，等它退出会等到自己。可以重复调用
    /// </remarks>
    public void Close()
    {
        // 锁内只翻标记，释放计时器放到锁外
        lock (_gate)
        {
            // 已经关闭过：只有第一次关闭往下走
            if (_closed)
            {
                return;
            }

            _closed = true;
        }

        _watchdog.Dispose();
        _renewal?.Dispose();
    }

    /// <summary>
    /// 关闭并等续期循环退出
    /// </summary>
    /// <remarks>
    /// 释放句柄时调用；只在 <paramref name="cancellationToken"/> 内等进行中的一次续约结束，等不及就返回、不抛出
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Close();
        // 没有自动续期：没有循环要等
        if (_renewal is not null)
        {
            await _renewal.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 续约返回 <see langword="false"/>：锁已到期或被他人持有
    /// </summary>
    public void LogNotHeld() => LogLockNotHeld(_logger, _handle.Resource.Value);

    /// <summary>
    /// 续约时存储不可达
    /// </summary>
    /// <param name="exception">异常</param>
    public void LogExtendFailed(Exception exception) => LogLockExtendFailed(_logger, _handle.Resource.Value, exception);

    /// <summary>
    /// 失锁通知上登记的回调抛出
    /// </summary>
    /// <param name="exception">异常</param>
    private void LogCallbackFailed(Exception exception) => LogLostCallbackFailed(_logger, _handle.Resource.Value, exception);

    /// <summary>
    /// 距 <paramref name="expiresAt"/> 还有多久，截到计时器的范围内
    /// </summary>
    /// <param name="expiresAt">本地到期时刻</param>
    /// <returns>看门狗下一次计时的时长；已到期时为 0，立即响</returns>
    private TimeSpan DueIn(DateTimeOffset expiresAt)
    {
        // 毫秒向上取整，免得在到期之前一点点就响
        var remaining = expiresAt - _clock.GetUtcNow();
        return remaining <= TimeSpan.Zero
            ? TimeSpan.Zero
            : TimeSpan.FromMilliseconds(Math.Min(Math.Ceiling(remaining.TotalMilliseconds), MaxDueMilliseconds));
    }

    /// <summary>
    /// 看门狗响了
    /// </summary>
    /// <remarks>
    /// 到了本地到期还没续上即失锁；续约刚改了到期时刻或计时被截短时按新的到期时刻重新计时
    /// </remarks>
    private void OnWatchdog()
    {
        // 核对到期与重新计时在同一把锁内，不会与续约的改期交错
        lock (_gate)
        {
            // 已经失锁或释放：这次响铃作废
            if (_closed)
            {
                return;
            }

            // 与续约的改期并发时可能响得过早：以到期时刻为准，不以定时器为准
            if (_clock.GetUtcNow() < _expiresAt)
            {
                _watchdog.Change(DueIn(_expiresAt), Timeout.InfiniteTimeSpan);
                return;
            }
        }

        // 失锁要回头关闭本守护者，不能在锁里做
        if (TrySignalLost())
        {
            LogLockExpired(_logger, _handle.Resource.Value);
        }
    }

    /// <summary>
    /// 自动续期的一个周期
    /// </summary>
    /// <remarks>
    /// 续约返回 <see langword="false"/> 或抛出时句柄已经失锁、关掉了本循环并记过日志，这里不再处理；停止引起的取消交给循环
    /// </remarks>
    /// <param name="stopping">停止令牌</param>
    private async ValueTask RenewAsync(CancellationToken stopping)
    {
        try
        {
            await _handle.TryExtendAsync(_timeToLive, stopping).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 存储不可达：句柄已按失锁处理，不重试，循环随即停下
        }
    }

    /// <summary>
    /// 到了本地到期还没续上
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="resource">被锁的资源</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Distributed lock '{Resource}' reached its local expiry before it was renewed; it is treated as lost.")]
    private static partial void LogLockExpired(ILogger logger, string resource);

    /// <summary>
    /// 续约发现锁已到期或被他人持有
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="resource">被锁的资源</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Distributed lock '{Resource}' is no longer held: it expired or another holder has it.")]
    private static partial void LogLockNotHeld(ILogger logger, string resource);

    /// <summary>
    /// 续约时存储不可达
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="resource">被锁的资源</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Distributed lock '{Resource}' could not be extended; it is treated as lost.")]
    private static partial void LogLockExtendFailed(ILogger logger, string resource, Exception exception);

    /// <summary>
    /// 失锁通知上的回调抛出
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="resource">被锁的资源</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "A callback registered on the lost signal of distributed lock '{Resource}' threw.")]
    private static partial void LogLostCallbackFailed(ILogger logger, string resource, Exception exception);
}
