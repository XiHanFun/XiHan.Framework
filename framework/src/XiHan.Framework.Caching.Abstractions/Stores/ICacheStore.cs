// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Stores;

/// <summary>
/// 字节级缓存存储，Provider 实现它
/// </summary>
/// <remarks>
/// 基础设施失败抛出携带 <see cref="CachingErrors.StoreUnavailable"/> 的 <see cref="FrameworkException"/>。返回的字节不可修改。批量方法按 <c>spec/conventions/batch-first.md</c>：一次往返、结果与入参顺序一一对应、空集合不触后端；<see cref="TryAddAsync"/> 与 <see cref="TryRemoveAsync"/> 是锁与幂等的原子原语，保持单键
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface ICacheStore
{
    /// <summary>
    /// 读取
    /// </summary>
    /// <remarks>
    /// 不存在或已过期为无值。滑动过期的条目在读取时延长
    /// </remarks>
    /// <param name="key">缓存键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>值的字节；不存在或已过期时无值</returns>
    ValueTask<Maybe<ReadOnlyMemory<byte>>> GetAsync(CacheKey key, CancellationToken cancellationToken);

    /// <summary>
    /// 批量读取
    /// </summary>
    /// <remarks>
    /// 逐键同 <see cref="GetAsync"/>，一次往返；结果与 <paramref name="keys"/> 顺序一一对应，命中的滑动过期条目逐个延长
    /// </remarks>
    /// <param name="keys">要读取的缓存键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="keys"/> 一一对应的值；不存在或已过期的位置无值</returns>
    ValueTask<IReadOnlyList<Maybe<ReadOnlyMemory<byte>>>> GetManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken);

    /// <summary>
    /// 写入或覆盖
    /// </summary>
    /// <param name="key">缓存键</param>
    /// <param name="value">值的字节</param>
    /// <param name="options">过期选项</param>
    /// <param name="cancellationToken">取消令牌</param>
    ValueTask SetAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// 批量写入或覆盖
    /// </summary>
    /// <remarks>
    /// 逐项同 <see cref="SetAsync"/>（每项自带过期选项），一次往返；同一键出现多次后者覆盖，任一项选项不合法时整批不写
    /// </remarks>
    /// <param name="entries">要写入的条目</param>
    /// <param name="cancellationToken">取消令牌</param>
    ValueTask SetManyAsync(IReadOnlyList<CacheEntry> entries, CancellationToken cancellationToken);

    /// <summary>
    /// 不存在（或已过期）才写入
    /// </summary>
    /// <remarks>
    /// 写入返回 <see langword="true"/>。原子
    /// </remarks>
    /// <param name="key">缓存键</param>
    /// <param name="value">值的字节</param>
    /// <param name="options">过期选项</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>由这次调用写入为真；键已存在为假</returns>
    ValueTask<bool> TryAddAsync(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// 删除
    /// </summary>
    /// <remarks>
    /// 存在返回 <see langword="true"/>
    /// </remarks>
    /// <param name="key">缓存键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除前存在为真，不存在为假</returns>
    ValueTask<bool> RemoveAsync(CacheKey key, CancellationToken cancellationToken);

    /// <summary>
    /// 批量删除
    /// </summary>
    /// <remarks>
    /// 逐键同 <see cref="RemoveAsync"/>，一次往返；结果与 <paramref name="keys"/> 顺序一一对应，同一键出现多次第二次为 <see langword="false"/>
    /// </remarks>
    /// <param name="keys">要删除的缓存键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="keys"/> 一一对应；删除前存在的位置为真</returns>
    ValueTask<IReadOnlyList<bool>> RemoveManyAsync(IReadOnlyList<CacheKey> keys, CancellationToken cancellationToken);

    /// <summary>
    /// 当前值等于 <paramref name="expectedValue"/> 时才删除
    /// </summary>
    /// <remarks>
    /// 删除返回 <see langword="true"/>。原子
    /// </remarks>
    /// <param name="key">缓存键</param>
    /// <param name="expectedValue">期望的当前值，逐字节比较</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>值相同并已删除为真；不存在、已过期或值不同为假</returns>
    ValueTask<bool> TryRemoveAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, CancellationToken cancellationToken);

    /// <summary>
    /// 当前值等于 <paramref name="expectedValue"/> 时才把到期时刻重设为现在加 <paramref name="timeToLive"/>
    /// </summary>
    /// <remarks>
    /// 重设返回 <see langword="true"/>；不存在、已过期或值不同返回 <see langword="false"/>。原子，不改值，滑动过期的条目只重设这一次的到期时刻、滑动窗口不变。分布式锁的续约用它（ADR-0215）
    /// </remarks>
    /// <param name="key">缓存键</param>
    /// <param name="expectedValue">期望的当前值，逐字节比较</param>
    /// <param name="timeToLive">从现在起重新计算的存活时间，必须为正</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>值相同并已重设为真；不存在、已过期或值不同为假</returns>
    ValueTask<bool> TryRefreshAsync(CacheKey key, ReadOnlyMemory<byte> expectedValue, TimeSpan timeToLive, CancellationToken cancellationToken);
}
