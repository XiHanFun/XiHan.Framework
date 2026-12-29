// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Persistence.Abstractions.Repositories;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 在内存里算出一列更新应有的值
/// </summary>
/// <remarks>
/// 用来与数据库里写出的比对；只看一列
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
/// <param name="row">更新之前的行</param>
internal sealed class CompiledUpdate<TEntity>(TEntity row) : IEntityUpdateVisitor<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 应有的新值
    /// </summary>
    public object? Value { get; private set; }

    /// <summary>
    /// 算新值的表达式，写进失败消息
    /// </summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>
    /// 从一行里取出要比对的列
    /// </summary>
    public Func<TEntity, object?> Read { get; private set; } = static _ => null;

    /// <inheritdoc />
    public void SetValue<TProperty>(Expression<Func<TEntity, TProperty>> selector, TProperty value)
        => Record(selector, value, $"{selector.Body} = {value}");

    /// <inheritdoc />
    public void SetExpression<TProperty>(Expression<Func<TEntity, TProperty>> selector, Expression<Func<TEntity, TProperty>> value)
        => Record(selector, value.Compile()(row), $"{selector.Body} = {value.Body}");

    /// <summary>
    /// 记下这一列
    /// </summary>
    /// <typeparam name="TProperty">列的类型</typeparam>
    /// <param name="selector">要改的属性</param>
    /// <param name="value">应有的新值</param>
    /// <param name="text">写进失败消息的文字</param>
    private void Record<TProperty>(Expression<Func<TEntity, TProperty>> selector, object? value, string text)
    {
        var read = selector.Compile();
        (Value, Text, Read) = (value, text, entity => read(entity));
    }
}
