// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// Oracle 上两个事务同时改同一条分表记录
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_ORACLE</c>，未设置即跳过。每个用例一个临时用户
/// </remarks>
public sealed class OracleSplitTableRaceTests : SqlSugarSplitTableRaceTests, IDisposable
{
    /// <summary>
    /// 本测试实例独占的临时用户
    /// </summary>
    /// <remarks>
    /// 首次访问时建出
    /// </remarks>
    private OracleSchema? _schema;

    /// <inheritdoc />
    protected override DbType DbType => DbType.Oracle;

    /// <inheritdoc />
    protected override string ConnectionString => (_schema ??= OracleTestServer.CreateSchema()).ConnectionString;

    /// <summary>
    /// 测试结束后断开连接并删除临时用户
    /// </summary>
    public void Dispose() => _schema?.Dispose();
}
