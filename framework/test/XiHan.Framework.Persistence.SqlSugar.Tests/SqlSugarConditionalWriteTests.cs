// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Linq.Expressions;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 按条件写入在 SqlSugar 上特有的行为（ADR-0406）
/// </summary>
/// <remarks>
/// 一致性套件已覆盖的不重复；这里是各种类型的列与表达式、列的先后、写库回调、差异日志与分表。SQLite 必跑，其余按环境变量跑
/// </remarks>
public sealed class SqlSugarConditionalWriteTests : IDisposable
{
    /// <summary>
    /// 固定的时刻，带偏移
    /// </summary>
    private static readonly DateTimeOffset _at = new(2026, 11, 1, 8, 0, 0, TimeSpan.FromHours(8));

    /// <summary>
    /// 三个月各一天（UTC）
    /// </summary>
    private static readonly DateTime[] _months = [new(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), new(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc), new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc)];

    /// <summary>
    /// 本测试建出的临时数据库，结束时删除
    /// </summary>
    private readonly List<IDisposable> _databases = [];

    /// <summary>
    /// 写库回调填过修改人的次数
    /// </summary>
    private int _filled;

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
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task ConstantColumns_AreStoredLikeAWholeRowUpdate(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType);
        var id = await AddAsync(host, static _ => { });

        await UpdateAsync(host, id, static set => set
            .Set(static r => r.Name, "it's, \\ 名")
            .Set(static r => r.Amount, 7)
            .Set(static r => r.Score, 0)
            .Set(static r => r.Flag, true)
            .Set(static r => r.Maybe, false)
            .Set(static r => r.Kind, ConditionalKind.Archived)
            .Set(static r => r.Price, 12.34m)
            .Set(static r => r.StartsAt, _at)
            .Set(static r => r.EndsAt, _at.AddDays(1))
            .Set(static r => r.Note, "note")
            .Set(static r => r.Detail, new ConditionalDetail { Code = "a,'b" }));
        var stored = await FindAsync(host, id);
        Assert.Equal(("it's, \\ 名", 7, 0, true, false, ConditionalKind.Archived, 12.34m), (stored.Name, stored.Amount, stored.Score, stored.Flag, stored.Maybe, stored.Kind, stored.Price));
        Assert.Equal((_at, _at.AddDays(1), "note"), (stored.StartsAt, stored.EndsAt, stored.Note));
        Assert.Equal("a,'b", stored.Detail?.Code);
        Assert.Equal(TimeSpan.Zero, stored.StartsAt.Offset);

        // 空值也按列的类型写
        await UpdateAsync(host, id, static set => set.Set(static r => r.Score, null).Set(static r => r.Maybe, null).Set(static r => r.EndsAt, null).Set(static r => r.Note, null).Set(static r => r.Detail, null));
        stored = await FindAsync(host, id);
        Assert.Equal((null, null, null, null), (stored.Score, stored.Maybe, stored.EndsAt, stored.Note));
        Assert.Null(stored.Detail);
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task ComputedColumns_GiveTheSameValuesAsInMemory(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType);
        var limit = 3;
        var until = _at.AddDays(7);
        int? none = null;
        var yes = true;
        var kind = ConditionalKind.Archived;
        Action<EntityUpdate<ConditionalRecord>>[] updates =
        [
            static set => set.Set(static r => r.Amount, static r => r.Amount * 2 + 1),
            static set => set.Set(static r => r.Name, static r => r.Name + "!"),
            static set => set.Set(static r => r.Name, static r => r.Amount > 4 ? r.Name + "," : r.Name + ";"),
            static set => set.Set(static r => r.Name, static r => r.Note ?? "none"),
            static set => set.Set(static r => r.Flag, static r => r.Amount >= 4),
            static set => set.Set(static r => r.Flag, static r => !r.Flag),
            static set => set.Set(static r => r.Flag, static r => r.Other),
            static set => set.Set(static r => r.Flag, static r => r.Score.HasValue),
            static set => set.Set(static r => r.Flag, static r => r.Score == null || r.Note != null),
            static set => set.Set(static r => r.Flag, static r => r.Name.Contains("ow")),
            static set => set.Set(static r => r.Flag, static r => r.Maybe ?? true),
            static set => set.Set(static r => r.Flag, static r => r.Amount > 4 ? r.Other : r.Score == null),
            set => set.Set(static r => r.Flag, _ => yes),
            static set => set.Set(static r => r.Maybe, static r => r.Amount > 4),
            static set => set.Set(static r => r.Maybe, static r => r.Amount > 4 ? null : r.Flag),
            static set => set.Set(static r => r.Score, static r => r.Amount > 4 ? (int?)null : r.Amount),
            set => set.Set(static r => r.Score, r => r.Amount > 4 ? none : r.Amount),
            static set => set.Set(static r => r.Score, static r => (int?)r.Amount),
            static set => set.Set(static r => r.Amount, static r => r.Score ?? -1),
            static set => set.Set(static r => r.Price, static r => r.Price * 0.5m + r.Amount),
            set => set.Set(static r => r.Kind, r => r.Kind == ConditionalKind.Active ? kind : ConditionalKind.Active),
            static set => set.Set(static r => r.StartsAt, static r => r.EndsAt ?? r.StartsAt),
            static set => set.Set(static r => r.EndsAt, static r => (DateTimeOffset?)r.StartsAt),
            set => set.Set(static r => r.EndsAt, r => r.Amount + 1 >= limit ? until : r.EndsAt),
            set => set.Set(static r => r.EndsAt, r => r.StartsAt < until ? null : r.EndsAt),
            set => set.Set(static r => r.StartsAt, r => r.EndsAt ?? until),
        ];

        var failures = new List<string>();
        for (var index = 0; index < updates.Length; index++)
        {
            // 两行一条走一个分支，内存里照同一条更新算出应有的值
            var rows = new[] { Record(1), Record(5) };
            rows[0].Score = 0;
            rows[1].EndsAt = _at.AddHours(1);
            rows[1].Note = "text";
            rows[1].Maybe = false;
            rows[1].Other = true;
            rows[1].Kind = ConditionalKind.Active;
            await RunAsync(host, async context => context.SetOutcome((await Records(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
            foreach (var row in rows)
            {
                var update = new EntityUpdate<ConditionalRecord>();
                updates[index](update);
                var expected = new CompiledUpdate<ConditionalRecord>(row);
                update.Accept(expected);
                try
                {
                    await UpdateAsync(host, row.Id, updates[index]);
                    var stored = await FindAsync(host, row.Id);
                    if (!Equals(expected.Value, expected.Read(stored)))
                    {
                        failures.Add($"#{index} {expected.Text}: expected {expected.Value ?? "null"}, stored {expected.Read(stored) ?? "null"}");
                    }
                }
#pragma warning disable CA1031 // 一次看全哪些表达式不行
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    failures.Add($"#{index} {expected.Text}: {exception.GetType().Name} {exception.Message}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task ComputedColumns_ReadTheValuesBeforeTheUpdate(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType);
        var id = await AddAsync(host, static row => row.Score = 100);

        // 实体里 Amount 在 Score 前面：照声明的次序写，MySQL 上 Score 读到的就是改过的 Amount
        await UpdateAsync(host, id, static set => set.Set(static r => r.Amount, static r => r.Amount + 1).Set(static r => r.Score, static r => (int?)(r.Amount * 10)).Set(static r => r.Flag, true).Set(static r => r.Other, static r => r.Flag));
        var stored = await FindAsync(host, id);
        Assert.Equal((2, 10, true, false), (stored.Amount, stored.Score, stored.Flag, stored.Other));

        // 互相读的两列：MySQL 逐列赋值，写不对，直接拒绝；别的数据库照常交换
        Action<EntityUpdate<ConditionalRecord>> swap = static set => set.Set(static r => r.Amount, static r => r.Score!.Value).Set(static r => r.Score, static r => (int?)r.Amount);
        if (dbType == DbType.MySql)
        {
            var exception = await Assert.ThrowsAsync<NotSupportedException>(() => UpdateAsync(host, id, swap));
            Assert.Contains("Amount, Score", exception.Message, StringComparison.Ordinal);
            return;
        }

        await UpdateAsync(host, id, swap);
        stored = await FindAsync(host, id);
        Assert.Equal((10, 2), (stored.Amount, stored.Score));
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task NullChecks_CountZeroAndFalseAsValues(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType);
        await AddAsync(host, static row => (row.Score, row.Maybe) = (0, false));
        await AddAsync(host, static _ => { });

        // 查询与按条件写入用同一套改写；与 / 或两侧、取反都试到
        await RunAsync(host, async context =>
        {
            var records = Records(context);
            Assert.Equal(1, await CountAsync(static r => r.Score != null));
            Assert.Equal(1, await CountAsync(static r => r.Maybe.HasValue));
            Assert.Equal(1, await CountAsync(static r => r.Amount == 1 && (r.Score != null || r.Amount == 9)));
            Assert.Equal(1, await CountAsync(static r => r.Amount == 1 && (r.Amount == 9 || r.Maybe != null)));
            Assert.Equal(1, await CountAsync(static r => !r.Score.HasValue && r.Amount == 1));
            Assert.Equal(1, await CountAsync(static r => !(r.Score == null) && !(r.Maybe == null)));
            Assert.Equal(1, (await records.UpdateWhereAsync(static r => r.Score != null, static set => set.Set(static r => r.Amount, 2), context.CancellationToken)).ValueOrThrow());
            Assert.Equal(1, (await records.PurgeWhereAsync(static r => r.Maybe.HasValue && r.Amount == 2, context.CancellationToken)).ValueOrThrow());

            ValueTask<long> CountAsync(Expression<Func<ConditionalRecord, bool>> condition) => records.CountAsync(EntityQuery.All<ConditionalRecord>().Where(condition), context.CancellationToken);
        });
    }

    [Fact]
    public async Task ColumnsThatAreNotUpdated_AreRejected()
    {
        await using var host = await StartHostAsync(DbType.Sqlite);

        // 没有映射、更新时忽略：SqlSugar 会悄悄漏掉；没有满足条件的行也照样报
        var ignored = await Assert.ThrowsAsync<ArgumentException>(() => UpdateAsync(host, Guid.Empty, static set => set.Set(static r => r.Title, "x"), rows: 0));
        Assert.Contains("ConditionalRecord.Title", ignored.Message, StringComparison.Ordinal);
        var insertOnly = await Assert.ThrowsAsync<ArgumentException>(() => UpdateAsync(host, Guid.Empty, static set => set.Set(static r => r.Origin, "x"), rows: 0));
        Assert.Contains("ConditionalRecord.Origin", insertOnly.Message, StringComparison.Ordinal);

        // 分表字段决定行在哪张表
        await Assert.ThrowsAsync<ArgumentException>(() => RunAsync(host, async context => await Splits(context).UpdateWhereAsync(static r => r.Text == "x", static set => set.Set(static r => r.RecordedAt, _months[0]), context.CancellationToken)));
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    public async Task ModifierFilledByTheWriteCallback_IsWritten_OnlyForModifications(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType, config => config.AopEvents = new AopEvents { DataExecuting = FillModifier });
        var id = await AddAsync(host, static _ => { });

        await UpdateAsync(host, id, static set => set.Set(static r => r.Amount, 2));
        var stored = await FindAsync(host, id);
        Assert.Equal((2, "callback", 1), (stored.Amount, stored.UpdatedBy, _filled));

        // 调用方自己给的优先
        await UpdateAsync(host, id, static set => set.Set(static r => r.UpdatedBy, "caller"));
        Assert.Equal("caller", (await FindAsync(host, id)).UpdatedBy);

        // 不算修改：回调不触发，修改人、修改时间与并发戳都不动
        var (before, filled) = (await FindAsync(host, id), _filled);
        await UpdateAsync(host, id, static set => set.Set(static r => r.Amount, 3), new UpdateWhereOptions { AsModification = false });
        stored = await FindAsync(host, id);
        Assert.Equal((3, "caller", before.ModifiedAt, before.ConcurrencyStamp, filled), (stored.Amount, stored.UpdatedBy, stored.ModifiedAt, stored.ConcurrencyStamp, _filled));

        // 之后的整行更新照常触发回调
        stored.Amount = 4;
        await RunAsync(host, async context =>
        {
            await Records(context).UpdateWhereAsync(static r => r.Amount == -1, static set => set.Set(static r => r.Amount, 0), context.CancellationToken);
            context.SetOutcome(await Records(context).UpdateAsync(stored, context.CancellationToken));
        });
        Assert.Equal("callback", (await FindAsync(host, id)).UpdatedBy);
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task DiffLog_CoversExactlyTheRowsWritten(DbType dbType)
    {
        var sink = new DiffLogSink();
        await using var host = await StartHostAsync(dbType, config => config.AopEvents = new AopEvents { OnDiffLogEvent = sink.Record }, static _ => true);
        // 多到要分两段写，主键里带引号、逗号、反斜杠与汉字
        var rows = Enumerable.Range(0, CommandBatches.MaxRows + 9).Select(static index => new TextKeyRecord { Id = $"订'{index:D4},", Name = index < CommandBatches.MaxRows + 4 ? "old" : "other" }).ToList();
        await RunAsync(host, async context => context.SetOutcome((await Texts(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));
        // 带反斜杠的单独加：批量添加的标识预查在 MySQL 上认不出它（ADR-0100）
        await RunAsync(host, async context => context.SetOutcome(await Texts(context).AddAsync(new TextKeyRecord { Id = "a\\'", Name = "old" }, context.CancellationToken)));
        sink.Clear();

        // 条件里的列就是要改的列：写后按同一条件查不到，日志仍有写后值
        await RunAsync(host, async context => Assert.Equal(CommandBatches.MaxRows + 5, (await Texts(context).UpdateWhereAsync(static r => r.Name == "old", static set => set.Set(static r => r.Name, "new"), context.CancellationToken)).ValueOrThrow()));
        Assert.Equal([DiffType.update, DiffType.update], sink.Events.Select(static e => e.Model.DiffType));
        Assert.All(sink.Events, static e => Assert.Equal(typeof(TextKeyRecord), Assert.IsType<SqlSugarDiffLogData>(e.Model.BusinessData).EntityType));
        Assert.Equal((CommandBatches.MaxRows + 5, "old"), Values(sink.Events.SelectMany(static e => e.Model.BeforeData)));
        Assert.Equal((CommandBatches.MaxRows + 5, "new"), Values(sink.Events.SelectMany(static e => e.Model.AfterData)));

        // 不算修改的更新不记日志，行照样改到
        sink.Clear();
        await RunAsync(host, async context => Assert.Equal(5, (await Texts(context).UpdateWhereAsync(static r => r.Name == "other", static set => set.Set(static r => r.Name, "counted"), new UpdateWhereOptions { AsModification = false }, context.CancellationToken)).ValueOrThrow()));
        Assert.Empty(sink.Events);

        // 清除：写前值是被删的行
        await RunAsync(host, async context => Assert.Equal(5, (await Texts(context).PurgeWhereAsync(static r => r.Name == "counted", context.CancellationToken)).ValueOrThrow()));
        Assert.Equal(DiffType.delete, Assert.Single(sink.Events).Model.DiffType);
        Assert.Equal((5, "counted"), Values(sink.Events[0].Model.BeforeData));

        // 一行都没有写到：没有日志
        sink.Clear();
        await RunAsync(host, async context => Assert.Equal(0, (await Texts(context).PurgeWhereAsync(static r => r.Name == "counted", context.CancellationToken)).ValueOrThrow()));
        Assert.Empty(sink.Events);

        static (int Count, string? Name) Values(IEnumerable<DiffLogTableInfo> logged)
        {
            var names = logged.Select(static row => row.Columns.Single(static column => string.Equals(column.ColumnName, nameof(TextKeyRecord.Name), StringComparison.OrdinalIgnoreCase)).Value?.ToString()).ToList();
            return (names.Count, Assert.Single(names.Distinct()));
        }
    }

    [Theory]
    [InlineData(DbType.Sqlite, false)]
    [InlineData(DbType.Sqlite, true)]
    [InlineData(DbType.PostgreSQL, false)]
    [InlineData(DbType.PostgreSQL, true)]
    [InlineData(DbType.MySql, false)]
    [InlineData(DbType.SqlServer, false)]
    [InlineData(DbType.Oracle, false)]
    public async Task SplitTables_AreWrittenOneByOne_AndTheRangePicksTables(DbType dbType, bool diffLog)
    {
        var sink = new DiffLogSink();
        await using var host = await StartHostAsync(dbType, config => config.AopEvents = new AopEvents { OnDiffLogEvent = sink.Record }, _ => diffLog);
        var ids = _months.Select(static _ => Guid.CreateVersion7()).ToList();
        await RunAsync(host, async context => context.SetOutcome((await Splits(context).AddRangeAsync([.. _months.Select((month, index) => new SplitTableRecord { Id = ids[index], RecordedAt = month, Text = "old" })], context.CancellationToken)).FirstFailure()));
        sink.Clear();

        // 不给范围：三张表都改，共用一个新戳
        await RunAsync(host, async context => Assert.Equal(3, (await Splits(context).UpdateWhereAsync(static r => r.Text == "old", static set => set.Set(static r => r.Text, "all"), context.CancellationToken)).ValueOrThrow()));
        var stored = await ListAsync();
        Assert.Equal(["all", "all", "all"], stored.Select(static r => r.Text));
        Assert.Single(stored.Select(static r => r.ConcurrencyStamp).Distinct());
        Assert.Equal(diffLog ? 3 : 0, sink.Events.Count);
        Assert.All(sink.Events, static e => Assert.Equal(("old", "all"), (Text(e.Model.BeforeData), Text(e.Model.AfterData))));

        // 给了范围：只到范围内的表，并限定分表字段，与查询看到的行一致
        var february = EntityQuery.All<SplitTableRecord>().Where(static r => r.Text == "all").Within(_months[1], _months[2].AddDays(-1));
        await RunAsync(host, async context =>
        {
            Assert.Equal(1, await Splits(context).CountAsync(february, context.CancellationToken));
            Assert.Equal(1, (await Splits(context).UpdateWhereAsync(february, static set => set.Set(static r => r.Text, "february"), cancellationToken: context.CancellationToken)).ValueOrThrow());
        });
        Assert.Equal(["all", "february", "all"], (await ListAsync()).Select(static r => r.Text));

        // 锁行读取跨表，顺序按入参；之后在同一工作单元里更新
        await RunAsync(host, async context =>
        {
            var locked = await Splits(context).FindManyForUpdateAsync([ids[2], Guid.Empty, ids[0], ids[2]], context.CancellationToken);
            Assert.Equal([ids[2], ids[0]], locked.Select(static r => r.Id));
            locked[0].Text = "march";
            context.SetOutcome(await Splits(context).UpdateAsync(locked[0], context.CancellationToken));
        });

        // 清除两张表里的，剩下三月那条
        await RunAsync(host, async context => Assert.Equal(2, (await Splits(context).PurgeWhereAsync(static r => r.Text == "all" || r.Text == "february", context.CancellationToken)).ValueOrThrow()));
        Assert.Equal("march", Assert.Single(await ListAsync()).Text);

        async Task<IReadOnlyList<SplitTableRecord>> ListAsync()
        {
            IReadOnlyList<SplitTableRecord> found = [];
            await RunAsync(host, async context => found = await Splits(context).ListAllAsync(EntityQuery.All<SplitTableRecord>().OrderBy(static r => r.RecordedAt), context.CancellationToken));
            return found;
        }

        static string? Text(List<DiffLogTableInfo> rows) => Assert.Single(rows).Columns.Single(static column => string.Equals(column.ColumnName, nameof(SplitTableRecord.Text), StringComparison.OrdinalIgnoreCase)).Value?.ToString();
    }

    [Theory]
    [InlineData(DbType.Sqlite)]
    [InlineData(DbType.PostgreSQL)]
    [InlineData(DbType.MySql)]
    [InlineData(DbType.SqlServer)]
    [InlineData(DbType.Oracle)]
    public async Task FindManyForUpdate_BeyondOneSegment_KeepsTheRequestedOrder(DbType dbType)
    {
        await using var host = await StartHostAsync(dbType);
        var rows = Enumerable.Range(0, CommandBatches.MaxRows + 20).Select(static index => new TextKeyRecord { Id = $"k{index:D4}", Name = "x" }).ToList();
        await RunAsync(host, async context => context.SetOutcome((await Texts(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));

        var requested = rows.Select(static row => row.Id).Reverse().ToList();
        await RunAsync(host, async context => Assert.Equal(requested, (await Texts(context).FindManyForUpdateAsync(requested, context.CancellationToken)).Select(static row => row.Id)));
    }

    /// <summary>
    /// 写库回调：更新时填修改人，并试着改掉别的列
    /// </summary>
    /// <param name="value">列的当前值</param>
    /// <param name="column">要写的列</param>
    private void FillModifier(object value, DataFilterModel column)
    {
        // 只管更新；框架维护的列填了也不算
        if (column.OperationType != DataFilterType.UpdateByObject)
        {
            return;
        }

        switch (column.PropertyName)
        {
            case nameof(ConditionalRecord.UpdatedBy):
                _filled++;
                column.SetValue("callback");
                break;
            case nameof(ConditionalRecord.ConcurrencyStamp) when column.EntityValue is ConditionalRecord { Id: var id } && id == Guid.Empty:
                column.SetValue("callback");
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// 一行记录
    /// </summary>
    /// <param name="amount">金额</param>
    /// <returns>还没有写入的记录</returns>
    private static ConditionalRecord Record(int amount) => new() { Id = Guid.CreateVersion7(), Name = "row", Amount = amount, Price = 10m, StartsAt = _at };

    /// <summary>
    /// 在一次完整管道调用内执行，失败与异常都抛出
    /// </summary>
    /// <remarks>
    /// 管道把没有处理的异常转成统一的结果，测试要看的是原来那个
    /// </remarks>
    /// <param name="host">测试宿主</param>
    /// <param name="action">调用里做的事</param>
    private static async Task RunAsync(TestHost host, Func<InvocationContext, Task> action)
    {
        ExceptionDispatchInfo? thrown = null;
        var result = await host.InvokeAsync(async context =>
        {
            try
            {
                await action(context);
            }
            catch (Exception exception)
            {
                thrown = ExceptionDispatchInfo.Capture(exception);
                throw;
            }
        });
        thrown?.Throw();
        result.ThrowIfFailure();
    }

    /// <summary>
    /// 写入一行
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="configure">写入前改动这一行</param>
    /// <returns>这一行的标识</returns>
    private static async Task<Guid> AddAsync(TestHost host, Action<ConditionalRecord> configure)
    {
        var row = Record(1);
        configure(row);
        await RunAsync(host, async context => context.SetOutcome(await Records(context).AddAsync(row, context.CancellationToken)));
        return row.Id;
    }

    /// <summary>
    /// 按标识更新一行
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="id">标识</param>
    /// <param name="set">要改的列</param>
    /// <param name="options">更新选项</param>
    /// <param name="rows">应当改到的行数</param>
    private static async Task UpdateAsync(TestHost host, Guid id, Action<EntityUpdate<ConditionalRecord>> set, UpdateWhereOptions? options = null, long rows = 1)
        => await RunAsync(host, async context => Assert.Equal(rows, (await Records(context).UpdateWhereAsync(r => r.Id == id, set, options ?? UpdateWhereOptions.Default, context.CancellationToken)).ValueOrThrow()));

    /// <summary>
    /// 读回一行
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="id">标识</param>
    /// <returns>库里的当前行</returns>
    private static async Task<ConditionalRecord> FindAsync(TestHost host, Guid id)
    {
        ConditionalRecord? found = null;
        await RunAsync(host, async context => found = (await Records(context).FindAsync(id, context.CancellationToken)).ValueOrThrow());
        return found!;
    }

    /// <summary>
    /// 启动宿主，数据库没有配置时跳过
    /// </summary>
    /// <param name="dbType">数据库类型</param>
    /// <param name="configure">连接配置的其余部分</param>
    /// <param name="diffLog">哪些实体开差异日志</param>
    /// <returns>已启动的宿主</returns>
    private Task<TestHost> StartHostAsync(DbType dbType, Action<ConnectionConfig>? configure = null, Func<Type, bool>? diffLog = null)
    {
        var configuration = dbType switch
        {
            DbType.PostgreSQL => Keep(PostgresTestServer.CreateDatabase()).Configuration,
            DbType.MySql => Keep(MySqlTestServer.CreateDatabase()).Configuration,
            DbType.SqlServer => Keep(SqlServerTestServer.CreateDatabase()).Configuration,
            DbType.Oracle => Keep(OracleTestServer.CreateSchema()).Configuration,
            _ => Keep(new SqliteDatabase()).Configuration,
        };
        var feature = new SqlSugarPersistenceFeature((binding, config) =>
        {
            config.DbType = dbType;
            config.ConnectionString = binding.ValueOrThrow().Value;
            configure?.Invoke(config);
        })
        {
            DiffLog = diffLog,
        };
        return TestHost.StartAsync(
            builder => builder.UseFeature(feature),
            configuration,
            static services =>
            {
                services.AddSingleton(TimeProvider.System);
                services.AddRepository<ConditionalRecord, Guid>();
                services.AddRepository<TextKeyRecord, string>();
                services.AddRepository<SplitTableRecord, Guid>();
            });
    }

    /// <summary>
    /// 记下临时数据库，测试结束时删除
    /// </summary>
    /// <typeparam name="TDatabase">临时数据库的类型</typeparam>
    /// <param name="database">临时数据库</param>
    /// <returns>传入的同一个数据库</returns>
    private TDatabase Keep<TDatabase>(TDatabase database)
        where TDatabase : IDisposable
    {
        _databases.Add(database);
        return database;
    }

    /// <summary>
    /// 各种列的实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<ConditionalRecord, Guid> Records(InvocationContext context) => context.Services.GetRequiredService<IRepository<ConditionalRecord, Guid>>();

    /// <summary>
    /// 文本主键的实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TextKeyRecord, string> Texts(InvocationContext context) => context.Services.GetRequiredService<IRepository<TextKeyRecord, string>>();

    /// <summary>
    /// 分表实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<SplitTableRecord, Guid> Splits(InvocationContext context) => context.Services.GetRequiredService<IRepository<SplitTableRecord, Guid>>();
}
