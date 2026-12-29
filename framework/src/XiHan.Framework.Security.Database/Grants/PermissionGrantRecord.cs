// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

namespace XiHan.Framework.Security.Database.Grants;

/// <summary>
/// 一条权限授予的行
/// </summary>
/// <remarks>
/// 主体种类、主体 ID、权限码与租户共同唯一。平台级数据，不实现 <see cref="IMultiTenant"/>（授予表自带租户列，不受当前调用租户过滤），不软删除。平台授予的 <see cref="TenantId"/> 存 <see cref="PlatformTenantId"/>（空字符串）而不是 NULL：唯一索引对 NULL 的语义各数据库不一致，空字符串在哪里都参与唯一性；契约边界（<see cref="PermissionGrant"/>）仍以 <see langword="null"/> 表示平台，经 <see cref="ToGrant"/> 换算。每个租户的授予原样存 <see cref="PermissionGrant.AnyTenant"/>（<c>*</c>，不合租户 ID 文法，不与租户撞名，ADR-0197）。四列的唯一索引由 <see cref="EntityIndexAttribute"/> 声明，按主体的查询走它的 <c>(SubjectKind, SubjectId)</c> 前缀；EF Core 应用在自己的 <c>DbContext</c> 里 <c>modelBuilder.Entity&lt;PermissionGrantRecord&gt;()</c> 后调用 <c>ApplyPersistenceConventions(Database)</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
[EntityIndex(nameof(SubjectKind), nameof(SubjectId), nameof(Permission), nameof(TenantId), IsUnique = true)]
public sealed class PermissionGrantRecord : IEntity<Guid>, IHasCreationTime
{
    /// <summary>
    /// 平台授予在 <see cref="TenantId"/> 列里的值：空字符串
    /// </summary>
    public const string PlatformTenantId = "";

    /// <inheritdoc />
    public Guid Id { get; set; }

    /// <summary>
    /// 主体种类：<see cref="GrantSubject.User"/> 或 <see cref="GrantSubject.Role"/>
    /// </summary>
    [StringLength(32)]
    public string SubjectKind { get; set; } = string.Empty;

    /// <summary>
    /// 主体 ID（用户 ID 或角色名，区分大小写）
    /// </summary>
    [StringLength(256)]
    public string SubjectId { get; set; } = string.Empty;

    /// <summary>
    /// 权限码，或 <see cref="PermissionGrant.All"/>
    /// </summary>
    [StringLength(256)]
    public string Permission { get; set; } = string.Empty;

    /// <summary>
    /// 租户
    /// </summary>
    /// <remarks>
    /// 平台授予为 <see cref="PlatformTenantId"/>，每个租户的授予为 <see cref="PermissionGrant.AnyTenant"/>
    /// </remarks>
    [StringLength(128)]
    public string TenantId { get; set; } = PlatformTenantId;

    /// <inheritdoc />
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// 换算成契约里的授予：空字符串租户换成 <see langword="null"/>
    /// </summary>
    /// <returns>契约里的授予</returns>
    public PermissionGrant ToGrant() => new() { Subject = new GrantSubject(SubjectKind, SubjectId), Permission = Permission, TenantId = TenantId.Length == 0 ? null : TenantId };

    /// <summary>
    /// 契约里的范围换算成列值：<see langword="null"/>（平台）换成 <see cref="PlatformTenantId"/>，其余原样
    /// </summary>
    /// <param name="tenantId">契约里的范围；平台为 <see langword="null"/></param>
    /// <returns>租户列的值</returns>
    public static string TenantColumnOf(string? tenantId) => tenantId ?? PlatformTenantId;
}
