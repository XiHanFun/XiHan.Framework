// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using SqlSugar;
using XiHan.Framework.Persistence.Abstractions.Repositories;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 按条件的写入入口
/// </summary>
/// <remarks>
/// 仓储的实体类型没有 <c>new()</c> 约束，按闭合类型构造 <see cref="ConditionalWrites{T}"/> 后经本接口调用
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
internal interface IConditionalWrites<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 备好这次更新要写的列
    /// </summary>
    /// <remarks>
    /// 算修改时另加修改时间、并发戳，以及应用的 <c>DataExecuting</c> 回调填进来的列（多为修改人）
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="update">调用方要改的列</param>
    /// <param name="modifiedAt">修改时间；不算修改时为 <see langword="null"/></param>
    /// <returns>要写的列，可以用在同一实体的几张分表上</returns>
    SqlSugarAssignments<TEntity> Assign(ISqlSugarClient client, EntityUpdate<TEntity> update, DateTimeOffset? modifiedAt);

    /// <summary>
    /// 一条语句更新一张表里满足条件的行
    /// </summary>
    /// <param name="client">实体所在的连接</param>
    /// <param name="assignments">要写的列</param>
    /// <param name="table">分表的表名；不分表时为 <see langword="null"/></param>
    /// <param name="conditions">全部要满足的条件</param>
    /// <param name="diffLog">差异日志的业务数据；没有开启时为 <see langword="null"/></param>
    /// <returns>影响的行数</returns>
    Task<int> UpdateAsync(ISqlSugarClient client, SqlSugarAssignments<TEntity> assignments, string? table, IReadOnlyList<Expression<Func<TEntity, bool>>> conditions, SqlSugarDiffLogData? diffLog);

    /// <summary>
    /// 一条语句物理删除一张表里满足条件的行
    /// </summary>
    /// <param name="client">实体所在的连接</param>
    /// <param name="table">分表的表名；不分表时为 <see langword="null"/></param>
    /// <param name="conditions">全部要满足的条件</param>
    /// <param name="diffLog">差异日志的业务数据；没有开启时为 <see langword="null"/></param>
    /// <returns>影响的行数</returns>
    Task<int> DeleteAsync(ISqlSugarClient client, string? table, IReadOnlyList<Expression<Func<TEntity, bool>>> conditions, SqlSugarDiffLogData? diffLog);

    /// <summary>
    /// 按主键整行更新一行，主键写成条件
    /// </summary>
    /// <remarks>
    /// 分表实体按分表字段定位所在的表
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="row">要更新的行</param>
    /// <param name="diffLog">差异日志的业务数据；没有开启时为 <see langword="null"/></param>
    /// <returns>影响的行数</returns>
    Task<int> UpdateRowAsync(ISqlSugarClient client, TEntity row, SqlSugarDiffLogData? diffLog);

    /// <summary>
    /// 按主键物理删除已经取到的行
    /// </summary>
    /// <remarks>
    /// 分表实体按分表字段定位所在的表，每张表一条语句
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="rows">要删除的行</param>
    /// <param name="diffLog">差异日志的业务数据；没有开启时为 <see langword="null"/></param>
    /// <returns>影响的行数；分表时为各张表之和</returns>
    Task<int> DeleteRowsAsync(ISqlSugarClient client, List<TEntity> rows, SqlSugarDiffLogData? diffLog);
}
