// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 确认支付的内部操作
/// </summary>
/// <remarks>
/// 只在进程内调用（<c>Expose.None</c>）；把看到的身份、来源与 Baggage 记进 <see cref="PaymentLedger"/>。订单号 <c>fail</c> 返回失败
/// </remarks>
internal sealed class ConfirmPaymentOperation(PaymentLedger ledger) : IOperation<ConfirmPayment, PaymentConfirmed>
{
    /// <summary>
    /// 操作 ID
    /// </summary>
    public const string Id = "payments.confirm";

    /// <summary>
    /// 失败时的错误码
    /// </summary>
    public const string FailureCode = "PAYMENTS_CONFLICT_001";

    /// <inheritdoc />
    public ValueTask<Result<PaymentConfirmed>> HandleAsync(ConfirmPayment request, InvocationContext context)
    {
        if (request.Order == "fail")
        {
            return ValueTask.FromResult<Result<PaymentConfirmed>>(Error.Literal(FailureCode, "The payment cannot be confirmed."));
        }

        var principal = context.GetSecurity().Principal;
        var origin = context.FindOrigin().TryGetValue(out var found) ? found : null;
        var call = new PaymentCall(
            request.Order,
            principal.Id,
            principal.AuthenticationScheme,
            origin?.Protocol,
            origin?.Target,
            origin?.RemoteAddress,
            context.TryGetBaggage(BaggageKeys.Correlation, out var correlation) ? correlation : null,
            context.IsPlatformCall());
        var times = ledger.Confirm(call);
        return ValueTask.FromResult(Result.Success(new PaymentConfirmed(request.Order, times)));
    }
}
