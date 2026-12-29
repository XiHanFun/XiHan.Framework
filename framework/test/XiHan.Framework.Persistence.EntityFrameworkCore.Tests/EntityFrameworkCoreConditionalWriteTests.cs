// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Conformance.Fixtures;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Persistence.EntityFrameworkCore.Tests;

/// <summary>
/// 按条件写入与锁行读取在 EF Core 上特有的行为（ADR-0406）
/// </summary>
/// <remarks>
/// 一致性套件已覆盖的不重复；这里是跟踪器、值转换、语句形态与撞唯一索引
/// </remarks>
public sealed class EntityFrameworkCoreConditionalWriteTests : IDisposable
{
    /// <summary>
    /// 固定的时刻
    /// </summary>
    private static readonly DateTimeOffset _at = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 本测试实例独占的临时 SQLite 数据库
    /// </summary>
    private readonly SqliteDatabase _database = new();

    /// <summary>
    /// 测试结束后删除临时数据库文件
    /// </summary>
    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task UpdateWhere_IsOneParameterizedStatement()
    {
        var log = new CommandLog();
        await using var host = await _database.StartHostAsync(interceptor: log);
        (await host.InvokeAsync(async context => context.SetOutcome((await Orders(context).AddRangeAsync([Order(1), Order(2), Order(3)], context.CancellationToken)).FirstFailure()))).ThrowIfFailure();
        log.Writes.Clear();

        (await host.InvokeAsync(async context =>
        {
            for (var amount = 10; amount <= 20; amount += 10)
            {
                Assert.Equal(3, (await Orders(context).UpdateWhereAsync(static o => o.Amount > 0, set => set.Set(static o => o.Amount, amount), context.CancellationToken)).ValueOrThrow());
            }
        })).ThrowIfFailure();

        // 三行一条语句；换一个值文本不变，数据库能复用计划
        Assert.Equal(2, log.Writes.Count);
        Assert.Single(log.Writes.Distinct());
        Assert.StartsWith("UPDATE", log.Writes.First(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConditionalWrites_SaveWhatWasChangedOnTrackedInstances_First()
    {
        await using var host = await _database.StartHostAsync();
        var order = Order(1);
        (await host.InvokeAsync(async context => context.SetOutcome(await Orders(context).AddAsync(order, context.CancellationToken)))).ThrowIfFailure();

        (await host.InvokeAsync(async context =>
        {
            // 只改跟踪实例、没有调用更新：提交时本来也会写入，条件要看得到它
            var tracked = (await Orders(context).FindAsync(order.Id, context.CancellationToken)).ValueOrThrow();
            tracked.Name = "edited";
            Assert.Equal(1, (await Orders(context).UpdateWhereAsync(static o => o.Name == "edited", static set => set.Set(static o => o.Amount, 5), context.CancellationToken)).ValueOrThrow());

            // 手里的实例已成为游离实例，带着旧戳：再更新按并发冲突返回
            Assert.Equal(1, tracked.Amount);
            Assert.Equal(PersistenceErrors.Concurrency, (await Orders(context).UpdateAsync(tracked, context.CancellationToken)).Error?.Code);
        })).ThrowIfFailure();

        var stored = await host.InvokeAsync(async context =>
        {
            var found = (await Orders(context).FindAsync(order.Id, context.CancellationToken)).ValueOrThrow();
            Assert.Equal(("edited", 5), (found.Name, found.Amount));
        });
        stored.ThrowIfFailure();
    }

    [Fact]
    public async Task ConvertedAndNullableColumns_AreWrittenAsTheModelStoresThem()
    {
        await using var host = await TestHost.StartAsync(
            static builder => builder.UseFeature(new EntityFrameworkCorePersistenceFeature<TimedDbContext>(static (binding, options) => options.UseSqlite(binding.ValueOrThrow().Value))),
            _database.Configuration,
            static services => services.AddRepository<TimedRow, Guid>());
        var row = new TimedRow { Id = Guid.CreateVersion7(), At = _at };
        (await host.InvokeAsync(async context => context.SetOutcome(await Timed(context).AddAsync(row, context.CancellationToken)))).ThrowIfFailure();

        // 常量、取自另一列、置空，都按 UTC ticks 存取
        var due = _at.AddDays(1).ToOffset(TimeSpan.FromHours(8));
        await ChangeAsync(set => set.Set(static r => r.Due, due));
        Assert.Equal((_at, due.ToUniversalTime()), await ReadAsync());
        await ChangeAsync(static set => set.Set(static r => r.At, static r => r.Due!.Value).Set(static r => r.Due, static r => (DateTimeOffset?)r.At));
        Assert.Equal((due.ToUniversalTime(), _at), await ReadAsync());
        await ChangeAsync(static set => set.Set(static r => r.Due, null));
        Assert.Equal((due.ToUniversalTime(), null), await ReadAsync());

        // 没有并发戳的实体锁行用普通列，时刻列原样
        (await host.InvokeAsync(async context => Assert.Equal(due, (await Timed(context).FindForUpdateAsync(row.Id, context.CancellationToken)).ValueOrThrow().At))).ThrowIfFailure();
        Assert.Equal((due.ToUniversalTime(), null), await ReadAsync());

        async Task ChangeAsync(Action<EntityUpdate<TimedRow>> set)
            => (await host.InvokeAsync(async context => Assert.Equal(1, (await Timed(context).UpdateWhereAsync(r => r.Id == row.Id, set, context.CancellationToken)).ValueOrThrow()))).ThrowIfFailure();

        async Task<(DateTimeOffset At, DateTimeOffset? Due)> ReadAsync()
        {
            (DateTimeOffset, DateTimeOffset?) read = default;
            (await host.InvokeAsync(async context =>
            {
                var found = (await Timed(context).FindAsync(row.Id, context.CancellationToken)).ValueOrThrow();
                read = (found.At, found.Due);
            })).ThrowIfFailure();
            return read;
        }
    }

    [Fact]
    public async Task UpdateWhere_HittingAUniqueIndex_ThrowsTheDatabaseError_AndRollsBack()
    {
        await using var host = await TestHost.StartAsync(
            static builder => builder.UseFeature(new EntityFrameworkCorePersistenceFeature<IndexedDbContext>(static (binding, options) => options.UseSqlite(binding.ValueOrThrow().Value))),
            _database.Configuration,
            static services => services.AddRepository<IndexedRow, Guid>());
        (await host.InvokeAsync(async context => context.SetOutcome((await Rows(context).AddRangeAsync([Row("A"), Row("B")], context.CancellationToken)).FirstFailure()))).ThrowIfFailure();

        var outcome = await host.InvokeAsync(async context =>
        {
            Assert.Equal(1, (await Rows(context).UpdateWhereAsync(static r => r.Code == "A", static set => set.Set(static r => r.Category, "touched"), context.CancellationToken)).ValueOrThrow());
            await Assert.ThrowsAsync<SqliteException>(async () => await Rows(context).UpdateWhereAsync(static r => r.Code == "A", static set => set.Set(static r => r.Code, "B"), context.CancellationToken));
            context.SetOutcome(Error.Literal("TEST_CONFLICT_001", "The key is taken."));
        });

        Assert.True(outcome.IsFailure);
        (await host.InvokeAsync(async context => Assert.Equal(0, await Rows(context).CountAsync(static r => r.Category == "touched", context.CancellationToken)))).ThrowIfFailure();
    }

    /// <summary>
    /// 一张订单，名称取金额
    /// </summary>
    /// <param name="amount">金额</param>
    /// <returns>还没有写入的订单</returns>
    private static ConformanceOrder Order(int amount) => new() { Id = Guid.CreateVersion7(), Name = $"order {amount}", Amount = amount };

    /// <summary>
    /// 一行带唯一编码的实体
    /// </summary>
    /// <param name="code">编码</param>
    /// <returns>还没有写入的行</returns>
    private static IndexedRow Row(string code) => new() { Id = Guid.CreateVersion7(), TenantId = "acme", Code = code, At = _at };

    /// <summary>
    /// 调用作用域里的订单仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>订单仓储</returns>
    private static IRepository<ConformanceOrder, Guid> Orders(InvocationContext context) => context.Services.GetRequiredService<IRepository<ConformanceOrder, Guid>>();

    /// <summary>
    /// 调用作用域里的时刻列实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>时刻列实体仓储</returns>
    private static IRepository<TimedRow, Guid> Timed(InvocationContext context) => context.Services.GetRequiredService<IRepository<TimedRow, Guid>>();

    /// <summary>
    /// 调用作用域里带唯一索引的实体仓储
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>带唯一索引的实体仓储</returns>
    private static IRepository<IndexedRow, Guid> Rows(InvocationContext context) => context.Services.GetRequiredService<IRepository<IndexedRow, Guid>>();
}
