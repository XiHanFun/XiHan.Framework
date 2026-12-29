// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 直接交给 Provider 的排期
/// </summary>
/// <remarks>
/// 没有装配发件箱时的 <see cref="IMessageScheduler"/>。在调用内排期时先从当前调用补齐信封缺失的扩展，与 <see cref="DirectPublisher"/> 相同（RFC-0009「延迟投递」）
/// </remarks>
/// <param name="broker">提供延迟投递的代理</param>
/// <param name="invocation">当前调用的访问器；为 <see langword="null"/> 时不补扩展</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class DirectScheduler(IDelayedMessageBroker broker, IInvocationAccessor? invocation) : IMessageScheduler
{
    /// <summary>
    /// 不补扩展的直接排期
    /// </summary>
    /// <param name="broker">提供延迟投递的代理</param>
    public DirectScheduler(IDelayedMessageBroker broker)
        : this(broker, null)
    {
    }

    /// <summary>
    /// 提供延迟投递的代理
    /// </summary>
    private readonly IDelayedMessageBroker _broker = broker ?? throw new ArgumentNullException(nameof(broker));

    /// <summary>
    /// 当前调用的访问器
    /// </summary>
    /// <remarks>
    /// 排期时从它取调用上下文补齐扩展
    /// </remarks>
    private readonly IInvocationAccessor? _invocation = invocation;

    /// <inheritdoc />
    public async ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return (await ScheduleManyAsync(topic, [message], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        // 主题不合法：整批每一项都是同一个错误，不碰代理
        if (!TopicName.IsValid(topic))
        {
            return ValueTask.FromResult(DirectPublisher.Repeat(DirectPublisher.InvalidTopic(topic), messages.Count));
        }

        // 空集合不碰代理；其余从当前调用补齐扩展后一次交给代理
        return messages.Count == 0
            ? ValueTask.FromResult<IReadOnlyList<Result>>([])
            : _broker.ScheduleManyAsync(topic, InvocationEnvelopes.Enrich(messages, _invocation), cancellationToken);
    }
}
