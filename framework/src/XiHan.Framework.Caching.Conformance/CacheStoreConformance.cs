// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;
using Xunit;

namespace XiHan.Framework.Caching.Conformance;

/// <summary>
/// <see cref="ICacheStore"/> 的一致性套件（含批量用例）
/// </summary>
/// <remarks>
/// 继承并实现 <see cref="CreateStore"/>，全部用例随之执行
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class CacheStoreConformance
{
    /// <summary>
    /// 过期用例在存活时间之外额外等待的时间，给 Provider 的过期粒度留余量
    /// </summary>
    protected virtual TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// 被测存储是否实现了比较后重设到期
    /// </summary>
    /// <remarks>
    /// 默认是，<see cref="ICacheStore.TryRefreshAsync"/> 是契约的一部分（ADR-0215）。只有接入尚未跟上契约的外部实现时临时关掉，相关用例跳过
    /// </remarks>
    protected virtual bool SupportsRefresh => true;

    /// <summary>
    /// 被测存储外面的包装给每个键加的前缀占的 UTF-8 字节数
    /// </summary>
    /// <remarks>
    /// 默认 0。夹具用加前缀的包装隔离各用例（共用一个后端）时覆写它：最长键的用例让出这些字节，到达后端的键恰好 <see cref="CacheKey.MaxBytes"/> 字节
    /// </remarks>
    protected virtual int KeyPrefixBytes => 0;

    /// <summary>
    /// 创建被测存储
    /// </summary>
    /// <remarks>
    /// 每个用例调用一次；返回的存储不应含有本套件使用的键
    /// </remarks>
    /// <returns>被测存储</returns>
    protected abstract ICacheStore CreateStore();

    /// <summary>
    /// 用例 1：写入后能读到同样的字节
    /// </summary>
    /// <remarks>
    /// 没写过的键为无值
    /// </remarks>
    [Fact]
    public async Task Set_ThenGet_RoundTrips_AndMissingIsNone()
    {
        var store = CreateStore();
        var key = Key();

        await store.SetAsync(key, Bytes("hello"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false);

        var hit = await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal("hello", Text(hit));
        Assert.False((await store.GetAsync(Key(), CancellationToken.None).ConfigureAwait(false)).HasValue);
    }

    /// <summary>
    /// 用例 2：再次写入覆盖旧值
    /// </summary>
    /// <remarks>
    /// 键区分大小写
    /// </remarks>
    [Fact]
    public async Task Set_Overwrites_AndKeysAreCaseSensitive()
    {
        var store = CreateStore();
        var key = Key();
        var upper = new CacheKey(key.Value.ToUpperInvariant());

        await store.SetAsync(key, Bytes("v1"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false);
        await store.SetAsync(key, Bytes("v2"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false);

        Assert.Equal("v2", Text(await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)));
        Assert.False((await store.GetAsync(upper, CancellationToken.None).ConfigureAwait(false)).HasValue);
    }

    /// <summary>
    /// 用例 3：删除报告是否存在，删除后读不到
    /// </summary>
    [Fact]
    public async Task Remove_ReportsExistence()
    {
        var store = CreateStore();
        var key = Key();
        await store.SetAsync(key, Bytes("x"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false);

        Assert.True(await store.RemoveAsync(key, CancellationToken.None).ConfigureAwait(false));
        Assert.False(await store.RemoveAsync(key, CancellationToken.None).ConfigureAwait(false));
        Assert.False((await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)).HasValue);
    }

    /// <summary>
    /// 用例 4：不存在才写——首次成功，之后失败，删除后又能写
    /// </summary>
    [Fact]
    public async Task TryAdd_OnlyFirstWins_UntilRemoved()
    {
        var store = CreateStore();
        var key = Key();

        Assert.True(await store.TryAddAsync(key, Bytes("first"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false));
        Assert.False(await store.TryAddAsync(key, Bytes("second"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false));
        Assert.Equal("first", Text(await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)));

        await store.RemoveAsync(key, CancellationToken.None).ConfigureAwait(false);
        Assert.True(await store.TryAddAsync(key, Bytes("third"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 5：并发的不存在才写恰好一个成功
    /// </summary>
    [Fact]
    public async Task TryAdd_Concurrent_ExactlyOneWins()
    {
        var store = CreateStore();
        var key = Key();

        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(async i =>
        {
            await Task.Yield();
            return await store.TryAddAsync(key, Bytes($"w{i}"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false);
        })).ConfigureAwait(false);

        Assert.Equal(1, results.Count(static r => r));
    }

    /// <summary>
    /// 用例 6：比较删只在值相同时删除
    /// </summary>
    [Fact]
    public async Task TryRemove_RequiresMatchingValue()
    {
        var store = CreateStore();
        var key = Key();
        await store.SetAsync(key, Bytes("token-a"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false);

        Assert.False(await store.TryRemoveAsync(key, Bytes("token-b"), CancellationToken.None).ConfigureAwait(false));
        Assert.True((await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)).HasValue);
        Assert.True(await store.TryRemoveAsync(key, Bytes("token-a"), CancellationToken.None).ConfigureAwait(false));
        Assert.False((await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)).HasValue);
        Assert.False(await store.TryRemoveAsync(key, Bytes("token-a"), CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 7：绝对存活时间到期后读不到，也能重新"不存在才写"
    /// </summary>
    [Fact]
    public async Task TimeToLive_ExpiresEntry()
    {
        var store = CreateStore();
        var key = Key();
        var timeToLive = TimeSpan.FromMilliseconds(400);

        Assert.True(await store.TryAddAsync(key, Bytes("short"), CacheEntryOptions.Expires(timeToLive), CancellationToken.None).ConfigureAwait(false));
        Assert.True((await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)).HasValue);

        await Task.Delay(timeToLive + ExpirationGrace).ConfigureAwait(false);

        Assert.False((await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)).HasValue);
        Assert.True(await store.TryAddAsync(key, Bytes("again"), CacheEntryOptions.Expires(timeToLive), CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 8：滑动过期在读取时延长
    /// </summary>
    /// <remarks>
    /// 不再读取后到期
    /// </remarks>
    [Fact]
    public async Task SlidingExpiration_ExtendsOnRead_ThenExpires()
    {
        var store = CreateStore();
        var key = Key();
        var window = TimeSpan.FromMilliseconds(800);
        await store.SetAsync(key, Bytes("sliding"), CacheEntryOptions.Sliding(window), CancellationToken.None).ConfigureAwait(false);

        await Task.Delay(window / 2).ConfigureAwait(false);
        Assert.True((await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)).HasValue);
        // 第二次读取发生在原始窗口之外：只有第一次读取延长过到期时刻才仍然命中
        await Task.Delay(window / 2 + ExpirationGrace / 2).ConfigureAwait(false);
        Assert.True((await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)).HasValue, "Reading should extend the sliding expiration.");

        await Task.Delay(window + ExpirationGrace).ConfigureAwait(false);
        Assert.False((await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)).HasValue);
    }

    /// <summary>
    /// 用例 9：大值完整往返
    /// </summary>
    [Fact]
    public async Task LargeValue_RoundTrips()
    {
        var store = CreateStore();
        var key = Key();
        var payload = new byte[256 * 1024];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(i % 251);
        }

        await store.SetAsync(key, payload, CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false);

        var hit = await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false);
        Assert.True(hit.HasValue);
        Assert.True(payload.AsSpan().SequenceEqual(hit.ValueOrThrow().Span));
    }

    /// <summary>
    /// 用例：含多字节字符、UTF-8 编码后恰好 <see cref="CacheKey.MaxBytes"/> 字节的键完整往返
    /// </summary>
    /// <remarks>
    /// 键的上限按 UTF-8 字节计（ADR-0274）。两个只差最后一个字节的最长键是两个条目，存储不得截断或折叠键；夹具给键加前缀时按 <see cref="KeyPrefixBytes"/> 让出字节。实现了 <see cref="ICacheStoreInspector"/> 的存储按含多字节字符的前缀列出并删除它们
    /// </remarks>
    [Fact]
    public async Task Keys_AtMaxUtf8Bytes_RoundTrip()
    {
        var store = CreateStore();
        // 随机段之后用 3 字节字符填到上限，留最后一个字节区分两个键
        var prefix = $"conformance:{Guid.NewGuid():N}:键值:";
        var room = CacheKey.MaxBytes - KeyPrefixBytes - Encoding.UTF8.GetByteCount(prefix) - 1;
        var filler = string.Concat(Enumerable.Repeat("键", room / 3)) + new string('k', room % 3);
        var first = new CacheKey(prefix + filler + "a");
        var second = new CacheKey(prefix + filler + "b");
        Assert.Equal(CacheKey.MaxBytes - KeyPrefixBytes, Encoding.UTF8.GetByteCount(first.Value));
        Assert.True(first.Value.Length < CacheKey.MaxBytes, "The key should contain multi-byte characters.");

        await store.SetManyAsync([new CacheEntry(first, Bytes("one"), CacheEntryOptions.Default), new CacheEntry(second, Bytes("two"), CacheEntryOptions.Default)], CancellationToken.None).ConfigureAwait(false);

        Assert.Equal("one", Text(await store.GetAsync(first, CancellationToken.None).ConfigureAwait(false)));
        Assert.Equal(["one", "two"], (await store.GetManyAsync([first, second], CancellationToken.None).ConfigureAwait(false)).Select(Text));
        Assert.False(await store.TryAddAsync(first, Bytes("again"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false));
        Assert.True(await store.TryRemoveAsync(first, Bytes("one"), CancellationToken.None).ConfigureAwait(false));
        Assert.False((await store.GetAsync(first, CancellationToken.None).ConfigureAwait(false)).HasValue);
        Assert.Equal("two", Text(await store.GetAsync(second, CancellationToken.None).ConfigureAwait(false)));

        if (store is ICacheStoreInspector inspector)
        {
            // 走到续页为空：按页扫描的存储（Redis 的 SCAN）第一页可以是空的
            var listed = new HashSet<CacheKey>();
            string? continuation = null;
            var pages = 0;
            do
            {
                var page = (await inspector.ListKeysAsync(new CacheKeyQuery { Prefix = prefix + filler, ContinuationToken = continuation }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
                listed.UnionWith(page.Items);
                continuation = page.ContinuationToken;
                Assert.True(++pages <= 1000, "Listing should reach the last page.");
            }
            while (continuation is not null);
            Assert.Equal([second], listed);
            Assert.Equal(1, (await inspector.RemoveByPrefixAsync(prefix, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());
        }
        else
        {
            Assert.True(await store.RemoveAsync(second, CancellationToken.None).ConfigureAwait(false));
        }

        Assert.False((await store.GetAsync(second, CancellationToken.None).ConfigureAwait(false)).HasValue);
    }

    /// <summary>
    /// 用例 10：基于存储的分布式锁互斥、可释放、释放后可再获取、到期自动释放
    /// </summary>
    [Fact]
    public async Task DistributedLock_IsExclusive_ReleasableAndExpiring()
    {
        // 依次验证：持有时别人拿不到、释放只成功一次、到期后别人能取得而旧句柄释放失败
        var store = CreateStore();
        var locks = new StoreDistributedLock(store);
        var resource = Key();

        var first = await locks.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false);
        Assert.True(first.HasValue);
        Assert.False((await locks.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false)).HasValue);

        Assert.True(await first.ValueOrThrow().ReleaseAsync(CancellationToken.None).ConfigureAwait(false));
        Assert.False(await first.ValueOrThrow().ReleaseAsync(CancellationToken.None).ConfigureAwait(false));

        var timeToLive = TimeSpan.FromMilliseconds(400);
        await using (var second = (await locks.TryAcquireAsync(resource, timeToLive, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow())
        {
            Assert.Equal(resource, second.Resource);
            await Task.Delay(timeToLive + ExpirationGrace).ConfigureAwait(false);
            Assert.True((await locks.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false)).HasValue, "After expiry, the lock should be acquirable by others.");
            Assert.False(await second.ReleaseAsync(CancellationToken.None).ConfigureAwait(false), "After expiry, the token no longer matches and release should fail.");
        }
    }

    /// <summary>
    /// 用例 11：批量写入后批量读取
    /// </summary>
    /// <remarks>
    /// 结果与键顺序一一对应、未命中为无值；同一键在一批里出现多次后者覆盖
    /// </remarks>
    [Fact]
    public async Task SetMany_ThenGetMany_KeepsOrder_AndLastWriteWins()
    {
        // 一批里同一个键写两次；读取时混入不存在的键与重复的键，核对结果与键的次序对得上
        var store = CreateStore();
        var first = Key();
        var second = Key();

        await store.SetManyAsync(
        [
            new CacheEntry(first, Bytes("1")),
            new CacheEntry(second, Bytes("2"), CacheEntryOptions.Expires(TimeSpan.FromMinutes(1))),
            new CacheEntry(first, Bytes("1b")),
        ], CancellationToken.None).ConfigureAwait(false);

        var hits = await store.GetManyAsync([second, Key(), first, second], CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(4, hits.Count);
        Assert.Equal("2", Text(hits[0]));
        Assert.False(hits[1].HasValue);
        Assert.Equal("1b", Text(hits[2]));
        Assert.Equal("2", Text(hits[3]));
        Assert.Equal("1b", Text(await store.GetAsync(first, CancellationToken.None).ConfigureAwait(false)));
    }

    /// <summary>
    /// 用例 12：批量删除逐键报告是否存在，同一键出现多次第二次为假
    /// </summary>
    /// <remarks>
    /// 之后批量读取都未命中
    /// </remarks>
    [Fact]
    public async Task RemoveMany_ReportsPerKey()
    {
        var store = CreateStore();
        var first = Key();
        var second = Key();
        await store.SetManyAsync([new CacheEntry(first, Bytes("1")), new CacheEntry(second, Bytes("2"))], CancellationToken.None).ConfigureAwait(false);

        var removed = await store.RemoveManyAsync([first, first, second, Key()], CancellationToken.None).ConfigureAwait(false);

        Assert.Equal([true, false, true, false], removed);
        Assert.All(await store.GetManyAsync([first, second], CancellationToken.None).ConfigureAwait(false), static hit => Assert.False(hit.HasValue));
    }

    /// <summary>
    /// 用例 13：空集合返回空结果，不触后端也不抛出
    /// </summary>
    [Fact]
    public async Task BatchMethods_EmptyInput_ReturnEmpty()
    {
        var store = CreateStore();

        await store.SetManyAsync([], CancellationToken.None).ConfigureAwait(false);

        Assert.Empty(await store.GetManyAsync([], CancellationToken.None).ConfigureAwait(false));
        Assert.Empty(await store.RemoveManyAsync([], CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 14：批量写入的每项各自过期
    /// </summary>
    /// <remarks>
    /// 短存活的到期后读不到、长存活的仍在；批量读取同样延长滑动过期
    /// </remarks>
    [Fact]
    public async Task SetMany_HonoursPerEntryExpiration_AndGetManyExtendsSliding()
    {
        var store = CreateStore();
        var shortLived = Key();
        var longLived = Key();
        var sliding = Key();
        var timeToLive = TimeSpan.FromMilliseconds(400);
        // 滑动窗口取首次读取时刻的两倍：首次批量读取落在窗口中点，第二次读取落在原始窗口之外、延长后的窗口之内
        var window = 2 * (timeToLive + ExpirationGrace);
        await store.SetManyAsync(
        [
            new CacheEntry(shortLived, Bytes("s"), CacheEntryOptions.Expires(timeToLive)),
            new CacheEntry(longLived, Bytes("l"), CacheEntryOptions.Expires(TimeSpan.FromSeconds(30))),
            new CacheEntry(sliding, Bytes("w"), CacheEntryOptions.Sliding(window)),
        ], CancellationToken.None).ConfigureAwait(false);

        await Task.Delay(timeToLive + ExpirationGrace).ConfigureAwait(false);
        var hits = await store.GetManyAsync([shortLived, longLived, sliding], CancellationToken.None).ConfigureAwait(false);
        Assert.False(hits[0].HasValue);
        Assert.Equal("l", Text(hits[1]));
        Assert.Equal("w", Text(hits[2]));

        // 第二次读取发生在原始窗口之外：只有上面的批量读取延长过到期时刻才仍然命中
        await Task.Delay(window / 2 + ExpirationGrace / 2).ConfigureAwait(false);
        Assert.True((await store.GetManyAsync([sliding], CancellationToken.None).ConfigureAwait(false))[0].HasValue, "Batch reads should extend the sliding expiration.");
    }

    /// <summary>
    /// 键管理：按前缀分页列出、读大小与存活时间、按前缀删除
    /// </summary>
    /// <remarks>
    /// 存储没有实现 <see cref="ICacheStoreInspector"/> 时跳过。续页可能重复同一个键（Redis 的 SCAN），按集合比较
    /// </remarks>
    [Fact]
    public async Task Inspector_ListsInspectsAndRemovesByPrefix()
    {
        var store = CreateStore();
        Assert.SkipWhen(store is not ICacheStoreInspector, "The store does not implement ICacheStoreInspector.");
        var inspector = (ICacheStoreInspector)store;
        var prefix = $"conformance:{Guid.NewGuid():N}:";
        var keys = Enumerable.Range(0, 5).Select(i => new CacheKey($"{prefix}{i}")).ToList();
        await store.SetManyAsync([.. keys.Select(static key => new CacheEntry(key, Bytes("value"), CacheEntryOptions.Expires(TimeSpan.FromMinutes(5))))], CancellationToken.None).ConfigureAwait(false);
        var outsider = Key();
        await store.SetAsync(outsider, Bytes("outsider"), CacheEntryOptions.Default, CancellationToken.None).ConfigureAwait(false);

        // 每页 2 个，走到续页为空：不漏前缀下的键，也不带出前缀外的键
        var listed = new HashSet<string>(StringComparer.Ordinal);
        string? continuation = null;
        var pages = 0;
        do
        {
            var page = (await inspector.ListKeysAsync(new CacheKeyQuery { Prefix = prefix, PageSize = 2, ContinuationToken = continuation }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            Assert.All(page.Items, key => Assert.StartsWith(prefix, key.Value, StringComparison.Ordinal));
            listed.UnionWith(page.Items.Select(static key => key.Value));
            continuation = page.ContinuationToken;
            Assert.True(++pages <= 1000, "Listing should reach the last page.");
        }
        while (continuation is not null);
        Assert.Equal(keys.Select(static key => key.Value).Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));

        var info = (await inspector.InspectAsync(keys[0], CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(keys[0], info.Key);
        Assert.Equal(5, info.Size);
        Assert.InRange(info.TimeToLive!.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
        Assert.Null(info.SlidingExpiration);

        var sliding = Key();
        await store.SetAsync(sliding, Bytes("w"), CacheEntryOptions.Sliding(TimeSpan.FromMinutes(2)), CancellationToken.None).ConfigureAwait(false);
        var slidingInfo = (await inspector.InspectAsync(sliding, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(1, slidingInfo.Size);
        Assert.Equal(TimeSpan.FromMinutes(2), slidingInfo.SlidingExpiration);
        Assert.InRange(slidingInfo.TimeToLive!.Value, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));
        Assert.False((await inspector.InspectAsync(Key(), CancellationToken.None).ConfigureAwait(false)).HasValue);

        Assert.Equal(5, (await inspector.RemoveByPrefixAsync(prefix, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());
        Assert.All(await store.GetManyAsync(keys, CancellationToken.None).ConfigureAwait(false), static hit => Assert.False(hit.HasValue));
        Assert.Equal("outsider", Text(await store.GetAsync(outsider, CancellationToken.None).ConfigureAwait(false)));
        Assert.Empty((await inspector.ListKeysAsync(new CacheKeyQuery { Prefix = prefix }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Items);
        Assert.Equal(0, (await inspector.RemoveByPrefixAsync(prefix, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());

        // 空前缀不能删、不合法的前缀不能列也不能删：都以校验错误返回，不访问后端，前缀外的条目不受影响
        var empty = await inspector.RemoveByPrefixAsync(string.Empty, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(CachingErrors.PrefixInvalid, empty.Error?.Code);
        Assert.Equal(CachingMessages.PrefixRequired, empty.Error!.MessageKey);
        var invalidRemoval = await inspector.RemoveByPrefixAsync("has space", CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(CachingErrors.PrefixInvalid, invalidRemoval.Error?.Code);
        Assert.Equal("has space", invalidRemoval.Error!.Details!["prefix"]);
        var invalidListing = await inspector.ListKeysAsync(new CacheKeyQuery { Prefix = "has space" }, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(CachingErrors.PrefixInvalid, invalidListing.Error?.Code);
        Assert.Equal(CachingMessages.PrefixInvalid, invalidListing.Error!.MessageKey);
        Assert.Equal("outsider", Text(await store.GetAsync(outsider, CancellationToken.None).ConfigureAwait(false)));
    }

    /// <summary>
    /// 用例：键列表的每页上限越界以校验结果返回，边界值照常分页
    /// </summary>
    /// <remarks>
    /// 存储没有实现 <see cref="ICacheStoreInspector"/> 时跳过。0 与 <see cref="CacheKeyQuery.MaxPageSize"/> + 1 返回 <see cref="CachingErrors.ListPageSizeInvalid"/>（构造查询时不抛出）；1 与 <see cref="CacheKeyQuery.MaxPageSize"/> 照常列出
    /// </remarks>
    [Fact]
    public async Task Inspector_ListLimitOutOfRange_IsAValidationResult()
    {
        var store = CreateStore();
        Assert.SkipWhen(store is not ICacheStoreInspector, "The store does not implement ICacheStoreInspector.");
        var inspector = (ICacheStoreInspector)store;
        var prefix = $"conformance:{Guid.NewGuid():N}:";
        await store.SetManyAsync([new CacheEntry(new CacheKey($"{prefix}a"), Bytes("a"), CacheEntryOptions.Expires(TimeSpan.FromMinutes(5))), new CacheEntry(new CacheKey($"{prefix}b"), Bytes("b"), CacheEntryOptions.Expires(TimeSpan.FromMinutes(5)))], CancellationToken.None).ConfigureAwait(false);

        // 越界的条数以校验错误返回，参数里写明给的条数与上限
        foreach (var pageSize in new[] { 0, CacheKeyQuery.MaxPageSize + 1, -1 })
        {
            var rejected = await inspector.ListKeysAsync(new CacheKeyQuery { Prefix = prefix, PageSize = pageSize }, CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(CachingErrors.ListPageSizeInvalid, rejected.Error?.Code);
            Assert.Equal(CachingMessages.ListPageSizeInvalid, rejected.Error!.MessageKey);
            Assert.Equal(pageSize, rejected.Error.Details!["pageSize"]);
            Assert.Equal(CacheKeyQuery.MaxPageSize, rejected.Error.Details!["max"]);
        }

        // 边界值照常：上限 1 的续页走完同样列全（Redis 的 SCAN 只把上限当提示值，按集合比较）
        var listed = new HashSet<string>(StringComparer.Ordinal);
        string? continuation = null;
        var pages = 0;
        do
        {
            var page = (await inspector.ListKeysAsync(new CacheKeyQuery { Prefix = prefix, PageSize = 1, ContinuationToken = continuation }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            listed.UnionWith(page.Items.Select(static key => key.Value));
            continuation = page.ContinuationToken;
            Assert.True(++pages <= 1000, "Listing should reach the last page.");
        }
        while (continuation is not null);
        Assert.Equal([$"{prefix}a", $"{prefix}b"], listed.Order(StringComparer.Ordinal));
        var widest = new HashSet<string>(StringComparer.Ordinal);
        continuation = null;
        do
        {
            var page = (await inspector.ListKeysAsync(new CacheKeyQuery { Prefix = prefix, PageSize = CacheKeyQuery.MaxPageSize, ContinuationToken = continuation }, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            widest.UnionWith(page.Items.Select(static key => key.Value));
            continuation = page.ContinuationToken;
        }
        while (continuation is not null);
        Assert.Equal(listed, widest);
        Assert.Equal(2, (await inspector.RemoveByPrefixAsync(prefix, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow());
    }

    /// <summary>
    /// 用例 15：比较后重设到期只在值相同时生效
    /// </summary>
    /// <remarks>
    /// 重设之后过了原来的到期时刻仍能读到，值不变；不存在的键与值不同都不重设（ADR-0215）
    /// </remarks>
    [Fact]
    public async Task TryRefresh_RequiresMatchingValue_AndPostponesExpiry()
    {
        SkipUnlessRefreshSupported();
        var store = CreateStore();
        var key = Key();
        var timeToLive = TimeSpan.FromMilliseconds(400);
        Assert.True(await store.TryAddAsync(key, Bytes("token-a"), CacheEntryOptions.Expires(timeToLive), CancellationToken.None).ConfigureAwait(false));

        Assert.False(await store.TryRefreshAsync(key, Bytes("token-b"), TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false));
        Assert.False(await store.TryRefreshAsync(Key(), Bytes("token-a"), TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false));
        Assert.True(await store.TryRefreshAsync(key, Bytes("token-a"), TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false));

        await Task.Delay(timeToLive + ExpirationGrace).ConfigureAwait(false);
        Assert.Equal("token-a", Text(await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)));

        // 到期之后不能再续：重设到短的存活时间，等它过去
        Assert.True(await store.TryRefreshAsync(key, Bytes("token-a"), timeToLive, CancellationToken.None).ConfigureAwait(false));
        await Task.Delay(timeToLive + ExpirationGrace).ConfigureAwait(false);
        Assert.False(await store.TryRefreshAsync(key, Bytes("token-a"), TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false));
        Assert.False((await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false)).HasValue);
    }

    /// <summary>
    /// 用例 16：锁在持有期间可续约，续约期间别人一直拿不到
    /// </summary>
    /// <remarks>
    /// 释放之后与到期被他人取得之后，原句柄都续不回来（ADR-0215）
    /// </remarks>
    [Fact]
    public async Task DistributedLock_Extends_WhileHeld_AndNotAfterReleaseOrExpiry()
    {
        // 先验证持有期间：续约后过了原来的到期时刻仍然持有，释放之后续不回来
        SkipUnlessRefreshSupported();
        var store = CreateStore();
        var locks = new StoreDistributedLock(store);
        var resource = Key();
        var timeToLive = TimeSpan.FromMilliseconds(400);

        var held = (await locks.TryAcquireAsync(resource, timeToLive, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.True(await held.TryExtendAsync(TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false));
        await Task.Delay(timeToLive + ExpirationGrace).ConfigureAwait(false);
        Assert.False((await locks.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false)).HasValue, "An extended lock should still be held after its original expiry.");
        Assert.True(await held.ReleaseAsync(CancellationToken.None).ConfigureAwait(false));
        Assert.False(await held.TryExtendAsync(TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false));

        // 再验证到期之后：锁已被别人取得，旧句柄续约失败，新持有者不受影响
        var expiring = (await locks.TryAcquireAsync(resource, timeToLive, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        await Task.Delay(timeToLive + ExpirationGrace).ConfigureAwait(false);
        await using var successor = (await locks.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.False(await expiring.TryExtendAsync(TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false), "After expiry, extending must not take the lock back from its new holder.");
        Assert.True(await successor.TryExtendAsync(TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 17：自动续期按间隔续约，续期期间别人一直拿不到
    /// </summary>
    /// <remarks>
    /// 释放之后不再续约，失锁通知不触发（ADR-0369）
    /// </remarks>
    [Fact]
    public async Task DistributedLock_RenewsAtTheInterval_UntilReleased()
    {
        SkipUnlessRefreshSupported();
        var store = new ObservedCacheStore(CreateStore());
        var locks = new StoreDistributedLock(store);
        var clock = new FakeTimeProvider();
        var resource = Key();

        var held = (await locks.TryAcquireAsync(resource, Renewing(), clock, NullLoggerFactory.Instance, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(clock.GetUtcNow() + LockTimeToLive, held.ExpiresAt);
        // 每推进一个续期间隔，都应当看到一次成功的续约
        for (var renewal = 0; renewal < 3; renewal++)
        {
            clock.Advance(RenewInterval);
            Assert.True(await store.NextRefreshAsync().ConfigureAwait(false), "Each renewal should extend the held lock.");
        }

        Assert.False((await locks.TryAcquireAsync(resource, LockTimeToLive, CancellationToken.None).ConfigureAwait(false)).HasValue, "A renewed lock should stay held.");
        Assert.False(held.Lost.IsCancellationRequested);

        // 释放之后再推进两个间隔，不应再有新的续约
        var calls = store.RefreshCalls;
        Assert.True(await held.ReleaseAsync(CancellationToken.None).ConfigureAwait(false));
        clock.Advance(RenewInterval);
        clock.Advance(RenewInterval);
        Assert.Equal(calls, store.RefreshCalls);
        Assert.False(held.Lost.IsCancellationRequested, "Releasing must not signal the lock as lost.");
        Assert.True((await locks.TryAcquireAsync(resource, LockTimeToLive, CancellationToken.None).ConfigureAwait(false)).HasValue);
    }

    /// <summary>
    /// 用例 18：锁条目被他人取得之后，下一次续期发现失锁
    /// </summary>
    /// <remarks>
    /// 带选项获取的句柄触发失锁通知、不再续约，原句柄既续不回来也删不掉新持有者的锁；不带选项获取的句柄见用例 22（ADR-0369）
    /// </remarks>
    [Fact]
    public async Task DistributedLock_SignalsLost_WhenAnotherHolderTookTheLock()
    {
        SkipUnlessRefreshSupported();
        var store = new ObservedCacheStore(CreateStore());
        var locks = new StoreDistributedLock(store);
        var clock = new FakeTimeProvider();
        var resource = Key();
        var held = (await locks.TryAcquireAsync(resource, Renewing(), clock, NullLoggerFactory.Instance, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();

        // 模拟存储侧到期后被他人取得：删掉锁条目，另一个持有者随即取得
        Assert.True(await store.RemoveAsync(new CacheKey("lock:" + resource.Value), CancellationToken.None).ConfigureAwait(false));
        await using var successor = (await locks.TryAcquireAsync(resource, LockTimeToLive, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        clock.Advance(RenewInterval);

        Assert.False(await store.NextRefreshAsync().ConfigureAwait(false));
        await WhenLostAsync(held).ConfigureAwait(false);
        var calls = store.RefreshCalls;
        clock.Advance(RenewInterval);
        Assert.False(await held.TryExtendAsync(LockTimeToLive, CancellationToken.None).ConfigureAwait(false), "A lost handle must not extend again.");
        Assert.Equal(calls, store.RefreshCalls);
        Assert.False(await held.ReleaseAsync(CancellationToken.None).ConfigureAwait(false), "A lost handle must not remove the successor's lock.");
        Assert.False((await locks.TryAcquireAsync(resource, LockTimeToLive, CancellationToken.None).ConfigureAwait(false)).HasValue);
        Assert.True(await successor.TryExtendAsync(LockTimeToLive, CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 19：续期时存储不可达即失锁
    /// </summary>
    /// <remarks>
    /// 带选项获取的句柄不重试；存储恢复之后句柄仍然无效，释放照常比较删。不带选项获取的句柄见用例 22（ADR-0369）
    /// </remarks>
    [Fact]
    public async Task DistributedLock_SignalsLost_WhenTheStoreFailsDuringRenewal()
    {
        // 让续期撞上存储不可达：句柄随即失锁，之后的手动续约不再访问存储
        SkipUnlessRefreshSupported();
        var store = new ObservedCacheStore(CreateStore());
        var locks = new StoreDistributedLock(store);
        var clock = new FakeTimeProvider();
        var resource = Key();
        var held = (await locks.TryAcquireAsync(resource, Renewing(), clock, NullLoggerFactory.Instance, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();

        store.FailRefresh = true;
        clock.Advance(RenewInterval);

        Assert.False(await store.NextRefreshAsync().ConfigureAwait(false));
        await WhenLostAsync(held).ConfigureAwait(false);
        store.FailRefresh = false;
        var calls = store.RefreshCalls;
        clock.Advance(RenewInterval);
        Assert.False(await held.TryExtendAsync(LockTimeToLive, CancellationToken.None).ConfigureAwait(false));
        Assert.Equal(calls, store.RefreshCalls);
        Assert.True(await held.ReleaseAsync(CancellationToken.None).ConfigureAwait(false), "The entry is still ours in the store, so release removes it.");
        Assert.True((await locks.TryAcquireAsync(resource, LockTimeToLive, CancellationToken.None).ConfigureAwait(false)).HasValue);
    }

    /// <summary>
    /// 用例 20：续约没在本地到期之前完成即失锁
    /// </summary>
    /// <remarks>
    /// 存储迟迟不回应时，本地到期一到就触发失锁通知，不等续约的结果（ADR-0369）
    /// </remarks>
    [Fact]
    public async Task DistributedLock_SignalsLost_WhenRenewalDoesNotFinishBeforeLocalExpiry()
    {
        // 把续约挂起不返回，再把时钟推到本地到期：不等续约的结果就触发失锁
        SkipUnlessRefreshSupported();
        var store = new ObservedCacheStore(CreateStore());
        var locks = new StoreDistributedLock(store);
        var clock = new FakeTimeProvider();
        var resource = Key();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.HoldRefresh = hold;
        var held = (await locks.TryAcquireAsync(resource, Renewing(), clock, NullLoggerFactory.Instance, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();

        clock.Advance(RenewInterval);
        Assert.False(held.Lost.IsCancellationRequested);
        clock.Advance(LockTimeToLive - RenewInterval);

        await WhenLostAsync(held).ConfigureAwait(false);
        hold.SetResult();
        Assert.True(await held.ReleaseAsync(CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 21：等待期间持有者释放即取得，截止时刻仍被占用返回等待超时
    /// </summary>
    /// <remarks>
    /// 按重试间隔尝试，最后一次在截止时刻；等待时间 1 秒、间隔 100 毫秒共试 11 次（ADR-0369）
    /// </remarks>
    [Fact]
    public async Task DistributedLock_WaitsForRelease_AndTimesOutAtTheDeadline()
    {
        // 先验证等不到：持有者一直不释放，各次尝试都落空，最后报等待超时
        var store = new ObservedCacheStore(CreateStore());
        var locks = new StoreDistributedLock(store);
        var clock = new FakeTimeProvider();
        var resource = Key();
        var holder = (await locks.TryAcquireAsync(resource, LockTimeToLive, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.True(await store.NextAddAsync().ConfigureAwait(false));
        var options = new LockOptions(LockTimeToLive) { WaitTime = TimeSpan.FromSeconds(1), RetryInterval = TimeSpan.FromMilliseconds(100) };

        // 每次尝试的停顿在请求发出之前就开始计时：看到这次的结果之后推进时钟，下一次一定到来
        var timingOut = locks.AcquireAsync(resource, options, clock, NullLoggerFactory.Instance, CancellationToken.None).AsTask();
        for (var attempt = 1; attempt <= 11; attempt++)
        {
            Assert.False(await store.NextAddAsync().ConfigureAwait(false));
            // 最后一次尝试之后不再计时，不用推进时钟
            if (attempt < 11)
            {
                clock.Advance(options.RetryInterval);
            }
        }

        var timedOut = await timingOut.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Assert.Equal(CachingErrors.LockWaitTimedOut, timedOut.Error?.Code);
        Assert.Equal(CachingMessages.LockWaitTimedOut, timedOut.Error!.MessageKey);
        Assert.Equal(resource.Value, timedOut.Error.Details!["resource"]);
        Assert.Equal(1000L, timedOut.Error.Details["waitTime"]);

        // 再验证等得到：等待途中持有者释放，下一次尝试就取得
        var waiting = locks.AcquireAsync(resource, options, clock, NullLoggerFactory.Instance, CancellationToken.None).AsTask();
        Assert.False(await store.NextAddAsync().ConfigureAwait(false));
        Assert.True(await holder.ReleaseAsync(CancellationToken.None).ConfigureAwait(false));
        clock.Advance(options.RetryInterval);
        Assert.True(await store.NextAddAsync().ConfigureAwait(false));
        await using var acquired = (await waiting.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(resource, acquired.Resource);
        Assert.Equal(clock.GetUtcNow() + LockTimeToLive, acquired.ExpiresAt);
    }

    /// <summary>
    /// 用例 22：不带选项获取的句柄续约失败不留状态
    /// </summary>
    /// <remarks>
    /// 续约时存储不可达只是抛出，锁条目被他人取得之后续约返回 <see langword="false"/>；两者都不算失锁，之后的续约照常访问存储，条目仍是自己的就续得上（ADR-0215、ADR-0369）
    /// </remarks>
    [Fact]
    public async Task DistributedLock_HandleWithoutOptions_KeepsExtendingAfterAFailure()
    {
        SkipUnlessRefreshSupported();
        var store = new ObservedCacheStore(CreateStore());
        var locks = new StoreDistributedLock(store);
        var resource = Key();
        var held = (await locks.TryAcquireAsync(resource, LockTimeToLive, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        Assert.Null(held.ExpiresAt);

        store.FailRefresh = true;
        var failure = await Assert.ThrowsAsync<FrameworkException>(async () => await held.TryExtendAsync(LockTimeToLive, CancellationToken.None).ConfigureAwait(false)).ConfigureAwait(false);
        Assert.Equal(CachingErrors.StoreUnavailable, failure.Code);
        store.FailRefresh = false;
        Assert.True(await held.TryExtendAsync(LockTimeToLive, CancellationToken.None).ConfigureAwait(false), "A store failure must not invalidate a handle acquired without options.");
        Assert.False(held.Lost.IsCancellationRequested, "A handle acquired without options never signals lost.");

        // 模拟存储侧到期后被他人取得：删掉锁条目，另一个持有者随即取得
        Assert.True(await store.RemoveAsync(new CacheKey("lock:" + resource.Value), CancellationToken.None).ConfigureAwait(false));
        await using var successor = (await locks.TryAcquireAsync(resource, LockTimeToLive, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
        var calls = store.RefreshCalls;
        Assert.False(await held.TryExtendAsync(LockTimeToLive, CancellationToken.None).ConfigureAwait(false), "Extending must not take the lock back from its new holder.");
        Assert.False(await held.TryExtendAsync(LockTimeToLive, CancellationToken.None).ConfigureAwait(false));
        // 每次续约都访问存储：返回过 false 也照常再去
        Assert.Equal(calls + 2, store.RefreshCalls);
        Assert.False(held.Lost.IsCancellationRequested, "A handle acquired without options never signals lost.");
        Assert.False(await held.ReleaseAsync(CancellationToken.None).ConfigureAwait(false), "The old handle must not remove the successor's lock.");
        Assert.True(await successor.TryExtendAsync(LockTimeToLive, CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 锁用例的存活时间
    /// </summary>
    /// <remarks>
    /// 取得足够长，存储侧的过期不参与续期与等待用例：那几个用例只由假时钟推进
    /// </remarks>
    private static TimeSpan LockTimeToLive => TimeSpan.FromSeconds(30);

    /// <summary>
    /// 锁用例的续期间隔
    /// </summary>
    private static TimeSpan RenewInterval => TimeSpan.FromSeconds(10);

    /// <summary>
    /// 按 <see cref="RenewInterval"/> 自动续期的获取选项
    /// </summary>
    /// <returns>存活时间与续期间隔都固定的获取选项</returns>
    private static LockOptions Renewing() => new(LockTimeToLive) { RenewInterval = RenewInterval };

    /// <summary>
    /// 等句柄触发失锁通知
    /// </summary>
    /// <remarks>
    /// 失锁可能在线程池上的续期周期里发生；10 秒真实时间只是防止用例挂死的上限
    /// </remarks>
    /// <param name="handle">等待失锁的句柄</param>
    private static async Task WhenLostAsync(LockHandle handle)
    {
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (handle.Lost.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), lost).ConfigureAwait(false))
        {
            await lost.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 被测存储没有实现比较后重设到期时跳过当前用例
    /// </summary>
    private void SkipUnlessRefreshSupported()
    {
        // 被测存储声明不支持比较后重设到期：这个用例没有意义，跳过
        if (!SupportsRefresh)
        {
            Assert.Skip("The store under test does not implement TryRefreshAsync yet.");
        }
    }

    /// <summary>
    /// 新的随机键
    /// </summary>
    /// <returns>带随机后缀的缓存键，各用例互不干扰</returns>
    protected static CacheKey Key() => new($"conformance:{Guid.NewGuid():N}");

    /// <summary>
    /// UTF-8 字节
    /// </summary>
    /// <param name="text">要编码的文本</param>
    /// <returns>文本的 UTF-8 字节</returns>
    protected static ReadOnlyMemory<byte> Bytes(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>
    /// 读取结果转文本
    /// </summary>
    /// <remarks>
    /// 无值抛出
    /// </remarks>
    /// <param name="value">从存储读到的值</param>
    /// <returns>按 UTF-8 解码的文本</returns>
    protected static string Text(Maybe<ReadOnlyMemory<byte>> value) => Encoding.UTF8.GetString(value.ValueOrThrow().Span);
}
