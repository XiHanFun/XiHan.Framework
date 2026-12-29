// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Filters;

/// <summary>
/// 创建实体过滤器的条件
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class EntityFilterCriteria
{
    /// <summary>
    /// 不限制
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <returns>不加任何限制的条件，同一实体类型共用一个实例</returns>
    public static EntityFilterCriteria<TEntity> Unrestricted<TEntity>()
        where TEntity : class
        => Shared<TEntity>.Unrestricted;

    /// <summary>
    /// 不匹配任何行
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <returns>一行都不放行的条件，同一实体类型共用一个实例</returns>
    public static EntityFilterCriteria<TEntity> Nothing<TEntity>()
        where TEntity : class
        => Shared<TEntity>.Nothing;

    /// <summary>
    /// 只放行满足规约的行
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="specification">行要满足的规约</param>
    /// <returns>按规约放行的条件</returns>
    public static EntityFilterCriteria<TEntity> Where<TEntity>(ISpecification<TEntity> specification)
        where TEntity : class
        => new(specification ?? throw new ArgumentNullException(nameof(specification)), matchesNothing: false);

    /// <summary>
    /// 只放行满足条件的行
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="criteria">行要满足的条件表达式，会翻译成查询条件</param>
    /// <returns>按表达式放行的条件</returns>
    public static EntityFilterCriteria<TEntity> Where<TEntity>(Expression<Func<TEntity, bool>> criteria)
        where TEntity : class
        => Where(new Specification<TEntity>(criteria));

    /// <summary>
    /// 每个实体类型共用的两个无规约实例
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    private static class Shared<TEntity>
        where TEntity : class
    {
        /// <summary>
        /// 不限制
        /// </summary>
        public static readonly EntityFilterCriteria<TEntity> Unrestricted = new(null, matchesNothing: false);

        /// <summary>
        /// 不匹配任何行
        /// </summary>
        public static readonly EntityFilterCriteria<TEntity> Nothing = new(null, matchesNothing: true);
    }
}
