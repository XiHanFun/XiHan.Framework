// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using Oracle.ManagedDataAccess.Client;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// Oracle 夹具删用户时还有会话连着，报错带上这些会话
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_ORACLE</c>，未设置即跳过。以临时用户开着一个连接、不结束会话就删用户，DROP USER 确定地报 ORA-01940（ADR-0386）
/// </remarks>
public sealed class OracleTestServerDropTests
{
    [Fact]
    public void DroppingAUserWithAConnectedSession_ReportsThatSession()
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

            var failure = Assert.Throws<InvalidOperationException>(() => OracleTestServer.DropUser(maintenance, schema.User));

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
