// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 应用发布消息的入口
/// </summary>
/// <remarks>
/// 主题不合法返回 <see cref="MessagingErrors.InvalidTopic"/>。批量发布按 <c>spec/conventions/batch-first.md</c>：结果与入参顺序一一对应，单条是它的特例，空集合不触代理
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IMessagePublisher
{
    /// <summary>
    /// 发布
    /// </summary>
    /// <param name="topic">主题，须合主题文法</param>
    /// <param name="envelope">消息信封</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已交给代理（或写进发件箱）为成功；主题不合法、队列已满等为失败</returns>
    ValueTask<Result> PublishAsync(string topic, MessageEnvelope envelope, CancellationToken cancellationToken);

    /// <summary>
    /// 批量发布到同一主题，一次交给代理
    /// </summary>
    /// <remarks>
    /// 同一主题内保持入参顺序，重复 <see cref="MessageEnvelope.Id"/> 照发（去重是消费端的事）。主题不合法时每一项都是 <see cref="MessagingErrors.InvalidTopic"/>
    /// </remarks>
    /// <param name="topic">主题，须合主题文法</param>
    /// <param name="envelopes">要发布的信封</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="envelopes"/> 同序、等长的逐项结果</returns>
    ValueTask<IReadOnlyList<Result>> PublishManyAsync(string topic, IReadOnlyList<MessageEnvelope> envelopes, CancellationToken cancellationToken);
}
