// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 后台循环：管好常驻循环的停止信号、循环任务与停止等待
/// </summary>
/// <remarks>
/// 两种：<see cref="Periodic"/> 按间隔逐个周期调用；<see cref="Continuous"/> 把停止信号交给执行体，由它自己循环。<see cref="Start"/> 不阻塞调用方，循环在线程池上运行。
/// 周期抛出的异常（停止信号引起的取消除外）记 Error 后继续下一个周期；常驻执行体抛出或没收到停止信号就返回时记日志，不重启。
/// <see cref="StopAsync(CancellationToken)"/> 取消停止信号，只在调用方给的令牌内等循环退出，等不及就放手返回、不抛出，与 <c>BackgroundService.StopAsync</c> 一致。
/// 停止之后可以再启动；上一轮还没退出时，新一轮等它退出后才开始，前后两轮不重叠（ADR-0354）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class BackgroundLoop : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// <see cref="PeriodicTimer"/> 接受的最长间隔（毫秒）
    /// </summary>
    private const long MaxIntervalMilliseconds = 0xFFFFFFFE;

    /// <summary>
    /// 保护 <see cref="_stopping"/>、<see cref="_loop"/> 与 <see cref="_disposed"/> 的切换
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 启动一轮循环：参数是上一轮的循环任务与本轮的停止信号，返回本轮的循环任务
    /// </summary>
    /// <remarks>
    /// 在 <see cref="Start"/> 的锁里同步调用：周期循环的计时器在这里建好
    /// </remarks>
    private readonly Func<Task, CancellationToken, Task> _launch;

    /// <summary>
    /// 本轮的停止信号
    /// </summary>
    /// <remarks>
    /// 非空表示已启动、还没停止
    /// </remarks>
    private CancellationTokenSource? _stopping;

    /// <summary>
    /// 最近一轮的循环任务
    /// </summary>
    /// <remarks>
    /// 停止后仍保留：再次停止或释放时等它，下一轮启动时也先等它退出。循环任务从不出错
    /// </remarks>
    private Task _loop = Task.CompletedTask;

    /// <summary>
    /// 是否已释放
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="name">循环名，只用于日志</param>
    /// <param name="launch">启动一轮循环的方法：参数是上一轮的循环任务与本轮的停止信号，返回本轮的循环任务</param>
    private BackgroundLoop(string name, Func<Task, CancellationToken, Task> launch)
    {
        Name = name;
        _launch = launch;
    }

    /// <summary>
    /// 循环名
    /// </summary>
    /// <remarks>
    /// 只用于日志，例如 <c>messaging.outbox</c>
    /// </remarks>
    public string Name { get; }

    /// <summary>
    /// 是否在运行
    /// </summary>
    /// <remarks>
    /// <see cref="Start"/> 之后、<see cref="StopAsync(CancellationToken)"/> 或释放之前为真；执行体意外结束不改变它，以日志为准
    /// </remarks>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _stopping is not null;
            }
        }
    }

    /// <summary>
    /// 创建按间隔逐个周期调用的循环
    /// </summary>
    /// <remarks>
    /// 第一个周期在启动后一个间隔到来；要立即执行一次的，由持有者在启动前自己调用。周期按 <paramref name="clock"/> 计时，前一个周期超过间隔时下一个周期紧接着开始，错过的刻度不补
    /// </remarks>
    /// <param name="name">循环名，只用于日志</param>
    /// <param name="interval">间隔；1 毫秒到 4294967294 毫秒</param>
    /// <param name="cycle">每个周期调用的方法，参数是停止信号</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <returns>还没启动的循环</returns>
    public static BackgroundLoop Periodic(string name, TimeSpan interval, Func<CancellationToken, ValueTask> cycle, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(cycle);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        // 与 PeriodicTimer 同一条规则：在创建时就拒绝，不等到启动才抛
        var milliseconds = (long)interval.TotalMilliseconds;
        if (milliseconds is < 1 or > MaxIntervalMilliseconds)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), interval, "The loop interval must be between 1 millisecond and 4294967294 milliseconds.");
        }

        var logger = loggerFactory.CreateLogger<BackgroundLoop>();
        return new BackgroundLoop(name, (previous, stopping) =>
        {
            // 计时器在这里同步创建而不是在循环里：循环任务还没被调度时时钟已经推进（假时钟）也不会丢掉第一个周期
            var timer = new PeriodicTimer(interval, clock);
            return Task.Run(() => RunPeriodicAsync(logger, name, previous, timer, cycle, stopping), CancellationToken.None);
        });
    }

    /// <summary>
    /// 创建把停止信号交给执行体、由它自己循环的循环
    /// </summary>
    /// <remarks>
    /// 用于等待方式特殊的循环（定时与唤醒谁先到、可变间隔）。执行体要自己处理逐轮的意外；漏出来的异常记 Error，循环结束、不重启
    /// </remarks>
    /// <param name="name">循环名，只用于日志</param>
    /// <param name="body">执行体，参数是停止信号；收到信号后返回</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <returns>还没启动的循环</returns>
    public static BackgroundLoop Continuous(string name, Func<CancellationToken, Task> body, ILoggerFactory loggerFactory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        var logger = loggerFactory.CreateLogger<BackgroundLoop>();
        return new BackgroundLoop(name, (previous, stopping) => Task.Run(() => RunContinuousAsync(logger, name, previous, body, stopping), CancellationToken.None));
    }

    /// <summary>
    /// 启动循环
    /// </summary>
    /// <remarks>
    /// 同步返回，循环在线程池上运行。已在运行时什么也不做
    /// </remarks>
    /// <exception cref="ObjectDisposedException">已释放</exception>
    public void Start()
    {
        // 判断与切换在锁内完成，同时调用多次也只启动一轮
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // 已有一轮在运行：不重复启动
            if (_stopping is not null)
            {
                return;
            }

            // 新一轮拿着上一轮的循环任务：上一轮停止时调用方没等它退出，新一轮先等它
            var stopping = new CancellationTokenSource();
            _loop = _launch(_loop, stopping.Token);
            _stopping = stopping;
        }
    }

    /// <summary>
    /// 停止循环
    /// </summary>
    /// <remarks>
    /// 取消停止信号，只在 <paramref name="cancellationToken"/> 内等循环退出：等不及就返回、不抛出，循环收到信号后自己退出。没在运行时只等上一轮退出
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        var (stopping, loop) = Detach(dispose: false);
        return CancelAndWaitAsync(stopping, loop, cancellationToken);
    }

    /// <summary>
    /// 发出停止信号并释放，不等循环退出
    /// </summary>
    /// <remarks>
    /// 可以重复调用；之后 <see cref="Start"/> 抛出 <see cref="ObjectDisposedException"/>
    /// </remarks>
    public void Dispose()
    {
        var (stopping, loop) = Detach(dispose: true);
        // 没在运行：没有信号要发，标记已释放即可
        if (stopping is null)
        {
            return;
        }

        // 同步释放不阻塞：CancelAsync 在线程池上执行登记的回调，不在调用方线程上跑周期里的取消逻辑
        var cancelled = stopping.CancelAsync();
        ReleaseAfter(Task.WhenAll(loop, cancelled), stopping);
    }

    /// <summary>
    /// 停止循环并等它退出，然后释放
    /// </summary>
    /// <remarks>
    /// 等同于不限期的 <see cref="StopAsync(CancellationToken)"/>；可以重复调用
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        var (stopping, loop) = Detach(dispose: true);
        await CancelAndWaitAsync(stopping, loop, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// 循环退出后释放停止信号
    /// </summary>
    /// <remarks>
    /// 调用方等不及先返回时，循环还在用这个信号的令牌，不能立即释放
    /// </remarks>
    /// <param name="exited">循环任务，完成后才释放停止信号</param>
    /// <param name="stopping">要释放的停止信号</param>
    private static void ReleaseAfter(Task exited, CancellationTokenSource stopping)
        => _ = exited.ContinueWith(static (_, state) => ((CancellationTokenSource)state!).Dispose(), stopping, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <summary>
    /// 取消停止信号并在期限内等循环退出
    /// </summary>
    /// <param name="stopping">本轮的停止信号；为 <see langword="null"/> 表示没在运行</param>
    /// <param name="loop">最近一轮的循环任务</param>
    /// <param name="cancellationToken">取消令牌</param>
    private static async Task CancelAndWaitAsync(CancellationTokenSource? stopping, Task loop, CancellationToken cancellationToken)
    {
        // 有正在运行的一轮：先发停止信号，信号源等循环退出后再释放
        if (stopping is not null)
        {
            await stopping.CancelAsync().ConfigureAwait(false);
            ReleaseAfter(loop, stopping);
        }

        // 循环任务从不出错；这里压下的只有调用方的取消：等不及就放手，与 BackgroundService.StopAsync 一致
        await loop.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>
    /// 周期循环
    /// </summary>
    /// <remarks>
    /// 计时器由本方法释放；不抛出
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="name">循环名</param>
    /// <param name="previous">上一轮的循环任务</param>
    /// <param name="timer">计时器</param>
    /// <param name="cycle">每个周期调用的方法，参数是停止信号</param>
    /// <param name="stopping">停止令牌</param>
    private static async Task RunPeriodicAsync(ILogger logger, string name, Task previous, PeriodicTimer timer, Func<CancellationToken, ValueTask> cycle, CancellationToken stopping)
    {
        using (timer)
        {
            // 上一轮停止时调用方没等它退出：等它退出再开始，前后两轮的周期不重叠
            await previous.ConfigureAwait(false);
            try
            {
                // 每到一个刻度执行一个周期，直到收到停止信号
                while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false))
                {
                    try
                    {
                        await cycle(stopping).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                    {
                        // 周期因停止信号而取消：正常退出，不记错误
                        return;
                    }
                    catch (Exception exception)
                    {
                        // 一个周期的意外不能停掉循环；周期里自己的超时取消不是停止信号，同样记下后继续
                        LogCycleThrew(logger, name, exception);
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // 停止
            }
        }
    }

    /// <summary>
    /// 常驻循环
    /// </summary>
    /// <remarks>
    /// 不抛出
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="name">循环名</param>
    /// <param name="previous">上一轮的循环任务</param>
    /// <param name="body">执行体，参数是停止信号</param>
    /// <param name="stopping">停止令牌</param>
    private static async Task RunContinuousAsync(ILogger logger, string name, Task previous, Func<CancellationToken, Task> body, CancellationToken stopping)
    {
        // 上一轮停止时调用方没等它退出：等它退出再开始，前后两轮不重叠
        await previous.ConfigureAwait(false);
        if (stopping.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await body(stopping).ConfigureAwait(false);
            // 没收到停止信号就返回：常驻循环不该自己结束，记一条警告
            if (!stopping.IsCancellationRequested)
            {
                LogEndedEarly(logger, name);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // 停止
        }
        catch (Exception exception)
        {
            // 逐轮的意外由执行体自己处理；漏出来的记下、不重启：自动重启会让同一个故障无限重试、刷满日志
            LogBodyThrew(logger, name, exception);
        }
    }

    /// <summary>
    /// 摘下本轮的停止信号
    /// </summary>
    /// <remarks>
    /// 返回摘下的信号（没在运行时为空）与最近一轮的循环任务；<paramref name="dispose"/> 为真时同时标记为已释放
    /// </remarks>
    /// <param name="dispose">是否同时标记为已释放，之后不能再启动</param>
    /// <returns>本轮的停止信号（没在运行时为 <see langword="null"/>）与最近一轮的循环任务</returns>
    private (CancellationTokenSource? Stopping, Task Loop) Detach(bool dispose)
    {
        // 在锁内取走停止信号，并发停止时只有一个调用方拿到它
        lock (_gate)
        {
            _disposed |= dispose;
            var stopping = _stopping;
            _stopping = null;
            return (stopping, _loop);
        }
    }

    /// <summary>
    /// 一个周期抛出
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="name">循环名</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Background loop '{Name}' threw in a cycle; the next cycle continues.")]
    private static partial void LogCycleThrew(ILogger logger, string name, Exception exception);

    /// <summary>
    /// 常驻执行体抛出
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="name">循环名</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Background loop '{Name}' threw and has ended; it is not restarted.")]
    private static partial void LogBodyThrew(ILogger logger, string name, Exception exception);

    /// <summary>
    /// 常驻执行体没收到停止信号就返回
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="name">循环名</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Background loop '{Name}' ended before it was stopped.")]
    private static partial void LogEndedEarly(ILogger logger, string name);
}
