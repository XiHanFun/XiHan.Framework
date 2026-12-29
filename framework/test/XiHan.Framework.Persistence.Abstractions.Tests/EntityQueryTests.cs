// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Kernel;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// <see cref="EntityQuery{T}"/> 的默认值、过滤组合、排序追加、分页与参数校验
/// </summary>
public sealed class EntityQueryTests
{
    [Fact]
    public void All_HasNoFilter_DefaultPaging()
    {
        var query = EntityQuery.All<Widget>();

        Assert.Null(query.Filter);
        Assert.Empty(query.Orderings);
        Assert.Equal(0, query.Skip);
        Assert.Equal(EntityQuery.DefaultMaxTake, query.Take);
        Assert.False(query.IncludeDeleted);
    }

    [Fact]
    public void Where_ComposesFiltersWithAnd()
    {
        var query = EntityQuery.All<Widget>()
            .Where(new Specification<Widget>(static w => w.Rank > 1))
            .Where(new Specification<Widget>(static w => w.Name.StartsWith('a')));

        Assert.NotNull(query.Filter);
        Assert.True(query.Filter.IsSatisfiedBy(new Widget { Name = "abc", Rank = 2 }));
        Assert.False(query.Filter.IsSatisfiedBy(new Widget { Name = "abc", Rank = 1 }));
        Assert.False(query.Filter.IsSatisfiedBy(new Widget { Name = "xyz", Rank = 2 }));
    }

    [Fact]
    public void OrderBy_AppendsInOrder_AndPageSetsBounds()
    {
        var query = EntityQuery.All<Widget>()
            .OrderBy(static w => w.Rank, descending: true)
            .OrderBy(static w => w.Name)
            .Page(10, 20);

        Assert.Equal(2, query.Orderings.Count);
        Assert.True(query.Orderings[0].Descending);
        Assert.False(query.Orderings[1].Descending);
        Assert.Equal(10, query.Skip);
        Assert.Equal(20, query.Take);
        // 查询不可变：派生不影响共享的 All 实例
        Assert.Empty(EntityQuery.All<Widget>().Orderings);
    }

    [Fact]
    public void Page_RejectsNegativeSkip_AndTakeOutsideOneToTheMaximum()
    {
        // 构不成查询的值是编程错误
        Assert.Throws<ArgumentOutOfRangeException>(static () => EntityQuery.All<Widget>().Page(-1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(static () => EntityQuery.All<Widget>().Page(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(static () => EntityQuery.All<Widget>() with { Take = -5 });
        // 上限是校验而不是截断：超过就以带码的异常拒绝（调用里转为校验结果），等于上限照常
        Assert.Equal(EntityQuery.DefaultMaxTake, EntityQuery.All<Widget>().Page(0, EntityQuery.DefaultMaxTake).Take);
        Assert.Equal(PersistenceErrors.TakeExceeded, Assert.ThrowsAny<FrameworkException>(static () => EntityQuery.All<Widget>().Page(0, EntityQuery.DefaultMaxTake + 1)).Code);
        Assert.Equal(PersistenceErrors.TakeExceeded, Assert.ThrowsAny<FrameworkException>(static () => EntityQuery.All<Widget>() with { Take = int.MaxValue }).Code);
        Assert.Throws<ArgumentNullException>(static () => EntityQuery.All<Widget>().Where((ISpecification<Widget>)null!));
        Assert.Throws<ArgumentNullException>(static () => EntityQuery.All<Widget>().Where((Expression<Func<Widget, bool>>)null!));
        Assert.Throws<ArgumentNullException>(static () => EntityQuery.All<Widget>().OrderBy(null!));
    }

    [Fact]
    public void Where_TakesALambda_AndComposesItWithEarlierFilters()
    {
        var query = EntityQuery.All<Widget>().Where(static w => w.Rank > 1).Where(static w => w.Name == "abc");

        Assert.NotNull(query.Filter);
        Assert.True(query.Filter.IsSatisfiedBy(new Widget { Name = "abc", Rank = 2 }));
        Assert.False(query.Filter.IsSatisfiedBy(new Widget { Name = "abc", Rank = 1 }));
        Assert.False(query.Filter.IsSatisfiedBy(new Widget { Name = "xyz", Rank = 2 }));
    }

    [Fact]
    public void Unbounded_RequiresRevisionTwo_AndRejectsPaging()
    {
        var bounded = EntityQuery.All<Widget>();
        var unbounded = bounded with { Unbounded = true };

        // 只有用到不限条数的查询才要求修订 2，其余查询旧 Provider 照常服务
        Assert.True(bounded.Validate(1).IsSuccess);
        Assert.Equal(KernelErrors.QueryRevisionUnsupported, unbounded.Validate(1).Error?.Code);
        Assert.True(unbounded.Validate(EntityQuery<Widget>.Revision).IsSuccess);

        // 与分页先后设置都不行
        Assert.Throws<ArgumentException>(() => unbounded with { Skip = 1 });
        Assert.Throws<ArgumentException>(() => unbounded with { Take = 10 });
        Assert.Throws<ArgumentException>(() => bounded.Page(0, 10) with { Unbounded = true });
        Assert.Throws<ArgumentException>(() => bounded.Page(5, EntityQuery.DefaultMaxTake) with { Unbounded = true });
        // 关掉之后可以照常分页
        Assert.Equal(10, (unbounded with { Unbounded = false, Take = 10 }).Take);
    }
}
