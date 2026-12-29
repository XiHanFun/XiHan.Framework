// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions;

/// <summary>
/// Provider 共用的协议约定
/// </summary>
/// <remarks>
/// 按实体实现的接口写入创建时间、修改时间、租户、并发戳，并执行软删除与租户匹配
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class PersistenceConventions
{
    /// <summary>
    /// 新增前
    /// </summary>
    /// <remarks>
    /// 写入创建时间、租户与并发戳。多租户实体没有当前租户时返回 <see cref="PersistenceErrors.TenantRequired"/>
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="entity">要新增的实体，字段直接写在它上面</param>
    /// <param name="tenantId">当前租户；没有租户时为 <see langword="null"/></param>
    /// <param name="now">当前时刻</param>
    /// <returns>成功；多租户实体没有当前租户时为校验错误，实体保持原样</returns>
    public static Result ApplyOnAdd<TEntity>(TEntity entity, string? tenantId, DateTimeOffset now)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        // 租户校验放在最前面：失败时实体保持原样，不会只写入了一半审计字段
        if (entity is IMultiTenant tenant)
        {
            if (string.IsNullOrEmpty(tenantId))
            {
                return Error.Validation(PersistenceErrors.TenantRequired, PersistenceMessages.TenantRequired, MessageArguments.Of(("entity", typeof(TEntity).Name)));
            }

            tenant.TenantId = tenantId;
        }

        // 实现了哪个领域接口就填哪个字段，没实现的跳过
        if (entity is IHasCreationTime creation)
        {
            creation.CreatedAt = now;
        }

        if (entity is IHasConcurrencyStamp stamp)
        {
            stamp.ConcurrencyStamp = NewStamp();
        }

        return Result.Success();
    }

    /// <summary>
    /// 更新前：写入修改时间并刷新并发戳
    /// </summary>
    /// <remarks>
    /// 只处理这两个字段；调用方实例是游离实例或读出后改过的副本时用带存储行的重载，创建时间、租户与删除标记要沿用存储值
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="entity">要更新的实体，字段直接写在它上面</param>
    /// <param name="now">当前时刻</param>
    public static void ApplyOnUpdate<TEntity>(TEntity entity, DateTimeOffset now)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        // 实现了哪个领域接口就填哪个字段，没实现的跳过
        if (entity is IHasModificationTime modification)
        {
            modification.ModifiedAt = now;
        }

        // 每次更新都换新的并发戳，拿着旧戳的写入随后会被判为冲突
        if (entity is IHasConcurrencyStamp stamp)
        {
            stamp.ConcurrencyStamp = NewStamp();
        }
    }

    /// <summary>
    /// 更新前：沿用存储行的创建时间、租户与删除标记，再写入修改时间并刷新并发戳
    /// </summary>
    /// <remarks>
    /// 创建时间与租户只在新增时写入，删除标记只经删除写入：调用方实例上的这些值一律不生效，在这里换成 <paramref name="stored"/>（存储里的当前行）的值，更新不能把行改到别的租户或改掉创建时间。两者是同一实例时只写修改时间与并发戳
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="entity">要写入的调用方实例</param>
    /// <param name="stored">存储里的当前行</param>
    /// <param name="now">当前时刻</param>
    public static void ApplyOnUpdate<TEntity>(TEntity entity, TEntity stored, DateTimeOffset now)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(stored);
        // 传进来的不是存储行本身：把调用方无权改的字段逐个换回存储里的值
        if (!ReferenceEquals(entity, stored))
        {
            // 创建时间只在新增时写入
            if (entity is IHasCreationTime creation && stored is IHasCreationTime storedCreation)
            {
                creation.CreatedAt = storedCreation.CreatedAt;
            }

            // 租户只在新增时写入，更新不能把行搬到别的租户
            if (entity is IMultiTenant tenant && stored is IMultiTenant storedTenant)
            {
                tenant.TenantId = storedTenant.TenantId;
            }

            // 删除标记与删除时间只经删除写入，更新不能删除也不能恢复
            if (entity is ISoftDeletable deletable && stored is ISoftDeletable storedDeletable)
            {
                deletable.IsDeleted = storedDeletable.IsDeleted;
                deletable.DeletedAt = storedDeletable.DeletedAt;
            }
        }

        ApplyOnUpdate(entity, now);
    }

    /// <summary>
    /// 删除：实现 <see cref="ISoftDeletable"/> 时打标并返回 <see langword="true"/>，否则返回 <see langword="false"/> 表示应物理删除
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="entity">要删除的实体，打标时直接写在它上面</param>
    /// <param name="now">当前时刻</param>
    /// <returns>已打标（应当按更新写回）为真；应当物理删除为假</returns>
    public static bool TrySoftDelete<TEntity>(TEntity entity, DateTimeOffset now)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        // 不支持软删除：告诉调用方真正删掉这一行
        if (entity is not ISoftDeletable deletable)
        {
            return false;
        }

        deletable.IsDeleted = true;
        deletable.DeletedAt = now;
        return true;
    }

    /// <summary>
    /// 实体是否对当前租户可见
    /// </summary>
    /// <remarks>
    /// 非多租户实体总是可见；多租户实体要求租户相同
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="entity">要检查的实体</param>
    /// <param name="tenantId">当前租户；没有租户时为 <see langword="null"/></param>
    /// <returns>可见为真</returns>
    public static bool IsVisibleTo<TEntity>(TEntity entity, string? tenantId)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        // 没有当前租户（null）的调用看不到任何多租户实体：新增时已保证 TenantId 非空，所以 null 永远不相等
        return entity is not IMultiTenant tenant || string.Equals(tenant.TenantId, tenantId, StringComparison.Ordinal);
    }

    /// <summary>
    /// 实体是否已软删除
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="entity">要检查的实体</param>
    /// <returns>支持软删除且已打标为真</returns>
    public static bool IsDeleted<TEntity>(TEntity entity)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        return entity is ISoftDeletable { IsDeleted: true };
    }

    /// <summary>
    /// 新的并发戳
    /// </summary>
    /// <returns>不带连字符的随机标识，每次都不同</returns>
    public static string NewStamp() => Guid.NewGuid().ToString("N");
}
