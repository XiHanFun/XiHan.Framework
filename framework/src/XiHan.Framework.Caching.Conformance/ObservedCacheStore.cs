// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Threading.Channels;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Conformance;

/// <summary>
/// 记下锁原语调用、可让续约失败或挂起的存储包装
/// </summary>
/// <remarks>
/// 锁的等待与续期用例用它观察每一次「不存在才写」与「比较后重设到期」的结果，在假时钟推进之间同步；其余操作原样转给被测存储
/// </remarks>
/// <param name="inner">被包装的被测存储</param>
internal sealed class ObservedCacheStore(ICacheStore inner) : ICacheStore
{
    /// <summary>
    /// 等一次调用结果的最长真实时间
    /// </summary>
    /// <remarks>
    /// 只是防止用例挂死的上限，正常几毫秒内就有结果
    /// </remarks>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 每次「不存在才写」的结果
    /// </summary>
    private readonly Channel<bool> _adds = Channel.CreateUnbounded<bool>();

    /// <summary>
    /// 每次「比较后重设到期」的结果
    /// </summary>
    /// <remarks>
    /// 抛出的那次记为 <see langword="false"/>
    /// </remarks>
    private readonly Channel<bool> _refreshes = Channel.CreateUnbounded<bool>();

    /// <summary>
    /// 「比较后重设到期」被调用的次数
    /// </summary>
    private int _refreshCalls;

    /// <summary>
    /// 为真时「比较后重设到期」抛出存储不可达
    /// </summary>
    private volatile bool _failRefresh;

    /// <summary>
    /// 非空时「比较后重设到期」先等它完成（或调用被取消）
    /// </summary>
    private volatile TaskCompletionSource? _holdRefresh;

    /// <summary>
    /// 「比较后重设到期」被调用的次数
    /// </summary>
    public int RefreshCalls => Volatile.Read(ref _refreshCalls);

    /// <summary>
    /// 为真时「比较后重设到期」抛出携带 <see cref="CachingErrors.StoreUnavailable"/> 的异常
    /// </summary>
    public bool FailRefresh
    {
        get => _failRefresh;
        set => _failRefresh = value;
    }

    /// <summary>
    /// 非空时「比较后重设到期」挂起到它完成
    /// </summary>
    public TaskCompletionSource? HoldRefresh
    {
        get => _holdRefresh;
        set => _holdRefresh = value;
    }

    /// <summary>
    /// 等下一次「不存在才写」的结果
    /// </summary>
    /// <returns>写入成功为真，键已存在为假；等太久时抛出取消异常</returns>
    public async Task<bool> NextAddAsync()
    {
        using var patience = new CancellationTokenSource(_patience);
        return await _adds.Reader.ReadAsync(patience.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// 等下一次「比较后重设到期」的结果
    /// </summary>
    /// <returns>重设成功为真；没有重设或模拟的存储不可达为假；等太久时抛出取消异常</returns>
    public async Task<bool> NextRefreshAsync()
    {
        using var patience = new CancellationTokenSource(_patience);
        return await _refreshes.Reader.ReadAsync(patience.Token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask<Maybe<ReadOnlyMemory<byte>>> GetAsync(CacheKey key, CancellationToken cancellationToken) => inner.GetAsync(key, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Maybe<ReadOnlyMemory<byte>>>> GetManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken) => inner.GetManyAsync(keys, cancellationToken);

    /// <inheritdoc />
    public ValueTask SetAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken) => inner.SetAsync(key, value, options, cancellationToken);

    /// <inheritdoc />
    public ValueTask SetManyAsync(IReadOnlyList<CacheEntry> entries, CancellationToken cancellationToken) => inner.SetManyAsync(entries, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<bool> TryAddAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken)
    {
        var added = await inner.TryAddAsync(key, value, options, cancellationToken).ConfigureAwait(false);
        _adds.Writer.TryWrite(added);
        return added;
    }

    /// <inheritdoc />
    public ValueTask<bool> RemoveAsync(CacheKey key, CancellationToken cancellationToken) => inner.RemoveAsync(key, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<bool>> RemoveManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken) => inner.RemoveManyAsync(keys, cancellationToken);

    /// <inheritdoc />
    public ValueTask<bool> TryRemoveAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, CancellationToken cancellationToken) => inner.TryRemoveAsync(key, expectedValue, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<bool> TryRefreshAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _refreshCalls);
        // 用例要求挂起：等用例放行或调用被取消，模拟迟迟不回应的存储
        if (_holdRefresh is { } hold)
        {
            await hold.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        // 用例要求失败：记下一次未成功的续约，再抛出存储不可达
        if (_failRefresh)
        {
            _refreshes.Writer.TryWrite(false);
            throw new FrameworkException(CachingErrors.StoreUnavailable, "The cache store is unreachable.");
        }

        var refreshed = await inner.TryRefreshAsync(key, expectedValue, timeToLive, cancellationToken).ConfigureAwait(false);
        _refreshes.Writer.TryWrite(refreshed);
        return refreshed;
    }
}
