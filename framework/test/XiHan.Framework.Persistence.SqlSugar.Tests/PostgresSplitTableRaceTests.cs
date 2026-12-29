// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// PostgreSQL 上两个事务同时改同一条分表记录
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_POSTGRES</c>，未设置即跳过。每个用例一个临时库
/// </remarks>
public sealed class PostgresSplitTableRaceTests : SqlSugarSplitTableRaceTests, IDisposable
{
    /// <summary>
    /// 本测试实例独占的临时库
    /// </summary>
    /// <remarks>
    /// 首次访问时建出
    /// </remarks>
    private PostgresDatabase? _database;

    /// <inheritdoc />
    protected override DbType DbType => DbType.PostgreSQL;

    /// <inheritdoc />
    protected override string ConnectionString => (_database ??= PostgresTestServer.CreateDatabase()).ConnectionString;

    /// <summary>
    /// 测试结束后断开连接并删除临时库
    /// </summary>
    public void Dispose() => _database?.Dispose();
}
