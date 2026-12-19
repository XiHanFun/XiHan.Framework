// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// MySQL 上两个事务同时改同一条分表记录
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_MYSQL</c>，未设置即跳过。每个用例一个临时库
/// </remarks>
public sealed class MySqlSplitTableRaceTests : SqlSugarSplitTableRaceTests, IDisposable
{
    /// <summary>
    /// 本测试实例独占的临时库
    /// </summary>
    /// <remarks>
    /// 首次访问时建出
    /// </remarks>
    private MySqlDatabase? _database;

    /// <inheritdoc />
    protected override DbType DbType => DbType.MySql;

    /// <inheritdoc />
    protected override string ConnectionString => (_database ??= MySqlTestServer.CreateDatabase()).ConnectionString;

    /// <summary>
    /// 测试结束后断开连接并删除临时库
    /// </summary>
    public void Dispose() => _database?.Dispose();
}
