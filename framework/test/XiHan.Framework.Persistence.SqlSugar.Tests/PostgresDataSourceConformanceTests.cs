// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Persistence.Abstractions.DataSources;
using XiHan.Framework.Persistence.Conformance;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// SqlSugar Provider 以真实 PostgreSQL 跑运行时数据源的一致性套件
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_POSTGRES</c>，未设置即跳过。应用库与外部库是同一个临时库；连不上的定义用错误的口令
/// </remarks>
public sealed class PostgresDataSourceConformanceTests : DataSourceConformance, IDisposable
{
    /// <summary>
    /// 本测试实例独占的临时库
    /// </summary>
    /// <remarks>
    /// 首次访问时建出（未设置环境变量时在此跳过用例）
    /// </remarks>
    private PostgresDatabase? _database;

    /// <summary>
    /// 临时库，按需创建
    /// </summary>
    private PostgresDatabase Database => _database ??= PostgresTestServer.CreateDatabase();

    /// <inheritdoc />
    protected override IEnumerable<KeyValuePair<string, string?>> Configuration => Database.Configuration;

    /// <inheritdoc />
    protected override IFeature CreateFeature()
    {
        _ = Database;
        return PostgresDatabase.CreateFeature();
    }

    /// <inheritdoc />
    protected override DataSourceDefinition CreateDefinition(string name) => new(name, DatabaseTypes.PostgreSql, Database.ConnectionString);

    /// <inheritdoc />
    protected override DataSourceDefinition CreateUnreachableDefinition(string name)
        => new(name, DatabaseTypes.PostgreSql, new Npgsql.NpgsqlConnectionStringBuilder(Database.ConnectionString) { Password = "Conformance-Wrong-Secret" }.ConnectionString);

    /// <summary>
    /// 测试结束后断开连接池并删库
    /// </summary>
    public void Dispose() => _database?.Dispose();
}
