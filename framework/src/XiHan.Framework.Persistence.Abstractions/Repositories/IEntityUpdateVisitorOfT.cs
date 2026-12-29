// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Repositories;

/// <summary>
/// 依次接收 <see cref="EntityUpdate{TEntity}"/> 里的每一列
/// </summary>
/// <remarks>
/// 由 Provider 实现：每一列带着自己的类型交过来，翻译成数据库的赋值时不需要反射
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
[ApiLevel(Stability.Preview, "5.0")]
public interface IEntityUpdateVisitor<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 一列改成给定的值
    /// </summary>
    /// <typeparam name="TProperty">列的类型</typeparam>
    /// <param name="selector">要改的属性</param>
    /// <param name="value">新值</param>
    void SetValue<TProperty>(Expression<Func<TEntity, TProperty>> selector, TProperty value);

    /// <summary>
    /// 一列改成由当前行算出的值
    /// </summary>
    /// <typeparam name="TProperty">列的类型</typeparam>
    /// <param name="selector">要改的属性</param>
    /// <param name="value">算出新值的表达式，读到的都是改之前的值</param>
    void SetExpression<TProperty>(Expression<Func<TEntity, TProperty>> selector, Expression<Func<TEntity, TProperty>> value);
}
