// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Hybrid;

/// <summary>
/// 两级缓存
/// </summary>
/// <remarks>
/// L1 是进程内对象引用（有界 LRU，存活时间不超过 <see cref="HybridCachingOptions.LocalTimeToLive"/>），L2 是被选中的 <see cref="ISharedCache"/>。读：L1 命中直接返回，未命中读 L2 并回填；批量读只把 L1 未命中的键一次交给 L2。写与删：先 L2 再 L1
/// L2 的存储实现了 <see cref="ICacheChangeFeed"/> 时（Redis），本实例与其他实例对存储的写入与删除让 L1 里的这些键（或前缀）立即失效；没有时别的实例的写入要等 <see cref="HybridCachingOptions.LocalTimeToLive"/> 才看得到（ADR-0055）。读 L2 的途中收到这个键的失效时，读回的值不回填 L1（它可能早于那次写入，ADR-0229）。L1 直接存对象引用，调用方不得修改取回的对象
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class HybridObjectCache : ICache, IDisposable
{
    /// <summary>
    /// L2
    /// </summary>
    private readonly ISharedCache _shared;

    /// <summary>
    /// 选项
    /// </summary>
    private readonly HybridCachingOptions _options;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// L1
    /// </summary>
    private readonly LocalEntryTable _local;

    /// <summary>
    /// 同键并发回源的在途表
    /// </summary>
    private readonly InFlightLoadTable _loads = new();

    /// <summary>
    /// 对 L2 存储变更的订阅
    /// </summary>
    /// <remarks>
    /// 存储没有变更通知时为 <see langword="null"/>
    /// </remarks>
    private readonly IDisposable? _changes;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="shared">L2：共享缓存</param>
    /// <param name="options">L1 的容量与最长存活时间</param>
    /// <param name="clock">时钟</param>
    public HybridObjectCache(ISharedCache shared, HybridCachingOptions options, TimeProvider clock)
    {
        _shared = shared ?? throw new ArgumentNullException(nameof(shared));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _local = new LocalEntryTable(options.LocalCapacity, clock);
        _changes = shared.Store is ICacheChangeFeed feed ? feed.Subscribe(Invalidate) : null;
    }

    /// <summary>
    /// 是否订阅了 L2 存储的变更
    /// </summary>
    public bool InvalidatesAcrossInstances => _changes is not null;

    /// <inheritdoc />
    public void Dispose() => _changes?.Dispose();

    /// <summary>
    /// 存储变了：失效 L1 里的这些键或前缀，在途的回源与它们脱钩
    /// </summary>
    /// <remarks>
    /// 通知到达之后才来的调用不加入通知之前开始的回源（它读到的可能是变更之前的数据），重新去读 L2
    /// </remarks>
    /// <param name="change">L2 存储的一次变更：一组键，或一个前缀</param>
    private void Invalidate(CacheChange change)
    {
        // 按前缀删除：前缀下的键全部作废
        if (change.Prefix is { } prefix)
        {
            _loads.SupersedePrefix(prefix);
            _local.RemovePrefix(prefix);
            return;
        }

        _loads.Supersede(change.Keys);
        foreach (var key in change.Keys)
        {
            _local.Remove(key.Value);
        }
    }

    /// <summary>
    /// L2 的字节存储
    /// </summary>
    public ICacheStore Store => _shared.Store;

    /// <summary>
    /// L1 当前条目数
    /// </summary>
    public int LocalCount => _local.Count;

    /// <summary>
    /// 在途的键数
    /// </summary>
    /// <remarks>
    /// 测试用它确认回源结束后表里不留条目
    /// </remarks>
    internal int InFlightCount => _loads.Count;

    /// <inheritdoc />
    public async ValueTask<Maybe<T>> GetAsync<T>(CacheKey key, CancellationToken cancellationToken)
    {
        // 同一键可能被以别的类型写过：类型不匹配视为未命中，交给 L2 判定
        if (_local.Get(key.Value) is T hit)
        {
            return Maybe.Some(hit);
        }

        // 读 L2 之前记下失效轮次：读的途中别的实例写了这个键，通知先到、读回的旧值后到，不能回填
        var epoch = _local.EpochOf(key.Value);
        var fetched = await _shared.GetAsync<T>(key, cancellationToken).ConfigureAwait(false);
        if (fetched.TryGetValue(out var value))
        {
            _local.SetIfUnchanged(key.Value, value!, ExpiresAt(CacheEntryOptions.Default), epoch);
        }

        return fetched;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Maybe<T>>> GetManyAsync<T>(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var results = new Maybe<T>[keys.Count];
        var missing = new List<int>();
        // 第一步：逐键查 L1；存的是别的类型时当作未命中
        for (var index = 0; index < keys.Count; index++)
        {
            if (_local.Get(keys[index].Value) is T hit)
            {
                results[index] = Maybe.Some(hit);
            }
            else
            {
                missing.Add(index);
            }
        }

        // L1 全部命中：不用去 L2
        if (missing.Count == 0)
        {
            return results;
        }

        // 只把 L1 未命中的键一次交给 L2，命中的回填 L1；读之前记下各键的失效轮次，读的途中失效过的键不回填
        var epochs = new long[missing.Count];
        for (var position = 0; position < missing.Count; position++)
        {
            epochs[position] = _local.EpochOf(keys[missing[position]].Value);
        }

        var fetched = await _shared.GetManyAsync<T>([.. missing.Select(index => keys[index])], cancellationToken).ConfigureAwait(false);
        var expiresAt = ExpiresAt(CacheEntryOptions.Default);
        // 第二步：L2 的结果放回各自的位置，命中的顺手回填 L1
        for (var position = 0; position < missing.Count; position++)
        {
            var index = missing[position];
            results[index] = fetched[position];
            if (fetched[position].TryGetValue(out var value))
            {
                _local.SetIfUnchanged(keys[index].Value, value!, expiresAt, epochs[position]);
            }
        }

        return results;
    }

    /// <inheritdoc />
    public async ValueTask SetAsync<T>(CacheKey key, T value, CacheEntryOptions options, CancellationToken cancellationToken)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        var validated = options.Validated();
        // 改缓存之前让在途的回源脱钩：它的结果可能早于这次写入，不能在这之后再写进 L2
        _loads.Supersede(key);
        // 先远后近：L2 写失败时 L1 不留下别的实例看不到的值
        await _shared.SetAsync(key, value, validated, cancellationToken).ConfigureAwait(false);
        _local.Set(key.Value, value, ExpiresAt(validated));
    }

    /// <inheritdoc />
    public async ValueTask SetManyAsync<T>(IReadOnlyList<KeyValuePair<CacheKey, T>> entries, CacheEntryOptions options, CancellationToken cancellationToken)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(options);
        var validated = options.Validated();
        var keys = new CacheKey[entries.Count];
        // 先核对整批并取出键：有一个空值就整批不写
        for (var index = 0; index < entries.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(entries[index].Value);
            keys[index] = entries[index].Key;
        }

        // 先让在途的回源脱钩，再写 L2，最后写 L1：旧值不会在写入之后又被回填
        _loads.Supersede(keys);
        await _shared.SetManyAsync(entries, validated, cancellationToken).ConfigureAwait(false);
        var expiresAt = ExpiresAt(validated);
        foreach (var entry in entries)
        {
            _local.Set(entry.Key.Value, entry.Value, expiresAt);
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveAsync(CacheKey key, CancellationToken cancellationToken)
    {
        // 先脱钩再删：删除之后才到的调用不会加入删除之前开始的回源
        _loads.Supersede(key);
        var removed = await _shared.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
        // 两级任一存在过都算删到了东西
        return _local.Remove(key.Value) | removed;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<bool>> RemoveManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        _loads.Supersede(keys);
        var removed = await _shared.RemoveManyAsync(keys, cancellationToken).ConfigureAwait(false);
        var results = new bool[keys.Count];
        for (var index = 0; index < keys.Count; index++)
        {
            results[index] = _local.Remove(keys[index].Value) | removed[index];
        }

        return results;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 合并的范围是本实例（ADR-0271）：L1 未命中的并发调用只读一次 L2，两级都未命中才由先到的调用执行工厂。本实例对这个键的写入、删除与 L2 存储的变更通知都让在途的回源脱钩；L2 是异步的，脱钩只挡得住还没发出的写回
    /// </remarks>
    public async ValueTask<T> GetOrCreateAsync<T>(CacheKey key, Func<CancellationToken, ValueTask<T>> factory, CacheEntryOptions options, CancellationToken cancellationToken)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(options);
        // L1 命中是常态：不进在途表
        if (_local.Get(key.Value) is T hit)
        {
            return hit;
        }

        var validated = options.Validated();
        return await _loads.RunAsync(
            key,
            async (load, token) =>
            {
                // 领头的调用再看一次 L1：上面的未命中可能已经过时，上一次回源刚好在那之后回填
                if (_local.Get(key.Value) is T filled)
                {
                    return filled;
                }

                // 读 L2 之前记下失效轮次：途中有失效（含下面写入 L2 引起的本实例通知）就不回填 L1，下一次读取再去 L2
                var epoch = _local.EpochOf(key.Value);
                var fetched = await _shared.GetAsync<T>(key, token).ConfigureAwait(false);
                if (fetched.TryGetValue(out var shared))
                {
                    Backfill(load, key.Value, shared, ExpiresAt(validated), epoch);
                    return shared;
                }

                // 两级都未命中才执行工厂。读与写分开交给 L2，不用它的 GetOrCreateAsync：L2 自己的在途表看不到这里收到的变更通知
                var created = await factory(token).ConfigureAwait(false);
                ArgumentNullException.ThrowIfNull(created, nameof(factory));
                // 回源期间这个键被写入、删除或收到变更通知：结果可能早于那次变更，交给等待的调用但不写进 L2
                if (!load.IsSuperseded)
                {
                    await _shared.SetAsync(key, created, validated, token).ConfigureAwait(false);
                }

                Backfill(load, key.Value, created, ExpiresAt(validated), epoch);
                return created;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 把在途回源得到的值回填 L1
    /// </summary>
    /// <remarks>
    /// 两道核对：回源没有被取代（本实例的写入不改失效轮次，只能靠它挡住；与取代互斥，被取代之后一定不回填），且键所在条带的失效轮次没有变过
    /// </remarks>
    /// <param name="load">得到这个值的在途回源</param>
    /// <param name="key">缓存键的文本</param>
    /// <param name="value">要回填的值</param>
    /// <param name="expiresAt">在 L1 里的过期时刻</param>
    /// <param name="epoch">读 L2 之前记下的失效轮次</param>
    private void Backfill(InFlightLoad load, string key, object value, DateTimeOffset expiresAt, long epoch)
        => load.TryWrite((Local: _local, Key: key, Value: value, ExpiresAt: expiresAt, Epoch: epoch), static entry => entry.Local.SetIfUnchanged(entry.Key, entry.Value, entry.ExpiresAt, entry.Epoch));

    /// <summary>
    /// L1 的过期时刻
    /// </summary>
    /// <remarks>
    /// 条目自己的存活或滑动时长与 <see cref="HybridCachingOptions.LocalTimeToLive"/> 的较小者（滑动在 L1 里按绝对时间处理）
    /// </remarks>
    /// <param name="options">条目的过期选项</param>
    /// <returns>从现在起算的过期时刻</returns>
    private DateTimeOffset ExpiresAt(CacheEntryOptions options)
    {
        var limit = _options.LocalTimeToLive;
        var own = options.TimeToLive ?? options.SlidingExpiration;
        var lifetime = own is { } span && span < limit ? span : limit;
        return _clock.GetUtcNow() + lifetime;
    }
}
