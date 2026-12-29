// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 按 HMAC 签名验签的测试接收方
/// </summary>
/// <remarks>
/// 签名是请求体的 HMAC-SHA256（小写十六进制），在 <c>X-Signature</c> 头里。订单号按内容类型取：表单的 <c>order</c> 字段、JSON 的 <c>order</c> 成员、其余按原始文本整体。订单号 <c>ignore</c> 不调用操作，<c>reject</c> 派发失败。应答：验签不通过 401、成功 200 <c>success</c>、失败 500 <c>fail:&lt;错误码&gt;</c>
/// </remarks>
internal class SignedReceiver : IWebhookReceiver
{
    /// <summary>
    /// 签名密钥
    /// </summary>
    public const string Secret = "test-secret";

    /// <summary>
    /// 签名头
    /// </summary>
    public const string SignatureHeader = "X-Signature";

    /// <summary>
    /// 派发失败时的错误码
    /// </summary>
    public const string RejectCode = "PAYMENTS_VALIDATION_001";

    /// <inheritdoc />
    public long MaxBodyBytes => 1024;

    /// <inheritdoc />
    public virtual WebhookProcessing Processing => WebhookProcessing.Dispatch;

    /// <summary>
    /// 请求体的签名
    /// </summary>
    public static string Sign(ReadOnlySpan<byte> body) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), body));

    /// <inheritdoc />
    public ValueTask<Result> VerifyAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        var valid = webhook.Header(SignatureHeader).TryGetValue(out var signature) && string.Equals(signature, Sign(webhook.Body.Span), StringComparison.Ordinal);
        return ValueTask.FromResult(valid
            ? Result.Success()
            : Result.Failure(Error.Denied(WebhooksErrors.SignatureInvalid, WebhooksMessages.SignatureInvalid, MessageArguments.Of(("kind", webhook.Kind)))));
    }

    /// <inheritdoc />
    public ValueTask<Result<WebhookDispatch>> DispatchAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        var order = OrderOf(webhook);
        Result<WebhookDispatch> dispatch = order switch
        {
            "ignore" => WebhookDispatch.Ignore with { BusinessKey = order },
            "reject" => Error.Literal(RejectCode, "The notification is malformed."),
            _ => WebhookDispatch.Invoke(ConfirmPaymentOperation.Id, new ConfirmPayment(order), PaymentsJsonContext.Default.ConfirmPayment) with { BusinessKey = order },
        };
        return ValueTask.FromResult(dispatch);
    }

    /// <inheritdoc />
    public async ValueTask WriteAckAsync(HttpResponse response, WebhookAck ack, CancellationToken cancellationToken)
    {
        if (!ack.Verified)
        {
            response.StatusCode = StatusCodes.Status401Unauthorized;
            await response.WriteAsync("invalid signature", cancellationToken);
            return;
        }

        response.StatusCode = ack.IsSuccess ? StatusCodes.Status200OK : StatusCodes.Status500InternalServerError;
        await response.WriteAsync(ack.IsSuccess ? "success" : "fail:" + ack.Outcome.Error!.Code, cancellationToken);
    }

    /// <summary>
    /// 按内容类型取订单号
    /// </summary>
    private static string OrderOf(InboundWebhook webhook)
    {
        var contentType = webhook.ContentType ?? string.Empty;
        if (contentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            return webhook.ReadForm().First(static pair => pair.Key == "order").Value;
        }

        if (contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
        {
            using var document = JsonDocument.Parse(webhook.Body);
            return document.RootElement.GetProperty("order").GetString()!;
        }

        return webhook.ReadText().Trim();
    }
}
