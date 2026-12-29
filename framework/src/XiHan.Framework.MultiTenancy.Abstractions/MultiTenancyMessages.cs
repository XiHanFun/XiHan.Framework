// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.MultiTenancy.Abstractions;

/// <summary>
/// 多租户子系统的消息键
/// </summary>
/// <remarks>
/// 各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>，Provider 装配时注册 <see cref="Catalog"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class MultiTenancyMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "multitenancy";

    /// <summary>
    /// 调用必须带租户但没有解析到
    /// </summary>
    public const string TenantRequired = "multitenancy.tenant.required";

    /// <summary>
    /// 租户 ID 不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>tenantId</c>
    /// </remarks>
    public const string InvalidTenantId = "multitenancy.tenant.invalid_id";

    /// <summary>
    /// 租户不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>tenantId</c>
    /// </remarks>
    public const string TenantNotFound = "multitenancy.tenant.not_found";

    /// <summary>
    /// 租户已禁用
    /// </summary>
    /// <remarks>
    /// 参数：<c>tenantId</c>
    /// </remarks>
    public const string TenantDisabled = "multitenancy.tenant.disabled";

    /// <summary>
    /// 租户存储容量已满
    /// </summary>
    /// <remarks>
    /// 参数：<c>capacity</c>
    /// </remarks>
    public const string CapacityExceeded = "multitenancy.store.capacity_exceeded";

    /// <summary>
    /// 租户分片无法解析
    /// </summary>
    /// <remarks>
    /// 参数：<c>tenantId</c>、<c>reason</c>
    /// </remarks>
    public const string ShardUnavailable = "multitenancy.shard.unavailable";

    /// <summary>
    /// 租户存储不可达
    /// </summary>
    /// <remarks>
    /// 无参数；底层异常只进日志（ADR-0115）
    /// </remarks>
    public const string StoreUnavailable = "multitenancy.store.unavailable";

    /// <summary>
    /// 租户列表的每页条数越界
    /// </summary>
    /// <remarks>
    /// 参数：<c>pageSize</c>、<c>max</c>
    /// </remarks>
    public const string QueryPageInvalid = "multitenancy.tenant.query_page_invalid";

    /// <summary>
    /// 租户列表的续页令牌无效
    /// </summary>
    /// <remarks>
    /// 无参数
    /// </remarks>
    public const string QueryTokenInvalid = "multitenancy.tenant.query_token_invalid";

    /// <summary>
    /// 已认证主体带多个值不同的租户声明
    /// </summary>
    public const string ClaimsConflict = "multitenancy.tenant.claims_conflict";

    /// <summary>
    /// 租户 ID 属于已删除的租户
    /// </summary>
    /// <remarks>
    /// 参数：<c>tenantId</c>
    /// </remarks>
    public const string TenantIdRetired = "multitenancy.tenant.id_retired";

    /// <summary>
    /// 延迟装载的目录
    /// </summary>
    /// <remarks>
    /// 首次访问时读嵌入的语言文件，之后复用同一实例
    /// </remarks>
    private static readonly Lazy<MessageCatalog> _catalog = new(static () => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(MultiTenancyMessages)));

    /// <summary>
    /// 目录实例
    /// </summary>
    /// <remarks>
    /// 首次访问时从嵌入资源装载
    /// </remarks>
    public static MessageCatalog Catalog => _catalog.Value;
}
