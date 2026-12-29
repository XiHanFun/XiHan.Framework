// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Caching.InMemory;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// <see cref="LeasedWorkerIdSource"/>
/// </summary>
/// <remarks>
/// 多个实例共用一个锁存储时取最小空位、续约没完成即本地到期、租约句柄按三分之一存活时间续约保持机器位、空位被抢后重新分配、存储不可达按丢失处理、机器位全被占时启动失败、后台循环在失锁后重新分配
/// </remarks>
public sealed class LeasedWorkerIdSourceTests
{
    /// <summary>
    /// 用例的起始时刻
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 10, 27, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 租约存活时间
    /// </summary>
    /// <remarks>
    /// 续约间隔是它的三分之一
    /// </remarks>
    private static readonly TimeSpan _timeToLive = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 等线程池上的续约或重新分配完成的真实时间上限
    /// </summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task StartAsync_TakesLowestFreeWorkerId_AcrossInstancesSharingTheLockStore()
    {
        var clock = new FakeTimeProvider(_start);
        var store = Store(clock);
        await using var first = Create(store, clock);
        await using var second = Create(store, clock);

        await first.StartAsync(CancellationToken.None);
        await second.StartAsync(CancellationToken.None);
        Assert.Equal(0, first.Current.ValueOrThrow());
        Assert.Equal(1, second.Current.ValueOrThrow());
        Assert.Equal(_start + _timeToLive, first.ExpiresAt);
        Assert.Equal(_timeToLive / 3, first.RenewInterval);

        // 第一个实例停掉释放 0，新实例拿到 0
        await first.StopAsync(CancellationToken.None);
        Assert.False(first.Current.HasValue);
        await using var third = Create(store, clock);
        await third.StartAsync(CancellationToken.None);
        Assert.Equal(0, third.Current.ValueOrThrow());
    }

    [Fact]
    public async Task Current_ExpiresLocally_WhenRenewalDoesNotComplete_AndHealthTurnsDegraded()
    {
        var clock = new FakeTimeProvider(_start);
        var store = new SwitchableCacheStore(Store(clock));
        await using var source = Create(store, clock);
        // 直接分配一次，不起重新分配的循环：到期行为只由租约句柄的本地到期决定
        await source.ReallocateAsync(CancellationToken.None);
        Assert.Equal(0, source.Current.ValueOrThrow());
        Assert.Equal(LifecycleState.Ready, Assert.Single(source.Check()).State);

        // 存储迟迟不回应续约
        store.HoldRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        clock.Advance(_timeToLive - TimeSpan.FromSeconds(1));
        Assert.True(source.Current.HasValue);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(source.Current.HasValue);
        var status = Assert.Single(source.Check());
        Assert.Equal(LeasedWorkerIdSource.HealthName, status.Name);
        Assert.Equal(LifecycleState.Degraded, status.State);
        Assert.Equal(PersistenceErrors.WorkerIdUnavailable, status.Error!.Code);
        Assert.Equal(PersistenceMessages.WorkerIdUnavailable, status.Error.MessageKey);
        store.HoldRefresh.SetResult();
    }

    [Fact]
    public async Task LeaseHandle_RenewsEveryThirdOfTimeToLive_AndKeepsWorkerId()
    {
        var clock = new FakeTimeProvider(_start);
        var store = new SwitchableCacheStore(Store(clock));
        await using var source = Create(store, clock);
        await source.ReallocateAsync(CancellationToken.None);

        for (var renewal = 1; renewal <= 3; renewal++)
        {
            clock.Advance(source.RenewInterval);
            var expected = _start + (source.RenewInterval * renewal) + _timeToLive;
            Assert.True(SpinWait.SpinUntil(() => source.ExpiresAt == expected, _patience), $"Renewal {renewal} did not extend the lease.");
        }

        Assert.Equal(3, store.Refreshes);
        Assert.Equal(0, source.Current.ValueOrThrow());
        // 续约后别的实例仍拿不到 0
        await using var other = Create(store, clock);
        await other.StartAsync(CancellationToken.None);
        Assert.Equal(1, other.Current.ValueOrThrow());
    }

    [Fact]
    public async Task Renewal_NeverFreesTheSlot_SoAnotherInstanceCannotTakeItWhileItIsInUse()
    {
        var clock = new FakeTimeProvider(_start);
        var store = new SwitchableCacheStore(Store(clock));
        await using var source = Create(store, clock);
        await source.ReallocateAsync(CancellationToken.None);
        Assert.Equal(0, source.Current.ValueOrThrow());

        // 别的实例只要看到锁条目不在就去抢：抢到的那一刻本实例若仍在用 0，两边会发出相同的雪花 ID（ADR-0215）
        var contenderWon = false;
        var overlapped = false;
        store.AfterRemoved = async key =>
        {
            if (key == LockKey(0) && await store.TryAddAsync(key, "contender"u8.ToArray(), CacheEntryOptions.Expires(_timeToLive), CancellationToken.None))
            {
                contenderWon = true;
                overlapped = source.Current.HasValue;
            }
        };

        clock.Advance(source.RenewInterval);
        Assert.True(SpinWait.SpinUntil(() => store.Refreshes == 1, _patience), "The lease was not renewed.");

        Assert.False(contenderWon);
        Assert.False(overlapped);
        Assert.Equal(0, source.Current.ValueOrThrow());
    }

    [Fact]
    public async Task ReallocateAsync_TakesAnotherWorkerId_WhenTheSlotWasTaken()
    {
        var clock = new FakeTimeProvider(_start);
        var store = Store(clock);
        await using var source = Create(store, clock);
        await source.ReallocateAsync(CancellationToken.None);

        // 模拟存储侧租约到期后被别的实例拿走：删掉锁条目，让另一个实例取得 0
        Assert.True(await store.RemoveAsync(LockKey(0), CancellationToken.None));
        await using var intruder = Create(store, clock);
        await intruder.StartAsync(CancellationToken.None);
        Assert.Equal(0, intruder.Current.ValueOrThrow());

        // 下一次续约发现令牌不匹配：句柄失锁，机器位随即作废
        clock.Advance(source.RenewInterval);
        Assert.True(SpinWait.SpinUntil(() => !source.Current.HasValue, _patience), "The lost lease was still in use.");
        await source.ReallocateAsync(CancellationToken.None);

        Assert.Equal(1, source.Current.ValueOrThrow());
        Assert.Equal(0, intruder.Current.ValueOrThrow());
    }

    [Fact]
    public async Task StoreFailureDuringRenewal_IsTreatedAsLost_AndReallocationResumesWhenTheStoreReturns()
    {
        var clock = new FakeTimeProvider(_start);
        var store = new SwitchableCacheStore(Store(clock));
        await using var source = Create(store, clock);
        await source.ReallocateAsync(CancellationToken.None);
        Assert.True(source.Current.HasValue);

        store.Fail = true;
        clock.Advance(source.RenewInterval);
        Assert.True(SpinWait.SpinUntil(() => !source.Current.HasValue, _patience), "The lease was not dropped when the store failed.");
        Assert.Equal(LifecycleState.Degraded, Assert.Single(source.Check()).State);

        // 存储仍不可达：重新分配记日志、没有机器位
        await source.ReallocateAsync(CancellationToken.None);
        Assert.False(source.Current.HasValue);

        // 存储恢复：机器位 0 的锁条目还留在存储里（本实例的句柄已失效，只能等它在存储侧到期），所以重新分配拿到的是 1
        store.Fail = false;
        await source.ReallocateAsync(CancellationToken.None);
        Assert.Equal(1, source.Current.ValueOrThrow());
        Assert.Equal(LifecycleState.Ready, Assert.Single(source.Check()).State);

        // 旧条目在 0 + 存活时间到期，之后再来的实例才能拿回 0；1 由句柄续着
        var renewed = _start + source.RenewInterval + source.RenewInterval + _timeToLive;
        clock.Advance(source.RenewInterval);
        Assert.True(SpinWait.SpinUntil(() => source.ExpiresAt == renewed, _patience), "The new lease was not renewed.");
        clock.Advance(_timeToLive - source.RenewInterval - source.RenewInterval);
        await using var newcomer = Create(store, clock);
        await newcomer.StartAsync(CancellationToken.None);
        Assert.Equal(0, newcomer.Current.ValueOrThrow());
        Assert.Equal(1, source.Current.ValueOrThrow());
    }

    [Fact]
    public async Task StartAsync_Throws_WhenEveryWorkerIdIsLeased()
    {
        var clock = new FakeTimeProvider(_start);
        await using var source = Create(new SwitchableCacheStore(Store(clock)) { Refuse = true }, clock);

        var exception = await Assert.ThrowsAsync<FrameworkException>(() => source.StartAsync(CancellationToken.None));

        Assert.Equal(PersistenceErrors.WorkerIdUnavailable, exception.Code);
        Assert.False(source.Current.HasValue);
    }

    [Fact]
    public async Task BackgroundLoop_ReallocatesAsSoonAsTheLeaseIsLost()
    {
        var clock = new FakeTimeProvider(_start);
        var store = Store(clock);
        await using var source = Create(store, clock);
        await source.StartAsync(CancellationToken.None);
        Assert.Equal(0, source.Current.ValueOrThrow());

        Assert.True(await store.RemoveAsync(LockKey(0), CancellationToken.None));
        await using var intruder = Create(store, clock);
        await intruder.StartAsync(CancellationToken.None);

        // 续约发现失锁，循环不等下一个间隔就重新分配
        clock.Advance(source.RenewInterval);
        Assert.True(SpinWait.SpinUntil(() => source.Current.TryGetValue(out var workerId) && workerId == 1, _patience), "The loop did not reallocate the lost lease.");
        Assert.Equal(0, intruder.Current.ValueOrThrow());
    }

    /// <summary>
    /// 以假时钟计时的内存缓存存储
    /// </summary>
    private static InMemoryCacheStore Store(TimeProvider clock) => new(new InMemoryCachingOptions(), clock);

    /// <summary>
    /// 架在 <paramref name="store"/> 的分布式锁上的机器位来源
    /// </summary>
    private static LeasedWorkerIdSource Create(ICacheStore store, TimeProvider clock) =>
        new(new StoreDistributedLock(store), new SnowflakeOptions { LeaseTimeToLive = _timeToLive }, clock, NullLoggerFactory.Instance);

    /// <summary>
    /// 机器位在存储里的锁条目键（<see cref="StoreDistributedLock"/> 的前缀 + 资源名）
    /// </summary>
    private static CacheKey LockKey(int workerId) => new("lock:" + LeasedWorkerIdSource.ResourcePrefix + workerId);
}
