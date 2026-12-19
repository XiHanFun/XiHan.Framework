// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
