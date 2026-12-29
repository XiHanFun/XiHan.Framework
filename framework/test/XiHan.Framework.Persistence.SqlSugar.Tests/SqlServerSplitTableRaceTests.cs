// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// SQL Server 上两个事务同时改同一条分表记录
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_SQLSERVER</c>，未设置即跳过。每个用例一个临时库
/// </remarks>
public sealed class SqlServerSplitTableRaceTests : SqlSugarSplitTableRaceTests, IDisposable
{
    /// <summary>
    /// 本测试实例独占的临时库
    /// </summary>
    /// <remarks>
    /// 首次访问时建出
    /// </remarks>
    private SqlServerDatabase? _database;

    /// <inheritdoc />
    protected override DbType DbType => DbType.SqlServer;

    /// <inheritdoc />
    protected override string ConnectionString => (_database ??= SqlServerTestServer.CreateDatabase()).ConnectionString;

    /// <summary>
    /// 测试结束后断开连接并删除临时库
    /// </summary>
    public void Dispose() => _database?.Dispose();
}
