// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace SimpleApp.Orders;

/// <summary>
/// <c>/orders/stats</c> 端点的响应
/// </summary>
/// <param name="Handled">已处理的订单事件数</param>
public sealed record OrderStatistics(long Handled);
