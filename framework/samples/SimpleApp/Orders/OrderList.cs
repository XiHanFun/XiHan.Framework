// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.


namespace SimpleApp.Orders;

/// <summary>
/// 当前租户的订单列表
/// </summary>
/// <param name="Items">按创建时间排序的订单</param>
public sealed record OrderList(IReadOnlyList<OrderResponse> Items);
