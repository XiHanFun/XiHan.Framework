// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// 包一层的缓存存储
/// </summary>
/// <remarks>
/// <see cref="Refuse"/> 时"不存在才写"一律失败（模拟机器位全被占），<see cref="Fail"/> 时每个操作都抛存储不可用（模拟锁存储不可达），<see cref="HoldRefresh"/> 时续约挂起（模拟存储迟迟不回应）
/// </remarks>
/// <param name="inner">真正的存储</param>
internal sealed class SwitchableCacheStore(ICacheStore inner) : ICacheStore
{
    /// <summary>
    /// 为真时 <see cref="TryAddAsync"/> 总是返回 <see langword="false"/>
    /// </summary>
    public bool Refuse { get; set; }

    /// <summary>
    /// 为真时每个操作都抛出携带 <see cref="CachingErrors.StoreUnavailable"/> 的异常
    /// </summary>
    public bool Fail { get; set; }

    /// <summary>
    /// 比较删成功之后立即执行的动作
    /// </summary>
    /// <remarks>
    /// 模拟别的实例恰好在锁条目被删的那一刻来抢同一个资源
    /// </remarks>
    public Func<CacheKey, ValueTask>? AfterRemoved { get; set; }

    /// <summary>
    /// 非空时 <see cref="TryRefreshAsync"/> 先等它完成或调用被取消
    /// </summary>
    public TaskCompletionSource? HoldRefresh { get; set; }

    /// <summary>
    /// 成功续约的次数
    /// </summary>
    /// <remarks>
    /// 续约在线程池上跑，用例据此等它完成
    /// </remarks>
    public int Refreshes => Volatile.Read(ref _refreshes);

    /// <summary>
    /// 成功续约的次数
    /// </summary>
    private int _refreshes;

    /// <inheritdoc />
    public ValueTask<Maybe<ReadOnlyMemory<byte>>> GetAsync(CacheKey key, CancellationToken cancellationToken)
    {
        Guard();
        return inner.GetAsync(key, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Maybe<ReadOnlyMemory<byte>>>> GetManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken)
    {
        Guard();
        return inner.GetManyAsync(keys, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask SetAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken)
    {
        Guard();
        return inner.SetAsync(key, value, options, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask SetManyAsync(IReadOnlyList<CacheEntry> entries, CancellationToken cancellationToken)
    {
        Guard();
        return inner.SetManyAsync(entries, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<bool> TryAddAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken)
    {
        Guard();
        return Refuse ? ValueTask.FromResult(false) : inner.TryAddAsync(key, value, options, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<bool> RemoveAsync(CacheKey key, CancellationToken cancellationToken)
    {
        Guard();
        return inner.RemoveAsync(key, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<bool>> RemoveManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken)
    {
        Guard();
        return inner.RemoveManyAsync(keys, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRemoveAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, CancellationToken cancellationToken)
    {
        Guard();
        var removed = await inner.TryRemoveAsync(key, expectedValue, cancellationToken).ConfigureAwait(false);
        if (removed && AfterRemoved is { } after)
        {
            await after(key).ConfigureAwait(false);
        }

        return removed;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryRefreshAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        if (HoldRefresh is { } hold)
        {
            await hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        Guard();
        var refreshed = await inner.TryRefreshAsync(key, expectedValue, timeToLive, cancellationToken).ConfigureAwait(false);
        if (refreshed)
        {
            Interlocked.Increment(ref _refreshes);
        }

        return refreshed;
    }

    /// <summary>
    /// <see cref="Fail"/> 时抛出存储不可用
    /// </summary>
    private void Guard()
    {
        if (Fail)
        {
            throw new FrameworkException(CachingErrors.StoreUnavailable, "The lock store is unreachable.");
        }
    }
}
