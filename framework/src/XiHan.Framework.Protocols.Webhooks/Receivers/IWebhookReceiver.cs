// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Http;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 一种第三方回调的接收方
/// </summary>
/// <remarks>
/// 按类型登记：<c>services.AddWebhookReceiver&lt;TReceiver&gt;(kind)</c>，作用域服务，请求内在请求的作用域里解析，后台处理与重放各在新作用域里解析。接收方只读原始报文；验签与派发返回失败结果，不抛异常（抛出的异常记 Error 日志、结果为 <c>KERNEL_UNEXPECTED_001</c>）。流程见 <c>spec/protocol/webhooks.md</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IWebhookReceiver
{
    /// <summary>
    /// 请求体的字节上限
    /// </summary>
    /// <remarks>
    /// 不为负；<c>0</c> 表示不收请求体。超过即 400 <see cref="WebhooksErrors.BodyTooLarge"/>，报文不进存储
    /// </remarks>
    long MaxBodyBytes { get; }

    /// <summary>
    /// 验签通过之后的处理方式
    /// </summary>
    WebhookProcessing Processing { get; }

    /// <summary>
    /// 验签
    /// </summary>
    /// <remarks>
    /// 按原始字节核对签名，时效以 <see cref="InboundWebhook.ReceivedAt"/> 为准；不通过返回错误（可用 <see cref="WebhooksErrors.SignatureInvalid"/>），报文不进入管道。重放会再调用一次
    /// </remarks>
    /// <param name="webhook">原始报文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>通过为成功；不通过时为说明原因的错误</returns>
    ValueTask<Result> VerifyAsync(InboundWebhook webhook, CancellationToken cancellationToken);

    /// <summary>
    /// 决定以服务身份调用哪个操作
    /// </summary>
    /// <remarks>
    /// 返回 <see cref="WebhookDispatch.Invoke(string, ReadOnlyMemory{byte})"/> 或 <see cref="WebhookDispatch.Ignore"/>；返回错误即处理失败、不调用操作
    /// </remarks>
    /// <param name="webhook">验过的原始报文</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>要调用的操作或忽略；派发不了时为错误</returns>
    ValueTask<Result<WebhookDispatch>> DispatchAsync(InboundWebhook webhook, CancellationToken cancellationToken);

    /// <summary>
    /// 按对方的格式写应答
    /// </summary>
    /// <remarks>
    /// 状态码与正文都由接收方决定；没写状态码时是 200。只在请求内调用，后台处理与重放不应答
    /// </remarks>
    /// <param name="response">当前请求的响应</param>
    /// <param name="ack">交给接收方的结果</param>
    /// <param name="cancellationToken">取消令牌</param>
    ValueTask WriteAckAsync(HttpResponse response, WebhookAck ack, CancellationToken cancellationToken);
}
