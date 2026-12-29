// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Events;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.DomainEvents;

/// <summary>
/// 领域事件派发器（<see cref="IDomainEventDispatcher"/> 的 Messaging 实现，作用域）
/// </summary>
/// <remarks>
/// 把聚合里的事件按 <see cref="DomainEventRegistry"/> 映射成 CloudEvents 信封，同一主题一次 <see cref="IMessagePublisher.PublishManyAsync"/>（批量优先），全部成功后清空各聚合的缓冲。当前作用域的发布者是发件箱时，事件随业务写入同一事务
/// </remarks>
internal sealed class DomainEventDispatcher : IDomainEventDispatcher
{
    /// <summary>
    /// 登记表
    /// </summary>
    private readonly DomainEventRegistry _registry;

    /// <summary>
    /// 当前作用域的发布者（直接发布或发件箱）
    /// </summary>
    private readonly IMessagePublisher _publisher;

    /// <summary>
    /// 信封标识的生成器
    /// </summary>
    private readonly IIdGenerator<Guid> _ids;

    /// <summary>
    /// 按 <c>type</c> 登记的数据模式
    /// </summary>
    /// <remarks>
    /// 应用没有登记任何模式时为空
    /// </remarks>
    private readonly MessageDataSchemas? _schemas;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="registry">登记表</param>
    /// <param name="publisher">当前作用域的发布者</param>
    /// <param name="ids">信封标识的生成器</param>
    /// <param name="schemas">按 <c>type</c> 登记的数据模式；容器里没有时为 <see langword="null"/></param>
    public DomainEventDispatcher(DomainEventRegistry registry, IMessagePublisher publisher, IIdGenerator<Guid> ids, MessageDataSchemas? schemas = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        _ids = ids ?? throw new ArgumentNullException(nameof(ids));
        _schemas = schemas;
    }

    /// <inheritdoc />
    public async ValueTask<Result> DispatchAsync(IReadOnlyList<IHasDomainEvents> aggregates, string? tenantId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(aggregates);
        // 先把全部事件映射成信封并按主题分组（主题按首次出现顺序），任何一个事件未登记就整体失败、一条也不发
        var topics = new List<string>();
        var groups = new Dictionary<string, List<MessageEnvelope>>(StringComparer.Ordinal);
        foreach (var aggregate in aggregates)
        {
            foreach (var domainEvent in aggregate.DomainEvents)
            {
                // 事件类型没有登记：不知道该发到哪个主题，派发失败
                if (!_registry.Find(domainEvent.GetType()).TryGetValue(out var registration))
                {
                    return Error.Validation(MessagingErrors.DomainEventUnregistered, MessagingMessages.DomainEventUnregistered, MessageArguments.Of(("event", domainEvent.GetType().FullName ?? domainEvent.GetType().Name)));
                }

                // 第一次遇到这个主题：建一组，并记下它的先后
                if (!groups.TryGetValue(registration.Topic, out var envelopes))
                {
                    envelopes = [];
                    groups[registration.Topic] = envelopes;
                    topics.Add(registration.Topic);
                }

                // 应用给这个 type 登记了数据模式才带上 dataschema（RFC-0009「框架事件的数据模式」，ADR-0323）
                string? dataSchema = null;
                _ = _schemas?.Find(registration.CloudEventType).TryGetValue(out dataSchema);
                envelopes.Add(registration.ToEnvelope(domainEvent, _ids.NewId(), tenantId, dataSchema));
            }
        }

        // 同一主题一次批量发布；任一项失败即派发失败，调用方回滚，缓冲保留
        foreach (var topic in topics)
        {
            var results = await _publisher.PublishManyAsync(topic, groups[topic], cancellationToken).ConfigureAwait(false);
            // 批量发布逐项给结果：取第一个失败作为派发结果，后面的主题不再发
            foreach (var result in results)
            {
                if (result.IsFailure)
                {
                    return result;
                }
            }
        }

        // 全部发布成功才清空各聚合的事件缓冲，同一批事件不会再派发一次
        foreach (var aggregate in aggregates)
        {
            aggregate.ClearDomainEvents();
        }

        return Result.Success();
    }
}
