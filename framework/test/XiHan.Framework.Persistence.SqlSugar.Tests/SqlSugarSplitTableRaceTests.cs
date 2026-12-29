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
/// 两个事务同时改同一条分表记录
/// </summary>
/// <remarks>
/// 跨分表的查询是 <c>UNION ALL</c>、加不了行锁：取到当前行之后、写入之前，别的事务可能改了同一行并提交。这时更新要报并发冲突，不能整行盖掉对方的改动（ADR-0393）。子类给出数据库，各自按环境变量门控；SQLite 整库只有一个写者，写事务开着时别人改不了，不在这里跑
/// </remarks>
public abstract class SqlSugarSplitTableRaceTests
{
    /// <summary>
    /// 2026 年 1 月 10 日（UTC）
    /// </summary>
    private static readonly DateTime _january = new(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// 2026 年 2 月 10 日（UTC）
    /// </summary>
    private static readonly DateTime _february = new(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// 待插队的写入
    /// </summary>
    /// <remarks>
    /// 没有装上或已经触发时为空
    /// </remarks>
    private Func<Task>? _rival;

    /// <summary>
    /// 数据库类型
    /// </summary>
    protected abstract DbType DbType { get; }

    /// <summary>
    /// 本测试实例独占的库的连接串
    /// </summary>
    /// <remarks>
    /// 首次访问时建库，未设置环境变量时在此跳过用例
    /// </remarks>
    protected abstract string ConnectionString { get; }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Update_WhenTheRowChangesAfterItWasRead_Conflicts(bool batch)
    {
        await using var slow = await StartHostAsync(hooked: true);
        await using var fast = await StartHostAsync(hooked: false);
        var raced = new SplitTableRecord { Id = Guid.CreateVersion7(), RecordedAt = _january, Text = "seed" };
        var calm = new SplitTableRecord { Id = Guid.CreateVersion7(), RecordedAt = _february, Text = "seed" };
        (await RunAsync(slow, async ctx => Fold(await Repository<SplitTableRecord>(ctx).AddRangeAsync([raced, calm], ctx.CancellationToken)))).ThrowIfFailure();

        IReadOnlyList<Result> results = [];
        (await RunAsync(slow, async ctx =>
        {
            var repository = Repository<SplitTableRecord>(ctx);
            var mine = await repository.FindManyAsync([raced.Id, calm.Id], ctx.CancellationToken);
            foreach (var record in mine)
            {
                record.Text = "mine";
            }

            // 仓储取到当前行之后，另一个事务改了一月那条并提交
            _rival = () => RewriteAsync<SplitTableRecord>(fast, raced.Id, static record => record.Text = "rival");
            results = batch
                ? await repository.UpdateRangeAsync(mine, ctx.CancellationToken)
                : [await repository.UpdateAsync(mine[0], ctx.CancellationToken), Result.Success()];
            return Result.Success();
        })).ThrowIfFailure();

        Assert.Null(_rival);
        Assert.Equal(PersistenceErrors.Concurrency, results[0].Error?.Code);
        Assert.True(results[1].IsSuccess, results[1].ToString());
        Assert.Equal(("rival", batch ? "mine" : "seed"), (await TextAsync(fast, raced.Id), await TextAsync(fast, calm.Id)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SoftDelete_WhenTheRowChangesAfterItWasRead_KeepsTheOtherChange(bool batch)
    {
        await using var slow = await StartHostAsync(hooked: true);
        await using var fast = await StartHostAsync(hooked: false);
        var raced = new SoftDeletedSplitRecord { Id = Guid.CreateVersion7(), RecordedAt = _january, Text = "seed" };
        (await RunAsync(slow, ctx => Repository<SoftDeletedSplitRecord>(ctx).AddAsync(raced, ctx.CancellationToken))).ThrowIfFailure();

        // 软删除把取到的当前行整行写回：取到之后对方改了内容，写回的要是对方改过的内容
        _rival = () => RewriteAsync<SoftDeletedSplitRecord>(fast, raced.Id, static record => record.Text = "rival");
        (await RunAsync(slow, async ctx => batch
            ? Fold(await Repository<SoftDeletedSplitRecord>(ctx).RemoveRangeAsync([raced], ctx.CancellationToken))
            : await Repository<SoftDeletedSplitRecord>(ctx).RemoveAsync(raced, ctx.CancellationToken))).ThrowIfFailure();

        Assert.Null(_rival);
        IReadOnlyList<SoftDeletedSplitRecord> stored = [];
        (await RunAsync(fast, async ctx =>
        {
            stored = await Repository<SoftDeletedSplitRecord>(ctx).ListAsync(EntityQuery.All<SoftDeletedSplitRecord>() with { IncludeDeleted = true }, ctx.CancellationToken);
            return Result.Success();
        })).ThrowIfFailure();
        var row = Assert.Single(stored);
        Assert.Equal(("rival", true), (row.Text, row.IsDeleted));
    }

    [Fact]
    public async Task Update_WhenTheRowIsDeletedAfterItWasRead_ReportsNotFound()
    {
        await using var slow = await StartHostAsync(hooked: true);
        await using var fast = await StartHostAsync(hooked: false);
        var raced = new SplitTableRecord { Id = Guid.CreateVersion7(), RecordedAt = _january, Text = "seed" };
        (await RunAsync(slow, ctx => Repository<SplitTableRecord>(ctx).AddAsync(raced, ctx.CancellationToken))).ThrowIfFailure();

        _rival = async () => (await RunAsync(fast, ctx => Repository<SplitTableRecord>(ctx).RemoveAsync(raced, ctx.CancellationToken))).ThrowIfFailure();
        var outcome = await RunAsync(slow, async ctx => Fold(await Repository<SplitTableRecord>(ctx).UpdateRangeAsync([raced], ctx.CancellationToken)));

        Assert.Null(_rival);
        Assert.Equal(PersistenceErrors.NotFound, outcome.Error?.Code);
    }

    [Fact]
    public async Task Update_OnATableChosenByACustomRule_GoesToThatTable()
    {
        await using var host = await StartHostAsync(hooked: false);
        var north = new CustomSplitRecord { Id = Guid.CreateVersion7(), Region = "north", Text = "seed" };
        var south = new CustomSplitRecord { Id = Guid.CreateVersion7(), Region = "south", Text = "seed" };
        (await RunAsync(host, async ctx => Fold(await Repository<CustomSplitRecord>(ctx).AddRangeAsync([north, south], ctx.CancellationToken)))).ThrowIfFailure();

        await RewriteAsync<CustomSplitRecord>(host, south.Id, static record => record.Text = "updated");

        IReadOnlyList<CustomSplitRecord> stored = [];
        (await RunAsync(host, async ctx =>
        {
            stored = await Repository<CustomSplitRecord>(ctx).FindManyAsync([north.Id, south.Id], ctx.CancellationToken);
            return Result.Success();
        })).ThrowIfFailure();
        Assert.Equal([("north", "seed"), ("south", "updated")], stored.Select(static record => (record.Region, record.Text)));
    }

    /// <summary>
    /// 启动连到本库的宿主
    /// </summary>
    /// <param name="hooked">为真时，执行完一条分表查询就触发插队的写入</param>
    /// <returns>已启动的宿主，由调用方释放</returns>
    private Task<TestHost> StartHostAsync(bool hooked)
    {
        // 先取连接串：没配数据库时在这里跳过用例，放进客户端工厂里取会被管道接住、算成调用失败
        var connectionString = ConnectionString;
        return TestHost.StartAsync(
            static builder => builder.UseFeature(new SqlSugarPersistenceFeature()),
            [],
            services =>
            {
                services.AddSingleton(TimeProvider.System);
                services.AddRepository<SplitTableRecord, Guid>();
                services.AddRepository<SoftDeletedSplitRecord, Guid>();
                services.AddRepository<CustomSplitRecord, Guid>();
                services.AddScoped<ISqlSugarClient>(_ =>
                {
                    var client = new SqlSugarClient(SqlSugarConventions.Apply(new ConnectionConfig { DbType = DbType, ConnectionString = connectionString, IsAutoCloseConnection = true }));
                    if (hooked)
                    {
                        client.Aop.OnLogExecuted = (sql, _) => OnExecuted(client, sql);
                    }

                    return client;
                });
            });
    }

    /// <summary>
    /// 一条语句执行完：写事务里读过分表就触发插队的写入
    /// </summary>
    /// <param name="client">执行语句的客户端</param>
    /// <param name="sql">执行过的语句</param>
    private void OnExecuted(SqlSugarClient client, string sql)
    {
        // 没有待触发的写入，或不是写事务里读分表：照常继续
        if (_rival is null || client.Ado.Transaction is null || !sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || !sql.Contains("split_records_2026", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // 先取下再执行；回调是同步的，等对方提交完才让原来的写入继续
        var rival = _rival;
        _rival = null;
        Task.Run(rival).GetAwaiter().GetResult();
    }

    /// <summary>
    /// 在一次单独的调用里读出一条、改掉并写回
    /// </summary>
    /// <typeparam name="TRecord">分表实体</typeparam>
    /// <param name="host">宿主</param>
    /// <param name="id">记录的标识</param>
    /// <param name="change">要做的改动</param>
    private static async Task RewriteAsync<TRecord>(TestHost host, Guid id, Action<TRecord> change)
        where TRecord : class, IEntity<Guid>
        => (await RunAsync(host, async ctx =>
        {
            var record = (await Repository<TRecord>(ctx).FindAsync(id, ctx.CancellationToken)).ValueOrThrow();
            change(record);
            return await Repository<TRecord>(ctx).UpdateAsync(record, ctx.CancellationToken);
        })).ThrowIfFailure();

    /// <summary>
    /// 读出一条记录的内容
    /// </summary>
    /// <param name="host">宿主</param>
    /// <param name="id">记录的标识</param>
    /// <returns>内容</returns>
    private static async Task<string> TextAsync(TestHost host, Guid id)
    {
        var text = string.Empty;
        (await RunAsync(host, async ctx =>
        {
            text = (await Repository<SplitTableRecord>(ctx).FindAsync(id, ctx.CancellationToken)).ValueOrThrow().Text;
            return Result.Success();
        })).ThrowIfFailure();
        return text;
    }

    /// <summary>
    /// 取调用作用域内的仓储
    /// </summary>
    /// <typeparam name="TRecord">分表实体</typeparam>
    /// <param name="context">调用上下文</param>
    /// <returns>仓储</returns>
    private static IRepository<TRecord, Guid> Repository<TRecord>(InvocationContext context)
        where TRecord : class, IEntity<Guid>
        => context.Services.GetRequiredService<IRepository<TRecord, Guid>>();

    /// <summary>
    /// 逐项结果折叠成一个，第一个失败即整体失败
    /// </summary>
    /// <param name="results">逐项结果</param>
    /// <returns>第一个失败；没有失败时为成功</returns>
    private static Result Fold(IReadOnlyList<Result> results) => results.FirstOrDefault(static r => r.IsFailure, Result.Success());

    /// <summary>
    /// 在一次完整管道调用内执行动作，返回值作为调用结果
    /// </summary>
    /// <param name="host">宿主</param>
    /// <param name="action">要执行的动作</param>
    /// <returns>调用结果</returns>
    private static async Task<Result> RunAsync(TestHost host, Func<InvocationContext, ValueTask<Result>> action)
        => await host.InvokeAsync(async context => context.SetOutcome(await action(context)));
}
