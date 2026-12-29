// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Mcp.Tests;

/// <summary>
/// 同一实现登记在多个操作 ID 下
/// </summary>
/// <remarks>
/// 回显上下文里的操作 ID 与绑定到的字段；名字为 <c>fail</c> 时返回冲突
/// </remarks>
internal sealed class OrdersOperation : IOperation<OrderRequest, OrderReply>
{
    /// <inheritdoc />
    public ValueTask<Result<OrderReply>> HandleAsync(OrderRequest request, InvocationContext context)
    {
        context.Services.GetService<OriginLog>()?.Record(context);
        context.Services.GetService<CallLog>()?.Record(context);
        if (request.Name == "fail")
        {
            return ValueTask.FromResult<Result<OrderReply>>(Error.Conflict("ORDERS_CONFLICT_001", "orders.order.rejected"));
        }

        var operation = context.FindOperation().Map(static d => d.Id).ValueOr("-");
        return ValueTask.FromResult(Result.Success(new OrderReply(operation, request.Id, request.Name, request.Page, request.Tags ?? [], request.Reason)));
    }
}
