// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Stores;

/// <summary>
/// 批量写入（<see cref="ICacheStore.SetManyAsync"/>）的一项：键、值与该项自己的过期选项
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record CacheEntry
{
    /// <summary>
    /// 创建条目
    /// </summary>
    /// <remarks>
    /// 不给选项时用 Provider 的默认存活时间
    /// <c>options</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="key">缓存键</param>
    /// <param name="value">值的字节</param>
    public CacheEntry(CacheKey key, ReadOnlyMemory<byte> value)
        : this(key, value, null)
    {
    }

    /// <summary>
    /// 创建条目
    /// </summary>
    /// <remarks>
    /// 不给选项时用 Provider 的默认存活时间
    /// </remarks>
    /// <param name="key">缓存键</param>
    /// <param name="value">值的字节</param>
    /// <param name="options">过期选项；<see langword="null"/> 表示用默认存活时间</param>
    public CacheEntry(CacheKey key, ReadOnlyMemory<byte> value, CacheEntryOptions? options)
    {
        Key = key;
        Value = value;
        Options = options ?? CacheEntryOptions.Default;
    }

    /// <summary>
    /// 键
    /// </summary>
    public CacheKey Key { get; }

    /// <summary>
    /// 值
    /// </summary>
    /// <remarks>
    /// 存储在写入时复制，之后调用方修改自己的缓冲区不影响缓存
    /// </remarks>
    public ReadOnlyMemory<byte> Value { get; }

    /// <summary>
    /// 过期选项
    /// </summary>
    public CacheEntryOptions Options { get; }
}
