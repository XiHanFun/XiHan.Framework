// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 应用排期延迟消息的入口
/// </summary>
/// <remarks>
/// 能力 <c>messaging.delayed@1</c>（RFC-0009「延迟投递」，ADR-0366）：不早于 <see cref="ScheduledMessage.NotBefore"/> 投递，不保证准点与顺序，至少一次，不提供取消（失效由处理方判断）。有活动工作单元且装配了发件箱时写进发件箱、随事务提交，否则直接交给 Provider。
/// 批量按 <c>spec/conventions/batch-first.md</c>：结果与入参同序、等长，单条是它的特例，空集合不触代理。Provider 不提供这项能力时容器里没有它，不会退化成立即发布
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IMessageScheduler
{
    /// <summary>
    /// 排期一条消息
    /// </summary>
    ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// 批量排期到同一主题
    /// </summary>
    /// <remarks>
    /// 主题不合法时每一项都是 <see cref="MessagingErrors.InvalidTopic"/>；排期已满时整批每一项都是 <see cref="MessagingErrors.ScheduleFull"/>，不写入半批；重复的 <see cref="Envelopes.MessageEnvelope.Id"/> 照排
    /// </remarks>
    ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken);
}
