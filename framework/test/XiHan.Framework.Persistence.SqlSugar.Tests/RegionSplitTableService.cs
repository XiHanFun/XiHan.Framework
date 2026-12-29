// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 按区域分表：每个区域一张表
/// </summary>
public sealed class RegionSplitTableService : ISplitTableService
{
    /// <inheritdoc />
    public List<SplitTableInfo> GetAllTables(ISqlSugarClient db, EntityInfo EntityInfo, List<DbTableInfo> tableInfos)
    {
        ArgumentNullException.ThrowIfNull(EntityInfo);
        ArgumentNullException.ThrowIfNull(tableInfos);
        return [.. tableInfos.Where(table => table.Name.StartsWith(EntityInfo.DbTableName + "_", StringComparison.OrdinalIgnoreCase)).Select(static table => new SplitTableInfo { TableName = table.Name, String = table.Name }).OrderBy(static table => table.TableName, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public object GetFieldValue(ISqlSugarClient db, EntityInfo entityInfo, SplitType splitType, object entityValue)
    {
        ArgumentNullException.ThrowIfNull(entityInfo);
        return entityInfo.Columns.Single(static column => column.PropertyInfo.IsDefined(typeof(SplitFieldAttribute), inherit: false)).PropertyInfo.GetValue(entityValue)!;
    }

    /// <inheritdoc />
    public string GetTableName(ISqlSugarClient db, EntityInfo EntityInfo)
    {
        ArgumentNullException.ThrowIfNull(EntityInfo);
        return EntityInfo.DbTableName + "_none";
    }

    /// <inheritdoc />
    public string GetTableName(ISqlSugarClient db, EntityInfo EntityInfo, SplitType type) => GetTableName(db, EntityInfo);

    /// <inheritdoc />
    public string GetTableName(ISqlSugarClient db, EntityInfo entityInfo, SplitType splitType, object fieldValue)
    {
        ArgumentNullException.ThrowIfNull(entityInfo);
        return $"{entityInfo.DbTableName}_{fieldValue}";
    }
}
