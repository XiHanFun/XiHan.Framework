// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Persistence.Conformance;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 库的缺省会话时区不是 UTC 时，一致性套件在真实 PostgreSQL 上照样通过（ADR-0364）
/// </summary>
/// <remarks>
/// 环境变量 <c>XIHAN_TEST_POSTGRES</c>，未设置即跳过。每个用例一个临时库，建库后 <c>ALTER DATABASE … SET TimeZone</c> 设成 <see cref="DatabaseTimeZone"/>，不带约定的新会话都在这个时区（服务器装在非 UTC 的系统上、<c>timezone</c> 取当地时区时就是这样）。
/// 时刻按 UTC 写成不带时区的 <c>timestamp</c> 参数，会话时区不是 UTC 时服务器按它换算成 <c>timestamptz</c>，存下的时刻早了这个时区的偏移：读回的审计时间对不上时钟，按时刻比较的条件也跟着偏。约定在连接串写 <c>Timezone=UTC</c>，会话从建立起就是 UTC
/// </remarks>
public sealed class PostgresSessionTimeZoneConformanceTests : RepositoryConformance, IDisposable
{
    /// <summary>
    /// 临时库的缺省会话时区
    /// </summary>
    /// <remarks>
    /// 东八区、没有夏令时，偏移全年固定
    /// </remarks>
    private const string DatabaseTimeZone = "Asia/Shanghai";

    /// <summary>
    /// 命名连接的名字
    /// </summary>
    private const string Leases = "leases";

    /// <summary>
    /// 本测试实例独占的临时库
    /// </summary>
    /// <remarks>
    /// 首次访问时建出并设好缺省会话时区（未设置环境变量时在此跳过用例）
    /// </remarks>
    private PostgresDatabase? _database;

    /// <summary>
    /// 临时库，按需创建
    /// </summary>
    private PostgresDatabase Database => _database ??= CreateDatabase();

    /// <inheritdoc />
    protected override IEnumerable<KeyValuePair<string, string?>> Configuration =>
        [.. Database.Configuration, new($"{SqlSugarPersistenceOptions.ConfigurationSection}:Connections:{Leases}", Database.ConnectionString)];

    /// <inheritdoc />
    protected override Func<IUnitOfWork, CancellationToken, ValueTask>? EnsureTransaction
        => static (unitOfWork, cancellationToken) => ((SqlSugarUnitOfWork)unitOfWork).EnsureTransactionAsync(cancellationToken);

    /// <inheritdoc />
    protected override string? NamedConnection => Leases;

    [Fact]
    public async Task Connections_RunInUtc_WhileTheDatabaseDefaultIsNot()
    {
        _ = Database;
        await using var host = await TestHost.StartAsync(static builder => builder.UseFeature(PostgresDatabase.CreateFeature()), Database.Configuration);
        await using var scope = host.Services.CreateAsyncScope();

        Assert.Equal("UTC", await scope.ServiceProvider.GetRequiredService<ISqlSugarClient>().Ado.GetStringAsync("SHOW TimeZone"));
        // 不带约定的连接仍取库的缺省：套件的其余用例确实是在非 UTC 的库上跑的
        using var raw = new SqlSugarClient(new ConnectionConfig { DbType = DbType.PostgreSQL, ConnectionString = Database.ConnectionString, IsAutoCloseConnection = true });
        Assert.Equal(DatabaseTimeZone, await raw.Ado.GetStringAsync("SHOW TimeZone"));
    }

    /// <inheritdoc />
    protected override IFeature CreateFeature()
    {
        _ = Database;
        return PostgresDatabase.CreateFeature();
    }

    /// <summary>
    /// 测试结束后删库
    /// </summary>
    public void Dispose() => _database?.Dispose();

    /// <summary>
    /// 建临时库，并把它的缺省会话时区设为 <see cref="DatabaseTimeZone"/>
    /// </summary>
    private static PostgresDatabase CreateDatabase()
    {
        var database = PostgresTestServer.CreateDatabase();
        using var maintenance = PostgresTestServer.Maintenance(PostgresTestServer.RequireConfiguration().TrimEnd(';'));
        maintenance.Ado.ExecuteCommand($"ALTER DATABASE \"{database.Name}\" SET TimeZone = '{DatabaseTimeZone}'");
        return database;
    }
}
