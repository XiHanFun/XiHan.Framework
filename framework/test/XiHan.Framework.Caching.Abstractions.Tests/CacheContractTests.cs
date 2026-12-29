// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Idempotency;
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Serialization;
using XiHan.Framework.Caching.Abstractions.Stores;

namespace XiHan.Framework.Caching.Abstractions.Tests;

/// <summary>
/// 缓存契约层的单元测试
/// </summary>
/// <remarks>
/// 键与选项的校验、JSON 序列化器、序列化缓存、基于存储的锁、序列化器注册与幂等选项
/// </remarks>
public sealed class CacheContractTests
{
    /// <summary>
    /// 往返测试用的示例值类型
    /// </summary>
    private sealed record Profile(string Name, int Age);

    [Theory]
    [InlineData("user:42", true)]
    [InlineData("a", true)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("tab\tkey", false)]
    [InlineData("new\nline", false)]
    public void CacheKey_ValidatesShape(string value, bool valid)
    {
        Assert.Equal(valid, CacheKey.IsValid(value));
        if (valid)
        {
            CacheKey key = new CacheKey(value);
            Assert.Equal(value, key.Value);
            Assert.Equal(value, key.ToString());
        }
        else
        {
            Assert.Throws<ArgumentException>(() => new CacheKey(value));
        }
    }

    [Fact]
    public void CacheKey_RejectsOverlongAndNull()
    {
        Assert.False(CacheKey.IsValid(new string('k', CacheKey.MaxBytes + 1)));
        Assert.True(CacheKey.IsValid(new string('k', CacheKey.MaxBytes)));
        Assert.Throws<ArgumentNullException>(static () => new CacheKey(null!));
    }

    // 上限是 UTF-8 字节数，不是 string.Length（ADR-0274）：每行是「重复的字符 × 次数 + 尾巴」，注释里是码元数与字节数
    [Theory]
    [InlineData("k", 512, "", true)] // 512 码元、512 字节
    [InlineData("k", 513, "", false)] // 513 码元、513 字节
    [InlineData("é", 256, "", true)] // 2 字节字符：256 码元、512 字节
    [InlineData("é", 256, "k", false)] // 257 码元、513 字节
    [InlineData("键", 170, "", true)] // 3 字节字符：170 码元、510 字节，短到不用数字节的最长形态
    [InlineData("键", 170, "kk", true)] // 172 码元、512 字节
    [InlineData("键", 171, "", false)] // 171 码元、513 字节
    [InlineData("键", 170, "kkk", false)] // 173 码元、513 字节
    [InlineData("😀", 128, "", true)] // 4 字节字符（代理对）：256 码元、512 字节
    [InlineData("😀", 128, "k", false)] // 257 码元、513 字节
    [InlineData("键", 512, "", false)] // 码元数恰好 512、1536 字节：按 string.Length 算是合法的
    public void CacheKey_LimitsLengthByUtf8Bytes(string unit, int repeat, string tail, bool valid)
    {
        var value = string.Concat(Enumerable.Repeat(unit, repeat)) + tail;
        Assert.Equal(valid, Encoding.UTF8.GetByteCount(value) <= CacheKey.MaxBytes);

        Assert.Equal(valid, CacheKey.IsValid(value));
        // 前缀与键同一个上限
        Assert.Equal(valid, CacheKey.IsValidPrefix(value));
        if (valid)
        {
            Assert.Equal(value, new CacheKey(value).Value);
            Assert.Equal(value, CacheKey.Validate(value));
        }
        else
        {
            var thrown = Assert.Throws<ArgumentException>(() => new CacheKey(value));
            Assert.Contains("at most 512 bytes long in UTF-8", thrown.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void KeyPrefixes_AreLimitedByUtf8Bytes()
    {
        var fits = string.Concat(Enumerable.Repeat("键", 170)) + "kk";
        var over = string.Concat(Enumerable.Repeat("键", 171));
        Assert.Equal((512, 513), (Encoding.UTF8.GetByteCount(fits), Encoding.UTF8.GetByteCount(over)));

        Assert.True(new CacheKeyQuery { Prefix = fits }.Validate(CacheKeyQuery.Revision).IsSuccess);
        Assert.True(CacheKeyQuery.ValidateRemovalPrefix(fits).IsSuccess);
        Assert.Equal(fits, CacheChange.ForPrefix(fits).Prefix);

        // 码元数（171）远没到 512，字节数超了：列键与按前缀删除都以校验错误返回，不抛出
        var listing = new CacheKeyQuery { Prefix = over }.Validate(CacheKeyQuery.Revision);
        Assert.Equal(CachingErrors.PrefixInvalid, listing.Error?.Code);
        Assert.Equal(CachingErrors.PrefixInvalid, CacheKeyQuery.ValidateRemovalPrefix(over).Error?.Code);
        Assert.Throws<ArgumentException>(() => CacheChange.ForPrefix(over));

        // 空前缀仍是「全部」
        Assert.True(CacheKey.IsValidPrefix(string.Empty));
        Assert.True(new CacheKeyQuery().Validate(CacheKeyQuery.Revision).IsSuccess);
    }

    [Fact]
    public async Task ComposedKeys_AreLimitedByUtf8Bytes()
    {
        var store = new FakeCacheStore();
        var locks = new StoreDistributedLock(store);

        // 锁条目的键是 lock: 加资源名：资源名 507 字节时恰好 512 字节
        var resource = new CacheKey(string.Concat(Enumerable.Repeat("键", 169)));
        Assert.Equal(507, Encoding.UTF8.GetByteCount(resource.Value));
        var handle = (await locks.TryAcquireAsync(resource, TimeSpan.FromSeconds(30), CancellationToken.None)).ValueOrThrow();
        Assert.True(await handle.ReleaseAsync(CancellationToken.None));

        // 508 字节的资源名拼出 513 字节：与原先一样在拼键处抛出，只是现在按字节判
        var overlong = new CacheKey(resource.Value + "k");
        await Assert.ThrowsAsync<ArgumentException>(async () => await locks.TryAcquireAsync(overlong, TimeSpan.FromSeconds(30), CancellationToken.None));
    }

    [Fact]
    public void CacheEntryOptions_RequirePositiveDurations_AndRejectBoth()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), CacheEntryOptions.Expires(TimeSpan.FromSeconds(5)).TimeToLive);
        Assert.Equal(TimeSpan.FromSeconds(5), CacheEntryOptions.Sliding(TimeSpan.FromSeconds(5)).SlidingExpiration);
        Assert.Null(CacheEntryOptions.Default.TimeToLive);
        Assert.Same(CacheEntryOptions.Default, CacheEntryOptions.Default.Validated());

        Assert.Throws<ArgumentOutOfRangeException>(static () => CacheEntryOptions.Expires(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(static () => CacheEntryOptions.Sliding(TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentException>(static () => new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(1), SlidingExpiration = TimeSpan.FromSeconds(1) }.Validated());
    }

    [Fact]
    public void JsonCacheSerializer_RoundTrips_AndRejectsNull()
    {
        var serializer = JsonCacheSerializer.CreateReflectionBased();

        var bytes = serializer.Serialize(new Profile("ada", 36));
        Assert.Equal("{\"name\":\"ada\",\"age\":36}", Encoding.UTF8.GetString(bytes.Span));
        Assert.Equal(new Profile("ada", 36), serializer.Deserialize<Profile>(bytes));
        Assert.Equal(7, serializer.Deserialize<int>(Encoding.UTF8.GetBytes("7")));

        Assert.Throws<InvalidOperationException>(() => serializer.Deserialize<Profile>(Encoding.UTF8.GetBytes("null")));
        // 没有类型解析器的选项在 AOT 下无法取类型信息，必须在构造时拒绝
        Assert.Throws<ArgumentException>(static () => new JsonCacheSerializer(new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Throws<ArgumentNullException>(static () => new JsonCacheSerializer(null!));
    }

    [Fact]
    public async Task SerializingCache_GetSetRemove_AndGetOrCreate()
    {
        var store = new FakeCacheStore();
        var cache = new SerializingCache(store, JsonCacheSerializer.CreateReflectionBased());
        var key = new CacheKey("profile:1");
        var factoryCalls = 0;

        Assert.False((await cache.GetAsync<Profile>(key, CancellationToken.None)).HasValue);

        var created = await cache.GetOrCreateAsync(key, _ =>
        {
            factoryCalls++;
            return ValueTask.FromResult(new Profile("ada", 36));
        }, CacheEntryOptions.Default, CancellationToken.None);
        var again = await cache.GetOrCreateAsync<Profile>(key, static _ => throw new InvalidOperationException("The factory should not be called again."), CacheEntryOptions.Default, CancellationToken.None);

        Assert.Equal(created, again);
        Assert.Equal(1, factoryCalls);
        Assert.Same(store, cache.Store);
        Assert.Equal(new Profile("ada", 36), (await cache.GetAsync<Profile>(key, CancellationToken.None)).ValueOrThrow());

        await cache.SetAsync(key, new Profile("bob", 40), CacheEntryOptions.Expires(TimeSpan.FromMinutes(1)), CancellationToken.None);
        Assert.Equal("bob", (await cache.GetAsync<Profile>(key, CancellationToken.None)).ValueOrThrow().Name);
        Assert.True(await cache.RemoveAsync(key, CancellationToken.None));
        Assert.False(await cache.RemoveAsync(key, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await cache.SetAsync<Profile>(key, null!, CacheEntryOptions.Default, CancellationToken.None));
    }

    [Fact]
    public async Task StoreDistributedLock_UsesTokenForRelease()
    {
        var store = new FakeCacheStore();
        var locks = new StoreDistributedLock(store);
        var resource = new CacheKey("order:1");

        var handle = (await locks.TryAcquireAsync(resource, TimeSpan.FromSeconds(10), CancellationToken.None)).ValueOrThrow();
        Assert.Equal(resource, handle.Resource);
        Assert.Equal(32, handle.Token.Length);
        Assert.NotNull(store["lock:order:1"]);
        Assert.False((await locks.TryAcquireAsync(resource, TimeSpan.FromSeconds(10), CancellationToken.None)).HasValue);

        await handle.DisposeAsync();

        Assert.Null(store["lock:order:1"]);
        Assert.False(await handle.ReleaseAsync(CancellationToken.None));
        Assert.True((await locks.TryAcquireAsync(resource, TimeSpan.FromSeconds(10), CancellationToken.None)).HasValue);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await locks.TryAcquireAsync(resource, TimeSpan.Zero, CancellationToken.None));
    }

    [Fact]
    public async Task AcquireAsync_ReturnsLockHeld_WhenAnotherOwnerHoldsTheLock()
    {
        var locks = new StoreDistributedLock(new FakeCacheStore());
        var resource = new CacheKey("order:2");

        var first = await locks.AcquireAsync(resource, TimeSpan.FromSeconds(10), CancellationToken.None);
        var second = await locks.AcquireAsync(resource, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Equal(CachingErrors.LockHeld, second.Error?.Code);
        Assert.Equal("CONFLICT", XiHan.Framework.Primitives.ErrorCode.KindOf(second.Error!.Code));
        Assert.Equal(CachingMessages.LockHeld, second.Error.MessageKey);
        Assert.Equal("order:2", second.Error.Details?["resource"]);
        Assert.Contains("order:2", second.Error.Message, StringComparison.Ordinal);

        // 释放后再取成功
        await first.ValueOrThrow().DisposeAsync();
        Assert.True((await locks.AcquireAsync(resource, TimeSpan.FromSeconds(10), CancellationToken.None)).IsSuccess);
    }

    [Fact]
    public void CacheSerializerRegistration_PrefersExplicitSerializer_ThenJsonOptions()
    {
        var explicitServices = new ServiceCollection().AddSingleton<ICacheSerializer>(JsonCacheSerializer.CreateReflectionBased());
        Assert.True(CacheSerializerRegistration.TryAddJsonSerializer(explicitServices));
        Assert.Single(explicitServices, static d => d.ServiceType == typeof(ICacheSerializer));

        var withOptions = new ServiceCollection().AddSingleton(new JsonSerializerOptions(JsonSerializerDefaults.Web) { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() });
        Assert.True(CacheSerializerRegistration.TryAddJsonSerializer(withOptions));
        Assert.IsType<JsonCacheSerializer>(withOptions.BuildServiceProvider().GetRequiredService<ICacheSerializer>());

        Assert.False(CacheSerializerRegistration.TryAddJsonSerializer(new ServiceCollection()));
    }

    [Fact]
    public void CacheSerializerRegistration_AppendsComponentTypeInfo_AfterTheApplicationResolver()
    {
        var entry = new GenerationCacheEntry<string[]>("region", "scope", ["orders.write"]);

        // 应用的上下文只认识自己的类型：框架组件的缓存类型序列化不了
        var bare = new ServiceCollection().AddSingleton(new JsonSerializerOptions { TypeInfoResolver = ApplicationJsonContext.Default });
        Assert.True(CacheSerializerRegistration.TryAddJsonSerializer(bare));
        Assert.Throws<NotSupportedException>(() => bare.BuildServiceProvider().GetRequiredService<ICacheSerializer>().Serialize(entry));

        // 组件登记了自己的上下文（重复登记只留一份，登记早于或晚于序列化器都行）：两边的类型都能往返
        var services = new ServiceCollection().AddSingleton(new JsonSerializerOptions { TypeInfoResolver = ApplicationJsonContext.Default });
        Assert.True(CacheSerializerRegistration.TryAddJsonSerializer(services));
        CacheSerializerRegistration.AddTypeInfo(services, GenerationCacheJsonContext.Default);
        CacheSerializerRegistration.AddTypeInfo(services, GenerationCacheJsonContext.Default);
        Assert.Single(services, static d => d.ServiceType == typeof(CacheTypeInfoSource));
        var serializer = services.BuildServiceProvider().GetRequiredService<ICacheSerializer>();
        Assert.Equal(["orders.write"], serializer.Deserialize<GenerationCacheEntry<string[]>>(serializer.Serialize(entry)).Value);
        Assert.Equal(42, serializer.Deserialize<int>(serializer.Serialize(42)));

        // 应用选项没有解析器仍是配置错误，不因为组件登记了上下文就放过
        var unresolved = new ServiceCollection().AddSingleton(new JsonSerializerOptions());
        CacheSerializerRegistration.AddTypeInfo(unresolved, GenerationCacheJsonContext.Default);
        Assert.True(CacheSerializerRegistration.TryAddJsonSerializer(unresolved));
        Assert.Throws<ArgumentException>(() => unresolved.BuildServiceProvider().GetRequiredService<ICacheSerializer>());
    }

    [Fact]
    public void IdempotencyOptions_FromConfiguration_ParsesAndRejectsInvalid()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
        [
            new("XiHan:Caching:Idempotency:TimeToLiveSeconds", "3600"),
            new("XiHan:Caching:Idempotency:InProgressTimeToLiveSeconds", "1.5"),
        ]).Build();

        var options = IdempotencyOptions.FromConfiguration(configuration);

        Assert.Equal(TimeSpan.FromHours(1), options.TimeToLive);
        Assert.Equal(TimeSpan.FromSeconds(1.5), options.InProgressTimeToLive);
        Assert.Equal(TimeSpan.FromHours(24), IdempotencyOptions.FromConfiguration(new ConfigurationBuilder().Build()).TimeToLive);
        Assert.Throws<ArgumentException>(static () => IdempotencyOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection([new("XiHan:Caching:Idempotency:TimeToLiveSeconds", "0")]).Build()));
    }
}
