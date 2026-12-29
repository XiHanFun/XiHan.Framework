// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// <see cref="RepositoryExtensions"/> 的用例
/// </summary>
/// <remarks>
/// 常用读取发出的查询、按条件写入的查询校验、Provider 不支持时的错误
/// </remarks>
public sealed class RepositoryExtensionsTests
{
    /// <summary>
    /// 有内容的一行
    /// </summary>
    private static readonly Widget _row = new() { Id = Guid.CreateVersion7(), Name = "a", Rank = 1 };

    [Fact]
    public async Task ListAll_AsksOnce_Unbounded_OrderedByIdLast()
    {
        var repository = new PlainRepository<Widget>(_row);

        await repository.ListAllAsync(static w => w.Rank > 0, TestContext.Current.CancellationToken);
        await repository.ListAllAsync(EntityQuery.All<Widget>().OrderBy(static w => w.Name), TestContext.Current.CancellationToken);
        await repository.ListAllAsync(EntityQuery.All<Widget>().OrderBy(static w => w.Id, descending: true), TestContext.Current.CancellationToken);

        Assert.Equal(3, repository.Queries.Count);
        Assert.All(repository.Queries, static query => Assert.True(query.Unbounded));
        Assert.NotNull(repository.Queries[0].Filter);
        Assert.Single(repository.Queries[0].Orderings);
        Assert.Equal(2, repository.Queries[1].Orderings.Count);
        Assert.Contains(nameof(Widget.Name), repository.Queries[1].Orderings[0].KeySelector.ToString(), StringComparison.Ordinal);
        Assert.Contains(nameof(Widget.Id), repository.Queries[1].Orderings[1].KeySelector.ToString(), StringComparison.Ordinal);
        // 已经按标识排过的不再追加，方向照查询的
        Assert.True(Assert.Single(repository.Queries[2].Orderings).Descending);
    }

    [Fact]
    public async Task ListAll_RejectsPagedQueries()
    {
        var repository = new PlainRepository<Widget>();

        await Assert.ThrowsAsync<ArgumentException>(async () => await repository.ListAllAsync(EntityQuery.All<Widget>().Page(0, 10), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(async () => await repository.ListAllAsync(EntityQuery.All<Widget>().Page(1, EntityQuery.DefaultMaxTake), TestContext.Current.CancellationToken));
        Assert.Empty(repository.Queries);
    }

    [Fact]
    public async Task First_TakesOneRow_OrderedByIdUnlessTheQueryOrders()
    {
        var repository = new PlainRepository<Widget>(_row);

        var first = await repository.FirstAsync(static w => w.Rank > 0, TestContext.Current.CancellationToken);
        await repository.FirstAsync(EntityQuery.All<Widget>().OrderBy(static w => w.Name), TestContext.Current.CancellationToken);
        var none = await new PlainRepository<Widget>().FirstAsync(static w => w.Rank > 0, TestContext.Current.CancellationToken);

        Assert.Same(_row, first.ValueOrThrow());
        Assert.False(none.HasValue);
        Assert.All(repository.Queries, static query => Assert.Equal(1, query.Take));
        Assert.Contains(nameof(Widget.Id), Assert.Single(repository.Queries[0].Orderings).KeySelector.ToString(), StringComparison.Ordinal);
        Assert.Contains(nameof(Widget.Name), Assert.Single(repository.Queries[1].Orderings).KeySelector.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Any_TakesAtMostOneRow_WithoutOrdering()
    {
        var repository = new PlainRepository<Widget>(_row);

        Assert.True(await repository.AnyAsync(static w => w.Rank > 0, TestContext.Current.CancellationToken));
        Assert.True(await repository.AnyAsync(EntityQuery.All<Widget>().OrderBy(static w => w.Name), TestContext.Current.CancellationToken));
        Assert.False(await new PlainRepository<Widget>().AnyAsync(static w => w.Rank > 0, TestContext.Current.CancellationToken));

        Assert.All(repository.Queries, static query =>
        {
            Assert.Equal(1, query.Take);
            Assert.Empty(query.Orderings);
        });
    }

    [Fact]
    public async Task Count_And_FindMap_ForwardToTheRepository()
    {
        var repository = new PlainRepository<Widget>(_row);

        Assert.Equal(1, await repository.CountAsync(static w => w.Rank > 0, TestContext.Current.CancellationToken));
        Assert.NotNull(Assert.Single(repository.Queries).Filter);
        var map = await repository.FindMapAsync([_row.Id, Guid.CreateVersion7()], TestContext.Current.CancellationToken);
        Assert.Same(_row, Assert.Single(map).Value);
        Assert.True(map.ContainsKey(_row.Id));
    }

    [Fact]
    public async Task ConditionalWrites_ReachTheProvider_WithColumnsAndOptions()
    {
        var recorded = new ConditionalRepository();
        IRepository<Widget, Guid> repository = recorded;

        var updated = await repository.UpdateWhereAsync(static w => w.Rank > 0, static set => set.Set(static w => w.Name, "x").Set(static w => w.Rank, static w => w.Rank + 1), TestContext.Current.CancellationToken);
        Assert.Equal(3, updated.ValueOrThrow());
        Assert.Equal([nameof(Widget.Name), nameof(Widget.Rank)], recorded.Updated);
        Assert.True(recorded.Options?.AsModification);

        await repository.UpdateWhereAsync(static w => w.Rank > 0, static set => set.Set(static w => w.Name, "x"), new UpdateWhereOptions { AsModification = false }, TestContext.Current.CancellationToken);
        Assert.False(recorded.Options?.AsModification);

        Assert.Equal(3, (await repository.PurgeWhereAsync(static w => w.Rank > 0, TestContext.Current.CancellationToken)).ValueOrThrow());
        // 清除可以带已软删除的行，本来就会一起删
        Assert.Equal(3, (await repository.PurgeWhereAsync(EntityQuery.All<Widget>().Where(static w => w.Rank > 0) with { IncludeDeleted = true }, TestContext.Current.CancellationToken)).ValueOrThrow());
        Assert.Equal(4, recorded.Queries.Count);
    }

    [Fact]
    public async Task ConditionalWrites_RejectQueriesThatAreNotJustCriteria()
    {
        var recorded = new ConditionalRepository();
        // 应用注入的是接口：按接口调用才走到核对查询的扩展方法
        IRepository<Widget, Guid> repository = recorded;
        var filtered = EntityQuery.All<Widget>().Where(static w => w.Rank > 0);
        EntityQuery<Widget>[] rejected =
        [
            EntityQuery.All<Widget>(),
            filtered.OrderBy(static w => w.Name),
            filtered with { Skip = 1 },
            filtered with { Take = 10 },
        ];

        foreach (var query in rejected)
        {
            await Assert.ThrowsAsync<ArgumentException>(async () => await repository.UpdateWhereAsync(query, static set => set.Set(static w => w.Rank, 1), TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentException>(async () => await repository.PurgeWhereAsync(query, TestContext.Current.CancellationToken));
        }

        await Assert.ThrowsAsync<ArgumentException>(async () => await repository.UpdateWhereAsync(filtered with { IncludeDeleted = true }, static set => set.Set(static w => w.Rank, 1), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(async () => await repository.UpdateWhereAsync(filtered, static _ => { }, TestContext.Current.CancellationToken));
        Assert.Empty(recorded.Queries);
    }

    [Fact]
    public async Task MissingCapabilities_AreReported_NotEmulated()
    {
        var repository = new PlainRepository<Widget>(_row);

        var updated = await repository.UpdateWhereAsync(static w => w.Rank > 0, static set => set.Set(static w => w.Rank, 1), TestContext.Current.CancellationToken);
        Assert.Equal(PersistenceErrors.NotSupported, updated.Error?.Code);
        Assert.Equal(PersistenceMessages.RepositoryCapabilityNotSupported, updated.Error?.MessageKey);
        Assert.Equal(PersistenceErrors.NotSupported, (await repository.PurgeWhereAsync(static w => w.Rank > 0, TestContext.Current.CancellationToken)).Error?.Code);

        // 读取没有结果可以返回错误，只能抛出
        Assert.Equal(PersistenceErrors.NotSupported, (await Assert.ThrowsAnyAsync<FrameworkException>(async () => await repository.FindForUpdateAsync(_row.Id, TestContext.Current.CancellationToken))).Code);
        Assert.Equal(PersistenceErrors.NotSupported, (await Assert.ThrowsAnyAsync<FrameworkException>(async () => await repository.FindManyForUpdateAsync([_row.Id], TestContext.Current.CancellationToken))).Code);
        Assert.Empty(repository.Queries);
    }
}
