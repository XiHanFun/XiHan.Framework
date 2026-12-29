// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions;

/// <summary>
/// 缓存子系统的消息键
/// </summary>
/// <remarks>
/// 各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>，Provider 装配时注册 <see cref="Catalog"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class CachingMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "caching";

    /// <summary>
    /// 幂等键不合法
    /// </summary>
    public const string InvalidIdempotencyKey = "caching.idempotency.invalid_key";

    /// <summary>
    /// 同一幂等键的调用刚完成或仍在处理中
    /// </summary>
    public const string IdempotentRecentlyCompleted = "caching.idempotency.recently_completed";

    /// <summary>
    /// 同一幂等键的调用仍在处理中
    /// </summary>
    public const string IdempotentInProgress = "caching.idempotency.in_progress";

    /// <summary>
    /// 分布式锁被其他持有者占用
    /// </summary>
    /// <remarks>
    /// 参数：<c>resource</c>
    /// </remarks>
    public const string LockHeld = "caching.lock.held";

    /// <summary>
    /// 等待时间内没有取得分布式锁
    /// </summary>
    /// <remarks>
    /// 参数：<c>resource</c>、<c>waitTime</c>（等待时间的毫秒数）
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public const string LockWaitTimedOut = "caching.lock.wait_timed_out";

    /// <summary>
    /// 同一幂等键已被另一个调用使用
    /// </summary>
    /// <remarks>
    /// 参数：<c>operation</c>（本次调用的操作 ID，非操作调用为 <c>-</c>）、<c>recorded</c>（记录里的操作 ID，同样以 <c>-</c> 表示非操作调用）
    /// </remarks>
    public const string IdempotentKeyReused = "caching.idempotency.key_reused";

    /// <summary>
    /// 记录里的响应无法回放
    /// </summary>
    /// <remarks>
    /// 参数：<c>operation</c>、<c>reason</c>
    /// </remarks>
    public const string IdempotentResponseUnavailable = "caching.idempotency.response_unavailable";

    /// <summary>
    /// 内存缓存已达容量上限
    /// </summary>
    /// <remarks>
    /// 参数：<c>capacity</c>
    /// </remarks>
    public const string CapacityReached = "caching.store.capacity_reached";

    /// <summary>
    /// 键列表的每页条数越界
    /// </summary>
    /// <remarks>
    /// 参数：<c>pageSize</c>（请求的条数）、<c>max</c>（最大值）。与 <see cref="CachingErrors.ListPageSizeInvalid"/> 搭配
    /// </remarks>
    public const string ListPageSizeInvalid = "caching.inspector.page_size_invalid";

    /// <summary>
    /// 键前缀不合文法
    /// </summary>
    /// <remarks>
    /// 参数：<c>prefix</c>（给出的前缀）、<c>max</c>（UTF-8 编码后的最大字节数）。与 <see cref="CachingErrors.PrefixInvalid"/> 搭配
    /// </remarks>
    public const string PrefixInvalid = "caching.inspector.prefix_invalid";

    /// <summary>
    /// 按前缀删除时前缀为空
    /// </summary>
    /// <remarks>
    /// 与 <see cref="CachingErrors.PrefixInvalid"/> 搭配
    /// </remarks>
    public const string PrefixRequired = "caching.inspector.prefix_required";

    /// <summary>
    /// 延迟装载的目录
    /// </summary>
    /// <remarks>
    /// 首次访问时读嵌入的语言文件，之后复用同一实例
    /// </remarks>
    private static readonly Lazy<MessageCatalog> _catalog = new(static () => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(CachingMessages)));

    /// <summary>
    /// 目录实例
    /// </summary>
    /// <remarks>
    /// 首次访问时从嵌入资源装载
    /// </remarks>
    public static MessageCatalog Catalog => _catalog.Value;
}
