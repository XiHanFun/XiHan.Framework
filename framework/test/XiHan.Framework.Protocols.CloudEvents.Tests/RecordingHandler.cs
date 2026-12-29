// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.CloudEvents.Tests;

/// <summary>
/// 记录投递的处理器
/// </summary>
/// <remarks>
/// 主题标识为 <c>fail</c> 时返回冲突
/// </remarks>
/// <param name="log">记录</param>
internal sealed class RecordingHandler(DeliveryLog log) : IMessageHandler
{
    /// <inheritdoc />
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        log.Record(delivery, context.Baggage);
        return ValueTask.FromResult(delivery.Envelope.Subject == "fail"
            ? (Result)Error.Conflict("ORDERS_CONFLICT_001", "orders.order.rejected")
            : Result.Success());
    }
}
