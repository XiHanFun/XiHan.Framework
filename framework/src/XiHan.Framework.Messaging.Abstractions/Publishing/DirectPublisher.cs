// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 直接发布到代理
/// </summary>
/// <remarks>
/// 在调用内发布时先从当前调用补齐信封缺失的扩展（<c>traceparent</c>、租户、主体、关联、区域，RFC-0009「信封」），信封已有的扩展保持不变
/// </remarks>
/// <param name="broker">目标代理</param>
/// <param name="invocation">当前调用的访问器；为 <see langword="null"/> 时不补扩展</param>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class DirectPublisher(IMessageBroker broker, IInvocationAccessor? invocation) : IMessagePublisher
{
    /// <summary>
    /// 不补扩展的直接发布
    /// </summary>
    /// <param name="broker">目标代理</param>
    public DirectPublisher(IMessageBroker broker)
        : this(broker, null)
    {
    }

    /// <summary>
    /// 目标代理
    /// </summary>
    private readonly IMessageBroker _broker = broker ?? throw new ArgumentNullException(nameof(broker));

    /// <summary>
    /// 当前调用的访问器
    /// </summary>
    /// <remarks>
    /// 发布时从它取调用上下文补齐扩展
    /// </remarks>
    private readonly IInvocationAccessor? _invocation = invocation;

    /// <inheritdoc />
    public ValueTask<Result> PublishAsync(string topic, MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return TopicName.IsValid(topic)
            ? _broker.PublishAsync(topic, InvocationEnvelopes.Enrich(envelope, _invocation), cancellationToken)
            : ValueTask.FromResult<Result>(InvalidTopic(topic));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> PublishManyAsync(string topic, IReadOnlyList<MessageEnvelope> envelopes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelopes);
        // 主题不合法：整批每一项都是同一个错误，不碰代理
        if (!TopicName.IsValid(topic))
        {
            return ValueTask.FromResult(Repeat(InvalidTopic(topic), envelopes.Count));
        }

        // 空集合不碰代理；其余从当前调用补齐扩展后一次交给代理
        return envelopes.Count == 0
            ? ValueTask.FromResult<IReadOnlyList<Result>>([])
            : _broker.PublishManyAsync(topic, InvocationEnvelopes.Enrich(envelopes, _invocation), cancellationToken);
    }

    /// <summary>
    /// 构造主题不合法的错误
    /// </summary>
    /// <param name="topic">不合法的主题</param>
    /// <returns>验证错误，带上这个主题</returns>
    internal static Error InvalidTopic(string topic) => Error.Validation(MessagingErrors.InvalidTopic, MessagingMessages.InvalidTopic, MessageArguments.Of(("topic", topic)));

    /// <summary>
    /// 同一结果重复给每一项（主题不合法时整批同一错误）
    /// </summary>
    /// <param name="result">要重复的结果</param>
    /// <param name="count">项数，与入参等长</param>
    /// <returns>每一项都是同一结果的列表</returns>
    internal static IReadOnlyList<Result> Repeat(Result result, int count)
    {
        var results = new Result[count];
        Array.Fill(results, result);
        return results;
    }
}
