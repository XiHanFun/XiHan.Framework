// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Events;

namespace SimpleApp.Orders;

/// <summary>
/// 订单
/// </summary>
/// <remarks>
/// 多租户、带创建时间、软删除的聚合根。持久化子系统按协议自动维护这些字段
/// </remarks>
public sealed class Order : IAggregateRoot<Guid>, IMultiTenant, IHasCreationTime, ISoftDeletable
{
    /// <summary>
    /// 待发布的领域事件缓冲
    /// </summary>
    /// <remarks>
    /// 仓储写入成功后登记到工作单元，Transaction 阶段在提交前交给领域事件派发器，派发器发布成功后清空（ADR-0025）
    /// </remarks>
    private readonly DomainEventBuffer _events = new();

    /// <summary>
    /// 订单 ID
    /// </summary>
    /// <remarks>
    /// 由 <c>IIdGenerator{Guid}</c> 在创建时分配
    /// </remarks>
    public Guid Id { get; init; }

    /// <summary>
    /// 所属租户
    /// </summary>
    /// <remarks>
    /// 写入时由持久化子系统按当前调用上下文填充，查询时自动过滤
    /// </remarks>
    public string TenantId { get; set; } = string.Empty;

    /// <summary>
    /// 订单名称
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// 订单金额
    /// </summary>
    public int Amount { get; set; }

    /// <summary>
    /// 创建时间
    /// </summary>
    /// <remarks>
    /// 写入时由持久化子系统填充
    /// </remarks>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// 是否已软删除
    /// </summary>
    /// <remarks>
    /// 删除操作只置位，不物理移除
    /// </remarks>
    public bool IsDeleted { get; set; }

    /// <summary>
    /// 软删除时间
    /// </summary>
    /// <remarks>
    /// 未删除时为 <c>null</c>
    /// </remarks>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>
    /// 尚未发布的领域事件
    /// </summary>
    public IReadOnlyList<IDomainEvent> DomainEvents => _events.Items;

    /// <summary>
    /// 下单：记录一条 <see cref="OrderPlaced"/> 事件，事件随订单写入一起在工作单元内发布
    /// </summary>
    /// <param name="now">下单时间，写进事件</param>
    public void Place(DateTimeOffset now) => _events.Add(new OrderPlaced(Id, now));

    /// <summary>
    /// 清空已发布的领域事件
    /// </summary>
    /// <remarks>
    /// 由领域事件派发器在发布成功后、提交前调用
    /// </remarks>
    public void ClearDomainEvents() => _events.Clear();
}
