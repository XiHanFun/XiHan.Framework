// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 开启了差异日志的实体的写入入口
/// </summary>
/// <remarks>
/// 仓储的实体类型没有 <c>new()</c> 约束，按闭合类型构造 <see cref="DiffLoggedWrites{T}"/> 后经本接口调用
/// </remarks>
internal interface IDiffLoggedWrites
{
    /// <summary>
    /// 插入单个实体或实体列表，带差异日志
    /// </summary>
    /// <remarks>
    /// <paramref name="split"/> 时按分表字段落表
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="entityOrList">单个实体，或 <c>List&lt;实体&gt;</c></param>
    /// <param name="split">实体是否分表</param>
    /// <param name="data">随差异日志带出的数据</param>
    /// <returns>SqlSugar 报告的受影响行数</returns>
    Task<int> InsertAsync(ISqlSugarClient client, object entityOrList, bool split, SqlSugarDiffLogData data);

    /// <summary>
    /// 按主键整行更新单个实体或实体列表，带差异日志
    /// </summary>
    /// <remarks>
    /// <paramref name="split"/> 时按分表字段定位所在的表
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="entityOrList">单个实体，或 <c>List&lt;实体&gt;</c></param>
    /// <param name="split">实体是否分表</param>
    /// <param name="data">随差异日志带出的数据</param>
    /// <returns>SqlSugar 报告的受影响行数</returns>
    Task<int> UpdateAsync(ISqlSugarClient client, object entityOrList, bool split, SqlSugarDiffLogData data);

    /// <summary>
    /// 按主键物理删除单个实体或实体列表，带差异日志
    /// </summary>
    /// <remarks>
    /// <paramref name="split"/> 时按分表字段定位所在的表
    /// </remarks>
    /// <param name="client">实体所在的连接</param>
    /// <param name="entityOrList">单个实体，或 <c>List&lt;实体&gt;</c></param>
    /// <param name="split">实体是否分表</param>
    /// <param name="data">随差异日志带出的数据</param>
    /// <returns>SqlSugar 报告的受影响行数；分表时为各张表之和</returns>
    Task<int> DeleteAsync(ISqlSugarClient client, object entityOrList, bool split, SqlSugarDiffLogData data);
}
