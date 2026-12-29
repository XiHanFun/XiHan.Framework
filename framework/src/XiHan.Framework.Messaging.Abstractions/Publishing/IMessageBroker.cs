// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 消息传输，Provider 实现它
/// </summary>
/// <remarks>
/// 发布、按订阅（主题加方式）消费、至少一次投递、按 <see cref="MessagingOptions.MaxAttempts"/> 重试后死信（广播订阅到上限后丢弃）。基础设施失败抛出携带 <see cref="MessagingErrors.BrokerUnavailable"/> 的 <see cref="FrameworkException"/>；队列已满返回 <see cref="MessagingErrors.QueueFull"/>。主题由发布者校验，代理收到不合法主题是装配错误
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IMessageBroker
{
    /// <summary>
    /// 发布
    /// </summary>
    /// <param name="topic">主题，由调用方校验过</param>
    /// <param name="envelope">消息信封</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>代理已收下为成功；队列已满时为失败</returns>
    ValueTask<Result> PublishAsync(string topic, MessageEnvelope envelope, CancellationToken cancellationToken);

    /// <summary>
    /// 批量发布到同一主题，用代理的原生批量一次完成
    /// </summary>
    /// <remarks>
    /// 结果与入参顺序一一对应，主题内保持入参顺序，空集合不触代理。基础设施失败整批抛出；容量不足时整批返回 <see cref="MessagingErrors.QueueFull"/>，不写入半批
    /// </remarks>
    /// <param name="topic">主题，由调用方校验过</param>
    /// <param name="envelopes">要发布的信封</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="envelopes"/> 同序、等长的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> PublishManyAsync(string topic, IReadOnlyList<MessageEnvelope> envelopes, CancellationToken cancellationToken);

    /// <summary>
    /// 开始消费这些订阅，每条消息调用 <paramref name="dispatch"/>
    /// </summary>
    /// <remarks>
    /// 每个订阅（主题加方式）一份消费：竞争订阅在订阅了主题的实例之间分摊，广播订阅每个实例各一份（RFC-0009「订阅方式」）；投递的 <see cref="MessageDelivery.Mode"/> 是它来自的订阅的方式
    /// </remarks>
    /// <param name="subscriptions">要消费的订阅；为空时只启动代理、不消费</param>
    /// <param name="dispatch">把一次投递交给处理器的委托</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task StartAsync(IReadOnlyCollection<MessageSubscription> subscriptions, MessageDispatch dispatch, CancellationToken cancellationToken);

    /// <summary>
    /// 停止消费并等待进行中的投递结束
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    Task StopAsync(CancellationToken cancellationToken);
}
