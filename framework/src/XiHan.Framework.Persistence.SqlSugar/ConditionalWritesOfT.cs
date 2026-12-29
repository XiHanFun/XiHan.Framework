// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using System.Reflection;
using SqlSugar;
using SqlSugar.DbConvert;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Repositories;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 按条件的写入
/// </summary>
/// <remarks>
/// 不用 SqlSugar 的 <c>SetColumns(e => new T { … })</c>：值带逗号的分支会让它拆错列，取可空列的 <c>.Value</c> 会多出表别名，常量也不走列的转换器。给定值的列借整行更新取值（转换器、枚举、Json、数组与 <c>UpdateAsync</c> 写出的一致），由当前行算出的列逐列设置。实体须有公开无参构造函数，与 SqlSugar 按对象入口的要求相同
/// </remarks>
/// <typeparam name="T">实体类型</typeparam>
internal sealed class ConditionalWrites<T> : IConditionalWrites<T>
    where T : class, new()
{
    /// <summary>
    /// 实体是否分表
    /// </summary>
    private static readonly bool _isSplitTable = typeof(T).IsDefined(typeof(SplitTableAttribute), inherit: false);

    /// <inheritdoc />
    public SqlSugarAssignments<T> Assign(ISqlSugarClient client, EntityUpdate<T> update, DateTimeOffset? modifiedAt)
    {
        var columns = client.EntityMaintenance.GetEntityInfo<T>().Columns;
        foreach (var name in update.Properties)
        {
            var column = columns.Find(column => string.Equals(column.PropertyName, name, StringComparison.Ordinal));
            // 没有映射成列，或实体声明更新时不写：SqlSugar 会悄悄漏掉它，这里先报出来
            if (column is null || column.IsPrimarykey || !IsWritable(column))
            {
                throw new ArgumentException($"'{typeof(T).Name}.{name}' is not mapped to a column that can be updated.", nameof(update));
            }

            // 分表字段决定行在哪张表：改了它，行留在原来的表里，之后按它就找不到了
            if (IsSplitField(column))
            {
                throw new ArgumentException($"'{typeof(T).Name}.{name}' decides which table the row is stored in and cannot be set by a conditional update.", nameof(update));
            }
        }

        var assignments = new SqlSugarAssignments<T>(new T());
        update.Accept(assignments);
        // 不算修改：只改调用方给的列
        if (modifiedAt is not { } now)
        {
            return assignments;
        }

        AssignFromCallback(client, columns, assignments);
        // 列上声明了更新时由数据库给值的，与整行更新一样带上
        foreach (var column in columns.Where(column => (column.UpdateServerTime || !string.IsNullOrEmpty(column.UpdateSql)) && !assignments.Contains(column.PropertyName)))
        {
            assignments.Constants.Add(column.PropertyName);
        }

        // 修改时间与并发戳由框架写，回调填的不算
        if (assignments.Row is IHasModificationTime modified)
        {
            modified.ModifiedAt = now;
            assignments.Constants.Add(nameof(IHasModificationTime.ModifiedAt));
        }

        if (assignments.Row is IHasConcurrencyStamp stamped)
        {
            stamped.ConcurrencyStamp = PersistenceConventions.NewStamp();
            assignments.Constants.Add(nameof(IHasConcurrencyStamp.ConcurrencyStamp));
        }

        return assignments;
    }

    /// <inheritdoc />
    public Task<int> UpdateAsync(ISqlSugarClient client, SqlSugarAssignments<T> assignments, string? table, IReadOnlyList<Expression<Func<T, bool>>> conditions, SqlSugarDiffLogData? diffLog)
    {
        // 先当成整行更新建出来，拿到每一列换算好的值，再改成按条件更新、只留要写的列
        var updateable = UpdateableWithoutCallback(client, assignments.Row);
        updateable.UpdateParameterIsNull = true;
        var builder = updateable.UpdateBuilder;
        var constants = builder.DbColumnInfoList.FindAll(column => assignments.Constants.Contains(column.PropertyName));
        var columns = client.EntityMaintenance.GetEntityInfo<T>().Columns;
        var dbType = client.CurrentConnectionConfig.DbType;
        var computed = new List<DbColumnInfo>(assignments.Computed.Count);
        foreach (var (property, selector, value) in ComputedValues.InWriteOrder(assignments.Computed, dbType))
        {
            var column = columns.Find(column => string.Equals(column.PropertyName, property, StringComparison.Ordinal))!;
            var known = builder.Parameters.Count;
            updateable.SetColumns(Boxed(selector), Boxed(ComputedValues.Normalize(value)));
            // 只看这一列带进来的参数
            foreach (var parameter in builder.Parameters.Skip(known))
            {
                ComputedValues.Align(parameter, column.UnderType, dbType);
            }

            // 值已写成表达式：标成不带参数的列，SqlSugar 就不再给它补一个空参数
            computed.Add(new DbColumnInfo { DbColumnName = column.DbColumnName, PropertyName = column.PropertyName, PropertyType = column.UnderType, SqlParameterDbType = typeof(NoParameterCommonPropertyConvert) });
        }

        // SET 的次序就是这个列表的次序：先写由别的列算出的，再写给定值的
        builder.DbColumnInfoList = [.. computed, .. constants];
        if (table is not null)
        {
            updateable.AS(table);
        }

        foreach (var condition in conditions)
        {
            updateable.Where(condition);
        }

        return (diffLog is null ? updateable : updateable.EnableDiffLogEvent(diffLog)).ExecuteCommandAsync();
    }

    /// <inheritdoc />
    public Task<int> DeleteAsync(ISqlSugarClient client, string? table, IReadOnlyList<Expression<Func<T, bool>>> conditions, SqlSugarDiffLogData? diffLog)
    {
        // 表名要先给：带子查询的条件按它改写
        var deleteable = client.Deleteable<T>().AS(table);
        foreach (var condition in conditions)
        {
            deleteable.Where(condition);
        }

        return (diffLog is null ? deleteable : deleteable.EnableDiffLogEvent(diffLog)).ExecuteCommandAsync();
    }

    /// <inheritdoc />
    public Task<int> UpdateRowAsync(ISqlSugarClient client, T row, SqlSugarDiffLogData? diffLog)
        => UpdateRowAsync(client, _isSplitTable ? SplitTableCreation.TableOf(client.SplitHelper<T>(), typeof(T), row) : null, EntityExpressions.KeysOf<T>(client), row, diffLog);

    /// <inheritdoc />
    public async Task<int> DeleteRowsAsync(ISqlSugarClient client, List<T> rows, SqlSugarDiffLogData? diffLog)
    {
        // 不分表：一条语句即可
        if (!_isSplitTable)
        {
            return await DeleteRowsAsync(client, table: null, rows, diffLog).ConfigureAwait(false);
        }

        // SqlSugar 的分表删除按表重建删除构建器、丢掉差异日志开关，所以自己按表分组
        var tables = client.SplitHelper<T>();
        var deleted = 0;
        foreach (var table in rows.GroupBy(row => SplitTableCreation.TableOf(tables, typeof(T), row)))
        {
            deleted += await DeleteRowsAsync(client, table.Key, [.. table], diffLog).ConfigureAwait(false);
        }

        return deleted;
    }

    /// <summary>
    /// 按主键整行更新指定的表里的一行，主键写成条件
    /// </summary>
    /// <remarks>
    /// 按实体更新时，SqlSugar 自己拼主键条件、差异日志另按主键查写前写后的值，两处都可能走样；写成按条件更新，它们用同一个条件与同一份参数
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="table">分表的表名；不分表时为 <see langword="null"/></param>
    /// <param name="keys">主键列对应的属性</param>
    /// <param name="row">要更新的行</param>
    /// <param name="diffLog">差异日志的业务数据；没有开启时为 <see langword="null"/></param>
    /// <returns>影响的行数</returns>
    internal static Task<int> UpdateRowAsync(ISqlSugarClient client, string? table, List<PropertyInfo> keys, T row, SqlSugarDiffLogData? diffLog)
    {
        // 仍按实体建更新：应用的 DataExecuting 回调在这里触发，各列的值也在这里换算好
        var updateable = client.Updateable(row);
        updateable.UpdateParameterIsNull = true;
        // 按条件更新时主键也会进 SET，去掉
        var builder = updateable.UpdateBuilder;
        builder.DbColumnInfoList = builder.DbColumnInfoList.FindAll(static column => !column.IsPrimarykey);
        if (table is not null)
        {
            updateable.AS(table);
        }

        updateable.Where(EntityExpressions.SameKeys(keys, [row]));
        return (diffLog is null ? updateable : updateable.EnableDiffLogEvent(diffLog)).ExecuteCommandAsync();
    }

    /// <summary>
    /// 按主键物理删除同一张表里的行
    /// </summary>
    /// <remarks>
    /// SqlSugar 按实体删除时把主键拼成字面量。只有一列主键时只转义单引号，文本要换成按参数传的条件；其余类型拼出来没有歧义，沿用它的。几列主键时一律换（ADR-0100）：它什么都不转义，时间截到毫秒或秒，PostgreSQL 上 Guid 拼成了文本，不是删不到就是报错
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="table">分表的表名；不分表时为 <see langword="null"/></param>
    /// <param name="rows">要删除的行</param>
    /// <param name="diffLog">差异日志的业务数据；没有开启时为 <see langword="null"/></param>
    /// <returns>影响的行数</returns>
    private static Task<int> DeleteRowsAsync(ISqlSugarClient client, string? table, List<T> rows, SqlSugarDiffLogData? diffLog)
    {
        // 仍按实体建删除：应用的 DataExecuting 回调在这里触发，拿到要删的行
        var deleteable = client.Deleteable(rows).AS(table);
        var keys = EntityExpressions.KeysOf<T>(client);
        if (keys.Count > 1 || keys[0].PropertyType == typeof(string))
        {
            // 去掉拼好的字面量条件，换成同样意思、值是参数的条件
            var conditions = deleteable.DeleteBuilder.WhereInfos;
            conditions.Clear();
            // 几列主键逐行翻译：几百行拼成一个表达式，层数太深，SqlSugar 翻译起来像卡死了一样
            foreach (var part in keys.Count > 1 ? rows.ConvertAll(static row => new List<T> { row }) : [rows])
            {
                deleteable.Where(EntityExpressions.SameKeys(keys, part));
            }

            // 几个条件之间缺省是 AND：并成一个用 OR 接起来的
            var any = string.Join(" OR ", conditions.ConvertAll(static condition => $"({condition})"));
            conditions.Clear();
            conditions.Add($"({any})");
        }

        return (diffLog is null ? deleteable : deleteable.EnableDiffLogEvent(diffLog)).ExecuteCommandAsync();
    }

    /// <summary>
    /// 把应用的 <c>DataExecuting</c> 回调会填的列加进来
    /// </summary>
    /// <remarks>
    /// 应用靠这个回调填修改人，按条件更新没有实体可给，所以对一个清空了的占位实体触发一次，看它填了哪些列。调用方已设置的列、分表字段与由仓储维护的列以原来的为准；填成空值或缺省值的看不出来，不写
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="columns">实体映射的列</param>
    /// <param name="assignments">要写的列，填了的加在上面</param>
    private static void AssignFromCallback(ISqlSugarClient client, List<EntityColumnInfo> columns, SqlSugarAssignments<T> assignments)
    {
        // 应用没有登记回调：没有要填的
        if (client.CurrentConnectionConfig.AopEvents?.DataExecuting is null)
        {
            return;
        }

        var blank = new T();
        var writable = columns.FindAll(static column => !column.IsPrimarykey && IsWritable(column));
        // 清掉构造函数与属性初始值设上的：只在原值为空时才填的回调也照常填
        writable.ForEach(column => column.PropertyInfo.SetValue(blank, null));
        var before = writable.ConvertAll(column => column.PropertyInfo.GetValue(blank));
        // 建更新时 SqlSugar 就对每一列触发回调，不必执行
        _ = client.Updateable(blank);
        for (var index = 0; index < writable.Count; index++)
        {
            var column = writable[index];
            var filled = column.PropertyInfo.GetValue(blank);
            // 没有填，或这一列不归回调管
            if (Equals(filled, before[index]) || assignments.Contains(column.PropertyName) || IsSplitField(column) || IsMaintained(column.PropertyName))
            {
                continue;
            }

            column.PropertyInfo.SetValue(assignments.Row, filled);
            assignments.Constants.Add(column.PropertyName);
        }
    }

    /// <summary>
    /// 建一个更新，期间不触发 <c>DataExecuting</c>
    /// </summary>
    /// <remarks>
    /// 回调要填的列已经在 <see cref="AssignFromCallback"/> 里取过；再触发会改掉调用方给的值，不算修改的更新也不该触发。临时置空再还原，与 SqlSugar 的分表写入同一做法，连接配置每个作用域一份（ADR-0384），不影响别的作用域
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="row">放值的占位实体</param>
    /// <returns>还没有执行的更新</returns>
    private static IUpdateable<T> UpdateableWithoutCallback(ISqlSugarClient client, T row)
    {
        var events = client.CurrentConnectionConfig.AopEvents;
        // 没有登记回调：直接建
        if (events?.DataExecuting is not { } executing)
        {
            return client.Updateable(row);
        }

        events.DataExecuting = null;
        try
        {
            return client.Updateable(row);
        }
        finally
        {
            events.DataExecuting = executing;
        }
    }

    /// <summary>
    /// 把结果类型换成 <see cref="object"/>，SqlSugar 逐列设置的入口只收这一种
    /// </summary>
    /// <param name="expression">以实体为参数的表达式</param>
    /// <returns>表达式体外多一层装箱的表达式</returns>
    private static Expression<Func<T, object>> Boxed(LambdaExpression expression)
        => Expression.Lambda<Func<T, object>>(Expression.Convert(expression.Body, typeof(object)), expression.Parameters);

    /// <summary>
    /// 更新时能不能写这一列
    /// </summary>
    /// <param name="column">实体的列</param>
    /// <returns>映射成列、没有声明更新时忽略、属性可写为真</returns>
    private static bool IsWritable(EntityColumnInfo column)
        => !column.IsIgnore && !column.IsOnlyIgnoreUpdate && column.ForOwnsOnePropertyInfo is null && column.PropertyInfo.CanWrite;

    /// <summary>
    /// 是不是分表字段
    /// </summary>
    /// <param name="column">实体的列</param>
    /// <returns>实体分表且这一列带 <c>[SplitField]</c> 为真</returns>
    private static bool IsSplitField(EntityColumnInfo column) => _isSplitTable && column.PropertyInfo.IsDefined(typeof(SplitFieldAttribute), inherit: true);

    /// <summary>
    /// 是不是由仓储维护的列
    /// </summary>
    /// <remarks>
    /// 整行更新时租户、创建时间与删除标记沿用当前行，修改时间与并发戳由框架写；没有实现对应协议的同名属性是应用自己的
    /// </remarks>
    /// <param name="property">属性名</param>
    /// <returns>由仓储维护为真</returns>
    private static bool IsMaintained(string property) => property switch
    {
        nameof(IMultiTenant.TenantId) => typeof(IMultiTenant).IsAssignableFrom(typeof(T)),
        nameof(IHasCreationTime.CreatedAt) => typeof(IHasCreationTime).IsAssignableFrom(typeof(T)),
        nameof(IHasModificationTime.ModifiedAt) => typeof(IHasModificationTime).IsAssignableFrom(typeof(T)),
        nameof(IHasConcurrencyStamp.ConcurrencyStamp) => typeof(IHasConcurrencyStamp).IsAssignableFrom(typeof(T)),
        nameof(ISoftDeletable.IsDeleted) or nameof(ISoftDeletable.DeletedAt) => typeof(ISoftDeletable).IsAssignableFrom(typeof(T)),
        _ => false,
    };
}
