// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 仓储把字符串主键当值传，不拼进语句（ADR-0100）
/// </summary>
/// <remarks>
/// SqlSugar 的 <c>In(…)</c> 与按实体删除把主键拼成只转义单引号的字面量：MySQL 缺省把反斜杠当转义符，主键能逃出引号改写语句；SQL Server 的字面量没有 <c>N</c> 前缀，汉字主键漏行
/// </remarks>
public sealed class SqlSugarTextKeyTests : SqlSugarEveryDatabaseTests
{
    /// <summary>
    /// 拼成字面量会改写语句的主键
    /// </summary>
    /// <remarks>
    /// 前两个要放在一起：前一个的反斜杠吃掉收尾的引号，后一个就成了语句的一部分。第三个单独一个就能逃出引号
    /// </remarks>
    private static readonly string[] _escaping = ["x\\", "); DELETE FROM text_key_record; -- ", "\\') OR 1=1 -- ", "') OR 1=1 -- "];

    /// <summary>
    /// 带引号、括号、反斜杠、逗号、换行与汉字的主键
    /// </summary>
    private static readonly string[] _special = ["o'k", "a\\", "\\'", "x\\'y", "b,c", "c\\d", "line\nbreak", "订单", "@xh_key_0", "x\\')", "a\\')b\\c", "me@id.com 12:id", "plain"];

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task KeysThatEscapeALiteral_TouchNothingElse(DbType dbType, bool noBackslashEscapes)
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes);
        await AddAsync(host, [Text("one"), Text("two")]);

        // 库里没有这些主键：两个一起、逐个、锁行读取都查不到，别的行也还在
        await RunAsync(host, async context =>
        {
            Assert.Empty(await Texts(context).FindManyAsync(_escaping[..2], context.CancellationToken));
            Assert.Empty(await Texts(context).FindManyAsync(_escaping, context.CancellationToken));
            Assert.Empty(await Texts(context).FindManyForUpdateAsync(_escaping, context.CancellationToken));
            foreach (var key in _escaping)
            {
                Assert.Empty(await Texts(context).FindManyAsync([key], context.CancellationToken));
            }
        });
        Assert.Equal(["one", "two"], await KeysAsync<TextKeyRecord>(host));

        // 存进去再删掉：逐个删一次，成批删一次，每次都只删到自己
        await AddAsync(host, [.. _escaping.Select(static key => Text(key))]);
        Assert.Equal(_escaping.Length + 2, (await KeysAsync<TextKeyRecord>(host)).Count);
        foreach (var key in _escaping)
        {
            await RunAsync(host, async context => context.SetOutcome(await Texts(context).RemoveAsync(Text(key), context.CancellationToken)));
        }

        Assert.Equal(["one", "two"], await KeysAsync<TextKeyRecord>(host));
        await AddAsync(host, [.. _escaping.Select(static key => Text(key))]);
        await RunAsync(host, async context => context.SetOutcome((await Texts(context).RemoveRangeAsync([.. _escaping.Select(static key => Text(key))], context.CancellationToken)).FirstFailure()));
        Assert.Equal(["one", "two"], await KeysAsync<TextKeyRecord>(host));
    }

    [Fact]
    public async Task NoBackslashEscapes_IsInEffectInsideTheUnitOfWork()
    {
        await using var host = await StartHostAsync(DbType.MySql, noBackslashEscapes: true);
        await RunAsync(host, async context =>
        {
            _ = await Texts(context).FindManyForUpdateAsync(["one"], context.CancellationToken);
            Assert.Contains("NO_BACKSLASH_ESCAPES", await context.Services.GetRequiredService<ISqlSugarClient>().Ado.GetStringAsync("SELECT @@SESSION.sql_mode"), StringComparison.Ordinal);
        });
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task SpecialCharacters_SurviveEveryBatchPath(DbType dbType, bool noBackslashEscapes)
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes);
        // 多到要分几段取，每一段里都有特殊字符
        await SurvivesEveryBatchPathAsync(host, [.. _special, .. Enumerable.Range(0, CommandBatches.MaxRows).Select(static index => $"\\'订{index:D4}")], static key => Text(key));
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task SpecialCharacters_SurviveEveryBatchPath_AcrossSplitTables(DbType dbType, bool noBackslashEscapes)
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes);
        // 一张分表都还没有：查不到，不报错
        await RunAsync(host, async context => Assert.Empty(await Splits(context).FindManyAsync(_special, context.CancellationToken)));

        // 落在六张表上：每张表各带一份参数的话，SQL Server 一次请求就超过 2100 个
        string[] keys = [.. _special, .. Enumerable.Range(0, CommandBatches.MaxRows).Select(static index => $"\\'订{index:D4}")];
        var months = keys.Select(static (key, index) => (key, index)).ToDictionary(static pair => pair.key, static pair => new DateTime(2026, 1 + (pair.index % 6), 10, 0, 0, 0, DateTimeKind.Utc));
        await SurvivesEveryBatchPathAsync(host, keys, key => new SplitTextKeyRecord { Id = key, Name = "old", RecordedAt = months[key] });
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Deletes_StillReportRowsToCallbacksAndTheDiffLog(DbType dbType, bool noBackslashEscapes)
    {
        var sink = new DiffLogSink();
        var deleting = new List<string>();
        await using var host = await StartHostAsync(
            dbType,
            noBackslashEscapes,
            events =>
            {
                events.OnDiffLogEvent = sink.Record;
                events.DataExecuting = (value, model) => Collect(deleting, value, model);
            },
            static type => type != typeof(CompositeTextKeyRecord));
        var month = new DateTime(2026, 5, 10, 0, 0, 0, DateTimeKind.Utc);
        await AddAsync(host, [.. _special.Select(static key => Text(key))]);
        await AddAsync(host, [.. _special.Select((key, index) => new SplitTextKeyRecord { Id = key, Name = "old", RecordedAt = month.AddMonths(index % 2) })]);
        sink.Clear();

        await RunAsync(host, async context => context.SetOutcome((await Texts(context).RemoveRangeAsync([.. _special.Select(static key => Text(key))], context.CancellationToken)).FirstFailure()));
        AssertReported(1);
        await RunAsync(host, async context => context.SetOutcome((await Splits(context).RemoveRangeAsync([.. _special.Select(static key => new SplitTextKeyRecord { Id = key })], context.CancellationToken)).FirstFailure()));
        AssertReported(2);
        Assert.Empty(await KeysAsync<TextKeyRecord>(host));
        Assert.Empty(await KeysAsync<SplitTextKeyRecord>(host));

        // 每张表一条日志，写前值正好是删掉的行；回调也拿到同样的行
        void AssertReported(int tables)
        {
            Assert.Equal(tables, sink.Events.Count);
            Assert.All(sink.Events, static e => Assert.Equal(DiffType.delete, e.Model.DiffType));
            var logged = sink.Events.SelectMany(static e => e.Model.BeforeData).Select(static row => row.Columns.Single(static column => column.IsPrimaryKey).Value.ToString()!);
            Assert.Equal(_special.Order(StringComparer.Ordinal), logged.Order(StringComparer.Ordinal));
            Assert.Equal(_special.Order(StringComparer.Ordinal), deleting.Order(StringComparer.Ordinal));
            sink.Clear();
            deleting.Clear();
        }
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task CompositeKeysWithText_DeleteOnlyTheirOwnRow(DbType dbType, bool noBackslashEscapes)
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes);
        string[] scopes = [.. _special, "' OR 1=1 -- ", "\\' OR 1=1 -- "];
        var rows = scopes.Select(static scope => new CompositeTextKeyRecord { Id = Guid.CreateVersion7(), Scope = scope }).ToList();
        foreach (var row in rows)
        {
            await RunAsync(host, async context => context.SetOutcome(await Composites(context).AddAsync(row, context.CancellationToken)));
        }

        // 逐个删：每次只少一行
        for (var index = 0; index < rows.Count; index++)
        {
            await RunAsync(host, async context => context.SetOutcome(await Composites(context).RemoveAsync(rows[index], context.CancellationToken)));
            await RunAsync(host, async context => Assert.Equal(rows.Count - index - 1, await Composites(context).CountAsync(EntityQuery.All<CompositeTextKeyRecord>(), context.CancellationToken)));
        }
    }

    [Theory]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task KeysInsertedByOthersMeanwhile_AreReportedAsDuplicates(DbType dbType)
    {
        // 标识核对过之后、写入之前，另一个连接先写进同样主键的一行
        SqlSugarClient? other = null;
        string? contested = null;
        await using var host = await StartHostAsync(dbType, noBackslashEscapes: false, events => events.OnLogExecuting = (sql, _) =>
        {
            if (contested is { } key && other is not null && sql.Contains("INSERT", StringComparison.OrdinalIgnoreCase) && sql.Contains("text_key_record", StringComparison.OrdinalIgnoreCase))
            {
                contested = null;
                other.Insertable(Text(key)).ExecuteCommand();
            }
        });
        await using var scope = host.Services.CreateAsyncScope();
        using var client = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>().CopyNew();
        other = client;

        foreach (var key in _special)
        {
            contested = key;
            var result = await host.InvokeAsync(async context =>
            {
                var results = await Texts(context).AddRangeAsync([Text($"{key}-1"), Text(key)], context.CancellationToken);
                Assert.All(results, result => Assert.Equal((PersistenceErrors.Duplicate, key), (result.Error?.Code, result.Error?.Details?["id"])));
            });
            Assert.Equal(PersistenceErrors.Duplicate, result.Error?.Code);
        }

        Assert.Equal(_special.Order(StringComparer.Ordinal), await KeysAsync<TextKeyRecord>(host));
    }

    /// <summary>
    /// 批量读写的每条路径都认得这些主键
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="host">测试宿主</param>
    /// <param name="keys">主键</param>
    /// <param name="create">按主键建一行</param>
    private static async Task SurvivesEveryBatchPathAsync<TEntity>(TestHost host, string[] keys, Func<string, TEntity> create)
        where TEntity : class, IEntity<string>
    {
        await AddAsync(host, [.. keys.Select(create)]);
        var ordered = keys.Order(StringComparer.Ordinal).ToList();
        Assert.Equal(ordered, await KeysAsync<TEntity>(host));

        // 读取与锁行读取：行数不多不少，按入参的次序
        await RunAsync(host, async context => Assert.Equal(keys, (await Rows<TEntity>(context).FindManyAsync(keys, context.CancellationToken)).Select(static row => row.Id)));
        // 锁行读取之后在同一工作单元里批量更新
        await RunAsync(host, async context =>
        {
            var locked = await Rows<TEntity>(context).FindManyForUpdateAsync(keys, context.CancellationToken);
            Assert.Equal(keys, locked.Select(static row => row.Id));
            Rename(locked, "new");
            context.SetOutcome((await Rows<TEntity>(context).UpdateRangeAsync(locked, context.CancellationToken)).FirstFailure());
        });
        await RunAsync(host, async context => Assert.All(await Rows<TEntity>(context).FindManyAsync(keys, context.CancellationToken), static row => Assert.Equal("new", Name(row))));

        // 再加一次：写入之前就按主键认出来
        await RunAsync(host, async context => Assert.All(await Rows<TEntity>(context).AddRangeAsync([.. keys.Select(create)], context.CancellationToken), static result => Assert.Equal(PersistenceErrors.Duplicate, result.Error?.Code)));

        // 单个删除与成批删除
        await RunAsync(host, async context => context.SetOutcome(await Rows<TEntity>(context).RemoveAsync(create(keys[0]), context.CancellationToken)));
        Assert.Equal(ordered.Where(key => key != keys[0]), await KeysAsync<TEntity>(host));
        await RunAsync(host, async context => context.SetOutcome((await Rows<TEntity>(context).RemoveRangeAsync([.. keys.Skip(1).Select(create)], context.CancellationToken)).FirstFailure()));
        Assert.Empty(await KeysAsync<TEntity>(host));
    }

    /// <summary>
    /// 改掉各行的名字
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="rows">要改的行</param>
    /// <param name="name">新的名字</param>
    private static void Rename<TEntity>(IReadOnlyList<TEntity> rows, string name)
    {
        foreach (var row in rows)
        {
            switch (row)
            {
                case TextKeyRecord text:
                    text.Name = name;
                    break;
                case SplitTextKeyRecord split:
                    split.Name = name;
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>
    /// 一行的名字
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="row">行</param>
    /// <returns>名字</returns>
    private static string? Name<TEntity>(TEntity row) => row switch
    {
        TextKeyRecord text => text.Name,
        SplitTextKeyRecord split => split.Name,
        _ => null,
    };

    /// <summary>
    /// 收集按实体删除的回调拿到的主键
    /// </summary>
    /// <param name="keys">收集到哪里</param>
    /// <param name="value">回调给的行，可能是单个实体或列表</param>
    /// <param name="model">回调的上下文</param>
    private static void Collect(List<string> keys, object value, DataFilterModel model)
    {
        if (model.OperationType != DataFilterType.DeleteByObject)
        {
            return;
        }

        keys.AddRange(value is System.Collections.IEnumerable rows ? rows.Cast<IEntity<string>>().Select(static row => row.Id) : [((IEntity<string>)value).Id]);
    }

    /// <summary>
    /// 一行还没有写入的记录
    /// </summary>
    /// <param name="key">主键</param>
    /// <returns>记录</returns>
    private static TextKeyRecord Text(string key) => new() { Id = key, Name = "old" };

    /// <summary>
    /// 成批写入
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="host">测试宿主</param>
    /// <param name="rows">要写的行</param>
    private static async Task AddAsync<TEntity>(TestHost host, IReadOnlyList<TEntity> rows)
        where TEntity : class, IEntity<string>
        => await RunAsync(host, async context => context.SetOutcome((await Rows<TEntity>(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));

    /// <summary>
    /// 库里现有的主键，按序数排序
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="host">测试宿主</param>
    /// <returns>主键</returns>
    private static async Task<IReadOnlyList<string>> KeysAsync<TEntity>(TestHost host)
        where TEntity : class, IEntity<string>
    {
        IReadOnlyList<TEntity> rows = [];
        await RunAsync(host, async context => rows = await Rows<TEntity>(context).ListAllAsync(EntityQuery.All<TEntity>(), context.CancellationToken));
        return [.. rows.Select(static row => row.Id).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// 启动登记了三种文本主键实体的宿主
    /// </summary>
    /// <param name="dbType">数据库类型</param>
    /// <param name="noBackslashEscapes">MySQL 的会话是否开 <c>NO_BACKSLASH_ESCAPES</c></param>
    /// <param name="configure">登记 SqlSugar 的回调</param>
    /// <param name="diffLog">哪些实体开差异日志</param>
    /// <returns>已启动的宿主</returns>
    private Task<TestHost> StartHostAsync(DbType dbType, bool noBackslashEscapes, Action<AopEvents>? configure = null, Func<Type, bool>? diffLog = null)
        => StartHostAsync(
            dbType,
            noBackslashEscapes,
            static services =>
            {
                services.AddRepository<TextKeyRecord, string>();
                services.AddRepository<SplitTextKeyRecord, string>();
                services.AddRepository<CompositeTextKeyRecord, Guid>();
            },
            configure,
            diffLog);

    /// <summary>
    /// 字符串主键实体的仓储
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TEntity, string> Rows<TEntity>(InvocationContext context)
        where TEntity : class, IEntity<string>
        => context.Services.GetRequiredService<IRepository<TEntity, string>>();

    /// <summary>
    /// 不分表的实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TextKeyRecord, string> Texts(InvocationContext context) => Rows<TextKeyRecord>(context);

    /// <summary>
    /// 分表实体的仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<SplitTextKeyRecord, string> Splits(InvocationContext context) => Rows<SplitTextKeyRecord>(context);

    /// <summary>
    /// 两列主键的实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<CompositeTextKeyRecord, Guid> Composites(InvocationContext context) => context.Services.GetRequiredService<IRepository<CompositeTextKeyRecord, Guid>>();
}
