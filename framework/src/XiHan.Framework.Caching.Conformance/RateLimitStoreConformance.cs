// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;
using Xunit;

namespace XiHan.Framework.Caching.Conformance;

/// <summary>
/// <see cref="IRateLimitStore"/> 的一致性套件
/// </summary>
/// <remarks>
/// 提供限流存储的 Provider 继承并实现 <see cref="CreateStore"/>，全部用例随之执行（RFC-0006「一致性」）。用例用真实时间：除补充用例外，额度的补充间隔都以小时计，测试期间补不出新的许可
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class RateLimitStoreConformance
{
    /// <summary>
    /// 补充用例在补充间隔之外额外等待的时间，给 Provider 的往返留余量
    /// </summary>
    protected virtual TimeSpan ReplenishGrace => TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// 创建被测存储
    /// </summary>
    /// <remarks>
    /// 每个用例调用一次；用例的分区是随机的，不会与别的用例共用
    /// </remarks>
    /// <returns>被测存储</returns>
    protected abstract IRateLimitStore CreateStore();

    /// <summary>
    /// 用例 1：从空开始放行 Burst 个，之后拒绝
    /// </summary>
    /// <remarks>
    /// 剩余许可逐个减少；拒绝时剩余为 0，重试等待大于 0、不超过补充间隔
    /// </remarks>
    [Fact]
    public async Task FromEmpty_AllowsTheBurst_ThenDenies()
    {
        var store = CreateStore();
        var partition = Partition();
        var limit = new RateLimit(5, TimeSpan.FromHours(1));

        // 额度是 5 个：连续放行 5 次，剩余从 4 减到 0
        for (var expected = 4; expected >= 0; expected--)
        {
            var allowed = await store.AcquireAsync(partition, limit, 1, CancellationToken.None).ConfigureAwait(false);
            Assert.True(allowed.IsAllowed);
            Assert.Equal(expected, allowed.Remaining);
            Assert.Equal(TimeSpan.Zero, allowed.RetryAfter);
        }

        // 额度取完之后被拒绝，并给出多久之后再试
        var denied = await store.AcquireAsync(partition, limit, 1, CancellationToken.None).ConfigureAwait(false);
        Assert.False(denied.IsAllowed);
        Assert.Equal(0, denied.Remaining);
        Assert.InRange(denied.RetryAfter, TimeSpan.FromTicks(1), TimeSpan.FromMinutes(12));
        Assert.True(denied.ResetAfter > TimeSpan.Zero);
    }

    /// <summary>
    /// 用例 2：分区之间互不影响
    /// </summary>
    [Fact]
    public async Task Partitions_AreIndependent()
    {
        var store = CreateStore();
        var limit = new RateLimit(1, TimeSpan.FromHours(1));
        var first = Partition();
        var second = Partition();

        Assert.True((await store.AcquireAsync(first, limit, 1, CancellationToken.None).ConfigureAwait(false)).IsAllowed);
        Assert.False((await store.AcquireAsync(first, limit, 1, CancellationToken.None).ConfigureAwait(false)).IsAllowed);
        Assert.True((await store.AcquireAsync(second, limit, 1, CancellationToken.None).ConfigureAwait(false)).IsAllowed);
    }

    /// <summary>
    /// 用例 3：并发取许可时恰好放行 Burst 个
    /// </summary>
    /// <remarks>
    /// 读状态、判定与写回必须原子：分开做会让并发的调用读到同一个旧状态，放行多于额度
    /// </remarks>
    [Fact]
    public async Task ConcurrentAcquires_AllowExactlyTheBurst()
    {
        var store = CreateStore();
        var partition = Partition();
        var limit = new RateLimit(10, TimeSpan.FromHours(1));

        var decisions = await Task.WhenAll(Enumerable.Range(0, 64).Select(async _ =>
        {
            await Task.Yield();
            return await store.AcquireAsync(partition, limit, 1, CancellationToken.None).ConfigureAwait(false);
        })).ConfigureAwait(false);

        Assert.Equal(10, decisions.Count(static decision => decision.IsAllowed));
    }

    /// <summary>
    /// 用例 4：一次取多个许可
    /// </summary>
    /// <remarks>
    /// 不够时不放行、也不扣减，余下的许可仍能取走
    /// </remarks>
    [Fact]
    public async Task SeveralPermits_AreTakenTogether()
    {
        // 额度是 4 个：先取 3 个剩 1 个，再取 2 个不够而且不扣减，最后取 1 个仍然成功
        var store = CreateStore();
        var partition = Partition();
        var limit = new RateLimit(4, TimeSpan.FromHours(1));

        var three = await store.AcquireAsync(partition, limit, 3, CancellationToken.None).ConfigureAwait(false);
        Assert.True(three.IsAllowed);
        Assert.Equal(1, three.Remaining);

        var two = await store.AcquireAsync(partition, limit, 2, CancellationToken.None).ConfigureAwait(false);
        Assert.False(two.IsAllowed);
        Assert.Equal(1, two.Remaining);

        var one = await store.AcquireAsync(partition, limit, 1, CancellationToken.None).ConfigureAwait(false);
        Assert.True(one.IsAllowed);
        Assert.Equal(0, one.Remaining);
    }

    /// <summary>
    /// 用例 5：等过补充间隔后再放行
    /// </summary>
    [Fact]
    public async Task AfterTheInterval_AllowsAgain()
    {
        var store = CreateStore();
        var partition = Partition();
        // 补充间隔 2 秒：一次取走全部许可，紧接着的一次被拒；两次调用之间要停顿 2 秒才会提前补出许可，机器再忙也不至于
        var limit = new RateLimit(2, TimeSpan.FromSeconds(4));
        Assert.True((await store.AcquireAsync(partition, limit, 2, CancellationToken.None).ConfigureAwait(false)).IsAllowed);

        var denied = await store.AcquireAsync(partition, limit, 1, CancellationToken.None).ConfigureAwait(false);
        Assert.False(denied.IsAllowed);

        await Task.Delay(denied.RetryAfter + ReplenishGrace).ConfigureAwait(false);
        Assert.True((await store.AcquireAsync(partition, limit, 1, CancellationToken.None).ConfigureAwait(false)).IsAllowed);
    }

    /// <summary>
    /// 用例 6：许可数不在 1 到 Burst 之间时抛出
    /// </summary>
    [Fact]
    public async Task InvalidPermits_Throw()
    {
        var store = CreateStore();
        var partition = Partition();
        var limit = new RateLimit(4, TimeSpan.FromHours(1), burst: 2);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.AcquireAsync(partition, limit, 0, CancellationToken.None).AsTask()).ConfigureAwait(false);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.AcquireAsync(partition, limit, 3, CancellationToken.None).AsTask()).ConfigureAwait(false);
        // 拒绝的参数不动分区：额度仍是满的
        var decision = await store.AcquireAsync(partition, limit, 2, CancellationToken.None).ConfigureAwait(false);
        Assert.True(decision.IsAllowed);
        Assert.Equal(0, decision.Remaining);
    }

    /// <summary>
    /// 本用例独占的随机分区
    /// </summary>
    /// <returns>带随机后缀的分区键，各用例互不干扰</returns>
    protected static CacheKey Partition() => new($"conformance:ratelimit:{Guid.NewGuid():N}");
}
