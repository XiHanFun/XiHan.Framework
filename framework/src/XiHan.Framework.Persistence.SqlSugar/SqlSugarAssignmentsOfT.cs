// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using System.Reflection;
using XiHan.Framework.Persistence.Abstractions.Repositories;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 一次按条件更新要写的列
/// </summary>
/// <remarks>
/// 给定值的列把值放在 <see cref="Row"/> 的属性上，写入时与整行更新走同一条取值路径；由当前行算出的列留着表达式。分表实体的各张表共用一份，所以这批行的修改时间与并发戳相同
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
/// <param name="row">放值的占位实体，不会写成一行</param>
internal sealed class SqlSugarAssignments<TEntity>(TEntity row) : IEntityUpdateVisitor<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 放值的占位实体
    /// </summary>
    /// <remarks>
    /// 只有 <see cref="Constants"/> 里的属性有意义
    /// </remarks>
    public TEntity Row { get; } = row ?? throw new ArgumentNullException(nameof(row));

    /// <summary>
    /// 写给定值的属性名
    /// </summary>
    public HashSet<string> Constants { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 由当前行算出的列：属性名、取属性的表达式、算新值的表达式
    /// </summary>
    public List<(string Property, LambdaExpression Selector, LambdaExpression Value)> Computed { get; } = [];

    /// <summary>
    /// 这一列是否已有值或表达式
    /// </summary>
    /// <param name="property">属性名</param>
    /// <returns>已设置为真</returns>
    public bool Contains(string property) => Constants.Contains(property) || Computed.Exists(column => string.Equals(column.Property, property, StringComparison.Ordinal));

    /// <inheritdoc />
    public void SetValue<TProperty>(Expression<Func<TEntity, TProperty>> selector, TProperty value)
    {
        var property = PropertyOf(selector);
        property.SetValue(Row, value);
        Constants.Add(property.Name);
    }

    /// <inheritdoc />
    public void SetExpression<TProperty>(Expression<Func<TEntity, TProperty>> selector, Expression<Func<TEntity, TProperty>> value)
        => Computed.Add((PropertyOf(selector).Name, selector, value));

    /// <summary>
    /// 表达式取的是哪个属性
    /// </summary>
    /// <param name="selector">取属性的表达式，形态已由 <see cref="EntityUpdate{TEntity}"/> 核对</param>
    /// <returns>属性信息</returns>
    private static PropertyInfo PropertyOf(LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return (PropertyInfo)((MemberExpression)selector.Body).Member;
    }
}
