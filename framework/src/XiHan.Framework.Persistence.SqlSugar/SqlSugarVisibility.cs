// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using SqlSugar;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Filters;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 与仓储同一套可见性条件的直查入口
/// </summary>
/// <remarks>
/// 绕开仓储直接用 SqlSugar 分页、投影、联表时从这里起手：按实体落点选连接，加上软删除、当前租户与实体过滤器的条件（RFC-0005「实体过滤器」第 6 条，ADR-0367）。没有当前租户时多租户实体一行都查不到，与仓储同一规则
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class SqlSugarVisibility
{
    /// <summary>
    /// 在实体所在的连接上起一个只看可见行的查询
    /// </summary>
    /// <remarks>
    /// 工作单元必须是活动的；实体过滤器给不出条件时抛出 <see cref="EntityFilterException"/>
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="unitOfWork">本作用域的工作单元</param>
    /// <param name="filters">本作用域的实体过滤器；应用没有登记过滤器时为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>只含当前调用可见的行的查询，还没有执行</returns>
    public static async ValueTask<ISugarQueryable<TEntity>> VisibleAsync<TEntity>(this SqlSugarUnitOfWork unitOfWork, EntityFilters? filters, CancellationToken cancellationToken)
        where TEntity : class, new()
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        // 查询要在活动的工作单元里：没开始或已收尾都报错
        if (unitOfWork.State != UnitOfWorkState.Active)
        {
            throw new FrameworkException(PersistenceErrors.NoActiveUnitOfWork, $"The unit of work is in state '{unitOfWork.State}'; queries must run within the Transaction stage.");
        }

        // 取过滤器合并后的条件，再与软删除、租户条件一起加到查询上
        var criteria = filters is null ? null : await filters.CriteriaAsync<TEntity>(cancellationToken).ConfigureAwait(false);
        return Apply(unitOfWork.ConnectionFor(typeof(TEntity)).Queryable<TEntity>(), unitOfWork.TenantId, includeDeleted: false, criteria);
    }

    /// <summary>
    /// 给查询加上软删除、租户与实体过滤器的条件
    /// </summary>
    /// <remarks>
    /// 仓储与直查入口共用；过滤器的规约先经 <see cref="NullableComparisonRewriter"/>，可空值类型与 null 的比较按存在性翻译。<paramref name="includeDeleted"/> 只放开软删除，不放开过滤器
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="source">还没有加可见性条件的查询</param>
    /// <param name="tenantId">当前租户；为 <see langword="null"/> 时看不到任何多租户实体</param>
    /// <param name="includeDeleted">为真时不排除已软删除的行</param>
    /// <param name="criteria">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>加好条件的查询，还没有执行</returns>
    internal static ISugarQueryable<TEntity> Apply<TEntity>(ISugarQueryable<TEntity> source, string? tenantId, bool includeDeleted, ISpecification<TEntity>? criteria)
        where TEntity : class
    {
        // 什么都看不到：给一个永远不成立的条件
        if (Conditions(tenantId, includeDeleted, criteria) is not { } conditions)
        {
            return source.Where("1 = 0", (object?)null);
        }

        foreach (var condition in conditions)
        {
            source = source.Where(condition);
        }

        return source;
    }

    /// <summary>
    /// 当前调用看得到的行要满足的条件
    /// </summary>
    /// <remarks>
    /// 查询与按条件写入共用，改得到的行与查得到的行因此一致
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="tenantId">当前租户；为 <see langword="null"/> 时看不到任何多租户实体</param>
    /// <param name="includeDeleted">为真时不排除已软删除的行</param>
    /// <param name="criteria">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>全部要满足的条件，没有限制时为空列表；什么都看不到时为 <see langword="null"/></returns>
    internal static List<Expression<Func<TEntity, bool>>>? Conditions<TEntity>(string? tenantId, bool includeDeleted, ISpecification<TEntity>? criteria)
        where TEntity : class
    {
        var conditions = new List<Expression<Func<TEntity, bool>>>(3);
        // 软删除实体且没有要求包含已删除的：排除打了删除标记的行
        if (Protocols<TEntity>.IsSoftDeletable && !includeDeleted)
        {
            conditions.Add(EntityExpressions.NotDeleted<TEntity>());
        }

        // 多租户实体：只看当前租户的行
        if (Protocols<TEntity>.IsMultiTenant)
        {
            // 无租户（null）的调用匹配不到任何多租户实体
            if (tenantId is null)
            {
                return null;
            }

            conditions.Add(EntityExpressions.TenantIs<TEntity>(tenantId));
        }

        // 最后加上实体过滤器的条件
        if (criteria is not null)
        {
            conditions.Add(NullableComparisonRewriter.Rewrite(criteria.Criteria));
        }

        return conditions;
    }

    /// <summary>
    /// 实体实现的领域协议，按闭合泛型只判断一次
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    private static class Protocols<TEntity>
    {
        /// <summary>
        /// 是否实现 <see cref="ISoftDeletable"/>
        /// </summary>
        public static readonly bool IsSoftDeletable = typeof(ISoftDeletable).IsAssignableFrom(typeof(TEntity));

        /// <summary>
        /// 是否实现 <see cref="IMultiTenant"/>
        /// </summary>
        public static readonly bool IsMultiTenant = typeof(IMultiTenant).IsAssignableFrom(typeof(TEntity));
    }
}
