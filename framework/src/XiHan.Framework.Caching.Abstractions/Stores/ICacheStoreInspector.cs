// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Stores;

/// <summary>
/// 缓存存储的键管理
/// </summary>
/// <remarks>
/// 可选能力，给管理界面用：存储能做就实现（内存与 Redis 实现）。管理界面从容器取 <see cref="ICacheStore"/>，转成本接口即可用；读写值仍走 <see cref="ICacheStore"/>（ADR-0055）
/// 基础设施失败抛出 <see cref="CachingErrors.StoreUnavailable"/>，与 <see cref="ICacheStore"/> 一致
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface ICacheStoreInspector
{
    /// <summary>
    /// 按前缀分页列出键
    /// </summary>
    /// <remarks>
    /// 已过期的键不列出；分页的顺序与续页标记的含义由实现决定（见各实现）。先经 <see cref="CacheKeyQuery.Validate"/> 核对前缀与每页条数，不合法返回 <see cref="CachingErrors.PrefixInvalid"/> 或 <see cref="CachingErrors.ListPageSizeInvalid"/>、不访问后端
    /// </remarks>
    /// <param name="query">前缀、每页条数与续页标记</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>一页键；查询不合法时返回错误</returns>
    ValueTask<Result<CacheKeyPage>> ListKeysAsync(CacheKeyQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// 读一个条目的大小与剩余存活时间
    /// </summary>
    /// <remarks>
    /// 不存在或已过期为无值；读取不延长滑动过期
    /// </remarks>
    /// <param name="key">缓存键</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>大小与剩余存活时间；不存在或已过期时无值</returns>
    ValueTask<Maybe<CacheEntryInfo>> InspectAsync(CacheKey key, CancellationToken cancellationToken);

    /// <summary>
    /// 删除前缀下的全部键，返回删除数
    /// </summary>
    /// <remarks>
    /// 先经 <see cref="CacheKeyQuery.ValidateRemovalPrefix"/> 核对：前缀为空（防误删全部）或不合法返回 <see cref="CachingErrors.PrefixInvalid"/>、不访问后端。基础设施失败仍抛出
    /// </remarks>
    /// <param name="prefix">要删除的键的前缀，不能为空</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除的键数；前缀为空或不合法时返回错误</returns>
    ValueTask<Result<long>> RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken);
}
