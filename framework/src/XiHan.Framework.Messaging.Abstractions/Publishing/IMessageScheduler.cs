// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
    /// <param name="topic">主题，须合主题文法</param>
    /// <param name="message">要排期的消息：信封与最早投递时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已收下为成功；主题不合法、排期已满等为失败</returns>
    ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// 批量排期到同一主题
    /// </summary>
    /// <remarks>
    /// 主题不合法时每一项都是 <see cref="MessagingErrors.InvalidTopic"/>；排期已满时整批每一项都是 <see cref="MessagingErrors.ScheduleFull"/>，不写入半批；重复的 <see cref="Envelopes.MessageEnvelope.Id"/> 照排
    /// </remarks>
    /// <param name="topic">主题，须合主题文法</param>
    /// <param name="messages">要排期的消息，每条各带最早投递时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="messages"/> 同序、等长的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken);
}
