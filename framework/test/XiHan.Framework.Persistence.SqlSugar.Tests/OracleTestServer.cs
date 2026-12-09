// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Data.Common;
using System.Diagnostics;
using Oracle.ManagedDataAccess.Client;
using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 真实 Oracle 来自环境变量 <c>XIHAN_TEST_ORACLE</c>
/// </summary>
/// <remarks>
/// 有建用户权限的连接串，如 <c>Data Source=127.0.0.1:1521/FREEPDB1;User Id=system;Password=…</c>。Oracle 没有「建库」，每个用例建一个随机名的用户（即 schema），读结构读的是连接用户自己的表。未设置时跳过需要它的用例；CI 不提供 Oracle。
/// 用户的连接串用连接池：不用池时每次操作都新开一个专用服务器进程，监听程序把交出去的连接都算作负载，没到 <c>PROCESSES</c> 上限就拒绝新连接（<c>ORA-12516</c>，ADR-0350）
/// </remarks>
internal static class OracleTestServer
{
    /// <summary>
    /// 指向测试服务器的环境变量名
    /// </summary>
    public const string EnvironmentVariable = "XIHAN_TEST_ORACLE";

    /// <summary>
    /// 要结束的会话已经不存在（ORA-00030）
    /// </summary>
    private const int SessionMissing = 30;

    /// <summary>
    /// 会话一时结束不了，已标成 KILLED（ORA-00031）
    /// </summary>
    /// <remarks>
    /// 带 <c>IMMEDIATE</c> 也会这样回；会话随后自己消失（ADR-0350 修订）
    /// </remarks>
    private const int SessionMarkedForKill = 31;

    /// <summary>
    /// 用户还有会话连着，删不掉（ORA-01940）
    /// </summary>
    private const int UserConnected = 1940;

    /// <summary>
    /// 管理连接失败之后等多久再试
    /// </summary>
    /// <remarks>
    /// 监听程序拒绝新连接（<c>ORA-12516</c>）要等实例下一次报告负载才解除，实测约半秒（ADR-0350）
    /// </remarks>
    private static readonly TimeSpan _retryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 删用户前最多等它的会话结束多久
    /// </summary>
    /// <remarks>
    /// 账户已经锁住，不再有新会话登录：剩下的是一批固定的会话，等的是 Oracle 清掉它们的时间，有上界。CI 上 Oracle 与两个测试进程抢 4 个 vCPU，10 秒等满过（ADR-0386）
    /// </remarks>
    private static readonly TimeSpan _sessionWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 等会话结束时查询的间隔
    /// </summary>
    private static readonly TimeSpan _sessionPoll = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// 建一个随机名的用户，返回以它登录的连接串
    /// </summary>
    /// <remarks>
    /// 未设置连接串时跳过当前用例。释放时删用户（连同它的表）
    /// </remarks>
    public static OracleSchema CreateSchema()
    {
        var admin = Environment.GetEnvironmentVariable(EnvironmentVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(admin), $"Set the environment variable '{EnvironmentVariable}' to an Oracle connection string of a user that can create users to run this test.");
        return CreateSchema(admin!);
    }

    /// <summary>
    /// 以 <paramref name="admin"/> 建一个随机名的用户，管理连接失败时等两秒、清池再试一次
    /// </summary>
    /// <remarks>
    /// 与 <c>Workflow.Database.Tests</c> 的 Oracle 夹具同一处理（ADR-0338、ADR-0350）：CI 上管理连接失败（<c>ORA-50201</c>，内层是监听程序暂时拒绝新连接的 <c>ORA-12516</c>）之后，紧接着的再试与后面的用例都在几毫秒内失败，失败时等 <see cref="_retryDelay"/>、清掉这个连接串的池、换一个用户名再试一次；只试一次，再失败以 <see cref="AggregateException"/> 报告两次的异常（第一次在前）。只是测试夹具的处理，不改 Provider
    /// </remarks>
    /// <exception cref="AggregateException">两次都失败</exception>
    public static OracleSchema CreateSchema(string admin)
    {
        try
        {
            return CreateUser(admin);
        }
        catch (Exception first) when (first is SqlSugarException or OracleException)
        {
            // SqlSugar 把打开连接的失败包成不带内部异常的 SqlSugarException，执行语句的失败是 OracleException：两种都再试
            // 先等监听程序解除拒绝：立即再试仍落在同一段拒绝里；清池免得再拿到池里断了的连接
            Thread.Sleep(_retryDelay);
            using (var pooled = new OracleConnection(admin))
            {
                OracleConnection.ClearPool(pooled);
            }

            try
            {
                return CreateUser(admin);
            }
            catch (Exception second)
            {
                throw new AggregateException("Creating the Oracle test user failed, and failed again after waiting and clearing the connection pool.", first, second);
            }
        }
    }

    /// <summary>
    /// 建一个随机名的用户并授权，返回以它登录的夹具
    /// </summary>
    private static OracleSchema CreateUser(string admin)
    {
        var user = $"XIHAN_{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var password = $"P{Guid.NewGuid():N}"[..20];
        using (var maintenance = Maintenance(admin))
        {
            maintenance.Ado.ExecuteCommand($"CREATE USER {user} IDENTIFIED BY \"{password}\" QUOTA UNLIMITED ON USERS");
            maintenance.Ado.ExecuteCommand($"GRANT CREATE SESSION, CREATE TABLE, CREATE SEQUENCE TO {user}");
        }

        var builder = new DbConnectionStringBuilder { ConnectionString = admin };
        builder["User Id"] = user;
        builder["Password"] = password;
        return new OracleSchema(admin, user, builder.ConnectionString);
    }

    /// <summary>
    /// 以有建用户权限的账号连接的客户端，建用户与删用户用
    /// </summary>
    public static SqlSugarClient Maintenance(string admin)
        => new(new ConnectionConfig { DbType = DbType.Oracle, ConnectionString = admin, IsAutoCloseConnection = true });

    /// <summary>
    /// 释放本进程的 Oracle 连接池：删用户前要先断开
    /// </summary>
    public static void ClearPools() => OracleConnection.ClearAllPools();

    /// <summary>
    /// 结束 <paramref name="user"/> 的全部会话，等它们从 <c>v$session</c> 里消失
    /// </summary>
    /// <remarks>
    /// 清池断开的连接与 <c>KILL SESSION … IMMEDIATE</c> 都不等会话真正结束；在那之前 DROP USER 报 ORA-01940（ADR-0350）。最多等 <see cref="_sessionWait"/>，到时仍有会话就交给 <see cref="DropUser"/> 带上这些会话报错；结束时回 ORA-00030（已经没了）或 ORA-00031（只标成了 KILLED）不算失败
    /// </remarks>
    public static void EndSessions(SqlSugarClient maintenance, string user)
    {
        ArgumentNullException.ThrowIfNull(maintenance);
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            // 已标成 KILLED 的不再杀一次，只等它消失；期间新出现的会话（锁账户之前已在登录的）照样结束
            foreach (var session in maintenance.Ado.SqlQuery<string>("SELECT sid || ',' || serial# FROM v$session WHERE username = :u AND status <> 'KILLED'", new SugarParameter(":u", user)))
            {
                try
                {
                    maintenance.Ado.ExecuteCommand($"ALTER SYSTEM KILL SESSION '{session}' IMMEDIATE");
                }
                catch (OracleException e) when (e.Number is SessionMissing or SessionMarkedForKill)
                {
                    // 查完到结束之间会话自己没了，或一时结束不了、已标成 KILLED：都不是失败，下面照常等它从 v$session 里消失
                }
            }

            if (maintenance.Ado.GetInt("SELECT COUNT(*) FROM v$session WHERE username = :u", new SugarParameter(":u", user)) == 0
                || Stopwatch.GetElapsedTime(started) >= _sessionWait)
            {
                return;
            }

            Thread.Sleep(_sessionPoll);
        }
    }

    /// <summary>
    /// 删用户连同它的表，还有会话连着时带上这些会话报错
    /// </summary>
    /// <remarks>
    /// 先经 <see cref="EndSessions"/> 等会话消失。等满之后仍连着，DROP USER 报 ORA-01940：这里另查一次 <c>v$session</c>，把剩下会话的状态、登录时间、等待事件与最后执行的语句写进异常，CI 上偶发时看得出是哪类会话（ADR-0386）
    /// </remarks>
    /// <exception cref="InvalidOperationException">用户还有会话连着；内部异常是 ORA-01940</exception>
    public static void DropUser(SqlSugarClient maintenance, string user)
    {
        ArgumentNullException.ThrowIfNull(maintenance);
        try
        {
            maintenance.Ado.ExecuteCommand($"DROP USER {user} CASCADE");
        }
        catch (OracleException e) when (e.Number == UserConnected)
        {
            throw new InvalidOperationException($"Dropping the Oracle test user '{user}' failed because sessions were still connected after waiting up to {_sessionWait.TotalSeconds:F0} seconds: {DescribeSessions(maintenance, user)}.", e);
        }
    }

    /// <summary>
    /// 描述 <paramref name="user"/> 在 <c>v$session</c> 里剩下的会话
    /// </summary>
    /// <remarks>
    /// 每个会话一段：<c>sid,serial#</c>、状态、服务器类型、登录时刻、等待事件、客户端程序与最后执行的语句（前 60 个字符）。ADR-0352 里驱动建连接时自己发的查询与业务语句靠最后一项区分
    /// </remarks>
    private static string DescribeSessions(SqlSugarClient maintenance, string user)
    {
        var sessions = maintenance.Ado.SqlQuery<string>(
            """
            SELECT s.sid || ',' || s.serial# || ' ' || s.status || ' ' || s.server || ' logon ' || TO_CHAR(s.logon_time, 'HH24:MI:SS')
                || ' event ''' || s.event || ''' program ''' || s.program || ''' last ''' || SUBSTR(q.sql_text, 1, 60) || ''''
            FROM v$session s LEFT JOIN v$sql q ON q.sql_id = s.prev_sql_id AND q.child_number = s.prev_child_number
            WHERE s.username = :u
            """,
            new SugarParameter(":u", user));
        return sessions.Count == 0 ? "none were left when queried again" : string.Join("; ", sessions);
    }
}
