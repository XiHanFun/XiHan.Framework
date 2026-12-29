// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 交给接收方写应答的结果
/// </summary>
/// <remarks>
/// 四种情形（<c>spec/protocol/webhooks.md</c>「应答」）：验签不通过（<see cref="Verified"/> 为假，<see cref="Outcome"/> 是验签的错误）；同步派发完成（<see cref="Outcome"/> 是处理结果）；交给了后台（<see cref="Deferred"/> 为真、成功）；后台队列满（<see cref="WebhooksErrors.DeferredFull"/>）。失败时接收方应当写对方会重试的状态
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WebhookAck
{
    /// <summary>
    /// 原始报文
    /// </summary>
    /// <remarks>
    /// 回显挑战串之类的应答从这里取
    /// </remarks>
    public required InboundWebhook Webhook { get; init; }

    /// <summary>
    /// 验签是否通过
    /// </summary>
    public required bool Verified { get; init; }

    /// <summary>
    /// 是否已交给后台处理
    /// </summary>
    /// <remarks>
    /// 为真时还没有处理结果，<see cref="Outcome"/> 是成功
    /// </remarks>
    public bool Deferred { get; init; }

    /// <summary>
    /// 结果
    /// </summary>
    public required Result Outcome { get; init; }

    /// <summary>
    /// 被调用的操作的响应载荷（UTF-8 JSON）
    /// </summary>
    /// <remarks>
    /// 只在同步派发调用了操作且成功时有，其余为空
    /// </remarks>
    public ReadOnlyMemory<byte> Response { get; init; }

    /// <summary>
    /// 是否按成功应答
    /// </summary>
    public bool IsSuccess => Outcome.IsSuccess;
}
