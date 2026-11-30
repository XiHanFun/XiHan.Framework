// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 确认支付的请求
/// </summary>
/// <param name="Order">订单号；<c>fail</c> 让操作返回失败</param>
internal sealed record ConfirmPayment(string Order);
