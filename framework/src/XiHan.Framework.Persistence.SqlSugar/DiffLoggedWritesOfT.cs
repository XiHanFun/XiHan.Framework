// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// 带差异日志的写入
/// </summary>
/// <remarks>
/// SqlSugar 的按对象入口（<c>InsertableByObject</c> 等）不能同时带差异日志与分表，这里走泛型构建器并调 <c>EnableDiffLogEvent</c>，插入与更新的分表入口沿用差异日志开关。删除见 <see cref="ConditionalWrites{T}"/>。实体须有公开无参构造函数，与 SqlSugar 按对象入口的要求相同
/// </remarks>
/// <typeparam name="T">实体类型</typeparam>
internal sealed class DiffLoggedWrites<T> : IDiffLoggedWrites
    where T : class, new()
{
    /// <inheritdoc />
    public Task<int> InsertAsync(ISqlSugarClient client, object entityOrList, bool split, SqlSugarDiffLogData data)
    {
        var insertable = (entityOrList is List<T> list ? client.Insertable(list) : client.Insertable((T)entityOrList)).EnableDiffLogEvent(data);
        return split ? insertable.SplitTable().ExecuteCommandAsync() : insertable.ExecuteCommandAsync();
    }

    /// <inheritdoc />
    public Task<int> UpdateAsync(ISqlSugarClient client, object entityOrList, bool split, SqlSugarDiffLogData data)
    {
        var updateable = (entityOrList is List<T> list ? client.Updateable(list) : client.Updateable((T)entityOrList)).EnableDiffLogEvent(data);
        return split ? updateable.SplitTable().ExecuteCommandAsync() : updateable.ExecuteCommandAsync();
    }
}
