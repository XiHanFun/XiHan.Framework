// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

namespace SimpleApp.Orders;

/// <summary>
/// 订单事件处理器
/// </summary>
/// <remarks>
/// 收到的是 <see cref="OrderPlaced"/> 领域事件派发成的 <c>orders.placed</c> 消息；消息经完整管道派发，这里能看到租户等上下文
/// </remarks>
/// <param name="counter">订单事件的计数器</param>
public sealed class OrderPlacedHandler(OrderEventCounter counter) : IMessageHandler
{
    /// <summary>
    /// 每收到一条订单消息计数加一，总是返回成功
    /// </summary>
    /// <remarks>
    /// 失败时返回的错误会让消息进入重试与死信流程
    /// </remarks>
    /// <param name="delivery">收到的投递</param>
    /// <param name="context">派发这条消息的调用上下文</param>
    /// <returns>总是成功</returns>
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        counter.Increment();
        return ValueTask.FromResult(Result.Success());
    }
}
