// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 主键由几列组成的实体，单个与批量的读写都写到该写的行
/// </summary>
/// <remarks>
/// SqlSugar 自己拼几列主键的条件时：删除把 Guid 拼成 PostgreSQL 不认的文本、把时间截到毫秒或整秒，更新单个实体遇到带转换器的列就空引用，成批写入把时间截到毫秒，<c>In(主键)</c> 只认一列主键
/// </remarks>
public sealed class SqlSugarCompositeKeyTests : SqlSugarEveryDatabaseTests
{
    /// <summary>
    /// 带 100 纳秒的时刻（UTC），比库里存得下的更细
    /// </summary>
    private static readonly DateTime _at = new DateTime(2026, 3, 10, 1, 2, 3, DateTimeKind.Utc).AddTicks(1234567);

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task KeysWithTimes(DbType dbType, bool noBackslashEscapes)
        => await EveryPathHitsItsOwnRowsAsync(dbType, noBackslashEscapes, static index => new TimedKeyRecord { Id = Guid.CreateVersion7(), RecordedAt = _at.AddMicroseconds(index), OccurredAt = _at.AddMicroseconds(-index), Name = "old" });

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task KeysWithTimes_UnderTheDiffLog(DbType dbType, bool noBackslashEscapes)
        => await EveryPathHitsItsOwnRowsAsync(dbType, noBackslashEscapes, static index => new TimedKeyRecord { Id = Guid.CreateVersion7(), RecordedAt = _at.AddMicroseconds(index), OccurredAt = _at.AddMicroseconds(-index), Name = "old" }, static _ => true);

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task KeysOfSoftDeletedRows(DbType dbType, bool noBackslashEscapes)
        => await EveryPathHitsItsOwnRowsAsync(dbType, noBackslashEscapes, static index => new SoftTimedKeyRecord { Id = Guid.CreateVersion7(), OccurredAt = _at.AddMicroseconds(index), Name = "old" });

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task KeysWithEnumsNumbersAndDates(DbType dbType, bool noBackslashEscapes)
        => await EveryPathHitsItsOwnRowsAsync(dbType, noBackslashEscapes, static index => Numbered(index, "old"));

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task KeysWithText(DbType dbType, bool noBackslashEscapes)
        => await EveryPathHitsItsOwnRowsAsync(dbType, noBackslashEscapes, static index => new CompositeTextKeyRecord { Id = Guid.CreateVersion7(), Scope = $" o'k\\订单{index}" });

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task KeysWithTheSplitField(DbType dbType, bool noBackslashEscapes)
        => await EveryPathHitsItsOwnRowsAsync(dbType, noBackslashEscapes, static index => new SplitTimedKeyRecord { Id = Guid.CreateVersion7(), RecordedAt = _at.AddMonths(index % 3).AddMicroseconds(index), Name = "old" });

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task ChangingAnotherKeyColumn_IsAConflict(DbType dbType, bool noBackslashEscapes)
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes, static services => services.AddRepository<NumberedKeyRecord, Guid>());
        List<NumberedKeyRecord> rows = [Numbered(1, "old"), Numbered(2, "old")];
        await RunAsync(host, async context => context.SetOutcome((await Rows<NumberedKeyRecord>(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure()));

        // 第一行改了主键的一列，按它找不到库里的行：只有它报冲突，另一行照常更新
        rows[0].Serial = 9;
        Rename(rows, "new");
        await RunAsync(host, async context =>
        {
            Assert.Equal([PersistenceErrors.Concurrency, null], (await Rows<NumberedKeyRecord>(context).UpdateRangeAsync(rows, context.CancellationToken)).Select(static result => result.Error?.Code));
            Assert.Equal(PersistenceErrors.Concurrency, (await Rows<NumberedKeyRecord>(context).UpdateAsync(rows[0], context.CancellationToken)).Error?.Code);
        });

        await RunAsync(host, async context => Assert.Equal(["old", "new"], (await Rows<NumberedKeyRecord>(context).FindManyAsync(rows.ConvertAll(static row => row.Id), context.CancellationToken)).Select(static row => row.Name)));
    }

    [Fact]
    public async Task DeletingFewerRowsThanAsked_Throws()
    {
        await using var host = await StartHostAsync(DbType.Sqlite, noBackslashEscapes: false, static services => services.AddRepository<NumberedKeyRecord, Guid>());
        List<NumberedKeyRecord> rows = [Numbered(1, "old"), Numbered(2, "kept")];
        await RunAsync(host, async context =>
        {
            context.SetOutcome((await Rows<NumberedKeyRecord>(context).AddRangeAsync(rows, context.CancellationToken)).FirstFailure());
            // 触发器悄悄跳过第二行的删除
            await context.Services.GetRequiredService<SqlSugarUnitOfWork>().Client.Ado.ExecuteCommandAsync("CREATE TRIGGER keep_row BEFORE DELETE ON numbered_key_record WHEN old.Name = 'kept' BEGIN SELECT RAISE(IGNORE); END");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(host, async context => await Rows<NumberedKeyRecord>(context).RemoveAsync(rows[1], context.CancellationToken)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(host, async context => await Rows<NumberedKeyRecord>(context).RemoveRangeAsync(rows, context.CancellationToken)));

        // 成批删除已删掉的那一行随事务回滚
        await RunAsync(host, async context => Assert.Equal(2, (await Rows<NumberedKeyRecord>(context).ListAllAsync(EntityQuery.All<NumberedKeyRecord>(), context.CancellationToken)).Count));
    }

    /// <summary>
    /// 读写的每条路径都写到该写的行，不多不少
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="dbType">数据库类型</param>
    /// <param name="noBackslashEscapes">MySQL 的会话是否开 <c>NO_BACKSLASH_ESCAPES</c></param>
    /// <param name="create">按序号建一行</param>
    /// <param name="diffLog">哪些实体开差异日志</param>
    private async Task EveryPathHitsItsOwnRowsAsync<TEntity>(DbType dbType, bool noBackslashEscapes, Func<int, TEntity> create, Func<Type, bool>? diffLog = null)
        where TEntity : class, ICompositeKeyRecord
    {
        await using var host = await StartHostAsync(dbType, noBackslashEscapes, static services => services.AddRepository<TEntity, Guid>(), static events => events.OnDiffLogEvent = static _ => { }, diffLog);
        // 前几行逐个新增，其余成批新增，多到要分几段
        var rows = Enumerable.Range(0, CommandBatches.MaxRows + 5).Select(create).ToList();
        var ids = rows.ConvertAll(static row => row.Id);
        await WriteAsync(async (repository, cancellationToken) =>
        [
            await repository.AddAsync(rows[0], cancellationToken),
            await repository.AddAsync(rows[1], cancellationToken),
            await repository.AddAsync(rows[2], cancellationToken),
            .. await repository.AddRangeAsync(rows[3..], cancellationToken),
        ]);

        // 再加一次：写入之前就认出标识重复
        await RunAsync(host, async context => Assert.All(await Rows<TEntity>(context).AddRangeAsync(rows, context.CancellationToken), static result => Assert.Equal(PersistenceErrors.Duplicate, result.Error?.Code)));
        await RunAsync(host, async context => Assert.Equal(ids, (await Rows<TEntity>(context).FindManyAsync(ids, context.CancellationToken)).Select(static row => row.Id)));

        // 锁行读取后成批更新
        await WriteAsync(async (repository, cancellationToken) =>
        {
            var locked = await repository.FindManyForUpdateAsync(ids, cancellationToken);
            Assert.Equal(ids, locked.Select(static row => row.Id));
            Rename(locked, "batch");
            return await repository.UpdateRangeAsync(locked, cancellationToken);
        });
        await AssertStoredAsync(ids, "batch");

        // 新增时的那批实例接着更新，时间比库里的细：先成批，再逐个
        Rename(rows, "own");
        await WriteAsync(async (repository, cancellationToken) => await repository.UpdateRangeAsync(rows, cancellationToken));
        await AssertStoredAsync(ids, "own");
        rows = [.. rows[..5].Select((row, index) => CopyOf(row, create(index))), .. rows[5..]];
        Rename(rows, "one");
        await WriteAsync(async (repository, cancellationToken) =>
        {
            var results = new List<Result>();
            foreach (var row in rows[..5])
            {
                results.Add(await repository.UpdateAsync(row, cancellationToken));
            }

            return results;
        });
        await AssertStoredAsync(ids[..5], "one");

        // 逐个删除、成批删除：每次只少该少的
        await WriteAsync(async (repository, cancellationToken) => [await repository.RemoveAsync(rows[0], cancellationToken), await repository.RemoveAsync(rows[4], cancellationToken)]);
        await AssertLeftAsync(ids.Where((_, index) => index is not (0 or 4)));
        await WriteAsync(async (repository, cancellationToken) => await repository.RemoveRangeAsync([rows[1], rows[5]], cancellationToken));
        await AssertLeftAsync(ids.Where((_, index) => index is not (0 or 1 or 4 or 5)));
        await WriteAsync(async (repository, cancellationToken) => await repository.RemoveRangeAsync([rows[2], rows[3], .. rows[6..]], cancellationToken));
        await AssertLeftAsync([]);

        // 在一个事务里写入，每一项都要成功
        async Task WriteAsync(Func<IRepository<TEntity, Guid>, CancellationToken, Task<IReadOnlyList<Result>>> write)
            => await RunAsync(host, async context => context.SetOutcome((await write(Rows<TEntity>(context), context.CancellationToken)).FirstFailure()));

        // 这些行的名字都是给定的
        async Task AssertStoredAsync(List<Guid> expected, string name) => await RunAsync(host, async context =>
        {
            var stored = await Rows<TEntity>(context).FindManyAsync(expected, context.CancellationToken);
            Assert.Equal(expected.Count, stored.Count);
            Assert.All(stored, row => Assert.Equal(name, row.Name));
        });

        // 库里正好剩下这些行
        async Task AssertLeftAsync(IEnumerable<Guid> expected) => await RunAsync(host, async context =>
        {
            var stored = await Rows<TEntity>(context).ListAllAsync(EntityQuery.All<TEntity>(), context.CancellationToken);
            Assert.Equal(expected.Order(), stored.Select(static row => row.Id).Order());
        });

        // 主键与新增时一样、时间没有对齐过的另一个实例
        static TEntity CopyOf(TEntity row, TEntity copy)
        {
            copy.Id = row.Id;
            return copy;
        }
    }

    /// <summary>
    /// 取调用作用域内的仓储
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TEntity, Guid> Rows<TEntity>(InvocationContext context)
        where TEntity : class, ICompositeKeyRecord
        => context.Services.GetRequiredService<IRepository<TEntity, Guid>>();

    /// <summary>
    /// 建一行主键带枚举、数字与日期的
    /// </summary>
    /// <param name="index">序号</param>
    /// <param name="name">名字</param>
    /// <returns>还没有写入的行</returns>
    private static NumberedKeyRecord Numbered(int index, string name)
        => new() { Id = Guid.CreateVersion7(), Kind = (ConditionalKind)(index % 3), Serial = index, Day = new DateOnly(2026, 3, 10).AddDays(index), Name = name };

    /// <summary>
    /// 改掉各行的名字
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="rows">要改的行</param>
    /// <param name="name">新的名字</param>
    private static void Rename<TEntity>(IReadOnlyList<TEntity> rows, string name)
        where TEntity : class, ICompositeKeyRecord
    {
        foreach (var row in rows)
        {
            row.Name = name;
        }
    }
}
