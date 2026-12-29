// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Conformance;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.InMemory.Tests;

/// <summary>
/// 记下投递后一直等到取消的处理器
/// </summary>
/// <remarks>
/// 模拟宿主停止时还在处理的投递
/// </remarks>
internal sealed class BlockingHandler(DeliveryLog log) : IMessageHandler
{
    /// <inheritdoc />
    public async ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(context);
        log.Record(new ReceivedMessage(delivery, new Dictionary<string, string>(context.Baggage, StringComparer.Ordinal), context.TraceId));
        await Task.Delay(Timeout.Infinite, context.CancellationToken);
        return Result.Success();
    }
}
