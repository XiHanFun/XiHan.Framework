// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Persistence.Abstractions.Repositories;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// 把收到的列记成文本的访问者
/// </summary>
/// <remarks>
/// 值写成 <c>属性:类型=值</c>，表达式写成 <c>属性:类型:表达式</c>
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
internal sealed class RecordingUpdateVisitor<TEntity> : IEntityUpdateVisitor<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 收到的列，按交过来的次序
    /// </summary>
    public List<string> Columns { get; } = [];

    /// <inheritdoc />
    public void SetValue<TProperty>(Expression<Func<TEntity, TProperty>> selector, TProperty value)
        => Columns.Add($"{Name(selector)}:{typeof(TProperty).Name}={value}");

    /// <inheritdoc />
    public void SetExpression<TProperty>(Expression<Func<TEntity, TProperty>> selector, Expression<Func<TEntity, TProperty>> value)
        => Columns.Add($"{Name(selector)}:{typeof(TProperty).Name}:{value}");

    /// <summary>
    /// 选择器选中的属性名
    /// </summary>
    /// <param name="selector">属性选择器</param>
    /// <returns>属性名</returns>
    private static string Name(LambdaExpression selector) => ((MemberExpression)selector.Body).Member.Name;
}
