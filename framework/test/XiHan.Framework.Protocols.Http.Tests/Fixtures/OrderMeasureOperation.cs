// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 原样返回计量请求的操作
/// </summary>
internal sealed class OrderMeasureOperation : IOperation<OrderMeasureRequest, OrderMeasureRequest>
{
    /// <inheritdoc />
    public ValueTask<Result<OrderMeasureRequest>> HandleAsync(OrderMeasureRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(request));
}
