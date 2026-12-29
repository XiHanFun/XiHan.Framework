// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Oracle.ManagedDataAccess.Client;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// Oracle 夹具删用户时还有会话连着：结束它们再删，等满仍删不掉时报错带上这些会话
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_ORACLE</c>，未设置即跳过。以临时用户开着一个连接就删用户，第一次 DROP USER 确定地报 ORA-01940（ADR-0386、ADR-0405）
/// </remarks>
public sealed class OracleTestServerDropTests
{
    [Fact]
    public void DroppingAUserWithAConnectedSession_EndsTheSessionAndDropsTheUser()
    {
        // 不经夹具的 Dispose：要核对的正是删用户这一步，删成之后用户已经不在
        var schema = OracleTestServer.CreateSchema();
        using var connection = new OracleConnection(schema.ConnectionString);
        connection.Open();
        using var maintenance = OracleTestServer.Maintenance(Environment.GetEnvironmentVariable(OracleTestServer.EnvironmentVariable)!);

        OracleTestServer.DropUser(maintenance, schema.User);

        Assert.Equal(0, maintenance.Ado.GetInt("SELECT COUNT(*) FROM all_users WHERE username = :u", new SugarParameter(":u", schema.User)));
    }

    [Fact]
    public void DroppingAUserWithAConnectedSession_ReportsThatSession_WhenTheWaitIsOver()
    {
        var schema = OracleTestServer.CreateSchema();
        try
        {
            using var connection = new OracleConnection(schema.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT SYS_CONTEXT('USERENV', 'SID') FROM dual";
            var sid = Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            using var maintenance = OracleTestServer.Maintenance(Environment.GetEnvironmentVariable(OracleTestServer.EnvironmentVariable)!);

            // 等待为零：第一次删不掉就报错，不结束会话
            var failure = Assert.Throws<InvalidOperationException>(() => OracleTestServer.DropUser(maintenance, schema.User, TimeSpan.Zero));

            Assert.Equal(1940, Assert.IsType<OracleException>(failure.InnerException).Number);
            Assert.Contains($"'{schema.User}'", failure.Message, StringComparison.Ordinal);
            // 开着的那个会话按 sid 列出，最后执行的语句是上面那句
            Assert.Contains($"{sid},", failure.Message, StringComparison.Ordinal);
            Assert.Contains("SYS_CONTEXT", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            schema.Dispose();
        }
    }
}
