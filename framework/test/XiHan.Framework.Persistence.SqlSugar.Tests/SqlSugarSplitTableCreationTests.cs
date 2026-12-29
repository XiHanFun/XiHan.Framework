// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 写入时按需建出分表
/// </summary>
/// <remarks>
/// 新周期的第一批写入都发现表不在。表要是建在业务事务里，别的事务建同一张表就得等它提交，等的时候占着 SqlSugar 进程级的建表锁，业务事务接着写下一张新表时又要等这把锁，互等到命令超时（ADR-0390）。
/// 建表锁是进程级的，并行用例建表时会占着它，所以不与其他用例并行
/// </remarks>
[Collection(nameof(CodeFirstLockGroup))]
public sealed class SqlSugarSplitTableCreationTests
{
    /// <summary>
    /// 命令超时（秒）
    /// </summary>
    /// <remarks>
    /// 被别的事务挡住的建表等满即失败，测试不必等缺省的 300 秒
    /// </remarks>
    private const int CommandTimeoutSeconds = 5;

    /// <summary>
    /// 2026 年 1 月 10 日（UTC）
    /// </summary>
    private static readonly DateTime _january = new(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// 2026 年 2 月 10 日（UTC）
    /// </summary>
    private static readonly DateTime _february = new(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// 直接用客户端写分表的几种写法
    /// </summary>
    public static TheoryData<string> Writes => ["entity", "list", "object"];

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task FirstWrite_DoesNotWaitForAnOpenTransactionWritingTheSameNewTable(string write)
    {
        using var database = PostgresTestServer.CreateDatabase();
        using var first = Client(database.ConnectionString);
        using var second = Client(database.ConnectionString);

        // 第一个事务写了新表、还没提交，第二个事务照样写得进同一张表
        first.Ado.BeginTran();
        Insert(first, write, Record(_january, "first"));
        second.Ado.BeginTran();
        await Task.Run(() => Insert(second, write, Record(_january, "second")), TestContext.Current.CancellationToken);
        second.Ado.CommitTran();

        // 第一个事务接着写另一张新表
        first.Insertable(new SplitTableRecord { Id = Guid.CreateVersion7(), RecordedAt = _january, Text = "other" }).SplitTable().ExecuteCommand();
        first.Ado.CommitTran();

        Assert.Equal(["first", "second"], Texts(database.ConnectionString));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Repository_FirstWrite_DoesNotWaitForAnOpenTransactionWritingTheSameNewTable(bool diffLog)
    {
        using var database = PostgresTestServer.CreateDatabase();
        var feature = new SqlSugarPersistenceFeature(static (binding, config) =>
        {
            config.DbType = DbType.PostgreSQL;
            config.ConnectionString = binding.ValueOrThrow().Value;
        })
        {
            DiffLog = type => diffLog && type == typeof(SplitCreationRecord),
        };
        await using var host = await TestHost.StartAsync(
            builder => builder.UseFeature(feature),
            [new("XiHan:Bindings:db", database.ConnectionString), new("XiHan:Persistence:SqlSugar:CommandTimeoutSeconds", CommandTimeoutSeconds.ToString(CultureInfo.InvariantCulture))],
            static services =>
            {
                services.AddSingleton(TimeProvider.System);
                services.AddRepository<SplitCreationRecord, Guid>();
            });

        var outcome = await host.InvokeAsync(async outer =>
        {
            (await Repository(outer).AddAsync(Record(_january, "outer"), outer.CancellationToken)).ThrowIfFailure();
            // 外层调用的事务还开着，另一个调用写同一张新表并提交
            (await host.InvokeAsync(async inner => inner.SetOutcome(await Repository(inner).AddAsync(Record(_january, "inner"), inner.CancellationToken)))).ThrowIfFailure();
            outer.SetOutcome(await Repository(outer).AddAsync(Record(_february, "outer"), outer.CancellationToken));
        });

        outcome.ThrowIfFailure();
        Assert.Equal(["inner", "outer", "outer"], Texts(database.ConnectionString));
    }

    [Fact]
    public async Task FirstWrites_FromManyTransactions_AllSucceed()
    {
        const int Transactions = 20;
        using var database = PostgresTestServer.CreateDatabase();
        var connectionString = database.ConnectionString;

        await Task.WhenAll(Enumerable.Range(0, Transactions).Select(i => Task.Run(
            async () =>
            {
                using var client = Client(connectionString);
                client.Ado.BeginTran();
                await client.Insertable(Record(_january, $"{i:00}")).SplitTable().ExecuteCommandAsync();
                await client.Insertable(new SplitTableRecord { Id = Guid.CreateVersion7(), RecordedAt = _january, Text = "other" }).SplitTable().ExecuteCommandAsync();
                client.Ado.CommitTran();
            },
            TestContext.Current.CancellationToken)));

        Assert.Equal(Enumerable.Range(0, Transactions).Select(static i => $"{i:00}"), Texts(connectionString));
    }

    [Fact]
    public void RolledBackWrite_LeavesTheEmptyTable_WithItsIndexes()
    {
        using var database = PostgresTestServer.CreateDatabase();
        using var client = Client(database.ConnectionString);

        client.Ado.BeginTran();
        client.Insertable(new List<SplitCreationRecord> { Record(_january, "jan"), Record(_february, "feb") }).SplitTable().ExecuteCommand();
        client.Ado.RollbackTran();

        Assert.Equal(["split_creation_20260101", "split_creation_20260201"], Tables(client));
        Assert.Empty(Texts(database.ConnectionString));
        // 每张表的索引按自己的表命名
        Assert.Equal(["ix_split_creation_20260101_text", "ix_split_creation_20260201_text"], client.Ado.SqlQuery<string>("SELECT indexname FROM pg_indexes WHERE schemaname = 'public' AND indexname LIKE 'ix%' ORDER BY indexname"));
    }

    [Fact]
    public void FirstWrite_CreatesTheTable_OnTheConnectionBeingWritten()
    {
        using var main = PostgresTestServer.CreateDatabase();
        using var shard = PostgresTestServer.CreateDatabase();
        using var client = new SqlSugarClient(new List<ConnectionConfig> { Config(main.ConnectionString, "main"), Config(shard.ConnectionString, "shard") });

        client.AsTenant().BeginTran();
        client.GetConnection("shard").Insertable(Record(_january, "shard")).SplitTable().ExecuteCommand();
        client.AsTenant().RollbackTran();

        Assert.Empty(Tables(client.GetConnection("main")));
        Assert.Equal(["split_creation_20260101"], Tables(client.GetConnection("shard")));
    }

    [Fact]
    public void FirstWrite_IgnoresALaggingReplica()
    {
        using var primary = PostgresTestServer.CreateDatabase();
        using var replica = PostgresTestServer.CreateDatabase();
        using (var seeding = Client(primary.ConnectionString))
        {
            seeding.Insertable(Record(_january, "seed")).SplitTable().ExecuteCommand();
        }

        // 从库上还没有这张表；连接串不同，进程里没有它已建好的记录
        var config = Config($"{primary.ConnectionString};Application Name=lagging", "main");
        config.SlaveConnectionConfigs = [new SlaveConnectionConfig { ConnectionString = replica.ConnectionString, HitRate = 10 }];
        using var client = new SqlSugarClient(config);
        client.Insertable(Record(_january, "row")).SplitTable().ExecuteCommand();

        Assert.Equal(["row", "seed"], Texts(primary.ConnectionString));
        using var onReplica = Client(replica.ConnectionString);
        Assert.Empty(Tables(onReplica));
    }

    [Fact]
    public void Write_RecreatesATableDroppedAfterItWasCreated()
    {
        using var database = PostgresTestServer.CreateDatabase();
        using var client = Client(database.ConnectionString);
        client.Insertable(Record(_january, "archived")).SplitTable().ExecuteCommand();
        client.DbMaintenance.DropTable("split_creation_20260101");

        client.Insertable(Record(_january, "late")).SplitTable().ExecuteCommand();

        Assert.Equal(["late"], Texts(database.ConnectionString));
    }

    /// <summary>
    /// 按指定写法插入一条
    /// </summary>
    private static void Insert(SqlSugarClient client, string write, SplitCreationRecord record)
    {
        var inserted = write switch
        {
            "entity" => client.Insertable(record).SplitTable().ExecuteCommand(),
            "list" => client.Insertable(new List<SplitCreationRecord> { record }).SplitTable().ExecuteCommand(),
            _ => client.InsertableByObject(record).SplitTable().ExecuteCommand(),
        };
        Assert.Equal(1, inserted);
    }

    /// <summary>
    /// 取调用作用域内的仓储
    /// </summary>
    private static IRepository<SplitCreationRecord, Guid> Repository(InvocationContext context)
        => context.Services.GetRequiredService<IRepository<SplitCreationRecord, Guid>>();

    /// <summary>
    /// 一条记录
    /// </summary>
    private static SplitCreationRecord Record(DateTime recordedAt, string text) => new() { Id = Guid.CreateVersion7(), RecordedAt = recordedAt, Text = text };

    /// <summary>
    /// 该连接所在库的全部表名，按字母序
    /// </summary>
    private static List<string> Tables(ISqlSugarClient client) => [.. client.DbMaintenance.GetTableInfoList(false).Select(static t => t.Name).Order(StringComparer.Ordinal)];

    /// <summary>
    /// 全部分表里的内容，按字母序
    /// </summary>
    private static List<string> Texts(string connectionString)
    {
        using var client = Client(connectionString);
        return [.. client.Queryable<SplitCreationRecord>().SplitTable().Select(static r => r.Text).ToList().Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// 按约定装配的客户端
    /// </summary>
    private static SqlSugarClient Client(string connectionString)
    {
        var client = new SqlSugarClient(Config(connectionString, "main"));
        client.Ado.CommandTimeOut = CommandTimeoutSeconds;
        return client;
    }

    /// <summary>
    /// 按约定装配的 PostgreSQL 连接配置
    /// </summary>
    private static ConnectionConfig Config(string connectionString, string configId)
        => SqlSugarConventions.Apply(new ConnectionConfig { ConfigId = configId, DbType = DbType.PostgreSQL, ConnectionString = connectionString, IsAutoCloseConnection = true });
}
