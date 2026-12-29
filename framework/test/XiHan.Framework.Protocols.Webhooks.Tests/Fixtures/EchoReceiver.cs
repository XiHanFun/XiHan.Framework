// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Http;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 回显挑战串的测试接收方
/// </summary>
/// <remarks>
/// 地址校验握手：查询串 <c>token</c> 是 <see cref="Token"/> 即验过，不调用操作，应答写子路径与查询串的 <c>echostr</c>
/// </remarks>
internal sealed class EchoReceiver : IWebhookReceiver
{
    /// <summary>
    /// 握手令牌
    /// </summary>
    public const string Token = "handshake";

    /// <inheritdoc />
    public long MaxBodyBytes => 0;

    /// <inheritdoc />
    public WebhookProcessing Processing => WebhookProcessing.Dispatch;

    /// <inheritdoc />
    public ValueTask<Result> VerifyAsync(InboundWebhook webhook, CancellationToken cancellationToken)
        => ValueTask.FromResult(webhook.ReadQuery().Any(static pair => pair.Key == "token" && pair.Value == Token)
            ? Result.Success()
            : Result.Failure(Error.Denied(WebhooksErrors.SignatureInvalid, WebhooksMessages.SignatureInvalid, MessageArguments.Of(("kind", webhook.Kind)))));

    /// <inheritdoc />
    public ValueTask<Result<WebhookDispatch>> DispatchAsync(InboundWebhook webhook, CancellationToken cancellationToken)
        => ValueTask.FromResult(Result.Success(WebhookDispatch.Ignore));

    /// <inheritdoc />
    public async ValueTask WriteAckAsync(HttpResponse response, WebhookAck ack, CancellationToken cancellationToken)
    {
        if (!ack.IsSuccess)
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var echo = ack.Webhook.ReadQuery().FirstOrDefault(static pair => pair.Key == "echostr").Value ?? string.Empty;
        await response.WriteAsync(ack.Webhook.Subpath + "|" + echo, cancellationToken);
    }
}
