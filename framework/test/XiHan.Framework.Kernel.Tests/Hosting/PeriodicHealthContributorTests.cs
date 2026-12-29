// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Kernel.Tests.Hosting;

/// <summary>
/// <see cref="PeriodicHealthContributor"/>
/// </summary>
/// <remarks>
/// 首探同步完成、失败结果 Degraded 并带原错误、再探成功回 Ready、异常与超时记为 <see cref="KernelErrors.HealthProbeFailed"/> 且不传播、按时钟重探、停止后不再探
/// </remarks>
public sealed class PeriodicHealthContributorTests
{
    /// <summary>
    /// 条目名
    /// </summary>
    private const string Name = "test.probe";

    /// <summary>
    /// 探针返回的失败结果
    /// </summary>
    private static readonly Error _failure = Error.Unavailable("TEST_UNAVAILABLE_001", "test.store.unavailable");

    /// <summary>
    /// 以假时钟与空日志创建贡献者
    /// </summary>
    /// <remarks>
    /// 间隔缺省 15 秒
    /// </remarks>
    private static PeriodicHealthContributor Create(Func<CancellationToken, ValueTask<Result>> probe, FakeTimeProvider clock, TimeSpan? interval = null)
        => new(Name, probe, interval ?? TimeSpan.FromSeconds(15), clock, NullLoggerFactory.Instance);

    /// <summary>
    /// 等条件成立，最多等 5 秒真实时间
    /// </summary>
    /// <remarks>
    /// 后台循环在线程池上跑，假时钟推进后要给它调度的机会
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

    [Fact]
    public async Task Probe_RecordsCheckedAtDuration_AndDescription()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 30, 8, 0, 0, TimeSpan.Zero));
        await using var contributor = new PeriodicHealthContributor(Name, probe: _ =>
        {
            // 探测本身花了 2 秒
            clock.Advance(TimeSpan.FromSeconds(2));
            return ValueTask.FromResult(Result.Success());
        }, TimeSpan.FromSeconds(15), clock, NullLoggerFactory.Instance, "store connectivity");

        // 还没探过：带说明，没有检查时刻与耗时
        var initial = Assert.Single(contributor.Check());
        Assert.Equal(("store connectivity", null, null), (initial.Description, initial.CheckedAt, initial.Duration));

        await contributor.ProbeAsync(CancellationToken.None);
        var status = Assert.Single(contributor.Check());
        Assert.Equal((LifecycleState.Ready, "store connectivity", clock.GetUtcNow(), TimeSpan.FromSeconds(2)), (status.State, status.Description, status.CheckedAt, status.Duration));
    }

    [Fact]
    public void StatusData_AcceptsScalars_AndRejectsOtherValues()
    {
        var status = new ContributorStatus(Name, LifecycleState.Ready)
        {
            Data = new Dictionary<string, object?> { ["used"] = 3L, ["ratio"] = 0.5, ["mode"] = "lru", ["full"] = false, ["none"] = null },
        };
        Assert.Equal(5, status.Data.Count);
        Assert.Empty(new ContributorStatus(Name, LifecycleState.Ready).Data);
        Assert.Throws<ArgumentException>(() => new ContributorStatus(Name, LifecycleState.Ready)
        {
            Data = new Dictionary<string, object?> { ["bad"] = new object() },
        });
        Assert.Throws<ArgumentException>(() => new ContributorStatus(Name, LifecycleState.Ready)
        {
            Data = new Dictionary<string, object?> { [" "] = 1 },
        });
    }

    [Fact]
    public void Constructor_RejectsNonPositiveInterval_AndBlankName()
    {
        var clock = new FakeTimeProvider();
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(static _ => ValueTask.FromResult(Result.Success()), clock, TimeSpan.Zero));
        Assert.Throws<ArgumentException>(() => new PeriodicHealthContributor(" ", static _ => ValueTask.FromResult(Result.Success()), TimeSpan.FromSeconds(1), clock, NullLoggerFactory.Instance));
    }

    [Fact]
    public async Task StartAsync_ProbesOnceBeforeReturning_AndReportsReady()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 10, 27, 8, 0, 0, TimeSpan.Zero));
        var probes = 0;
        await using var contributor = Create(_ => { probes++; return ValueTask.FromResult(Result.Success()); }, clock);

        // 还没探过：Started，不影响就绪
        var initial = Assert.Single(contributor.Check());
        Assert.Equal((Name, LifecycleState.Started), (initial.Name, initial.State));
        Assert.Null(contributor.LastProbedAt);

        await contributor.StartAsync(CancellationToken.None);

        Assert.Equal(1, probes);
        var status = Assert.Single(contributor.Check());
        Assert.Equal(LifecycleState.Ready, status.State);
        Assert.Null(status.Error);
        Assert.Equal(clock.GetUtcNow(), contributor.LastProbedAt);
        // 重复启动不再探，也不起第二个循环
        await contributor.StartAsync(CancellationToken.None);
        Assert.Equal(1, probes);
    }

    [Fact]
    public async Task Probe_FailureResult_IsDegradedWithThatError_AndSuccessRecovers()
    {
        var clock = new FakeTimeProvider();
        var outcome = Result.Failure(_failure);
        await using var contributor = Create(_ => ValueTask.FromResult(outcome), clock);

        await contributor.StartAsync(CancellationToken.None);
        var degraded = Assert.Single(contributor.Check());
        Assert.Equal(LifecycleState.Degraded, degraded.State);
        Assert.Same(_failure, degraded.Error);

        outcome = Result.Success();
        await contributor.ProbeAsync(CancellationToken.None);
        var ready = Assert.Single(contributor.Check());
        Assert.Equal(LifecycleState.Ready, ready.State);
        Assert.Null(ready.Error);
    }

    [Fact]
    public async Task Probe_Exception_IsDegradedWithHealthProbeFailed_WithoutPropagating()
    {
        var clock = new FakeTimeProvider();
        await using var contributor = Create(static _ => throw new InvalidOperationException("boom"), clock);

        await contributor.StartAsync(CancellationToken.None);

        var status = Assert.Single(contributor.Check());
        Assert.Equal(LifecycleState.Degraded, status.State);
        Assert.Equal(KernelErrors.HealthProbeFailed, status.Error?.Code);
        Assert.Equal(KernelMessages.HealthProbeFailed, status.Error?.MessageKey);
        Assert.Equal(Name, status.Error?.Details?["name"]);
        // reason 只写类型：探针接任意外部服务，异常消息可能带地址
        Assert.Equal(typeof(InvalidOperationException).FullName, status.Error?.Details?["reason"]);
        Assert.DoesNotContain("boom", status.Error?.Message ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_Exception_IsLogged_WarningOnceForAFailure_ThenDebug()
    {
        var logs = new LogCapture();
        Exception? fault = new InvalidOperationException("boom");
        await using var contributor = new PeriodicHealthContributor(Name, _ => fault is null ? ValueTask.FromResult(Result.Success()) : throw fault, TimeSpan.FromSeconds(5), new FakeTimeProvider(), logs);

        await contributor.ProbeAsync(CancellationToken.None);
        await contributor.ProbeAsync(CancellationToken.None);
        var thrown = logs.Entries.Where(static entry => entry.Exception is not null).ToList();
        Assert.Equal([LogLevel.Warning, LogLevel.Debug], thrown.Select(static entry => entry.Level));
        Assert.All(thrown, entry => Assert.Same(fault, entry.Exception));

        // 探针恢复后再失败是新的失败
        var original = fault;
        fault = null;
        await contributor.ProbeAsync(CancellationToken.None);
        fault = original;
        await contributor.ProbeAsync(CancellationToken.None);
        Assert.Equal([LogLevel.Warning, LogLevel.Debug, LogLevel.Warning], logs.Entries.Where(static entry => entry.Exception is not null).Select(static entry => entry.Level));
    }

    [Fact]
    public async Task Probe_Timeout_IsDegraded_WhenTheProbeOutlivesTheInterval()
    {
        var clock = new FakeTimeProvider();
        var interval = TimeSpan.FromSeconds(3);
        await using var contributor = Create(static async ct =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Result.Success();
        }, clock, interval);

        // 首探卡住：推进假时钟越过间隔，超时取消探针，启动随即完成且条目 Degraded
        var starting = contributor.StartAsync(CancellationToken.None);
        clock.Advance(interval);
        await starting.WaitAsync(TimeSpan.FromSeconds(5));

        var status = Assert.Single(contributor.Check());
        Assert.Equal(LifecycleState.Degraded, status.State);
        Assert.Equal(KernelErrors.HealthProbeFailed, status.Error?.Code);
    }

    [Fact]
    public async Task Loop_ReprobesWhenTheClockAdvances_AndStopsAfterStopAsync()
    {
        var clock = new FakeTimeProvider();
        var interval = TimeSpan.FromSeconds(10);
        var probes = 0;
        await using var contributor = Create(_ => { Interlocked.Increment(ref probes); return ValueTask.FromResult(Result.Success()); }, clock, interval);

        await contributor.StartAsync(CancellationToken.None);
        Assert.Equal(1, Volatile.Read(ref probes));

        clock.Advance(interval);
        await WaitUntilAsync(() => Volatile.Read(ref probes) == 2);

        await contributor.StopAsync(CancellationToken.None);
        clock.Advance(interval);
        await Task.Delay(100);
        Assert.Equal(2, Volatile.Read(ref probes));
        // 停止后缓存的最近结果保留
        Assert.Equal(LifecycleState.Ready, Assert.Single(contributor.Check()).State);
    }

    [Fact]
    public async Task ProbeAsync_PropagatesCallerCancellation_WithoutChangingTheStatus()
    {
        var clock = new FakeTimeProvider();
        await using var contributor = Create(static async ct =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Result.Success();
        }, clock);
        using var cancellation = new CancellationTokenSource();

        var probing = contributor.ProbeAsync(cancellation.Token).AsTask();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probing);
        Assert.Equal(LifecycleState.Started, Assert.Single(contributor.Check()).State);
    }
}
