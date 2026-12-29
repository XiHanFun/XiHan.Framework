// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Tests;

/// <summary>
/// 锁句柄的失锁通知、本地到期、自动续期与带等待的获取
/// </summary>
/// <remarks>
/// 用脚本化的锁实现控制每次续约的结果，假时钟驱动续期、本地到期与等待；存储相关的行为在一致性套件里。不带选项获取的句柄续约照 Stable 的约定，不失锁（ADR-0369）
/// </remarks>
public sealed class DistributedLockRenewalTests
{
    /// <summary>
    /// 用例的起始时刻
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 锁的存活时间
    /// </summary>
    private static readonly TimeSpan _timeToLive = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 续期间隔
    /// </summary>
    private static readonly TimeSpan _renewInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 被锁的资源
    /// </summary>
    private static readonly CacheKey _resource = new("orders:1");

    [Fact]
    public async Task PlainHandle_KeepsTheStableContract_AFailedExtensionLeavesNoState()
    {
        var locks = new ScriptedLock();
        var held = (await locks.TryAcquireAsync(_resource, _timeToLive, CancellationToken.None)).ValueOrThrow();
        Assert.Null(held.ExpiresAt);
        Assert.False(held.Lost.CanBeCanceled, "A handle acquired without options has no lost signal.");
        Assert.True(await held.TryExtendAsync(_timeToLive, CancellationToken.None));

        // 返回 false 不算失锁：下一次照常访问存储，存储里续得上就续上
        locks.Extend = static _ => ValueTask.FromResult(false);
        Assert.False(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        locks.Extend = static _ => ValueTask.FromResult(true);
        Assert.True(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.Equal(3, locks.ExtendCalls);

        // 抛出只是抛出：之后照常续约
        locks.Extend = static _ => throw new FrameworkException(CachingErrors.StoreUnavailable, "The lock store is unreachable.");
        var exception = await Assert.ThrowsAsync<FrameworkException>(async () => await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.Equal(CachingErrors.StoreUnavailable, exception.Code);
        locks.Extend = static _ => ValueTask.FromResult(true);
        Assert.True(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.Equal(5, locks.ExtendCalls);
        Assert.False(held.Lost.IsCancellationRequested);

        // 只有释放过的句柄不再续：不访问存储
        Assert.True(await held.ReleaseAsync(CancellationToken.None));
        Assert.False(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.Equal(5, locks.ExtendCalls);
    }

    [Fact]
    public async Task TryExtendAsync_ReturningFalse_SignalsLost_AndTheHandleStaysInvalid()
    {
        var locks = new ScriptedLock();
        var held = (await locks.TryAcquireAsync(_resource, new LockOptions(_timeToLive), new FakeTimeProvider(_start), NullLoggerFactory.Instance, CancellationToken.None)).ValueOrThrow();
        Assert.True(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.False(held.Lost.IsCancellationRequested);

        locks.Extend = static _ => ValueTask.FromResult(false);
        Assert.False(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.True(held.Lost.IsCancellationRequested);

        // 失锁之后句柄无效：存储里续得上也不再去续
        locks.Extend = static _ => ValueTask.FromResult(true);
        var calls = locks.ExtendCalls;
        Assert.False(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.Equal(calls, locks.ExtendCalls);
        Assert.True(await held.ReleaseAsync(CancellationToken.None));
    }

    [Fact]
    public async Task TryExtendAsync_Throwing_SignalsLost_UnlessTheCallerCancelled()
    {
        var locks = new ScriptedLock();
        var held = (await locks.TryAcquireAsync(_resource, new LockOptions(_timeToLive), new FakeTimeProvider(_start), NullLoggerFactory.Instance, CancellationToken.None)).ValueOrThrow();

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        locks.Extend = static cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(true);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await held.TryExtendAsync(_timeToLive, cancelled.Token));
        Assert.False(held.Lost.IsCancellationRequested);

        locks.Extend = static _ => throw new FrameworkException(CachingErrors.StoreUnavailable, "The lock store is unreachable.");
        var exception = await Assert.ThrowsAsync<FrameworkException>(async () => await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.Equal(CachingErrors.StoreUnavailable, exception.Code);
        Assert.True(held.Lost.IsCancellationRequested);

        // 存储恢复之后句柄仍然无效，不再去续
        locks.Extend = static _ => ValueTask.FromResult(true);
        var calls = locks.ExtendCalls;
        Assert.False(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.Equal(calls, locks.ExtendCalls);
    }

    [Fact]
    public async Task Renewal_ExtendsEveryInterval_AndMovesTheLocalExpiry()
    {
        var clock = new FakeTimeProvider(_start);
        var locks = new ScriptedLock();
        var held = (await locks.TryAcquireAsync(_resource, Renewing(), clock, NullLoggerFactory.Instance, CancellationToken.None)).ValueOrThrow();
        Assert.Equal(_start + _timeToLive, held.ExpiresAt);

        for (var renewal = 1; renewal <= 3; renewal++)
        {
            clock.Advance(_renewInterval);
            var expected = _start + (_renewInterval * renewal) + _timeToLive;
            // 续期在线程池上跑：等它完成这一次，本地到期取这次续约发出之前的时刻
            Assert.True(SpinWait.SpinUntil(() => held.ExpiresAt == expected, TimeSpan.FromSeconds(10)), $"Renewal {renewal} did not move the local expiry.");
        }

        Assert.Equal(3, locks.ExtendCalls);
        Assert.All(locks.ExtendedTimesToLive, static timeToLive => Assert.Equal(_timeToLive, timeToLive));
        Assert.False(held.Lost.IsCancellationRequested);
        await held.DisposeAsync();
    }

    [Fact]
    public async Task ReleaseAsync_StopsRenewal_AndDoesNotSignalLost()
    {
        var clock = new FakeTimeProvider(_start);
        var locks = new ScriptedLock();
        var held = (await locks.TryAcquireAsync(_resource, Renewing(), clock, NullLoggerFactory.Instance, CancellationToken.None)).ValueOrThrow();
        clock.Advance(_renewInterval);
        Assert.True(SpinWait.SpinUntil(() => held.ExpiresAt == _start + _renewInterval + _timeToLive, TimeSpan.FromSeconds(10)), "The renewal did not run.");

        Assert.True(await held.ReleaseAsync(CancellationToken.None));
        // 越过续期间隔与本地到期：释放之后既不续期，看门狗也不再让它失锁
        clock.Advance(_renewInterval);
        clock.Advance(_timeToLive);

        Assert.Equal(1, locks.ExtendCalls);
        Assert.Equal(1, locks.Releases);
        Assert.False(held.Lost.IsCancellationRequested);
        Assert.False(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.False(held.Lost.IsCancellationRequested);
    }

    [Fact]
    public async Task OptionsWithoutRenewal_SignalLostAtTheLocalExpiry_AndManualExtensionMovesIt()
    {
        var clock = new FakeTimeProvider(_start);
        var locks = new ScriptedLock();
        var held = (await locks.TryAcquireAsync(_resource, new LockOptions(_timeToLive), clock, NullLoggerFactory.Instance, CancellationToken.None)).ValueOrThrow();
        Assert.Equal(_start + _timeToLive, held.ExpiresAt);

        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.True(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.Equal(_start + TimeSpan.FromSeconds(50), held.ExpiresAt);

        clock.Advance(_timeToLive - TimeSpan.FromSeconds(1));
        Assert.False(held.Lost.IsCancellationRequested);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(held.Lost.IsCancellationRequested);
        Assert.Equal(_start + TimeSpan.FromSeconds(50), held.ExpiresAt);
        Assert.False(await held.TryExtendAsync(_timeToLive, CancellationToken.None));
        Assert.Equal(1, locks.ExtendCalls);
    }

    [Fact]
    public async Task LostCallbacks_RunOffTheRenewalLoop_SoReleasingInsideThemDoesNotDeadlock()
    {
        var clock = new FakeTimeProvider(_start);
        var locks = new ScriptedLock();
        var held = (await locks.TryAcquireAsync(_resource, Renewing(), clock, NullLoggerFactory.Instance, CancellationToken.None)).ValueOrThrow();
        var released = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = held.Lost.Register(() => released.TrySetResult(ReleaseBlocking(held)));

        locks.Extend = static _ => ValueTask.FromResult(false);
        clock.Advance(_renewInterval);

        Assert.True(await released.Task.WaitAsync(TimeSpan.FromSeconds(10)), "Releasing inside the lost callback did not finish.");
        Assert.Equal(1, locks.Releases);
    }

    [Fact]
    public async Task WaitingAcquisition_StopsWhenTheCallerCancels()
    {
        var clock = new FakeTimeProvider(_start);
        var locks = new ScriptedLock { Acquirable = false };
        using var cancellation = new CancellationTokenSource();

        var waiting = locks.TryAcquireAsync(_resource, new LockOptions(_timeToLive) { WaitTime = TimeSpan.FromMinutes(1) }, clock, NullLoggerFactory.Instance, cancellation.Token).AsTask();
        Assert.True(SpinWait.SpinUntil(() => locks.Attempts == 1, TimeSpan.FromSeconds(10)), "The first attempt did not happen.");
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(1, locks.Attempts);
    }

    [Fact]
    public async Task AcquireAsync_WithoutWaitTime_ReturnsLockHeld_AfterOneAttempt()
    {
        var clock = new FakeTimeProvider(_start);
        var locks = new ScriptedLock { Acquirable = false };

        var outcome = await locks.AcquireAsync(_resource, new LockOptions(_timeToLive), clock, NullLoggerFactory.Instance, CancellationToken.None);

        Assert.Equal(CachingErrors.LockHeld, outcome.Error?.Code);
        Assert.Equal(CachingMessages.LockHeld, outcome.Error!.MessageKey);
        Assert.Equal(1, locks.Attempts);
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await locks.TryAcquireAsync(_resource, null!, clock, NullLoggerFactory.Instance, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await locks.TryAcquireAsync(_resource, new LockOptions(_timeToLive), null!, NullLoggerFactory.Instance, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await locks.TryAcquireAsync(_resource, new LockOptions(_timeToLive), clock, null!, CancellationToken.None));
    }

    [Fact]
    public async Task AcquireAsync_AfterWaiting_ReturnsWaitTimedOut_WithTheWaitInMilliseconds()
    {
        var clock = new FakeTimeProvider(_start);
        var locks = new ScriptedLock { Acquirable = false };
        var options = new LockOptions(_timeToLive) { WaitTime = TimeSpan.FromMilliseconds(250), RetryInterval = TimeSpan.FromMilliseconds(100) };

        var waiting = locks.AcquireAsync(_resource, options, clock, NullLoggerFactory.Instance, CancellationToken.None).AsTask();
        // 0、100、200 各试一次，最后一次在截止时刻 250
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.True(SpinWait.SpinUntil(() => locks.Attempts == attempt, TimeSpan.FromSeconds(10)), $"Attempt {attempt} did not happen.");
            clock.Advance(attempt < 3 ? options.RetryInterval : TimeSpan.FromMilliseconds(50));
        }

        var outcome = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(4, locks.Attempts);
        Assert.Equal(CachingErrors.LockWaitTimedOut, outcome.Error?.Code);
        Assert.Equal("CONFLICT", ErrorCode.KindOf(outcome.Error!.Code));
        Assert.Equal(CachingMessages.LockWaitTimedOut, outcome.Error.MessageKey);
        Assert.Equal(250L, outcome.Error.Details?["waitTime"]);
        Assert.Equal("orders:1", outcome.Error.Details?["resource"]);
    }

    /// <summary>
    /// 每隔 <see cref="_renewInterval"/> 自动续期的选项
    /// </summary>
    private static LockOptions Renewing() => new(_timeToLive) { RenewInterval = _renewInterval };

    /// <summary>
    /// 同步等释放完成
    /// </summary>
    /// <remarks>
    /// 失锁回调里这样做：回调若在续期循环里同步执行，释放等循环退出就等到了自己
    /// </remarks>
    private static bool ReleaseBlocking(LockHandle handle) => handle.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));

    /// <summary>
    /// 按脚本续约的锁
    /// </summary>
    /// <remarks>
    /// 记下获取、续约与释放的次数；续约的结果由 <see cref="Extend"/> 决定
    /// </remarks>
    private sealed class ScriptedLock : IDistributedLock
    {
        /// <summary>
        /// 获取的次数
        /// </summary>
        private int _attempts;

        /// <summary>
        /// 续约的次数
        /// </summary>
        private int _extendCalls;

        /// <summary>
        /// 底层释放的次数
        /// </summary>
        private int _releases;

        /// <summary>
        /// 续约的结果
        /// </summary>
        private Func<CancellationToken, ValueTask<bool>> _extend = static _ => ValueTask.FromResult(true);

        /// <summary>
        /// 获取是否成功
        /// </summary>
        public bool Acquirable { get; init; } = true;

        /// <summary>
        /// 续约的结果
        /// </summary>
        /// <remarks>
        /// 续期在线程池上读它
        /// </remarks>
        public Func<CancellationToken, ValueTask<bool>> Extend
        {
            get => Volatile.Read(ref _extend);
            set => Volatile.Write(ref _extend, value);
        }

        /// <summary>
        /// 获取的次数
        /// </summary>
        public int Attempts => Volatile.Read(ref _attempts);

        /// <summary>
        /// 续约的次数
        /// </summary>
        public int ExtendCalls => Volatile.Read(ref _extendCalls);

        /// <summary>
        /// 底层释放的次数
        /// </summary>
        public int Releases => Volatile.Read(ref _releases);

        /// <summary>
        /// 每次续约给的存活时间
        /// </summary>
        public System.Collections.Concurrent.ConcurrentQueue<TimeSpan> ExtendedTimesToLive { get; } = new();

        /// <inheritdoc />
        public ValueTask<Maybe<LockHandle>> TryAcquireAsync(CacheKey resource, TimeSpan timeToLive, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            return ValueTask.FromResult(Acquirable ? Maybe.Some<LockHandle>(new Handle(this, resource)) : Maybe.None<LockHandle>());
        }

        /// <summary>
        /// 本锁的句柄
        /// </summary>
        private sealed class Handle(ScriptedLock owner, CacheKey resource) : LockHandle(resource, Guid.NewGuid().ToString("N"))
        {
            /// <inheritdoc />
            protected override ValueTask<bool> ReleaseCoreAsync(CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref owner._releases);
                return ValueTask.FromResult(true);
            }

            /// <inheritdoc />
            protected override ValueTask<bool> ExtendCoreAsync(TimeSpan timeToLive, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref owner._extendCalls);
                owner.ExtendedTimesToLive.Enqueue(timeToLive);
                return owner.Extend(cancellationToken);
            }
        }
    }
}
