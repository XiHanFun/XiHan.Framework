// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Primitives.Tests.Results;

/// <summary>
/// <see cref="ResultExtensions"/>：逐项结果里的第一个失败
/// </summary>
public sealed class ResultExtensionsTests
{
    [Fact]
    public void FirstFailure_ReturnsTheFirstFailure_InItemOrder()
    {
        var first = Error.NotFound("ORDERS_NOTFOUND_001", "orders.order.not_found");
        var second = Error.Conflict("ORDERS_CONFLICT_001", "orders.order.conflict");

        Assert.Equal(first, new Result[] { Result.Success(), first, second }.FirstFailure().Error);
        Assert.Equal(first, new Result<int>[] { 1, first, second }.FirstFailure().Error);
    }

    [Fact]
    public void FirstFailure_IsSuccess_WhenEverythingSucceededOrThereIsNothing()
    {
        Assert.True(new[] { Result.Success(), Result.Success() }.FirstFailure().IsSuccess);
        Assert.True(Array.Empty<Result>().FirstFailure().IsSuccess);
        Assert.True(new Result<int>[] { 1, 2 }.FirstFailure().IsSuccess);
        Assert.Throws<ArgumentNullException>(static () => ((IEnumerable<Result>)null!).FirstFailure());
    }
}
