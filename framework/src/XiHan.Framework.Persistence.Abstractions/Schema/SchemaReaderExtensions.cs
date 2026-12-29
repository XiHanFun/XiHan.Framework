// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Persistence.Abstractions.DataSources;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Schema;

/// <summary>
/// <see cref="ISchemaReader"/> 的单表形式
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class SchemaReaderExtensions
{
    /// <summary>
    /// 读一张表的结构（含列）
    /// </summary>
    /// <remarks>
    /// 是 <see cref="ISchemaReader.GetTablesAsync"/> 的单项特例：整批的失败与该项的失败（如 <see cref="PersistenceErrors.TableNotFound"/>）合成一个结果。读多张表时调批量方法，不要循环调用它
    /// </remarks>
    /// <param name="reader">库结构读取器</param>
    /// <param name="dataSource">运行时数据源；<see langword="null"/> 为应用的缺省连接</param>
    /// <param name="table">表名（<c>ListTablesAsync</c> 返回的名字）</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>表结构；整批失败或该表找不到时为对应的错误</returns>
    public static async Task<Result<TableSchema>> GetTableAsync(this ISchemaReader reader, DataSourceDefinition? dataSource, string table, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(table);
        var batch = await reader.GetTablesAsync(dataSource, [table], cancellationToken).ConfigureAwait(false);
        return batch.TryGetValue(out var items) ? items[0] : batch.Error!;
    }
}
