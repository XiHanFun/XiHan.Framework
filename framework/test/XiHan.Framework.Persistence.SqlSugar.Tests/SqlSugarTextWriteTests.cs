// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 仓储写入的文本按参数传，存进去什么就读出什么（ADR-0100）
/// </summary>
/// <remarks>
/// SqlSugar 的多行写入与按列表更新把文本拼成字面量，有几种文本会被悄悄改掉：同时有单引号、右括号与 <c>\'</c> 的多一个反斜杠；Oracle 上含参数名的（如邮箱）被当成参数改写，含 <c>{SugarSeq:=}</c> 的直接成了语句的一部分
/// </remarks>
public sealed partial class SqlSugarTextWriteTests : SqlSugarEveryDatabaseTests
{
    /// <summary>
    /// 每段文本里都带着的记号，语句里不应该出现
    /// </summary>
    private const string Marker = "needle";

    /// <summary>
    /// 拼成字面量容易走样的文本
    /// </summary>
    private static readonly string[] _texts =
    [
        "plain", "o'k", "a\\", "x\\')", "a\\')b\\c", "it's (a) \\'quoted\\' path C:\\temp", "'); DELETE FROM text_value_record; -- ",
        "订单", "🙂", "line\r\nbreak", "tab\t", "a;b", "@xh_text_0", ":xh_text_0", "bob@text.com 12:text", "@Id", "${0}", "{0}", "{SugarSeq:=}'pwned'",
    ];

    /// <summary>
    /// 长文本
    /// </summary>
    /// <remarks>
    /// SqlSugar 在 Oracle 上另行处理长于 1000 的文本，数据库按 4000 分界，几种长度各一份
    /// </remarks>
    private static readonly string[] _longTexts =
    [
        $"x\\'){new string('长', 990)}", $"x\\'){new string('长', 1200)}", $"x\\'){new string('长', 3990)}", $"x\\'){new string('长', 5000)}", $"{{SugarSeq:=}}'{new string('p', 1200)}'", $"{{SugarSeq:=}}'{new string('长', 5000)}'",
    ];

    /// <summary>
    /// 两段 ASCII 文本
    /// </summary>
    private static readonly string[] _ansi = ["one", "two"];

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task EveryKindOfTextColumn_IsStoredAsIs(DbType dbType, bool noBackslashEscapes)
    {
        await using var host = await StartValuesAsync(dbType, noBackslashEscapes);
        List<TextValueRecord> rows = [.. _texts.Select(Value), .. _longTexts.Select(Value)];

        // 多行新增
        await RunAsync(host, async context => context.SetOutcome((await Values(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync(host, rows);

        // 多行更新：每行换成下一行的文本
        Rotate(rows);
        await RunAsync(host, async context => context.SetOutcome((await Values(context).UpdateRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync(host, rows);

        // 只有一行的列表：更新照样走多行的语句
        Rotate(rows);
        foreach (var row in rows)
        {
            await RunAsync(host, async context => context.SetOutcome((await Values(context).UpdateRangeAsync([row], context.CancellationToken)).FirstFailure()));
        }

        await AssertStoredAsync(host, rows);

        // 软删除把整行写回，文本不变
        await RunAsync(host, async context => context.SetOutcome((await Values(context).RemoveRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync(host, rows, deleted: true);
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task SplitTableText_IsStoredAsIs_WhetherWrittenAloneOrTogether(DbType dbType, bool noBackslashEscapes)
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes, static services => services.AddRepository<SplitTextKeyRecord, string>());
        var month = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        // 单数行落在另一张表
        var rows = _texts.Select((text, index) => new SplitTextKeyRecord { Id = text, Name = text, RecordedAt = month.AddMonths(index % 2) }).ToList();

        await RunAsync(host, async context => context.SetOutcome((await Splits(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertNamesAsync();
        Rename();
        await RunAsync(host, async context => context.SetOutcome((await Splits(context).UpdateRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertNamesAsync();

        // 逐行更新：SqlSugar 在每张分表上总是按列表更新
        Rename();
        foreach (var row in rows)
        {
            await RunAsync(host, async context => context.SetOutcome(await Splits(context).UpdateAsync(row, context.CancellationToken)));
        }

        await AssertNamesAsync();

        // 每行的名字换成下一行的
        void Rename()
        {
            var first = rows[0].Name;
            for (var index = 0; index < rows.Count; index++)
            {
                rows[index].Name = index + 1 < rows.Count ? rows[index + 1].Name : first;
            }
        }

        // 库里的主键与名字同内存里的一一对应
        async Task AssertNamesAsync() => await RunAsync(host, async context =>
        {
            var stored = await Splits(context).ListAllAsync(EntityQuery.All<SplitTextKeyRecord>(), context.CancellationToken);
            Assert.Equal(rows.OrderBy(static row => row.Id, StringComparer.Ordinal).Select(static row => (row.Id, row.Name)), stored.OrderBy(static row => row.Id, StringComparer.Ordinal).Select(static row => (row.Id, row.Name)));
        });
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Statements_NeverContainTheText(DbType dbType, bool noBackslashEscapes)
    {
        var statements = new List<string>();
        var recording = false;
        await using var host = await StartHostAsync(
            dbType,
            noBackslashEscapes,
            static services =>
            {
                services.AddRepository<TextValueRecord, Guid>();
                services.AddRepository<TextKeyRecord, string>();
                services.AddRepository<SplitTextKeyRecord, string>();
            },
            events =>
            {
                events.OnLogExecuting = (sql, _) =>
                {
                    if (recording)
                    {
                        statements.Add(sql);
                    }
                };
                events.OnDiffLogEvent = static _ => { };
            },
            static type => type == typeof(TextKeyRecord));
        var month = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        var values = Enumerable.Range(0, 3).Select(static index => Value($"{Marker}{index}")).ToList();
        // 主键以空白开头的更新走另一条语句
        var keys = Enumerable.Range(0, 4).Select(static index => new TextKeyRecord { Id = $"{(index > 1 ? " " : null)}{Marker}{index}", Name = $"{Marker}{index}" }).ToList();
        var splits = Enumerable.Range(0, 4).Select(index => new SplitTextKeyRecord { Id = $"{(index > 1 ? " " : null)}{Marker}{index}", Name = $"{Marker}{index}", RecordedAt = month.AddMonths(index % 2) }).ToList();

        recording = true;
        await WriteAsync<TextValueRecord, Guid>(values);
        // 开了差异日志的实体走另一个入口
        await WriteAsync<TextKeyRecord, string>(keys);
        await WriteAsync<SplitTextKeyRecord, string>(splits);
        recording = false;

        Assert.Contains(statements, static sql => InsertStatement().IsMatch(sql));
        Assert.Contains(statements, static sql => UpdateStatement().IsMatch(sql));
        Assert.DoesNotContain(statements, static sql => sql.Contains(Marker, StringComparison.OrdinalIgnoreCase));

        // 新增、更新与删除，更新另有一行的列表与单个实体两种
        async Task WriteAsync<TEntity, TKey>(IReadOnlyList<TEntity> rows)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull, IEquatable<TKey>
        {
            await RunAsync(host, async context =>
            {
                var repository = Rows<TEntity, TKey>(context);
                context.SetOutcome(((Result[])
                [
                    .. await repository.AddRangeAsync(rows, context.CancellationToken),
                    .. await repository.UpdateRangeAsync(rows, context.CancellationToken),
                    .. await repository.UpdateRangeAsync([rows[0]], context.CancellationToken),
                    await repository.UpdateAsync(rows[1], context.CancellationToken),
                    .. await repository.RemoveRangeAsync(rows, context.CancellationToken),
                ]).FirstFailure());
            });
        }

        // 实体的仓储
        static IRepository<TEntity, TKey> Rows<TEntity, TKey>(InvocationContext context)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull, IEquatable<TKey>
            => context.Services.GetRequiredService<IRepository<TEntity, TKey>>();
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task DiffLog_ReportsTheTextAsIs(DbType dbType, bool noBackslashEscapes)
    {
        var sink = new DiffLogSink();
        await using var host = await StartHostAsync(
            dbType,
            noBackslashEscapes,
            static services =>
            {
                services.AddRepository<TextKeyRecord, string>();
                services.AddRepository<SplitTextKeyRecord, string>();
            },
            events => events.OnDiffLogEvent = sink.Record,
            static _ => true);
        var month = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        // 前两个只差开头的空白：SqlSugar 按主键查写前写后的行时裁掉两头的空白，找到的会是另一行
        string[] texts = ["lead", " lead", "trail ", "\t", "　全角　", "null", "[null]", " null ", .. _texts];
        var keys = texts.Select(static text => new TextKeyRecord { Id = text, Name = "old" }).ToList();
        var splits = texts.Select((text, index) => new SplitTextKeyRecord { Id = text, Name = "old", RecordedAt = month.AddMonths(index % 2) }).ToList();

        await RunAsync(host, async context => context.SetOutcome((await Keys(context).AddRangeAsync(keys, context.CancellationToken)).FirstFailure()));
        await RunAsync(host, async context => context.SetOutcome((await Splits(context).AddRangeAsync(splits, context.CancellationToken)).FirstFailure()));
        sink.Clear();
        keys.ForEach(static row => row.Name = row.Id);
        splits.ForEach(static row => row.Name = row.Id);

        await RunAsync(host, async context => context.SetOutcome((await Keys(context).UpdateRangeAsync(keys, context.CancellationToken)).FirstFailure()));
        AssertReported();
        await RunAsync(host, async context => context.SetOutcome((await Splits(context).UpdateRangeAsync(splits, context.CancellationToken)).FirstFailure()));
        AssertReported();

        // 逐个更新：每次一条日志，正好是这一行
        for (var index = 0; index < texts.Length; index++)
        {
            (keys[index].Name, splits[index].Name) = ("one", "one");
            await RunAsync(host, async context => context.SetOutcome(await Keys(context).UpdateAsync(keys[index], context.CancellationToken)));
            AssertSingle(texts[index]);
            await RunAsync(host, async context => context.SetOutcome(await Splits(context).UpdateAsync(splits[index], context.CancellationToken)));
            AssertSingle(texts[index]);
        }

        // 只有一条日志，写前写后都是这一行
        void AssertSingle(string text)
        {
            Assert.Single(sink.Events);
            Assert.Equal([(text, text)], Rows(static model => model.BeforeData));
            Assert.Equal([(text, "one")], Rows(static model => model.AfterData));
            sink.Clear();
        }

        // 写前值是旧名字，写后值与主键一致，每行一次
        void AssertReported()
        {
            var expected = texts.Order(StringComparer.Ordinal).ToList();
            // 每条日志的写前值与写后值是同样的行
            Assert.All(sink.Events, static e => Assert.Equal(Ids(e.Model.BeforeData), Ids(e.Model.AfterData)));
            Assert.Equal(expected, Rows(static model => model.BeforeData).Select(static row => row.Id));
            Assert.All(Rows(static model => model.BeforeData), static row => Assert.Equal("old", row.Name));
            Assert.Equal(expected.Select(static text => (text, text)), Rows(static model => model.AfterData));
            sink.Clear();
        }

        // 日志里各行的主键与名字，按主键排序
        List<(string Id, string Name)> Rows(Func<DiffLogModel, List<DiffLogTableInfo>> data) =>
        [
            .. sink.Events
                .SelectMany(e => data(e.Model))
                .Select(static row => (Id: Column(row, nameof(TextKeyRecord.Id)), Name: Column(row, nameof(TextKeyRecord.Name))))
                .OrderBy(static row => row.Id, StringComparer.Ordinal),
        ];

        // 日志里各行的主键，按序数排序
        static List<string> Ids(List<DiffLogTableInfo> rows) => [.. rows.Select(static row => Column(row, nameof(TextKeyRecord.Id))).Order(StringComparer.Ordinal)];

        // 一行里某一列的值
        static string Column(DiffLogTableInfo row, string name) => row.Columns.Single(column => string.Equals(column.ColumnName, name, StringComparison.OrdinalIgnoreCase)).Value.ToString()!;
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task HundredsOfRows_FitTheParameterLimit(DbType dbType, bool noBackslashEscapes)
    {
        await using var host = await StartValuesAsync(dbType, noBackslashEscapes);
        // 每列都是文本：一段写满时参数最多
        var rows = Enumerable.Range(0, CommandBatches.MaxRows + 100).Select(static index => Value($"x\\')${{0}}{index}")).ToList();

        await RunAsync(host, async context => context.SetOutcome((await Values(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync(host, rows);
        Rotate(rows);
        await RunAsync(host, async context => context.SetOutcome((await Values(context).UpdateRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync(host, rows);
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task NullCharacter_IsStoredAsIs(DbType dbType, bool noBackslashEscapes)
    {
        // PostgreSQL 的文本不能有空字符，写入本来就报错
        Assert.SkipWhen(dbType == DbType.PostgreSQL, "PostgreSQL text cannot contain the null character.");
        await using var host = await StartValuesAsync(dbType, noBackslashEscapes);
        List<TextValueRecord> rows = [Value("a\0b"), Value("x\\')\0")];

        await RunAsync(host, async context => context.SetOutcome((await Values(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync(host, rows);
        Rotate(rows);
        await RunAsync(host, async context => context.SetOutcome((await Values(context).UpdateRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertStoredAsync(host, rows);
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task WritesFromCallbacks_AreLeftToSqlSugar(DbType dbType, bool noBackslashEscapes)
    {
        // 仓储写入的过程里，应用在回调里用同一个库写自己的一行：主键是文本，按单个实体更新
        SqlSugarClient? other = null;
        await using var host = await StartHostAsync(
            dbType,
            noBackslashEscapes,
            static services => services.AddRepository<TextKeyRecord, string>(),
            events => events.OnLogExecuting = (sql, _) =>
            {
                if (other is { } client && UpdateStatement().IsMatch(sql))
                {
                    other = null;
                    var updated = client.Updateable(new TextKeyRecord { Id = "own", Name = "x\\')" });
                    // 只看拼出来的语句：另一个连接在 SQLite 上写不进去
                    Assert.Equal(["ID", "NAME"], updated.ToSql().Value.Select(static parameter => parameter.ParameterName.TrimStart('@', ':').ToUpperInvariant()).Order(StringComparer.Ordinal));
                    other = client;
                }
            });
        await using var scope = host.Services.CreateAsyncScope();
        using var client = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>().CopyNew();
        List<TextKeyRecord> rows = [new() { Id = "a", Name = "old" }, new() { Id = "b", Name = "old" }];
        await RunAsync(host, async context => context.SetOutcome((await Keys(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));

        other = client;
        await RunAsync(host, async context => context.SetOutcome((await Keys(context).UpdateRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        Assert.Same(client, other);
    }

    [Fact]
    public async Task PostgreSqlColumnsOfOtherTypes_StillAcceptText()
    {
        await using var host = await StartHostAsync(DbType.PostgreSQL, noBackslashEscapes: false, static services => services.AddRepository<TypedTextRecord, Guid>());
        var rows = Enumerable.Range(0, 3).Select(static index => new TypedTextRecord { Id = Guid.CreateVersion7(), Payload = $$"""{"n": {{index}}}""", Reference = Guid.CreateVersion7().ToString() }).ToList();

        await RunAsync(host, async context => context.SetOutcome((await Typed(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertTypedAsync();
        foreach (var row in rows)
        {
            row.Payload = """{"n": "x\\')"}""";
            row.Reference = Guid.CreateVersion7().ToString();
        }

        await RunAsync(host, async context => context.SetOutcome((await Typed(context).UpdateRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        await AssertTypedAsync();

        // 库里的值同内存里的一样
        async Task AssertTypedAsync() => await RunAsync(host, async context =>
        {
            var stored = await Typed(context).FindManyAsync([.. rows.Select(static row => row.Id)], context.CancellationToken);
            Assert.Equal(rows.Select(static row => (row.Payload, row.Reference)), stored.Select(static row => (row.Payload, row.Reference)));
        });
    }

    [Fact]
    public async Task SqlServerAnsiColumns_GetAnsiParameters()
    {
        // 非 Unicode 列按 Unicode 参数比较或写入，SQL Server 要逐行转换
        var ansi = new List<string>();
        await using var host = await StartHostAsync(
            DbType.SqlServer,
            noBackslashEscapes: false,
            static services => services.AddRepository<TextValueRecord, Guid>(),
            events => events.OnLogExecuting = (_, parameters) => ansi.AddRange(parameters.Where(static parameter => parameter.DbType == System.Data.DbType.AnsiString).Select(static parameter => (string)parameter.Value)));
        var rows = _ansi.Select(Value).ToList();

        await RunAsync(host, async context => context.SetOutcome((await Values(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        Assert.Equal(_ansi.Select(static text => $"x{text}"), ansi);
        ansi.Clear();
        await RunAsync(host, async context => context.SetOutcome((await Values(context).UpdateRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        Assert.Equal(_ansi.Select(static text => $"x{text}"), ansi);
    }

    /// <summary>
    /// 新增语句
    /// </summary>
    /// <returns>匹配用的正则</returns>
    [GeneratedRegex(@"\bINSERT\b", RegexOptions.IgnoreCase)]
    private static partial Regex InsertStatement();

    /// <summary>
    /// 更新语句
    /// </summary>
    /// <returns>匹配用的正则</returns>
    [GeneratedRegex(@"\bUPDATE\b[\s\S]*\bSET\b", RegexOptions.IgnoreCase)]
    private static partial Regex UpdateStatement();

    /// <summary>
    /// 启动只登记了 <see cref="TextValueRecord"/> 的宿主
    /// </summary>
    /// <param name="dbType">数据库类型</param>
    /// <param name="noBackslashEscapes">MySQL 的会话是否开 <c>NO_BACKSLASH_ESCAPES</c></param>
    /// <returns>已启动的宿主</returns>
    private Task<TestHost> StartValuesAsync(DbType dbType, bool noBackslashEscapes)
        => StartHostAsync(dbType, noBackslashEscapes, static services => services.AddRepository<TextValueRecord, Guid>());

    /// <summary>
    /// 每一列都放同一段文本的记录
    /// </summary>
    /// <param name="text">文本</param>
    /// <returns>还没有写入的记录</returns>
    private static TextValueRecord Value(string text) => Fill(new TextValueRecord { Id = Guid.CreateVersion7() }, text);

    /// <summary>
    /// 把一段文本放进记录的每一列
    /// </summary>
    /// <remarks>
    /// 定长列只取装得下的前一段，非 Unicode 列只取 ASCII 字符
    /// </remarks>
    /// <param name="row">记录</param>
    /// <param name="text">文本</param>
    /// <returns>传入的同一条记录</returns>
    private static TextValueRecord Fill(TextValueRecord row, string text)
    {
        row.Body = text;
        row.Text = text.Length > 200 ? text[..200] : text;
        // 开头垫一个字母：全是汉字的文本筛完是空串，Oracle 把空串当成空值
        row.Ansi = string.Concat(row.Text[..Math.Min(row.Text.Length, 199)].Where(char.IsAscii).Prepend('x'));
        row.Note = new TextValueNote { Text = text };
        return row;
    }

    /// <summary>
    /// 每行换成下一行的文本
    /// </summary>
    /// <param name="rows">记录</param>
    private static void Rotate(List<TextValueRecord> rows)
    {
        var texts = rows.Select(static row => row.Body!).ToList();
        for (var index = 0; index < rows.Count; index++)
        {
            Fill(rows[index], texts[(index + 1) % texts.Count]);
        }
    }

    /// <summary>
    /// 库里每一行的每一列都与内存里的一样
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="rows">应该存在的记录</param>
    /// <param name="deleted">是否已软删除</param>
    private static async Task AssertStoredAsync(TestHost host, List<TextValueRecord> rows, bool deleted = false) => await RunAsync(host, async context =>
    {
        var stored = (await Values(context).ListAllAsync(new EntityQuery<TextValueRecord> { IncludeDeleted = deleted }, context.CancellationToken)).ToDictionary(static row => row.Id);
        Assert.Equal(rows.Count, stored.Count);
        Assert.All(rows, expected =>
        {
            var actual = stored[expected.Id];
            Assert.Equal((expected.Text, expected.Body, expected.Ansi, expected.Note.Text, deleted), (actual.Text, actual.Body, actual.Ansi, actual.Note.Text, actual.IsDeleted));
        });
    });

    /// <summary>
    /// 各种文本列的实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TextValueRecord, Guid> Values(InvocationContext context) => context.Services.GetRequiredService<IRepository<TextValueRecord, Guid>>();

    /// <summary>
    /// 文本主键的实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TextKeyRecord, string> Keys(InvocationContext context) => context.Services.GetRequiredService<IRepository<TextKeyRecord, string>>();

    /// <summary>
    /// 分表实体的仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<SplitTextKeyRecord, string> Splits(InvocationContext context) => context.Services.GetRequiredService<IRepository<SplitTextKeyRecord, string>>();

    /// <summary>
    /// PostgreSQL 非文本列的实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TypedTextRecord, Guid> Typed(InvocationContext context) => context.Services.GetRequiredService<IRepository<TypedTextRecord, Guid>>();
}
