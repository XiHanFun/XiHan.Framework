// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Events;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Conformance.Fixtures;

/// <summary>
/// 套件实体
/// </summary>
/// <remarks>
/// 实现全部持久化协议的聚合根。Provider 的测试需要把它映射到存储
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ConformanceOrder : IAggregateRoot<Guid>, IHasCreationTime, IHasModificationTime, IHasConcurrencyStamp, ISoftDeletable
{
    /// <summary>
    /// 以组合方式持有的领域事件缓冲
    /// </summary>
    /// <remarks>
    /// 不映射到存储
    /// </remarks>
    private readonly DomainEventBuffer _events = new();

    /// <inheritdoc />
    public Guid Id { get; init; }

    /// <summary>
    /// 名称
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 金额（整数，避免 Provider 对 decimal 的排序差异）
    /// </summary>
    public int Amount { get; set; }

    /// <inheritdoc />
    public DateTimeOffset CreatedAt { get; set; }

    /// <inheritdoc />
    public DateTimeOffset? ModifiedAt { get; set; }

    /// <inheritdoc />
    public string ConcurrencyStamp { get; set; } = string.Empty;

    /// <inheritdoc />
    public bool IsDeleted { get; set; }

    /// <inheritdoc />
    public DateTimeOffset? DeletedAt { get; set; }

    /// <inheritdoc />
    public IReadOnlyList<IDomainEvent> DomainEvents => _events.Items;

    /// <summary>
    /// 记录事件
    /// </summary>
    /// <param name="domainEvent">要记录的领域事件，保存时派发</param>
    public void Raise(IDomainEvent domainEvent) => _events.Add(domainEvent);

    /// <inheritdoc />
    public void ClearDomainEvents() => _events.Clear();
}
