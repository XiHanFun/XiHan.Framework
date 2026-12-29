// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Kubernetes.Leases;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Scheduling.Kubernetes.Tests;

/// <summary>
/// API Server 失败时的日志（ADR-0378）
/// </summary>
/// <remarks>
/// 同一原因第一次记 Warning、持续时记 Debug，原因变了再记 Warning，API Server 重新作答时记一条 Information；被他人持有不是故障，不记；令牌不进日志；记着原因的 Lease 个数有上限
/// </remarks>
public sealed class LeaseFailureLoggingTests
{
    /// <summary>
    /// 调度器竞争的资源
    /// </summary>
    private static readonly JobName _resource = new("scheduling.jobs");

    /// <summary>
    /// 一个 Pod 的选举，日志收进给定的捕获器
    /// </summary>
    private static KubernetesLeaderElection Pod(FakeLeaseApi api, LogCapture logs, TimeProvider clock, TimeSpan? timeout = null)
    {
        var options = new KubernetesSchedulingOptions { Lease = "orders-scheduler", Namespace = "shop", Holder = "pod-a", Token = FakeLeaseApi.Token, ApiServer = new Uri("https://api.test") };
        var http = new HttpClient(api) { BaseAddress = options.ApiServer };
        if (timeout is { } value)
        {
            http.Timeout = value;
        }

        return new KubernetesLeaderElection(new KubernetesLeaseClient(http, options), options, clock, logs);
    }

    /// <summary>
    /// 某一级别的日志
    /// </summary>
    private static LogCaptureEntry[] At(LogCapture logs, LogLevel level) => [.. logs.Entries.Where(entry => entry.Level == level)];

    [Theory]
    [InlineData("<html>login</html>")]
    [InlineData("")]
    [InlineData("{\"metadata\":")]
    public async Task AnswerThatIsNotALease_IsUnavailable(string text)
    {
        var api = new FakeLeaseApi { AnswerWith = text };
        var election = Pod(api, new LogCapture(), new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.Zero)));

        Assert.Equal(SchedulingErrors.LeaseUnavailable, (await election.TryAcquireAsync(_resource, TimeSpan.FromSeconds(15), CancellationToken.None)).Error?.Code);
    }

    [Fact]
    public async Task AcquireFailures_AreLoggedOncePerReason_AndRecoveryIsLogged()
    {
        var api = new FakeLeaseApi();
        var logs = new LogCapture();
        var election = Pod(api, logs, new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero)));

        // RBAC 不够：每轮都失败，同一原因只记一条 Warning，带 Lease 名、错误码与状态码，其余轮次记 Debug
        api.FailWith = HttpStatusCode.Forbidden;
        for (var round = 0; round < 3; round++)
        {
            Assert.Equal(SchedulingErrors.LeaseUnavailable, (await election.TryAcquireAsync(_resource, TimeSpan.FromSeconds(15), CancellationToken.None)).Error?.Code);
        }

        var forbidden = Assert.Single(At(logs, LogLevel.Warning));
        Assert.Contains("'orders-scheduler'", forbidden.Message, StringComparison.Ordinal);
        Assert.Contains($"'{SchedulingErrors.LeaseUnavailable}'", forbidden.Message, StringComparison.Ordinal);
        Assert.Contains("HTTP 403", forbidden.Message, StringComparison.Ordinal);
        Assert.Contains("acquire", forbidden.Message, StringComparison.Ordinal);
        Assert.Equal(2, At(logs, LogLevel.Debug).Length);

        // 原因变了（连不上）：再记一条 Warning
        api.FailWith = null;
        api.Unreachable = true;
        Assert.Equal(SchedulingErrors.LeaseUnavailable, (await election.TryAcquireAsync(_resource, TimeSpan.FromSeconds(15), CancellationToken.None)).Error?.Code);
        Assert.Equal(2, At(logs, LogLevel.Warning).Length);
        Assert.Contains("Connection refused", At(logs, LogLevel.Warning)[^1].Message, StringComparison.Ordinal);

        // API Server 重新作答：取得租约，记一条恢复
        api.Unreachable = false;
        var lease = (await election.TryAcquireAsync(_resource, TimeSpan.FromSeconds(15), CancellationToken.None)).ValueOrThrow();
        Assert.Single(At(logs, LogLevel.Information), static entry => entry.Message.Contains("answers requests for Kubernetes lease 'orders-scheduler' again", StringComparison.Ordinal));

        // 被持有（含自己，不可重入）是正常竞争，不记失败也不再记恢复
        var before = logs.Entries.Count;
        Assert.Equal(SchedulingErrors.LeaseHeld, (await election.TryAcquireAsync(_resource, TimeSpan.FromSeconds(15), CancellationToken.None)).Error?.Code);
        Assert.Equal(before, logs.Entries.Count);
        await lease.ReleaseAsync(CancellationToken.None);

        // 令牌不进日志
        Assert.DoesNotContain(logs.Entries, static entry => entry.Message.Contains(FakeLeaseApi.Token, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Timeouts_AreLoggedLikeOtherFailures()
    {
        var api = new FakeLeaseApi { Hang = true };
        var logs = new LogCapture();
        var election = Pod(api, logs, TimeProvider.System, TimeSpan.FromMilliseconds(100));

        Assert.Equal(SchedulingErrors.LeaseUnavailable, (await election.TryAcquireAsync(_resource, TimeSpan.FromSeconds(15), CancellationToken.None)).Error?.Code);

        var timedOut = Assert.Single(At(logs, LogLevel.Warning));
        Assert.Contains("'orders-scheduler'", timedOut.Message, StringComparison.Ordinal);
        Assert.Contains("HttpClient.Timeout", timedOut.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenewAndReleaseFailures_AreLogged_AndAnAnswerThatTheLeaseIsHeldEndsTheFailure()
    {
        var api = new FakeLeaseApi();
        var logs = new LogCapture();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));
        var election = Pod(api, logs, clock);
        var lease = (await election.TryAcquireAsync(_resource, TimeSpan.FromSeconds(15), CancellationToken.None)).ValueOrThrow();

        // 续约时 API Server 不可用：记 Warning，标明是续约
        api.FailWith = HttpStatusCode.ServiceUnavailable;
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(SchedulingErrors.LeaseUnavailable, (await lease.RenewAsync(CancellationToken.None)).Error?.Code);
        var renew = Assert.Single(At(logs, LogLevel.Warning));
        Assert.Contains("renew", renew.Message, StringComparison.Ordinal);
        Assert.Contains("HTTP 503", renew.Message, StringComparison.Ordinal);

        // 同一原因的释放失败记 Debug，租约留给到期
        Assert.Equal(SchedulingErrors.LeaseUnavailable, (await lease.ReleaseAsync(CancellationToken.None)).Error?.Code);
        Assert.Single(At(logs, LogLevel.Warning));
        Assert.Contains("release", Assert.Single(At(logs, LogLevel.Debug)).Message, StringComparison.Ordinal);

        // API Server 恢复后答「仍被持有」（释放没写进去）：故障结束，记恢复
        api.FailWith = null;
        Assert.Equal(SchedulingErrors.LeaseHeld, (await election.TryAcquireAsync(_resource, TimeSpan.FromSeconds(15), CancellationToken.None)).Error?.Code);
        Assert.Single(At(logs, LogLevel.Information), static entry => entry.Message.Contains("again", StringComparison.Ordinal));
    }

    [Fact]
    public void FailingLeases_AreTrackedUpToTheCapacity()
    {
        var logs = new LogCapture();
        var failures = new LeaseFailureLog(logs.CreateLogger("leases"));
        var error = Error.Unavailable(SchedulingErrors.LeaseUnavailable, SchedulingMessages.LeaseUnavailable, MessageArguments.Of(("resource", "lease"), ("reason", "HTTP 503")));
        for (var index = 0; index < LeaseFailureLog.Capacity; index++)
        {
            failures.Report($"lease-{index}", LeaseFailureLog.Acquire, error);
        }

        Assert.Equal(LeaseFailureLog.Capacity, At(logs, LogLevel.Warning).Length);

        // 表满：新的 Lease 不记原因，每次失败都记 Warning，成功时也没有可报的恢复
        failures.Report("overflow", LeaseFailureLog.Acquire, error);
        failures.Report("overflow", LeaseFailureLog.Acquire, error);
        failures.Report("overflow", LeaseFailureLog.Acquire, null);
        Assert.Equal(LeaseFailureLog.Capacity + 2, At(logs, LogLevel.Warning).Length);
        Assert.Empty(At(logs, LogLevel.Debug));
        Assert.Empty(At(logs, LogLevel.Information));

        // 已记着的照常去重；恢复一个就腾出位置
        failures.Report("lease-0", LeaseFailureLog.Renew, error);
        Assert.Single(At(logs, LogLevel.Debug));
        failures.Report("lease-0", LeaseFailureLog.Renew, null);
        Assert.Single(At(logs, LogLevel.Information));
        failures.Report("overflow", LeaseFailureLog.Acquire, error);
        failures.Report("overflow", LeaseFailureLog.Acquire, error);
        Assert.Equal(LeaseFailureLog.Capacity + 3, At(logs, LogLevel.Warning).Length);
        Assert.Equal(2, At(logs, LogLevel.Debug).Length);
    }
}
