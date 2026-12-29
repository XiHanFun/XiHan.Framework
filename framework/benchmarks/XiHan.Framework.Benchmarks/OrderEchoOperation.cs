// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Benchmarks;

/// <summary>
/// 把请求原样作为响应交回的操作
/// </summary>
public sealed class OrderEchoOperation : IOperation<OrderSummary, OrderSummary>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "orders.echo";

    /// <inheritdoc />
    public ValueTask<Result<OrderSummary>> HandleAsync(OrderSummary request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(request));
}
