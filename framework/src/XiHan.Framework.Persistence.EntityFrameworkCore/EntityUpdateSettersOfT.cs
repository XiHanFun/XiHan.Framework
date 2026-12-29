// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using XiHan.Framework.Persistence.Abstractions.Repositories;

namespace XiHan.Framework.Persistence.EntityFrameworkCore;

/// <summary>
/// 把按条件更新的各列交给 EF Core 的 <c>ExecuteUpdate</c>
/// </summary>
/// <typeparam name="TEntity">实体类型</typeparam>
/// <param name="setters">正在拼的更新</param>
internal sealed class EntityUpdateSetters<TEntity>(UpdateSettersBuilder<TEntity> setters) : IEntityUpdateVisitor<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 正在拼的更新
    /// </summary>
    private readonly UpdateSettersBuilder<TEntity> _setters = setters ?? throw new ArgumentNullException(nameof(setters));

    /// <inheritdoc />
    /// <remarks>
    /// 写成闭包里的值而不是直接给值：前者翻译成参数，换一个值还是同一条语句；后者写死在语句里
    /// </remarks>
    public void SetValue<TProperty>(Expression<Func<TEntity, TProperty>> selector, TProperty value)
        => _setters.SetProperty(selector, _ => value);

    /// <inheritdoc />
    public void SetExpression<TProperty>(Expression<Func<TEntity, TProperty>> selector, Expression<Func<TEntity, TProperty>> value)
        => _setters.SetProperty(selector, value);
}
