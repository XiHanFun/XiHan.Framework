// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Redis.Tests;

/// <summary>
/// 按前缀删除中途停下：已经删掉的键照样通知
/// </summary>
/// <remarks>
/// 不通知的话，其他实例的进程内副本会留着已经删掉的键，直到过期
/// </remarks>
public sealed class RedisPrefixRemovalTests
{
    [Fact]
    public async Task FailsHalfway_StillNotifiesThePrefix()
    {
        var (connection, fake) = FakeScanConnection.Create();
        fake.Pages.Add(static () => ["app:orders:1", "app:orders:2"]);
        fake.Pages.Add(static () => throw new TimeoutException("The second page timed out."));
        var store = new RedisCacheStore(connection, new RedisCachingOptions { Configuration = "fake", KeyPrefix = "app:" });
        var seen = Listen(store);

        var exception = await Assert.ThrowsAsync<FrameworkException>(async () => await store.RemoveByPrefixAsync("orders:", CancellationToken.None));

        Assert.Equal(CachingErrors.StoreUnavailable, exception.Code);
        Assert.Equal(["app:orders:1", "app:orders:2"], fake.Deleted);
        Assert.Equal(["orders:"], seen);
        Assert.EndsWith("orders:", Assert.Single(fake.Published), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CanceledHalfway_StillNotifiesThePrefix()
    {
        using var canceled = new CancellationTokenSource();
        var (connection, fake) = FakeScanConnection.Create();
        fake.Pages.Add(() =>
        {
            canceled.Cancel();
            return ["app:orders:1"];
        });
        fake.Pages.Add(static () => ["app:orders:2"]);
        var store = new RedisCacheStore(connection, new RedisCachingOptions { Configuration = "fake", KeyPrefix = "app:" });
        var seen = Listen(store);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.RemoveByPrefixAsync("orders:", canceled.Token));

        Assert.Equal(["app:orders:1"], fake.Deleted);
        Assert.Equal(["orders:"], seen);
        Assert.Single(fake.Published);
    }

    [Fact]
    public async Task FailsBeforeDeletingAnything_DoesNotNotify()
    {
        var (connection, fake) = FakeScanConnection.Create();
        fake.Pages.Add(static () => throw new TimeoutException("The first page timed out."));
        var store = new RedisCacheStore(connection, new RedisCachingOptions { Configuration = "fake", KeyPrefix = "app:" });
        var seen = Listen(store);

        await Assert.ThrowsAsync<FrameworkException>(async () => await store.RemoveByPrefixAsync("orders:", CancellationToken.None));

        Assert.Empty(seen);
        Assert.Empty(fake.Published);
    }

    /// <summary>
    /// 订阅存储的变更，记下收到的前缀
    /// </summary>
    /// <param name="store">存储</param>
    /// <returns>收到的前缀，按次序</returns>
    private static List<string?> Listen(RedisCacheStore store)
    {
        var seen = new List<string?>();
        store.Subscribe(change => seen.Add(change.Prefix));
        return seen;
    }
}
