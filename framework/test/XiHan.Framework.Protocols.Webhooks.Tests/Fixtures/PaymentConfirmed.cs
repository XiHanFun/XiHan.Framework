// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 确认支付的响应
/// </summary>
/// <param name="Order">订单号</param>
/// <param name="Times">这个订单被确认过的次数（幂等：业务上只算一次）</param>
internal sealed record PaymentConfirmed(string Order, int Times);
