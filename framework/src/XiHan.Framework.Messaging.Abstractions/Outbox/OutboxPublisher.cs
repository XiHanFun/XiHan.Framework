// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Outbox;

/// <summary>
/// 事务性发布者
/// </summary>
/// <remarks>
/// 有活动工作单元时写入发件箱表（随业务事务提交或回滚），否则直接发布到代理。批量发布用仓储的批量新增一次写入。在调用内发布时先从当前调用补齐信封缺失的扩展（<c>traceparent</c>、租户、主体、关联、区域，RFC-0009「信封」），写进发件箱的就是补齐后的信封
/// </remarks>
/// <param name="unitOfWork">当前作用域的工作单元</param>
/// <param name="outbox">发件箱仓储</param>
/// <param name="ids">发件箱消息的 ID 生成器</param>
/// <param name="broker">没有活动工作单元时直接发布的目标代理</param>
/// <param name="timeProvider">时间源</param>
/// <param name="invocation">当前调用的访问器；为 <see langword="null"/> 时不补扩展</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class OutboxPublisher(IUnitOfWork unitOfWork, IRepository<OutboxMessage, Guid> outbox, IIdGenerator<Guid> ids, IMessageBroker broker, TimeProvider timeProvider, IInvocationAccessor? invocation = null) : IMessagePublisher
{
    /// <summary>
    /// 当前作用域的工作单元
    /// </summary>
    /// <remarks>
    /// 活动时消息随它提交或回滚
    /// </remarks>
    private readonly IUnitOfWork _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));

    /// <summary>
    /// 发件箱仓储
    /// </summary>
    private readonly IRepository<OutboxMessage, Guid> _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));

    /// <summary>
    /// 发件箱消息的 ID 生成器
    /// </summary>
    private readonly IIdGenerator<Guid> _ids = ids ?? throw new ArgumentNullException(nameof(ids));

    /// <summary>
    /// 没有活动工作单元时直接发布的目标代理
    /// </summary>
    private readonly IMessageBroker _broker = broker ?? throw new ArgumentNullException(nameof(broker));

    /// <summary>
    /// 时间源
    /// </summary>
    /// <remarks>
    /// 记消息创建时间
    /// </remarks>
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <summary>
    /// 当前调用的访问器
    /// </summary>
    /// <remarks>
    /// 发布时从它取调用上下文补齐扩展
    /// </remarks>
    private readonly IInvocationAccessor? _invocation = invocation;

    /// <inheritdoc />
    public async ValueTask<Result> PublishAsync(string topic, MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        // 主题不合法：既不写发件箱也不碰代理
        if (!TopicName.IsValid(topic))
        {
            return DirectPublisher.InvalidTopic(topic);
        }

        // 先从当前调用补齐租户、追踪等扩展：投递循环发出时已经不在这次调用里
        envelope = InvocationEnvelopes.Enrich(envelope, _invocation);
        // 没有活动工作单元就没有可依附的事务，直接发布；有则写入发件箱，随业务事务提交或回滚，由投递循环发出
        if (_unitOfWork.State != UnitOfWorkState.Active)
        {
            return await _broker.PublishAsync(topic, envelope, cancellationToken).ConfigureAwait(false);
        }

        return await _outbox.AddAsync(Message(topic, envelope, _timeProvider.GetUtcNow()), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> PublishManyAsync(string topic, IReadOnlyList<MessageEnvelope> envelopes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelopes);
        // 主题不合法：整批每一项都是同一个错误
        if (!TopicName.IsValid(topic))
        {
            return DirectPublisher.Repeat(DirectPublisher.InvalidTopic(topic), envelopes.Count);
        }

        // 空集合：不写发件箱，也不碰代理
        if (envelopes.Count == 0)
        {
            return [];
        }

        envelopes = InvocationEnvelopes.Enrich(envelopes, _invocation);
        // 没有活动工作单元就没有可依附的事务：整批直接发布
        if (_unitOfWork.State != UnitOfWorkState.Active)
        {
            return await _broker.PublishManyAsync(topic, envelopes, cancellationToken).ConfigureAwait(false);
        }

        // 整批一次写入发件箱表：与业务写入同一事务，提交后由投递循环按主题批量发出
        var now = _timeProvider.GetUtcNow();
        var messages = new OutboxMessage[envelopes.Count];
        for (var index = 0; index < envelopes.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(envelopes[index]);
            messages[index] = Message(topic, envelopes[index], now);
        }

        return await _outbox.AddRangeAsync(messages, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 把信封编码成一条发件箱消息
    /// </summary>
    /// <param name="topic">主题</param>
    /// <param name="envelope">消息信封</param>
    /// <param name="now">当前时刻</param>
    /// <returns>一条立即到期的发件箱行</returns>
    private OutboxMessage Message(string topic, MessageEnvelope envelope, DateTimeOffset now) => new()
    {
        Id = _ids.NewId(),
        Topic = topic,
        Payload = CloudEventsFormat.Encode(envelope),
        CreatedAt = now,
        NextAttemptAt = now,
    };
}
