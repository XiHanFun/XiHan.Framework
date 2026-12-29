// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
    public async Task<int> UpdateAsync(ISqlSugarClient client, object entityOrList, bool split, SqlSugarDiffLogData data)
    {
        var keys = EntityExpressions.KeysOf<T>(client);
        var rows = (entityOrList as List<T> ?? [(T)entityOrList]).ToLookup(row => keys.Exists(key => IsAltered(key.GetValue(row))));
        // SqlSugar 会改掉主键的行：逐行更新，写前写后的值按更新语句自己的条件查
        var tables = split ? client.SplitHelper<T>() : null;
        var updated = 0;
        foreach (var row in rows[true])
        {
            updated += await ConditionalWrites<T>.UpdateRowAsync(client, tables is null ? null : SplitTableCreation.TableOf(tables, typeof(T), row), keys, row, data).ConfigureAwait(false);
        }

        // 一行也没有这样的主键：原样交给 SqlSugar，否则只交剩下的
        var others = rows.Contains(true) ? rows[false].ToList() : entityOrList;
        if (others is List<T> { Count: 0 })
        {
            return updated;
        }

        var updateable = (others is List<T> list ? client.Updateable(list) : client.Updateable((T)others)).EnableDiffLogEvent(data);
        return updated + await (split ? updateable.SplitTable().ExecuteCommandAsync() : updateable.ExecuteCommandAsync()).ConfigureAwait(false);
    }

    /// <summary>
    /// SqlSugar 按主键查写前写后的值时，会不会把这个值换成别的
    /// </summary>
    /// <remarks>
    /// 它把主键先转成文本：两头的空白裁掉，<c>null</c> 当成空值，<c>[null]</c> 当成文本 <c>null</c>，<see cref="DateTime"/> 只留到毫秒——日志里不是缺了这一行，就是记成了别的行。<see cref="DateTimeOffset"/> 转不回来，直接报错
    /// </remarks>
    /// <param name="key">主键的值</param>
    /// <returns>会换成别的为真</returns>
    private static bool IsAltered(object? key) => key switch
    {
        string text => text.Trim() is var trimmed && (trimmed.Length != text.Length || trimmed is "null" or "[null]"),
        DateTime or DateTimeOffset => true,
        _ => false,
    };
}
