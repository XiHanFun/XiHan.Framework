// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Linq.Expressions;
using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 仓储用到的表达式
/// </summary>
/// <remarks>
/// 按属性名访问实体类上的属性，表达式树里不出现接口转换，SqlSugar 的表达式解析器能按列名翻译
/// </remarks>
internal static class EntityExpressions
{
    /// <summary>
    /// <c>entity => entity.Id == id</c>
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="id">要匹配的标识</param>
    /// <returns>标识相等的条件表达式</returns>
    public static Expression<Func<TEntity, bool>> IdEquals<TEntity, TKey>(TKey id)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        return Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(Expression.Property(entity, nameof(IEntity<>.Id)), Expression.Constant(id, typeof(TKey))), entity);
    }

    /// <summary>
    /// <c>entity => entity.Id</c>
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <returns>取标识的表达式</returns>
    public static Expression<Func<TEntity, TKey>> Id<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        return Expression.Lambda<Func<TEntity, TKey>>(Expression.Property(entity, nameof(IEntity<>.Id)), entity);
    }

    /// <summary>
    /// <c>entity => entity.Id</c>，结果装箱，用来排序
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <returns>取标识的表达式</returns>
    public static Expression<Func<TEntity, object>> IdOrder<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        return Expression.Lambda<Func<TEntity, object>>(Expression.Convert(Expression.Property(entity, nameof(IEntity<>.Id)), typeof(object)), entity);
    }

    /// <summary>
    /// <c>entity => ids.Contains(entity.Id)</c>
    /// </summary>
    /// <remarks>
    /// 文本标识一个值一个参数：SqlSugar 把集合 <c>Contains</c> 拼成字面量，SQL Server 上没有 <c>N</c> 前缀、汉字变成问号，MySQL 开了 <c>NO_BACKSLASH_ESCAPES</c> 时反斜杠变成两个，都会漏行。其余类型的字面量没有这些问题
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="ids">标识，不超过 <see cref="CommandBatches.MaxRows"/> 个</param>
    /// <returns>标识在其中的条件表达式</returns>
    public static Expression<Func<TEntity, bool>> IdIn<TEntity, TKey>(List<TKey> ids)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        var id = Expression.Property(entity, nameof(IEntity<>.Id));
        var contains = typeof(TKey) == typeof(string)
            ? Expression.Call(typeof(SqlFunc), nameof(SqlFunc.ContainsArrayUseSqlParameters), [typeof(TKey)], Expression.Constant(ids), Expression.Convert(id, typeof(object)))
            : Expression.Call(Expression.Constant(ids), nameof(List<>.Contains), null, id);
        return Expression.Lambda<Func<TEntity, bool>>(contains, entity);
    }

    /// <summary>
    /// <c>entity => entity.IsDeleted == false</c>
    /// </summary>
    /// <remarks>
    /// 用相等而不是取反，翻译成参数化的比较在各数据库上一致
    /// </remarks>
    /// <typeparam name="TEntity">实体类型，须实现软删除接口</typeparam>
    /// <returns>未删除的条件表达式</returns>
    public static Expression<Func<TEntity, bool>> NotDeleted<TEntity>()
        where TEntity : class
    {
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        return Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(Expression.Property(entity, nameof(ISoftDeletable.IsDeleted)), Expression.Constant(false)), entity);
    }

    /// <summary>
    /// <c>entity => entity.TenantId == tenantId</c>
    /// </summary>
    /// <typeparam name="TEntity">实体类型，须实现多租户接口</typeparam>
    /// <param name="tenantId">租户标识</param>
    /// <returns>属于该租户的条件表达式</returns>
    public static Expression<Func<TEntity, bool>> TenantIs<TEntity>(string tenantId)
        where TEntity : class
    {
        var entity = Expression.Parameter(typeof(TEntity), "entity");
        return Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(Expression.Property(entity, nameof(IMultiTenant.TenantId)), Expression.Constant(tenantId, typeof(string))), entity);
    }
}
