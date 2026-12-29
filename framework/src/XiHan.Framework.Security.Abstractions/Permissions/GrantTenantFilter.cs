// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Permissions;

/// <summary>
/// 列出授予时的范围过滤
/// </summary>
/// <remarks>
/// 三种之一：不按范围过滤（<see cref="Any"/>）、只要平台授予（<see cref="Platform"/>）、只要某个范围的授予（<see cref="Of"/>，<see cref="PermissionGrant.AnyTenant"/> 是每个租户的授予）。不用 <see langword="null"/> 表示「不过滤」，因为契约里 <see langword="null"/> 租户就是平台（RFC-0001「缺失用 null」，ADR-0158、ADR-0197）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record GrantTenantFilter
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="isAny">是否不按租户过滤</param>
    /// <param name="tenantId">要匹配的租户；为 <see langword="null"/> 时表示平台授予，<paramref name="isAny"/> 为真时不看它</param>
    private GrantTenantFilter(bool isAny, string? tenantId)
    {
        IsAny = isAny;
        TenantId = tenantId;
    }

    /// <summary>
    /// 不按租户过滤
    /// </summary>
    public static GrantTenantFilter Any { get; } = new(isAny: true, tenantId: null);

    /// <summary>
    /// 只要平台授予
    /// </summary>
    public static GrantTenantFilter Platform { get; } = new(isAny: false, tenantId: null);

    /// <summary>
    /// 是否不按租户过滤
    /// </summary>
    public bool IsAny { get; }

    /// <summary>
    /// 要的租户
    /// </summary>
    /// <remarks>
    /// <see cref="IsAny"/> 为假时，<see langword="null"/> 表示平台
    /// </remarks>
    public string? TenantId { get; }

    /// <summary>
    /// 只要某个范围的授予
    /// </summary>
    /// <remarks>
    /// 租户 ID 是该租户的专属授予，<see cref="PermissionGrant.AnyTenant"/> 是每个租户的授予
    /// </remarks>
    /// <param name="tenantId">租户 ID，或表示每个租户的 <c>PermissionGrant.AnyTenant</c></param>
    /// <returns>只匹配这个范围的过滤</returns>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> 为空或空白</exception>
    public static GrantTenantFilter Of(string tenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        return new(isAny: false, tenantId);
    }

    /// <summary>
    /// 授予的租户是否满足过滤
    /// </summary>
    /// <param name="tenantId">授予的租户；平台授予为 <see langword="null"/></param>
    /// <returns>满足过滤为真</returns>
    public bool Matches(string? tenantId) => IsAny || string.Equals(TenantId, tenantId, StringComparison.Ordinal);
}
