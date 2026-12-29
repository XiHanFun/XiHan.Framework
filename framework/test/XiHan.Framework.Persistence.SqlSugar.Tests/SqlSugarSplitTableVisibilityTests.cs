// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using IsolationLevel = System.Data.IsolationLevel;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 写入时才建出的分表，在同一个事务里就读得到、改得了（ADR-0390）
/// </summary>
/// <remarks>
/// 缺少的分表由另一个连接建出。MySQL 的可重复读事务只看得到取快照时已有的表：之后建出的，写得进去，再读、再改都报表定义已变
/// </remarks>
public sealed class SqlSugarSplitTableVisibilityTests : SqlSugarEveryDatabaseTests
{
    /// <summary>
    /// 命名连接的名字
    /// </summary>
    private const string Archive = "archive";

    /// <summary>
    /// 2026 年 1 月 10 日（UTC）
    /// </summary>
    private static readonly DateTime _january = new(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task RowsInNewTables_AreReadAndChangedInTheSameTransaction(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes: false, Register);

        await RunAsync(host, async context =>
        {
            // 先读写一张早就有的表：事务的快照在分表建出之前就取了
            (await Texts(context).AddAsync(new TextKeyRecord { Id = "first", Name = "old" }, context.CancellationToken)).ThrowIfFailure();
            await AddAndChangeAsync(context);

            var splits = Splits(context);
            string[] ids = ["0", "1", "2"];
            Assert.Equal(ids, (await splits.FindManyForUpdateAsync(ids, context.CancellationToken)).Select(static row => row.Id));
            Assert.Equal(3, (await splits.UpdateWhereAsync(static row => row.Name == "changed", static set => set.Set(static row => row.Name, "again"), context.CancellationToken)).ValueOrThrow());
            (await splits.RemoveAsync(Row(0), context.CancellationToken)).ThrowIfFailure();
            Assert.Equal(1, (await splits.PurgeWhereAsync(static row => row.Id == "1", context.CancellationToken)).ValueOrThrow());
        });

        await RunAsync(host, async context =>
        {
            var left = Assert.Single(await Splits(context).ListAllAsync(EntityQuery.All<SplitTextKeyRecord>(), context.CancellationToken));
            Assert.Equal(("2", "again"), (left.Id, left.Name));
        });
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task FailedCall_UndoesTheWritesMadeBeforeTheTableWasCreated(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes: false, Register);

        var outcome = await host.InvokeAsync(async context =>
        {
            (await Texts(context).AddAsync(new TextKeyRecord { Id = "first", Name = "old" }, context.CancellationToken)).ThrowIfFailure();
            await AddAndChangeAsync(context);
            context.SetOutcome(Error.Unexpected("TEST_UNEXPECTED_001", "test.failed"));
        });

        Assert.Equal("TEST_UNEXPECTED_001", outcome.Error?.Code);
        await RunAsync(host, async context =>
        {
            Assert.Equal(0, await Texts(context).CountAsync(EntityQuery.All<TextKeyRecord>(), context.CancellationToken));
            Assert.Equal(0, await Splits(context).CountAsync(EntityQuery.All<SplitTextKeyRecord>(), context.CancellationToken));
        });
    }

    [Theory]
    [InlineData(DbType.PostgreSQL, false)]
    [InlineData(DbType.PostgreSQL, true)]
    [InlineData(DbType.MySql, false)]
    [InlineData(DbType.MySql, true)]
    public async Task AnotherConnection_SeesItsNewTables_WhetherUsedBeforeOrAfterTheTransactionStarted(DbType dbType, bool readFirst)
    {
        await using var host = await StartWithArchiveAsync(dbType);

        // 不经 RunAsync：事务由第一次写入开
        var outcome = await host.InvokeAsync(async context =>
        {
            if (readFirst)
            {
                Assert.Equal(0, await Splits(context).CountAsync(EntityQuery.All<SplitTextKeyRecord>(), context.CancellationToken));
            }

            (await Texts(context).AddAsync(new TextKeyRecord { Id = "first", Name = "old" }, context.CancellationToken)).ThrowIfFailure();
            await AddAndChangeAsync(context);
        });
        outcome.ThrowIfFailure();

        // 两个连接一起提交；失败时一起回滚
        await AssertCountsAsync(host, texts: 1, splits: 3);
        await host.InvokeAsync(async context =>
        {
            (await Texts(context).AddAsync(new TextKeyRecord { Id = "second", Name = "old" }, context.CancellationToken)).ThrowIfFailure();
            (await Splits(context).AddAsync(Row(7), context.CancellationToken)).ThrowIfFailure();
            context.SetOutcome(Error.Unexpected("TEST_UNEXPECTED_001", "test.failed"));
        });
        await AssertCountsAsync(host, texts: 1, splits: 3);
    }

    [Theory]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.MySql)]
    public async Task BoundUnitOfWork_SeesItsNewTables(DbType dbType)
    {
        await using var host = await StartWithArchiveAsync(dbType);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await unitOfWork.BeginAsync(new UnitOfWorkOptions { Connection = Archive }, TestContext.Current.CancellationToken);
            // 落在别处的实体被拒绝，它的连接上也不开事务
            var bound = scope.ServiceProvider.GetRequiredService<SqlSugarUnitOfWork>();
            Assert.Throws<FrameworkException>(() => bound.ConnectionFor(typeof(TextKeyRecord)));
            await AddAndChangeAsync(scope.ServiceProvider.GetRequiredService<IRepository<SplitTextKeyRecord, string>>(), TestContext.Current.CancellationToken);
            Assert.Null(bound.Client.Ado.Transaction);
            (await unitOfWork.CommitAsync(TestContext.Current.CancellationToken)).ThrowIfFailure();
        }

        await AssertCountsAsync(host, texts: 0, splits: 3);
    }

    [Theory]
    [InlineData(true, "READ-COMMITTED")]
    [InlineData(false, "REPEATABLE-READ")]
    public async Task MySqlTransactions_ReadCommitted_OnlyWhenASplitEntityIsRegistered(bool split, string expected)
    {
        await using var host = await StartHostAsync(DbType.MySql, noBackslashEscapes: false, services =>
        {
            services.AddRepository<TextKeyRecord, string>();
            if (split)
            {
                services.AddRepository<SplitTextKeyRecord, string>();
            }
        });

        await RunAsync(host, async context => Assert.Equal(expected, await context.Services.GetRequiredService<SqlSugarUnitOfWork>().Client.Ado.GetStringAsync("SELECT @@SESSION.transaction_isolation")));
    }

    [Fact]
    public async Task IsolationLevelChosenByTheApplication_IsKept()
    {
        await using var host = await StartWithArchiveAsync(DbType.MySql);

        await host.InvokeAsync(async context =>
        {
            var client = context.Services.GetRequiredService<SqlSugarUnitOfWork>().Client;
            await client.Ado.BeginTranAsync(IsolationLevel.Serializable);
            (await Texts(context).AddAsync(new TextKeyRecord { Id = "first", Name = "old" }, context.CancellationToken)).ThrowIfFailure();
            Assert.Equal(IsolationLevel.Serializable, client.Ado.Transaction.IsolationLevel);
        });

        await AssertCountsAsync(host, texts: 1, splits: 0);
    }

    [Fact]
    public async Task StatementsRunDirectlyOnAConnection_AreNotLostWhenARepositoryUsesItLater()
    {
        await using var host = await StartWithArchiveAsync(DbType.MySql);
        await RunAsync(host, async context => context.SetOutcome(await Splits(context).AddAsync(Row(0), context.CancellationToken)));

        (await host.InvokeAsync(async context =>
        {
            (await Texts(context).AddAsync(new TextKeyRecord { Id = "first", Name = "old" }, context.CancellationToken)).ThrowIfFailure();
            // 事务已经开着，应用绕过仓储直接在另一个连接上写
            var archive = context.Services.GetRequiredService<SqlSugarUnitOfWork>().Client.AsTenant().GetConnection(Archive);
            Assert.Equal(1, await archive.Insertable(Row(0, "direct")).SplitTable().ExecuteCommandAsync());
            Assert.True((await Splits(context).FindAsync("direct", context.CancellationToken)).HasValue);
        })).ThrowIfFailure();

        await AssertCountsAsync(host, texts: 1, splits: 2);
    }

    /// <summary>
    /// 依次写进三张还不存在的分表，每写一张就读出来再改
    /// </summary>
    /// <param name="context">调用上下文</param>
    private static Task AddAndChangeAsync(InvocationContext context) => AddAndChangeAsync(Splits(context), context.CancellationToken);

    /// <summary>
    /// 依次写进三张还不存在的分表，每写一张就读出来再改
    /// </summary>
    /// <param name="splits">分表实体的仓储</param>
    /// <param name="cancellationToken">取消令牌</param>
    private static async Task AddAndChangeAsync(IRepository<SplitTextKeyRecord, string> splits, CancellationToken cancellationToken)
    {
        for (var month = 0; month < 3; month++)
        {
            var row = Row(month);
            (await splits.AddAsync(row, cancellationToken)).ThrowIfFailure();
            Assert.Equal("old", (await splits.FindAsync(row.Id, cancellationToken)).ValueOrThrow().Name);
            row.Name = "changed";
            (await splits.UpdateAsync(row, cancellationToken)).ThrowIfFailure();
            Assert.Equal("changed", (await splits.FindAsync(row.Id, cancellationToken)).ValueOrThrow().Name);
            Assert.Equal(month + 1, await splits.CountAsync(EntityQuery.All<SplitTextKeyRecord>(), cancellationToken));
        }
    }

    /// <summary>
    /// 核对两个实体各有多少行
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="texts">不分表的行数</param>
    /// <param name="splits">分表的行数</param>
    private static async Task AssertCountsAsync(TestHost host, long texts, long splits) => await RunAsync(host, async context =>
    {
        Assert.Equal(texts, await Texts(context).CountAsync(EntityQuery.All<TextKeyRecord>(), context.CancellationToken));
        Assert.Equal(splits, await Splits(context).CountAsync(EntityQuery.All<SplitTextKeyRecord>(), context.CancellationToken));
    });

    /// <summary>
    /// 一行还没有写入的分表记录
    /// </summary>
    /// <param name="month">从 2026 年 1 月起第几个月</param>
    /// <param name="id">主键，不给时用月份</param>
    /// <returns>记录</returns>
    private static SplitTextKeyRecord Row(int month, string? id = null) => new() { Id = id ?? $"{month}", Name = "old", RecordedAt = _january.AddMonths(month) };

    /// <summary>
    /// 登记一个不分表与一个分表的实体
    /// </summary>
    /// <param name="services">服务集合</param>
    private static void Register(IServiceCollection services)
    {
        services.AddRepository<TextKeyRecord, string>();
        services.AddRepository<SplitTextKeyRecord, string>();
    }

    /// <summary>
    /// 启动分表实体落在另一个库的宿主
    /// </summary>
    /// <param name="dbType">数据库类型，两个库相同</param>
    /// <returns>已启动的宿主</returns>
    private Task<TestHost> StartWithArchiveAsync(DbType dbType)
    {
        var (main, archive) = dbType == DbType.MySql
            ? (Keep(MySqlTestServer.CreateDatabase()).ConnectionString, Keep(MySqlTestServer.CreateDatabase()).ConnectionString)
            : (Keep(PostgresTestServer.CreateDatabase()).ConnectionString, Keep(PostgresTestServer.CreateDatabase()).ConnectionString);
        var feature = new SqlSugarPersistenceFeature((binding, config) =>
        {
            config.DbType = dbType;
            config.ConnectionString = binding.ValueOrThrow().Value;
        });
        return TestHost.StartAsync(
            builder => builder.UseFeature(feature),
            [
                new("XiHan:Bindings:db", main),
                new("XiHan:Persistence:SqlSugar:InitTables", "true"),
                new($"XiHan:Persistence:SqlSugar:Connections:{Archive}", archive),
            ],
            static services =>
            {
                services.AddSingleton(TimeProvider.System);
                services.AddRepository<TextKeyRecord, string>();
                services.AddRepository<SplitTextKeyRecord, string>(Archive);
            });
    }

    /// <summary>
    /// 不分表的实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TextKeyRecord, string> Texts(InvocationContext context) => context.Services.GetRequiredService<IRepository<TextKeyRecord, string>>();

    /// <summary>
    /// 分表实体的仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<SplitTextKeyRecord, string> Splits(InvocationContext context) => context.Services.GetRequiredService<IRepository<SplitTextKeyRecord, string>>();
}
