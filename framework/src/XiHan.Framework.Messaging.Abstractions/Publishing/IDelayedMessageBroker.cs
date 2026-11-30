// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
    ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// 批量排期到同一主题，一次交给代理
    /// </summary>
    /// <remarks>
    /// 结果与入参同序、等长，空集合不触代理
    /// </remarks>
    ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken);
}
