// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using System.Reflection;
using SqlSugar;
using XiHan.Framework.Persistence.Abstractions.Queries;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 按条件写入要到哪些分表上执行
/// </summary>
/// <remarks>
/// 查询把各张分表 <c>UNION ALL</c> 起来，写入不行，只能逐张表各发一条语句。时间范围提示的效果与查询相同：只到范围内的表，并限定分表字段落在范围里
/// </remarks>
internal static class SplitTableScan
{
    /// <summary>
    /// 列出要写的分表
    /// </summary>
    /// <remarks>
    /// 按表名排序：几个事务同时写时按同一次序锁各张表，免得互相等待
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="entityType">分表实体</param>
    /// <param name="range">时间范围提示；为 <see langword="null"/> 时是全部分表</param>
    /// <returns>已存在的分表的表名</returns>
    public static List<string> Tables(ISqlSugarClient client, Type entityType, TimeRange? range)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(entityType);
        var type = entityType.GetCustomAttribute<SplitTableAttribute>()!.SplitType;
        return [.. client.SplitHelper(entityType).GetTables()
            .Where(table => range is null || (table.Date <= range.To.UtcDateTime && EndOf(type, table.Date) > range.From.UtcDateTime))
            .Select(static table => table.TableName)
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// 分表字段落在时间范围里的条件
    /// </summary>
    /// <typeparam name="TEntity">分表实体</typeparam>
    /// <param name="range">时间范围提示，两端都含</param>
    /// <returns>条件表达式；分表字段不是时间时为 <see langword="null"/></returns>
    public static Expression<Func<TEntity, bool>>? Within<TEntity>(TimeRange range)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(range);
        var field = Array.Find(typeof(TEntity).GetProperties(), static property => property.IsDefined(typeof(SplitFieldAttribute), inherit: true));
        // 按别的值分表：时间范围对它没有意义
        if (field is null || (Nullable.GetUnderlyingType(field.PropertyType) ?? field.PropertyType) != typeof(DateTime))
        {
            return null;
        }

        var entity = Expression.Parameter(typeof(TEntity), "entity");
        var value = Expression.Property(entity, field);
        return Expression.Lambda<Func<TEntity, bool>>(
            Expression.AndAlso(
                Expression.GreaterThanOrEqual(value, Expression.Constant(range.From.UtcDateTime, field.PropertyType)),
                Expression.LessThanOrEqual(value, Expression.Constant(range.To.UtcDateTime, field.PropertyType))),
            entity);
    }

    /// <summary>
    /// 一张分表所管周期的终点（不含）
    /// </summary>
    /// <param name="type">分表的周期</param>
    /// <param name="start">周期的起点</param>
    /// <returns>下一周期的起点；自定义的分表方式不知道周期，总当作在范围里</returns>
    private static DateTime EndOf(SplitType type, DateTime start) => type switch
    {
        SplitType.Day => start.AddDays(1),
        SplitType.Week => start.AddDays(7),
        SplitType.Month => start.AddMonths(1),
        SplitType.Season => start.AddMonths(3),
        SplitType.Month_6 => start.AddMonths(6),
        SplitType.Year => start.AddYears(1),
        _ => DateTime.MaxValue,
    };
}
