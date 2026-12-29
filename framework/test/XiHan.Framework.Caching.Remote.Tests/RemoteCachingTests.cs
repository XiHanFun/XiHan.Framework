// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Caching.InMemory;
using XiHan.Framework.Localization.Abstractions.Locales;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Caching.Remote.Tests;

/// <summary>
/// 远程缓存 Provider 的装配
/// </summary>
/// <remarks>
/// 胜过内存默认实现、共享缓存与分布式锁经 Go 插件工作、插件与本包的同名消息目录互为补充、插件缺席时按不可用失败
/// </remarks>
public sealed class RemoteCachingTests
{
    [Fact]
    public async Task Feature_WinsOverTheInMemoryDefault_AndServesSharedCacheAndLockThroughTheGoPlugin()
    {
        await using var host = await CacheGoPluginHost.StartAsync(static b => b.UseFeature<InMemoryCachingFeature>());

        var shared = host.Services.GetRequiredService<ISharedCache>();
        Assert.IsType<SerializingCache>(shared);
        await shared.SetAsync(new CacheKey("greeting"), "hello from go", CacheEntryOptions.Expires(TimeSpan.FromMinutes(1)), CancellationToken.None);
        var cached = await shared.GetAsync<string>(new CacheKey("greeting"), CancellationToken.None);
        Assert.Equal("hello from go", cached.ValueOrThrow());
        Assert.False((await shared.GetAsync<string>(new CacheKey("missing"), CancellationToken.None)).HasValue);

        var locks = host.Services.GetRequiredService<IDistributedLock>();
        var first = await locks.TryAcquireAsync(new CacheKey("orders"), TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.True(first.HasValue);
        Assert.False((await locks.TryAcquireAsync(new CacheKey("orders"), TimeSpan.FromSeconds(30), CancellationToken.None)).HasValue);
        Assert.True(await first.ValueOrThrow().ReleaseAsync(CancellationToken.None));
        Assert.True((await locks.TryAcquireAsync(new CacheKey("orders"), TimeSpan.FromSeconds(30), CancellationToken.None)).HasValue);

        var local = host.Services.GetRequiredService<ICache>();
        Assert.IsType<InMemoryObjectCache>(local);

        // 插件握手带来的 caching.remote 目录（两种语言）以插件的清单 ID 为归属登记，排在本包的同名目录（十种语言）之后：两份互为补充、都在，本包其余八种语言的译文不被丢弃（ADR-0252）
        var named = host.Services.GetRequiredService<MessageCatalogRegistry>().Catalogs.Where(static c => c.Name == RemoteCachingMessages.CatalogName).ToList();
        Assert.Equal(2, named.Count);
        Assert.Equal(SupportedLocales.All.Count, named[0].Locales.Count);
        Assert.Equal("キャッシュストアがいっぱいです（{capacity} 件）。", named[0].Find(RemoteCachingMessages.CapacityReached, "ja-JP").ValueOrThrow());
        Assert.Same(named[0], Assert.Single(host.Services.GetServices<MessageCatalog>(), static c => c.Name == RemoteCachingMessages.CatalogName));
    }

    [Fact]
    public async Task Feature_RegistersTheRemoteStoreAsICacheStore_InsteadOfTheInMemoryDefault()
    {
        // 解析服务不触及插件：没有插件也能核对登记
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryCachingFeature>().UseFeature<RemoteCachingFeature>());

        var store = host.Services.GetRequiredService<ICacheStore>();

        Assert.IsType<RemoteCacheStore>(store);
        Assert.Same(host.Services.GetRequiredService<RemoteCacheStore>(), store);
        Assert.Same(store, host.Services.GetRequiredService<ISharedCache>().Store);
        Assert.Single(host.Services.GetServices<ICacheStore>());
    }

    [Fact]
    public async Task Store_FailsAsUnavailable_WhenNoPluginProvidesTheOperations()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<RemoteCachingFeature>(), [new("XiHan:Caching:Remote:TimeoutMilliseconds", "500")]);
        var store = host.Services.GetRequiredService<RemoteCacheStore>();

        var exception = await Assert.ThrowsAsync<FrameworkException>(async () => await store.GetAsync(new CacheKey("orders:1"), CancellationToken.None));

        Assert.Equal(CachingErrors.StoreUnavailable, exception.Code);
        Assert.Contains("KERNEL_NOTFOUND_001", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Store_PassesThePluginsValidationError_ThroughWithItsCode()
    {
        // .NET 侧的 CacheEntryOptions 已经校验过；插件仍按操作集拒绝时，CACHING_VALIDATION_002 原样成为异常的错误码，不被改写成不可用
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<RemoteCachingFeature>().UseFeature<RejectingPluginFeature>());
        var store = host.Services.GetRequiredService<RemoteCacheStore>();

        var exception = await Assert.ThrowsAsync<FrameworkException>(async () => await store.SetAsync(new CacheKey("orders:1"), new byte[] { 1 }, CacheEntryOptions.Expires(TimeSpan.FromMinutes(1)), CancellationToken.None));

        Assert.Equal(CachingErrors.InvalidOptions, exception.Code);
        Assert.Contains(RemoteCacheOperations.Set, exception.Message, StringComparison.Ordinal);
        // 选项本身不合法时 .NET 侧在调用插件之前就抛 ArgumentException
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.SetAsync(new CacheKey("orders:1"), new byte[] { 1 }, new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(1), SlidingExpiration = TimeSpan.FromMinutes(1) }, CancellationToken.None));
    }

    [Fact]
    public async Task Store_RefusesAKeyThatCannotBeEncodedAsUtf8_BeforeWritingTheRequest()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<RemoteCachingFeature>().UseFeature<RejectingPluginFeature>());
        var store = host.Services.GetRequiredService<RemoteCacheStore>();
        var valid = new CacheKey("orders:1");
        var lone = Unchecked("orders:\uD800");
        var options = CacheEntryOptions.Expires(TimeSpan.FromMinutes(1));
        byte[] value = [1];

        // 第二道防线：CacheKey 已经拒收孤立的代理项，绕过核对的键在写出请求之前按编程错误抛出；
        // 以前 System.Text.Json 把它写成转义的 U+FFFD，插件收到的是 orders:� 这个别的键（ADR-0316）
        Func<Task>[] calls =
        [
            async () => await store.GetAsync(lone, CancellationToken.None),
            async () => await store.SetAsync(lone, value, options, CancellationToken.None),
            async () => await store.TryAddAsync(lone, value, options, CancellationToken.None),
            async () => await store.RemoveAsync(lone, CancellationToken.None),
            async () => await store.TryRemoveAsync(lone, value, CancellationToken.None),
            async () => await store.TryRefreshAsync(lone, value, TimeSpan.FromMinutes(1), CancellationToken.None),
            async () => await store.GetManyAsync([valid, lone], CancellationToken.None),
            async () => await store.SetManyAsync([new CacheEntry(valid, value, options), new CacheEntry(lone, value, options)], CancellationToken.None),
            async () => await store.RemoveManyAsync([valid, lone], CancellationToken.None),
        ];
        for (var index = 0; index < calls.Length; index++)
        {
            var error = await Record.ExceptionAsync(calls[index]);
            Assert.True(error is ArgumentException { InnerException: EncoderFallbackException }, $"Call {index} must fail before writing the request, got {error?.GetType().Name ?? "no exception"}: {error?.Message}");
        }

        // 成对的代理项照常写出：请求到了插件，插件按选项拒绝
        var reached = await Assert.ThrowsAsync<FrameworkException>(async () => await store.SetAsync(new CacheKey("orders:\U0001F600"), value, options, CancellationToken.None));
        Assert.Equal(CachingErrors.InvalidOptions, reached.Code);
    }

    [Fact]
    public void Options_ReadTheTimeoutFromConfiguration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("XiHan:Caching:Remote:TimeoutMilliseconds", "1500")]).Build();

        Assert.Equal(TimeSpan.FromMilliseconds(1500), RemoteCachingOptions.FromConfiguration(configuration).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(5), RemoteCachingOptions.FromConfiguration(new ConfigurationBuilder().Build()).Timeout);
        Assert.Throws<ArgumentOutOfRangeException>(static () => new RemoteCachingOptions { Timeout = TimeSpan.Zero });

        // 配置了但不合法时抛出，不静默退回 5 秒
        foreach (var invalid in new[] { "0", "-5", "abc", "1.5", "" })
        {
            var bad = new ConfigurationBuilder().AddInMemoryCollection([new("XiHan:Caching:Remote:TimeoutMilliseconds", invalid)]).Build();
            Assert.Throws<ArgumentException>(() => RemoteCachingOptions.FromConfiguration(bad));
        }
    }

    [Fact]
    public async Task RateLimitRules_FailTheBuild_BecauseTheOperationSetHasNoRateLimiting()
    {
        // 配置了规则却悄悄不限流，调用方会以为有配额保护（RFC-0006「限流」第 6 条，ADR-0361）
        var exception = await Assert.ThrowsAsync<ArgumentException>(() => TestHost.StartAsync(
            static b => b.UseFeature<InMemoryCachingFeature>().UseFeature<RemoteCachingFeature>(),
            [
                new("XiHan:Caching:RateLimiting:Rules:all:PermitLimit", "1"),
                new("XiHan:Caching:RateLimiting:Rules:all:PeriodSeconds", "1"),
            ]));
        Assert.Contains("no rate limit store", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Messages_CoverTheOperationSetErrors()
    {
        var catalog = RemoteCachingMessages.Catalog;
        Assert.Equal(RemoteCachingMessages.CatalogName, catalog.Name);
        Assert.Equal(9, RemoteCacheOperations.All.Count);
        Assert.All(RemoteCacheOperations.All, static id => Assert.StartsWith("cache-entries.", id, StringComparison.Ordinal));
    }

    /// <summary>
    /// 不经文法核对的键
    /// </summary>
    /// <remarks>
    /// <see cref="CacheKey"/> 只有一个字符串字段，把字符串引用按位重新解释就得到一个没过 <see cref="CacheKey.Validate"/> 的键：模拟绕过核对的代码，只为测适配器的第二道防线
    /// </remarks>
    private static CacheKey Unchecked(string text) => Unsafe.As<string, CacheKey>(ref text);
}
