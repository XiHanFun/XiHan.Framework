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
/// 事务性排期
/// </summary>
/// <remarks>
/// 有活动工作单元时写入发件箱表（随业务事务提交或回滚），<see cref="OutboxMessage.NotBefore"/> 与 <see cref="OutboxMessage.NextAttemptAt"/> 都是最早投递时刻与写入时刻中较晚的那个，到期由投递循环与首次投递的消息一样按主题成批发布；没有活动工作单元时直接交给 Provider。
/// 批量一次写入；在调用内排期时先从当前调用补齐信封缺失的扩展，写进发件箱的是补齐后的信封（RFC-0009「延迟投递」第 4 条，ADR-0366）
/// </remarks>
/// <param name="unitOfWork">当前作用域的工作单元</param>
/// <param name="outbox">发件箱仓储</param>
/// <param name="ids">发件箱消息的 ID 生成器</param>
/// <param name="broker">没有活动工作单元时直接排期的代理</param>
/// <param name="timeProvider">时间源</param>
/// <param name="invocation">当前调用的访问器；为 <see langword="null"/> 时不补扩展</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class OutboxScheduler(IUnitOfWork unitOfWork, IRepository<OutboxMessage, Guid> outbox, IIdGenerator<Guid> ids, IDelayedMessageBroker broker, TimeProvider timeProvider, IInvocationAccessor? invocation = null) : IMessageScheduler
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
    /// 没有活动工作单元时直接排期的代理
    /// </summary>
    private readonly IDelayedMessageBroker _broker = broker ?? throw new ArgumentNullException(nameof(broker));

    /// <summary>
    /// 时间源
    /// </summary>
    /// <remarks>
    /// 记创建时间，并把已经过去的最早投递时刻抬到写入时刻
    /// </remarks>
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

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
    public async ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        // 主题不合法：整批每一项都是同一个错误
        if (!TopicName.IsValid(topic))
        {
            return DirectPublisher.Repeat(DirectPublisher.InvalidTopic(topic), messages.Count);
        }

        // 空集合：不写发件箱，也不碰代理
        if (messages.Count == 0)
        {
            return [];
        }

        messages = InvocationEnvelopes.Enrich(messages, _invocation);
        // 没有活动工作单元就没有可依附的事务，直接交给 Provider；有则写入发件箱，随业务事务提交或回滚，到期由投递循环发出
        if (_unitOfWork.State != UnitOfWorkState.Active)
        {
            return await _broker.ScheduleManyAsync(topic, messages, cancellationToken).ConfigureAwait(false);
        }

        var now = _timeProvider.GetUtcNow();
        var rows = new OutboxMessage[messages.Count];
        // 逐条编码成发件箱行，最后整批一次写入
        for (var index = 0; index < messages.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(messages[index]);
            // 已经过去的最早投递时刻按写入时刻记：投递循环下一轮就取到，健康项从写入时起算等待
            var due = messages[index].NotBefore > now ? messages[index].NotBefore.ToUniversalTime() : now;
            rows[index] = new OutboxMessage
            {
                Id = _ids.NewId(),
                Topic = topic,
                Payload = CloudEventsFormat.Encode(messages[index].Envelope),
                CreatedAt = now,
                NextAttemptAt = due,
                NotBefore = due,
            };
        }

        return await _outbox.AddRangeAsync(rows, cancellationToken).ConfigureAwait(false);
    }
}
