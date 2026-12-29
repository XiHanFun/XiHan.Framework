// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Http;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 后台派发停在闸门上的测试接收方
/// </summary>
/// <remarks>
/// 先存后应答、验签总通过；派发等 <see cref="ReceiverGate"/> 放行后不调用操作。应答：交给后台 202、失败 503 <c>&lt;错误码&gt;</c>
/// </remarks>
internal sealed class GatedReceiver(ReceiverGate gate) : IWebhookReceiver
{
    /// <inheritdoc />
    public long MaxBodyBytes => 1024;

    /// <inheritdoc />
    public WebhookProcessing Processing => WebhookProcessing.Defer;

    /// <inheritdoc />
    public ValueTask<Result> VerifyAsync(InboundWebhook webhook, CancellationToken cancellationToken) => ValueTask.FromResult(Result.Success());

    /// <inheritdoc />
    public async ValueTask<Result<WebhookDispatch>> DispatchAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        await gate.PassAsync(cancellationToken);
        return WebhookDispatch.Ignore;
    }

    /// <inheritdoc />
    public async ValueTask WriteAckAsync(HttpResponse response, WebhookAck ack, CancellationToken cancellationToken)
    {
        response.StatusCode = ack.Deferred ? StatusCodes.Status202Accepted : StatusCodes.Status503ServiceUnavailable;
        await response.WriteAsync(ack.IsSuccess ? "accepted" : ack.Outcome.Error!.Code, cancellationToken);
    }
}
