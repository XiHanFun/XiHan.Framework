// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using System.Reflection;
using XiHan.Framework.Persistence.Abstractions.Repositories;

namespace XiHan.Framework.Persistence.InMemory;

/// <summary>
/// 把按条件更新的各列落到内存里的实体上
/// </summary>
/// <remarks>
/// 表达式只编译一次，再逐行使用。值一律取自改之前的行，写到它的副本上，各列之间看不到彼此的新值
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
internal sealed class InMemoryAssignments<TEntity> : IEntityUpdateVisitor<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 每一列的赋值：第一个参数是改之前的行，第二个是要写的副本
    /// </summary>
    private readonly List<Action<TEntity, TEntity>> _assignments = [];

    /// <summary>
    /// 收集更新里的全部列
    /// </summary>
    /// <param name="update">要改的列与值</param>
    public InMemoryAssignments(EntityUpdate<TEntity> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        update.Accept(this);
    }

    /// <summary>
    /// 把全部列写到副本上
    /// </summary>
    /// <param name="current">改之前的行，只读不改</param>
    /// <param name="next">它的副本，新值写在上面</param>
    public void Apply(TEntity current, TEntity next)
    {
        foreach (var assignment in _assignments)
        {
            assignment(current, next);
        }
    }

    /// <inheritdoc />
    public void SetValue<TProperty>(Expression<Func<TEntity, TProperty>> selector, TProperty value)
    {
        var property = Property(selector);
        _assignments.Add((_, next) => property.SetValue(next, value));
    }

    /// <inheritdoc />
    public void SetExpression<TProperty>(Expression<Func<TEntity, TProperty>> selector, Expression<Func<TEntity, TProperty>> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var property = Property(selector);
        var compute = value.Compile();
        _assignments.Add((current, next) => property.SetValue(next, compute(current)));
    }

    /// <summary>
    /// 选择器选中的属性
    /// </summary>
    /// <remarks>
    /// <see cref="EntityUpdate{TEntity}"/> 收下时已核对过是直接取实体的可写属性
    /// </remarks>
    /// <param name="selector">属性选择器</param>
    /// <returns>选中的属性</returns>
    private static PropertyInfo Property(LambdaExpression selector)
        => (PropertyInfo)((MemberExpression)selector.Body).Member;
}
