// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using StackExchange.Redis;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Redis.Tests;

/// <summary>
/// 客户端异常的归类（RFC-0006：基础设施失败抛出 <c>CACHING_UNAVAILABLE_001</c>）
/// </summary>
/// <remarks>
/// <see cref="RedisCommandException"/> 不继承 <see cref="RedisException"/>：主从切换后连着只读副本时客户端抛的就是它。不需要 Redis
/// </remarks>
public sealed class RedisFailureTests
{
    /// <summary>
    /// 用例共用的缓存键
    /// </summary>
    private static readonly CacheKey _key = new("orders:1");

    /// <summary>
    /// 用例共用的值
    /// </summary>
    private static readonly ReadOnlyMemory<byte> _value = "v"u8.ToArray();

    /// <summary>
    /// 存储发往 Redis 的全部调用，按方法名取用
    /// </summary>
    private static readonly Dictionary<string, Func<IConnectionMultiplexer, RedisCachingOptions, Task>> _calls = new(StringComparer.Ordinal)
    {
        [nameof(RedisCacheStore.GetAsync)] = static async (connection, options) => await Store(connection, options).GetAsync(_key, CancellationToken.None),
        [nameof(RedisCacheStore.GetManyAsync)] = static async (connection, options) => await Store(connection, options).GetManyAsync([_key], CancellationToken.None),
        [nameof(RedisCacheStore.SetAsync)] = static async (connection, options) => await Store(connection, options).SetAsync(_key, _value, CacheEntryOptions.Default, CancellationToken.None),
        [nameof(RedisCacheStore.SetManyAsync)] = static async (connection, options) => await Store(connection, options).SetManyAsync([new CacheEntry(_key, _value, CacheEntryOptions.Default)], CancellationToken.None),
        [nameof(RedisCacheStore.TryAddAsync)] = static async (connection, options) => await Store(connection, options).TryAddAsync(_key, _value, CacheEntryOptions.Default, CancellationToken.None),
        [nameof(RedisCacheStore.RemoveAsync)] = static async (connection, options) => await Store(connection, options).RemoveAsync(_key, CancellationToken.None),
        [nameof(RedisCacheStore.RemoveManyAsync)] = static async (connection, options) => await Store(connection, options).RemoveManyAsync([_key], CancellationToken.None),
        [nameof(RedisCacheStore.TryRemoveAsync)] = static async (connection, options) => await Store(connection, options).TryRemoveAsync(_key, _value, CancellationToken.None),
        [nameof(RedisCacheStore.TryRefreshAsync)] = static async (connection, options) => await Store(connection, options).TryRefreshAsync(_key, _value, TimeSpan.FromSeconds(1), CancellationToken.None),
        [nameof(RedisCacheStore.ListKeysAsync)] = static async (connection, options) => await Store(connection, options).ListKeysAsync(new CacheKeyQuery(), CancellationToken.None),
        [nameof(RedisCacheStore.InspectAsync)] = static async (connection, options) => await Store(connection, options).InspectAsync(_key, CancellationToken.None),
        [nameof(RedisCacheStore.RemoveByPrefixAsync)] = static async (connection, options) => await Store(connection, options).RemoveByPrefixAsync("orders:", CancellationToken.None),
        [nameof(RedisRateLimitStore.AcquireAsync)] = static async (connection, options) => await new RedisRateLimitStore(connection, options).AcquireAsync(_key, new RateLimit(1, TimeSpan.FromSeconds(1)), 1, CancellationToken.None),
    };

    /// <summary>
    /// 全部调用的名字
    /// </summary>
    public static TheoryData<string> Calls => [.. _calls.Keys];

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task CommandRefusedByTheClient_ReportsStoreUnavailable(string call)
    {
        var refused = new RedisCommandException("Command cannot be issued to a replica: SET");

        var exception = await Assert.ThrowsAsync<FrameworkException>(() => _calls[call](FailingConnection.Create(refused), Options()));

        Assert.Equal(CachingErrors.StoreUnavailable, exception.Code);
        Assert.Same(refused, exception.InnerException);
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task ProgrammingErrors_AreNotDisguisedAsStoreUnavailable(string call)
    {
        var wrong = new ArgumentException("The argument is wrong.");

        var exception = await Assert.ThrowsAsync<ArgumentException>(() => _calls[call](FailingConnection.Create(wrong), Options()));

        Assert.Same(wrong, exception);
    }

    [Fact]
    public async Task NotificationRefusedByTheClient_DoesNotFailTheWrite()
    {
        var (connection, fake) = FakeScanConnection.Create();
        fake.PublishFailures.Enqueue(new RedisCommandException("This operation has been disabled in the command-map and cannot be used: PUBLISH"));

        // 写入已经成功，通知是尽力而为的
        await Store(connection, Options()).SetAsync(_key, _value, CacheEntryOptions.Default, CancellationToken.None);

        Assert.Single(fake.Expiries);
        Assert.Empty(fake.PublishFailures);
        Assert.Empty(fake.Published);
    }

    /// <summary>
    /// 在给定的连接上建一个存储
    /// </summary>
    /// <param name="connection">替身连接</param>
    /// <param name="options">Redis 选项</param>
    /// <returns>存储</returns>
    private static RedisCacheStore Store(IConnectionMultiplexer connection, RedisCachingOptions options) => new(connection, options);

    /// <summary>
    /// 不会真正去连接的选项
    /// </summary>
    /// <returns>选项</returns>
    private static RedisCachingOptions Options() => new() { Configuration = "fake" };
}
