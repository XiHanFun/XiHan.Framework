// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Stores;

/// <summary>
/// 存储的一次变更
/// </summary>
/// <remarks>
/// 写入或删除了这些键，或按前缀删除了一批键（此时 <see cref="Keys"/> 为空）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record CacheChange
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="keys">变了的键；按前缀删除时为空列表</param>
    /// <param name="prefix">被删除的键的前缀；逐键变更时为 <see langword="null"/></param>
    private CacheChange(IReadOnlyList<CacheKey> keys, string? prefix)
    {
        Keys = keys;
        Prefix = prefix;
    }

    /// <summary>
    /// 写入或删除的键
    /// </summary>
    public IReadOnlyList<CacheKey> Keys { get; }

    /// <summary>
    /// 按前缀删除时的前缀
    /// </summary>
    public string? Prefix { get; }

    /// <summary>
    /// 这些键变了
    /// </summary>
    /// <param name="keys">变了的键</param>
    /// <returns>逐键的变更，持有这些键的副本</returns>
    public static CacheChange ForKeys(IReadOnlyList<CacheKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return new CacheChange([.. keys], null);
    }

    /// <summary>
    /// 前缀下的键被删除了
    /// </summary>
    /// <param name="prefix">被删除的键的前缀，不能为空</param>
    /// <returns>按前缀的变更</returns>
    public static CacheChange ForPrefix(string prefix)
        => !string.IsNullOrEmpty(prefix) && CacheKey.IsValidPrefix(prefix) ? new CacheChange([], prefix) : throw new ArgumentException($"Cache key prefix '{prefix}' is invalid or empty.", nameof(prefix));
}
