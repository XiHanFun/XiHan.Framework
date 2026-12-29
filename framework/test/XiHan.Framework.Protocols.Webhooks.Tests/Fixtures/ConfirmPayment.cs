// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 确认支付的请求
/// </summary>
/// <param name="Order">订单号；<c>fail</c> 让操作返回失败</param>
internal sealed record ConfirmPayment(string Order);
