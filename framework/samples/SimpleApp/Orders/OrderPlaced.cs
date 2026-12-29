// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Events;

namespace SimpleApp.Orders;

/// <summary>
/// 订单已下单的领域事件
/// </summary>
/// <param name="OrderId">订单 ID</param>
/// <param name="OccurredAt">下单时间</param>
public sealed record OrderPlaced(Guid OrderId, DateTimeOffset OccurredAt) : IDomainEvent;
