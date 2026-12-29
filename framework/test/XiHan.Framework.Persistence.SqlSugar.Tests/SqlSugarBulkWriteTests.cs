// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 几千行的批量写入
/// </summary>
/// <remarks>
/// SqlSugar 的多行写入给转换器列（约定的 <see cref="DateTimeOffset"/> 列等）每行生成一个参数，整批一条命令时 SQL Server 超过一次请求 2100 个参数的上限（8003）；差异日志按主键逐行 <c>OR</c> 起来查前后值，SQLite 上超过表达式深度 1000；Oracle 19c 及以前的 <c>IN</c> 列表最多 1000 项（Oracle 23 已放宽，这里测不到）。批量新增、更新、删除（含分表实体与差异日志）对每一行都生效，后面一条命令撞上唯一索引时整批按唯一键重复报告、前面写入的命令一起回滚（ADR-0371）。SQLite 必跑，PostgreSQL、SQL Server、MySQL、Oracle 按各自的环境变量跑
/// </remarks>
public sealed class SqlSugarBulkWriteTests : IDisposable
{
    /// <summary>
    /// 每批的行数
    /// </summary>
    /// <remarks>
    /// 超过各库一条命令能带的行数，也超过 Oracle 19c 及以前 <c>IN</c> 列表的 1000 项
    /// </remarks>
    private const int Rows = 3000;

    /// <summary>
    /// 到期时刻的起点（整秒，各库都能原样存取）
    /// </summary>
    private static readonly DateTimeOffset _due = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 2026 年 1 月 10 日（UTC）
    /// </summary>
    private static readonly DateTime _january = new(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// 2026 年 2 月 10 日（UTC）
    /// </summary>
    private static readonly DateTime _february = new(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// 本测试建出的临时数据库，结束时删除
    /// </summary>
    private readonly List<IDisposable> _databases = [];

    /// <summary>
    /// 删除临时数据库
    /// </summary>
    public void Dispose()
    {
        foreach (var database in _databases)
        {
            database.Dispose();
        }
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.Oracle)]
    public async Task AddUpdateAndRemoveRange_OfThousandsOfRows_TakeEffectOnEveryRow(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType);
        var records = Enumerable.Range(0, Rows).Select(static i => new BulkRecord { Id = Guid.CreateVersion7(), Text = $"r{i}", Amount = i, Due = _due.AddMinutes(i) }).ToList();
        var ids = records.Select(static r => r.Id).ToList();

        // 新增：逐项成功，同一工作单元里按标识集合全部读得到、顺序按入参
        IReadOnlyList<BulkRecord> inside = [];
        (await RunAsync(host, async ctx =>
        {
            var added = await Records(ctx).AddRangeAsync(records, ctx.CancellationToken);
            Assert.All(added, static r => Assert.True(r.IsSuccess, r.ToString()));
            inside = await Records(ctx).FindManyAsync(ids, ctx.CancellationToken);
            return Result.Success();
        })).ThrowIfFailure();
        Assert.Equal(ids, inside.Select(static r => r.Id));
        Assert.Equal(Rows, await CountAsync<BulkRecord>(host));

        // 更新：读出全部、改值后批量写回，每一行都是新值
        (await RunAsync(host, async ctx =>
        {
            var found = await Records(ctx).FindManyAsync(ids, ctx.CancellationToken);
            foreach (var record in found)
            {
                record.Text += "-2";
                record.Due = record.Due.AddDays(1);
            }

            return Fold(await Records(ctx).UpdateRangeAsync(found, ctx.CancellationToken));
        })).ThrowIfFailure();
        IReadOnlyList<BulkRecord> updated = [];
        (await RunAsync(host, async ctx =>
        {
            updated = await Records(ctx).FindManyAsync(ids, ctx.CancellationToken);
            return Result.Success();
        })).ThrowIfFailure();
        Assert.Equal(ids, updated.Select(static r => r.Id));
        Assert.All(updated, static r =>
        {
            Assert.Equal($"r{r.Amount}-2", r.Text);
            Assert.Equal(_due.AddMinutes(r.Amount).AddDays(1), r.Due);
            Assert.NotNull(r.ModifiedAt);
        });

        // 删除：全部物理删除
        (await RunAsync(host, async ctx => Fold(await Records(ctx).RemoveRangeAsync(await Records(ctx).FindManyAsync(ids, ctx.CancellationToken), ctx.CancellationToken)))).ThrowIfFailure();
        Assert.Equal(0, await CountAsync<BulkRecord>(host));
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.Oracle)]
    public async Task AddRange_WhoseLastItemHitsAUniqueKey_ReportsItForEveryItem_AndRollsBackTheWholeBatch(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType);
        (await RunAsync(host, ctx => Indexed(ctx).AddAsync(Keyed("taken"), ctx.CancellationToken))).ThrowIfFailure();

        // 最后一项与已提交的行同键：它所在的那条命令失败，前面的命令已经写入
        var batch = Enumerable.Range(0, Rows - 1).Select(static i => Keyed($"k{i}")).Append(Keyed("taken")).ToList();
        IReadOnlyList<Result> results = [];
        var outcome = await RunAsync(host, async ctx =>
        {
            results = await Indexed(ctx).AddRangeAsync(batch, ctx.CancellationToken);
            return Result.Success();
        });

        Assert.Equal(Rows, results.Count);
        Assert.All(results, static r => Assert.Equal(PersistenceErrors.UniqueKeyConflict, r.Error?.Code));
        Assert.Equal("UX_indexed_record_TeId_Co", results[0].Error!.Details!["index"]);
        // 处理器没有返回失败，工作单元也已标为失败：提交回滚并以同一错误结束，前面的命令写入的行一起回滚
        Assert.Equal(PersistenceErrors.UniqueKeyConflict, outcome.Error?.Code);
        Assert.Equal(1, await CountAsync<IndexedRecord>(host));
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.Oracle)]
    public async Task SplitTableEntity_OfThousandsOfRows_IsAddedUpdatedAndRemoved(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType);
        var records = SplitRecords();
        var ids = records.Select(static r => r.Id).ToList();

        (await RunAsync(host, async ctx => Fold(await Splits(ctx).AddRangeAsync(records, ctx.CancellationToken)))).ThrowIfFailure();
        Assert.Equal(Rows, await CountSplitAsync(host));

        (await RunAsync(host, async ctx =>
        {
            var found = await Splits(ctx).FindManyAsync(ids, ctx.CancellationToken);
            Assert.Equal(Rows, found.Count);
            foreach (var record in found)
            {
                record.Text += "-2";
            }

            return Fold(await Splits(ctx).UpdateRangeAsync(found, ctx.CancellationToken));
        })).ThrowIfFailure();
        IReadOnlyList<BulkSplitRecord> updated = [];
        (await RunAsync(host, async ctx =>
        {
            updated = await Splits(ctx).FindManyAsync(ids, ctx.CancellationToken);
            return Result.Success();
        })).ThrowIfFailure();
        Assert.Equal(ids, updated.Select(static r => r.Id));
        Assert.All(updated, static r => Assert.EndsWith("-2", r.Text, StringComparison.Ordinal));

        (await RunAsync(host, async ctx => Fold(await Splits(ctx).RemoveRangeAsync(records, ctx.CancellationToken)))).ThrowIfFailure();
        Assert.Equal(0, await CountSplitAsync(host));
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.Oracle)]
    public async Task DiffLog_CoversEveryRow_OfThousandsOfRows(DbType dbType)
    {
        var sink = new DiffLogSink();
        await using var host = await StartHostAsync(dbType, sink);
        var records = Enumerable.Range(0, Rows).Select(static i => new BulkRecord { Id = Guid.CreateVersion7(), Text = $"r{i}", Amount = i, Due = _due }).ToList();
        var ids = records.Select(static r => r.Id).ToList();
        var splits = SplitRecords();
        var splitIds = splits.Select(static r => r.Id).ToList();

        // 新增：每条事件的业务数据都是仓储给的，写后值合起来正好是每一行一次
        (await RunAsync(host, async ctx => Fold([.. await Records(ctx).AddRangeAsync(records, ctx.CancellationToken), .. await Splits(ctx).AddRangeAsync(splits, ctx.CancellationToken)]))).ThrowIfFailure();
        Assert.All(sink.Events, static e => Assert.IsType<SqlSugarDiffLogData>(e.Model.BusinessData));
        Assert.Equal(ids.Concat(splitIds).Order(), Ids(sink, DiffType.insert, static m => m.AfterData));

        // 更新：写前值与写后值各覆盖每一行一次
        sink.Clear();
        (await RunAsync(host, async ctx =>
        {
            var found = await Records(ctx).FindManyAsync(ids, ctx.CancellationToken);
            var foundSplits = await Splits(ctx).FindManyAsync(splitIds, ctx.CancellationToken);
            foreach (var record in found)
            {
                record.Text += "-2";
            }

            foreach (var record in foundSplits)
            {
                record.Text += "-2";
            }

            return Fold([.. await Records(ctx).UpdateRangeAsync(found, ctx.CancellationToken), .. await Splits(ctx).UpdateRangeAsync(foundSplits, ctx.CancellationToken)]);
        })).ThrowIfFailure();
        Assert.Equal(ids.Concat(splitIds).Order(), Ids(sink, DiffType.update, static m => m.BeforeData));
        Assert.Equal(ids.Concat(splitIds).Order(), Ids(sink, DiffType.update, static m => m.AfterData));

        // 物理删除：写前值覆盖每一行一次
        sink.Clear();
        (await RunAsync(host, async ctx => Fold(
        [
            .. await Records(ctx).RemoveRangeAsync(await Records(ctx).FindManyAsync(ids, ctx.CancellationToken), ctx.CancellationToken),
            .. await Splits(ctx).RemoveRangeAsync(splits, ctx.CancellationToken),
        ]))).ThrowIfFailure();
        Assert.Equal(ids.Concat(splitIds).Order(), Ids(sink, DiffType.delete, static m => m.BeforeData));
        Assert.Equal(0, await CountAsync<BulkRecord>(host));
        Assert.Equal(0, await CountSplitAsync(host));
    }

    /// <summary>
    /// 一半落在一月、一半落在二月的分表记录
    /// </summary>
    private static List<BulkSplitRecord> SplitRecords()
        => [.. Enumerable.Range(0, Rows).Select(static i => new BulkSplitRecord { Id = Guid.CreateVersion7(), RecordedAt = (i % 2 == 0 ? _january : _february).AddSeconds(i), Text = $"s{i}", Due = _due })];

    /// <summary>
    /// 某种操作的全部事件里，某份行数据的主键，排好序
    /// </summary>
    /// <remarks>
    /// 同一行出现两次（重复记录）或漏掉都会与期望不等
    /// </remarks>
    private static List<Guid> Ids(DiffLogSink sink, DiffType type, Func<DiffLogModel, List<DiffLogTableInfo>?> rows)
        => [.. sink.Events
            .Where(e => e.Model.DiffType == type)
            .SelectMany(e => rows(e.Model) ?? [])
            .Select(static row => Guid.Parse(row.Columns.Single(static c => string.Equals(c.ColumnName, nameof(BulkRecord.Id), StringComparison.OrdinalIgnoreCase)).Value!.ToString()!))
            .Order()];

    /// <summary>
    /// 启动宿主
    /// </summary>
    /// <remarks>
    /// 给定数据库（外部数据库没有配置时跳过）与三种实体；给了 <paramref name="sink"/> 时两种大批量实体开启差异日志、回调接到它
    /// </remarks>
    private Task<TestHost> StartHostAsync(DbType dbType, DiffLogSink? sink = null)
    {
        var configuration = Open(dbType);
        var feature = new SqlSugarPersistenceFeature((binding, config) =>
        {
            config.DbType = dbType;
            config.ConnectionString = binding.ValueOrThrow().Value;
            if (sink is not null)
            {
                config.AopEvents = new AopEvents { OnDiffLogEvent = sink.Record };
            }
        })
        {
            DiffLog = sink is null ? static _ => false : static type => type == typeof(BulkRecord) || type == typeof(BulkSplitRecord),
        };

        return TestHost.StartAsync(
            builder => builder.UseFeature(feature),
            configuration,
            static services =>
            {
                services.AddSingleton(TimeProvider.System);
                services.AddRepository<BulkRecord, Guid>();
                services.AddRepository<BulkSplitRecord, Guid>();
                services.AddRepository<IndexedRecord, Guid>();
            });
    }

    /// <summary>
    /// 建出给定类型的临时数据库，返回它的配置
    /// </summary>
    /// <remarks>
    /// 外部数据库没有配置环境变量时跳过当前用例
    /// </remarks>
    private IEnumerable<KeyValuePair<string, string?>> Open(DbType dbType)
    {
        switch (dbType)
        {
            case DbType.Sqlite:
                var sqlite = new SqliteDatabase();
                _databases.Add(sqlite);
                return sqlite.Configuration;
            case DbType.PostgreSQL:
                var postgres = PostgresTestServer.CreateDatabase();
                _databases.Add(postgres);
                return postgres.Configuration;
            case DbType.SqlServer:
                var sqlServer = SqlServerTestServer.CreateDatabase();
                _databases.Add(sqlServer);
                return sqlServer.Configuration;
            case DbType.MySql:
                var mySql = MySqlTestServer.CreateDatabase();
                _databases.Add(mySql);
                return mySql.Configuration;
            case DbType.Oracle:
                var oracle = OracleTestServer.CreateSchema();
                _databases.Add(oracle);
                return oracle.Configuration;
            default:
                throw new ArgumentOutOfRangeException(nameof(dbType), dbType, "No test database for this type.");
        }
    }

    /// <summary>
    /// 表里的行数，绕过仓储直接查
    /// </summary>
    private static async Task<int> CountAsync<TEntity>(TestHost host)
        where TEntity : class, new()
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISqlSugarClient>().Queryable<TEntity>().CountAsync();
    }

    /// <summary>
    /// 全部分表里的行数，经仓储计数
    /// </summary>
    private static async Task<long> CountSplitAsync(TestHost host)
    {
        long count = -1;
        (await RunAsync(host, async ctx =>
        {
            count = await Splits(ctx).CountAsync(EntityQuery.All<BulkSplitRecord>(), ctx.CancellationToken);
            return Result.Success();
        })).ThrowIfFailure();
        return count;
    }

    /// <summary>
    /// 大批量实体的仓储
    /// </summary>
    private static IRepository<BulkRecord, Guid> Records(InvocationContext context) => context.Services.GetRequiredService<IRepository<BulkRecord, Guid>>();

    /// <summary>
    /// 分表实体的仓储
    /// </summary>
    private static IRepository<BulkSplitRecord, Guid> Splits(InvocationContext context) => context.Services.GetRequiredService<IRepository<BulkSplitRecord, Guid>>();

    /// <summary>
    /// 有唯一索引的实体的仓储
    /// </summary>
    private static IRepository<IndexedRecord, Guid> Indexed(InvocationContext context) => context.Services.GetRequiredService<IRepository<IndexedRecord, Guid>>();

    /// <summary>
    /// 一行有唯一索引的记录
    /// </summary>
    private static IndexedRecord Keyed(string code) => new() { Id = Guid.CreateVersion7(), TenantId = "acme", Code = code, Category = "c", At = _due };

    /// <summary>
    /// 逐项结果折叠成一个：第一个失败即整体失败
    /// </summary>
    private static Result Fold(IReadOnlyList<Result> results) => results.FirstOrDefault(static r => r.IsFailure, Result.Success());

    /// <summary>
    /// 在一次完整管道调用内执行 <paramref name="action"/>，其返回值作为调用结果
    /// </summary>
    private static async Task<Result> RunAsync(TestHost host, Func<InvocationContext, ValueTask<Result>> action)
        => await host.InvokeAsync(async context => context.SetOutcome(await action(context)));
}
