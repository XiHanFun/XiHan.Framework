// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 延迟投递的消息传输，Provider 实现它
/// </summary>
/// <remarks>
/// 提供 <c>messaging.delayed@1</c> 的 Provider 注册它；应用经 <see cref="IMessageScheduler"/> 排期，不直接用它。到期的消息进入主题，此后与发布的消息相同；到期时没有订阅者的主题按发布的规则丢弃。
/// 成功表示已收下（持久化的实现得到存储的确认）。排期已满时整批返回 <see cref="MessagingErrors.ScheduleFull"/>；基础设施失败整批抛出携带 <see cref="MessagingErrors.BrokerUnavailable"/> 的 <see cref="FrameworkException"/>。主题由调用方校验，收到不合法主题是装配错误
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IDelayedMessageBroker
{
    /// <summary>
    /// 排期一条消息
    /// </summary>
    /// <param name="topic">主题</param>
    /// <param name="message">要排期的消息：信封与最早投递时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>代理已收下为成功；排期已满时为失败</returns>
    ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// 批量排期到同一主题，一次交给代理
    /// </summary>
    /// <remarks>
    /// 结果与入参同序、等长，空集合不触代理
    /// </remarks>
    /// <param name="topic">主题</param>
    /// <param name="messages">要排期的消息，每条各带最早投递时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="messages"/> 同序、等长的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken);
}
