// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 主键里带时间的实体，差异日志照样记下写到的行
/// </summary>
/// <remarks>
/// 文本主键见 <see cref="SqlSugarTextWriteTests"/>
/// </remarks>
public sealed class SqlSugarDiffLogKeyTests : SqlSugarEveryDatabaseTests
{
    [Theory]
    [MemberData(nameof(Databases))]
    public async Task KeysWithMicroseconds_AreFoundBeforeAndAfterTheUpdate(DbType dbType, bool noBackslashEscapes)
    {
        var sink = new DiffLogSink();
        await using var host = await StartHostAsync(dbType, noBackslashEscapes, static services => services.AddRepository<TimedKeyRecord, Guid>(), events => events.OnDiffLogEvent = sink.Record, static _ => true);
        var at = new DateTime(2026, 3, 10, 1, 2, 3, DateTimeKind.Utc).AddMicroseconds(123456);
        var row = new TimedKeyRecord { Id = Guid.CreateVersion7(), RecordedAt = at, OccurredAt = at, Name = "old" };
        await RunAsync(host, async context => context.SetOutcome(await Rows(context).AddAsync(row, context.CancellationToken)));
        sink.Clear();

        row.Name = "new";
        await RunAsync(host, async context => context.SetOutcome(await Rows(context).UpdateAsync(row, context.CancellationToken)));

        var (logged, _) = Assert.Single(sink.Events);
        Assert.Equal(("old", "new"), (Name(logged.BeforeData), Name(logged.AfterData)));
        await RunAsync(host, async context => Assert.Equal("new", (await Rows(context).FindAsync(row.Id, context.CancellationToken)).ValueOrThrow().Name));

        // 日志里唯一一行的名字
        static string Name(List<DiffLogTableInfo> rows) => Assert.Single(rows).Columns.Single(static column => string.Equals(column.ColumnName, nameof(TimedKeyRecord.Name), StringComparison.OrdinalIgnoreCase)).Value.ToString()!;
    }

    /// <summary>
    /// 取调用作用域内的仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TimedKeyRecord, Guid> Rows(InvocationContext context) => context.Services.GetRequiredService<IRepository<TimedKeyRecord, Guid>>();
}
