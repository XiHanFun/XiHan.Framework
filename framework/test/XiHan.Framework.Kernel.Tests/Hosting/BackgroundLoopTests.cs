// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Kernel.Tests.Hosting;

/// <summary>
/// <see cref="BackgroundLoop"/>
/// </summary>
/// <remarks>
/// 第一个周期在一个间隔之后、周期抛出后继续、执行体抛出或提前结束不重启、停止只在期限内等、重复启停与再次启动、释放、并发启停（ADR-0354）
/// </remarks>
public sealed class BackgroundLoopTests
{
    /// <summary>
    /// 循环名
    /// </summary>
    private const string Name = "test.loop";

    /// <summary>
    /// 间隔
    /// </summary>
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 等条件成立，最多等 5 秒真实时间
    /// </summary>
    /// <remarks>
    /// 循环在线程池上跑，假时钟推进后要给它调度的机会
    /// </remarks>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition did not become true in time.");
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// 给线程池一点时间，用来断言某件事没有发生
    /// </summary>
    private static Task SettleAsync() => Task.Delay(100);

    /// <summary>
    /// 收到停止信号才返回的执行体
    /// </summary>
    private static async Task UntilStoppedAsync(CancellationToken stopping)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stopping);
        }
        catch (OperationCanceledException)
        {
            // 收到停止信号
        }
    }

    [Fact]
    public async Task Periodic_RunsTheFirstCycleOneIntervalAfterStart_ThenOnEveryTick_AndNotAfterStop()
    {
        var clock = new FakeTimeProvider();
        var cycles = 0;
        await using var loop = BackgroundLoop.Periodic(Name, _interval, _ => { Interlocked.Increment(ref cycles); return ValueTask.CompletedTask; }, clock, NullLoggerFactory.Instance);
        Assert.Equal(Name, loop.Name);
        Assert.False(loop.IsRunning);

        loop.Start();
        Assert.True(loop.IsRunning);
        // 计时器在 Start 里同步建好：循环任务还没被调度时推进时钟，也不会丢掉这个刻度
        clock.Advance(_interval - TimeSpan.FromMilliseconds(1));
        await SettleAsync();
        Assert.Equal(0, Volatile.Read(ref cycles));

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await WaitUntilAsync(() => Volatile.Read(ref cycles) == 1);
        clock.Advance(_interval);
        await WaitUntilAsync(() => Volatile.Read(ref cycles) == 2);

        await loop.StopAsync(CancellationToken.None);
        Assert.False(loop.IsRunning);
        clock.Advance(_interval);
        await SettleAsync();
        Assert.Equal(2, Volatile.Read(ref cycles));
    }

    [Fact]
    public async Task Periodic_KeepsRunningAfterACycleThrows_IncludingACancellationThatIsNotTheStopSignal()
    {
        var clock = new FakeTimeProvider();
        var logs = new LogCapture();
        var cycles = 0;
        using var own = new CancellationTokenSource();
        await own.CancelAsync();
        await using var loop = BackgroundLoop.Periodic(
            Name,
            _interval,
            _ => Interlocked.Increment(ref cycles) switch
            {
                1 => throw new InvalidOperationException("Cycle failed."),
                // 周期自己的超时取消不是停止信号：以前外层不加区分的 catch 会让循环悄悄结束
                2 => throw new OperationCanceledException(own.Token),
                _ => ValueTask.CompletedTask,
            },
            clock,
            logs);
        loop.Start();

        for (var expected = 1; expected <= 3; expected++)
        {
            clock.Advance(_interval);
            var target = expected;
            await WaitUntilAsync(() => Volatile.Read(ref cycles) == target);
        }

        await loop.StopAsync(CancellationToken.None);
        var errors = logs.Entries.Where(static e => e.Level == LogLevel.Error).ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, static e => Assert.Equal("Background loop 'test.loop' threw in a cycle; the next cycle continues.", e.Message));
        Assert.IsType<InvalidOperationException>(errors[0].Exception);
        Assert.IsType<OperationCanceledException>(errors[1].Exception);
    }

    [Fact]
    public async Task Periodic_StopDuringACycle_EndsWithoutLoggingTheCancellation()
    {
        var clock = new FakeTimeProvider();
        var logs = new LogCapture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var loop = BackgroundLoop.Periodic(
            Name,
            _interval,
            async stopping =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, stopping);
            },
            clock,
            logs);
        loop.Start();
        clock.Advance(_interval);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await loop.StopAsync(CancellationToken.None);

        Assert.Empty(logs.Entries);
    }

    [Fact]
    public async Task Continuous_BodyThatThrows_IsLoggedAndNotRestarted_AndStopDoesNotThrow()
    {
        var logs = new LogCapture();
        var runs = 0;
        await using var loop = BackgroundLoop.Continuous(Name, _ => { Interlocked.Increment(ref runs); throw new InvalidOperationException("Body failed."); }, logs);
        loop.Start();

        await WaitUntilAsync(() => logs.Entries.Count == 1);
        var entry = Assert.Single(logs.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("Background loop 'test.loop' threw and has ended; it is not restarted.", entry.Message);
        Assert.IsType<InvalidOperationException>(entry.Exception);

        await loop.StopAsync(CancellationToken.None);
        Assert.Equal(1, Volatile.Read(ref runs));
    }

    [Fact]
    public async Task Continuous_BodyThatReturnsBeforeTheStopSignal_LogsAWarning_AndStoppedBodiesLogNothing()
    {
        var logs = new LogCapture();
        await using (var early = BackgroundLoop.Continuous(Name, static _ => Task.CompletedTask, logs))
        {
            early.Start();
            await WaitUntilAsync(() => logs.Entries.Count == 1);
            var entry = Assert.Single(logs.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Equal("Background loop 'test.loop' ended before it was stopped.", entry.Message);
        }

        var quiet = new LogCapture();
        await using var stopped = BackgroundLoop.Continuous(Name, UntilStoppedAsync, quiet);
        stopped.Start();
        await stopped.StopAsync(CancellationToken.None);
        // 执行体按停止信号抛出取消也不记日志
        await using var throwing = BackgroundLoop.Continuous(Name, static stopping => Task.Delay(Timeout.InfiniteTimeSpan, stopping), quiet);
        throwing.Start();
        await throwing.StopAsync(CancellationToken.None);
        Assert.Empty(quiet.Entries);
    }

    [Fact]
    public async Task Stop_WaitsOnlyWithinTheCallersDeadline_AndReleasesTheSignalAfterTheLoopExits()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = false;
        CancellationToken observed = default;
        var loop = BackgroundLoop.Continuous(
            Name,
            async stopping =>
            {
                observed = stopping;
                entered.TrySetResult();
                await UntilStoppedAsync(stopping);
                signalled.TrySetResult();
                // 收到信号后收尾得慢，不受停止令牌约束
                await release.Task;
                finished = true;
            },
            NullLoggerFactory.Instance);
        loop.Start();
        // 执行体还没被调度就停止时它不会开始：先等它开始，才能断言停止不等它收尾
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await loop.StopAsync(deadline.Token);

        await signalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(Volatile.Read(ref finished));
        Assert.False(loop.IsRunning);
        Assert.True(observed.IsCancellationRequested);

        release.SetResult();
        await loop.DisposeAsync();
        Assert.True(Volatile.Read(ref finished));
    }

    [Fact]
    public async Task Restart_WaitsForThePreviousRoundToExit_SoRoundsNeverOverlap()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        await using var loop = BackgroundLoop.Continuous(
            Name,
            async stopping =>
            {
                if (Interlocked.Increment(ref started) == 1)
                {
                    await UntilStoppedAsync(stopping);
                    await release.Task;
                    return;
                }

                await UntilStoppedAsync(stopping);
            },
            NullLoggerFactory.Instance);
        loop.Start();
        await WaitUntilAsync(() => Volatile.Read(ref started) == 1);

        // 调用方等不及：第一轮收到信号但还在收尾
        using var given = new CancellationTokenSource();
        await given.CancelAsync();
        await loop.StopAsync(given.Token);
        loop.Start();
        Assert.True(loop.IsRunning);
        await SettleAsync();
        Assert.Equal(1, Volatile.Read(ref started));

        release.SetResult();
        await WaitUntilAsync(() => Volatile.Read(ref started) == 2);
        await loop.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Restart_StoppedBeforeThePreviousRoundExits_NeverRunsItsBody()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        await using var loop = BackgroundLoop.Continuous(
            Name,
            async stopping =>
            {
                Interlocked.Increment(ref started);
                await UntilStoppedAsync(stopping);
                await release.Task;
            },
            NullLoggerFactory.Instance);
        loop.Start();
        await WaitUntilAsync(() => Volatile.Read(ref started) == 1);
        using var given = new CancellationTokenSource();
        await given.CancelAsync();
        await loop.StopAsync(given.Token);

        // 第二轮排在第一轮之后，第一轮退出之前就停了：它的执行体一次也不跑
        loop.Start();
        await loop.StopAsync(given.Token);
        release.SetResult();
        await loop.DisposeAsync();
        Assert.Equal(1, Volatile.Read(ref started));
    }

    [Fact]
    public async Task StartAndStop_AreIdempotent_DisposeSignalsWithoutWaiting_AndStartAfterDisposeThrows()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        var finished = false;
        CancellationToken observed = default;
        var loop = BackgroundLoop.Continuous(
            Name,
            async stopping =>
            {
                Interlocked.Increment(ref runs);
                observed = stopping;
                await UntilStoppedAsync(stopping);
                await release.Task;
                finished = true;
            },
            NullLoggerFactory.Instance);

        // 没启动时停止什么也不做
        await loop.StopAsync(CancellationToken.None);
        loop.Start();
        loop.Start();
        await WaitUntilAsync(() => Volatile.Read(ref runs) == 1);
        await SettleAsync();
        Assert.Equal(1, Volatile.Read(ref runs));

        loop.Dispose();
        Assert.False(loop.IsRunning);
        Assert.True(observed.IsCancellationRequested);
        Assert.False(Volatile.Read(ref finished));
        Assert.Throws<ObjectDisposedException>(loop.Start);
        loop.Dispose();

        release.SetResult();
        await loop.DisposeAsync();
        Assert.True(Volatile.Read(ref finished));
        await loop.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ConcurrentStartAndStop_NeverRunTwoRoundsAtOnce_AndEndStopped()
    {
        var active = 0;
        var peak = 0;
        var runs = 0;
        await using var loop = BackgroundLoop.Continuous(
            Name,
            async stopping =>
            {
                var now = Interlocked.Increment(ref active);
                InterlockedMax(ref peak, now);
                Interlocked.Increment(ref runs);
                await UntilStoppedAsync(stopping);
                Interlocked.Decrement(ref active);
            },
            NullLoggerFactory.Instance);

        var workers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            for (var round = 0; round < 50; round++)
            {
                loop.Start();
                using var given = new CancellationTokenSource(TimeSpan.FromMilliseconds(1));
                await loop.StopAsync(given.Token);
            }
        })).ToArray();
        await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(30));

        // 并发启停之后照常可用：再启动一轮，它在之前的每一轮都退出后才开始
        loop.Start();
        await WaitUntilAsync(() => Volatile.Read(ref active) == 1);
        await loop.StopAsync(CancellationToken.None);
        Assert.False(loop.IsRunning);
        Assert.Equal(0, Volatile.Read(ref active));
        Assert.Equal(1, Volatile.Read(ref peak));
        Assert.True(Volatile.Read(ref runs) >= 1);

        // 局部函数：把 peak 抬到 value
        static void InterlockedMax(ref int target, int value)
        {
            var current = Volatile.Read(ref target);
            while (value > current)
            {
                var seen = Interlocked.CompareExchange(ref target, value, current);
                if (seen == current)
                {
                    return;
                }

                current = seen;
            }
        }
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    [InlineData(0.5d)]
    [InlineData(4294967295d)]
    public void Periodic_RejectsAnIntervalThePeriodicTimerCannotTake(double milliseconds)
    {
        var invalid = Assert.Throws<ArgumentOutOfRangeException>(() => BackgroundLoop.Periodic(Name, TimeSpan.FromMilliseconds(milliseconds), static _ => ValueTask.CompletedTask, TimeProvider.System, NullLoggerFactory.Instance));
        Assert.Equal("interval", invalid.ParamName);
    }

    [Fact]
    public void Factories_RejectMissingArguments()
    {
        Assert.Throws<ArgumentException>(() => BackgroundLoop.Periodic(" ", _interval, static _ => ValueTask.CompletedTask, TimeProvider.System, NullLoggerFactory.Instance));
        Assert.Throws<ArgumentNullException>(() => BackgroundLoop.Periodic(Name, _interval, null!, TimeProvider.System, NullLoggerFactory.Instance));
        Assert.Throws<ArgumentNullException>(() => BackgroundLoop.Periodic(Name, _interval, static _ => ValueTask.CompletedTask, null!, NullLoggerFactory.Instance));
        Assert.Throws<ArgumentNullException>(() => BackgroundLoop.Continuous(Name, null!, NullLoggerFactory.Instance));
        Assert.Throws<ArgumentNullException>(() => BackgroundLoop.Continuous(Name, UntilStoppedAsync, null!));
        // 上限本身可以
        using var longest = BackgroundLoop.Periodic(Name, TimeSpan.FromMilliseconds(4294967294d), static _ => ValueTask.CompletedTask, TimeProvider.System, NullLoggerFactory.Instance);
    }
}
