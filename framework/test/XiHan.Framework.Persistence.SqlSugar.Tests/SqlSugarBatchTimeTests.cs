// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 成批写入的 <see cref="DateTime"/> 与逐个写入的一样，原样存下
/// </summary>
/// <remarks>
/// SqlSugar 把成批写入的时间拼成字面量：SQLite、MySQL、SQL Server 上只留到毫秒，SQLite 上整秒的多出 <c>.000</c>、按相等查不到，除 PostgreSQL 外早于 1900 年的都改成 1900-01-01
/// </remarks>
public sealed class SqlSugarBatchTimeTests : SqlSugarEveryDatabaseTests
{
    /// <summary>
    /// 要原样存下的时间：带微秒、整秒、末位是零的毫秒、很早的日期
    /// </summary>
    private static readonly List<DateTime> _times =
    [
        At("2026-03-10T01:02:03.123456"),
        At("2026-03-10T01:02:04"),
        At("2026-03-10T01:02:05.500"),
        At("1890-05-06T07:08:09.000001"),
    ];

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task TimesWrittenTogether_AreStoredAsIs(DbType dbType, bool noBackslashEscapes)
        => await StoredAsIsAsync<WallClockRecord>(dbType, noBackslashEscapes, _times);

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task TimesUnderTheDiffLog_AreStoredAsIs(DbType dbType, bool noBackslashEscapes)
        => await StoredAsIsAsync<WallClockRecord>(dbType, noBackslashEscapes, _times, static _ => true);

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task TimesInSplitTables_AreStoredAsIs(DbType dbType, bool noBackslashEscapes)
        => await StoredAsIsAsync<SplitWallClockRecord>(dbType, noBackslashEscapes, [_times[0], _times[1].AddMonths(1), _times[2]]);

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task UnsetTime_IsStoredAsTheEarliestDateOfSqlSugar(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes: false, static services => services.AddRepository<WallClockRecord, Guid>());
        // 没有赋过值的时间与正常的混在一批里
        List<WallClockRecord> rows = [new() { Id = Guid.CreateVersion7() }, new() { Id = Guid.CreateVersion7(), RecordedAt = _times[0] }];
        await RunAsync(host, async context => context.SetOutcome((await Rows<WallClockRecord>(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertUnsetAsync();

        await RunAsync(host, async context => context.SetOutcome((await Rows<WallClockRecord>(context).UpdateRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertUnsetAsync();

        async Task AssertUnsetAsync() => await RunAsync(host, async context =>
            Assert.Equal([At("1900-01-01"), _times[0]], (await Rows<WallClockRecord>(context).FindManyAsync(rows.ConvertAll(static row => row.Id), context.CancellationToken)).Select(static row => row.RecordedAt)));
    }

    [Fact]
    public async Task DisableMillisecond_StillDropsTheFraction()
    {
        using var database = Keep(new SqliteDatabase());
        using var client = new SqlSugarClient(SqlSugarConventions.Apply(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = database.ConnectionString,
            IsAutoCloseConnection = true,
            MoreSettings = new ConnMoreSettings { DisableMillisecond = true },
        }));
        SqlSugarConventions.InitTables(client, typeof(WallClockRecord));
        List<WallClockRecord> rows = [new() { Id = Guid.CreateVersion7(), RecordedAt = _times[0] }, new() { Id = Guid.CreateVersion7(), RecordedAt = _times[2] }];

        await TextParameters.WriteAsync(rows, () => client.InsertableByObject(rows).ExecuteCommandAsync());

        Assert.Equal([At("2026-03-10T01:02:03"), At("2026-03-10T01:02:05")], (await client.Queryable<WallClockRecord>().OrderBy(static row => row.RecordedAt).ToListAsync(TestContext.Current.CancellationToken)).Select(static row => row.RecordedAt));
    }

    /// <summary>
    /// 成批新增、成批更新的时间都原样存下，也都能按原值查到
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="dbType">数据库类型</param>
    /// <param name="noBackslashEscapes">MySQL 的会话是否开 <c>NO_BACKSLASH_ESCAPES</c></param>
    /// <param name="times">要写入的时间，一行一个</param>
    /// <param name="diffLog">哪些实体开差异日志</param>
    private async Task StoredAsIsAsync<TEntity>(DbType dbType, bool noBackslashEscapes, List<DateTime> times, Func<Type, bool>? diffLog = null)
        where TEntity : class, IWallClockRecord, new()
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes, static services => services.AddRepository<TEntity, Guid>(), static events => events.OnDiffLogEvent = static _ => { }, diffLog);
        // 可空的时间隔一行留空：同一列里值与空混在一起
        var rows = times.Select((time, index) => new TEntity { Id = Guid.CreateVersion7(), RecordedAt = time, ClosedAt = index % 2 == 1 ? null : time }).ToList();
        await RunAsync(host, async context => context.SetOutcome((await Rows<TEntity>(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync();

        // 时间没有变：整行写回去，库里原有的微秒不能丢
        await RunAsync(host, async context => context.SetOutcome((await Rows<TEntity>(context).UpdateRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync();

        // 可空的时间有值的清空、空的填上；只有一行的列表也算成批
        rows.ForEach(static row => row.ClosedAt = row.ClosedAt is null ? row.RecordedAt : null);
        await RunAsync(host, async context => context.SetOutcome((await Rows<TEntity>(context).UpdateRangeAsync(rows[1..], context.CancellationToken)).FirstFailure()));
        await RunAsync(host, async context => context.SetOutcome((await Rows<TEntity>(context).UpdateRangeAsync(rows[..1], context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync();

        // 逐个更新：分表时 SqlSugar 同样拼字面量
        rows.ForEach(static row => row.ClosedAt = row.RecordedAt.AddMicroseconds(1));
        foreach (var row in rows)
        {
            await RunAsync(host, async context => context.SetOutcome(await Rows<TEntity>(context).UpdateAsync(row, context.CancellationToken)));
        }

        await AssertStoredAsync();

        async Task AssertStoredAsync() => await RunAsync(host, async context =>
        {
            var stored = await Rows<TEntity>(context).FindManyAsync(rows.ConvertAll(static row => row.Id), context.CancellationToken);
            Assert.Equal(rows.Select(static row => (row.RecordedAt, row.ClosedAt)), stored.Select(static row => (row.RecordedAt, row.ClosedAt)));
            foreach (var row in rows)
            {
                var recordedAt = row.RecordedAt;
                Assert.Equal(row.Id, Assert.Single(await Rows<TEntity>(context).ListAllAsync(EntityQuery.All<TEntity>().Where(new Specification<TEntity>(entity => entity.RecordedAt == recordedAt)), context.CancellationToken)).Id);
            }
        });
    }

    /// <summary>
    /// 解析时间，不带时区
    /// </summary>
    /// <param name="text">ISO 8601 的时间</param>
    /// <returns><see cref="DateTimeKind.Unspecified"/> 的时间</returns>
    private static DateTime At(string text) => DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// 取调用作用域内的仓储
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TEntity, Guid> Rows<TEntity>(InvocationContext context)
        where TEntity : class, IWallClockRecord
        => context.Services.GetRequiredService<IRepository<TEntity, Guid>>();
}
