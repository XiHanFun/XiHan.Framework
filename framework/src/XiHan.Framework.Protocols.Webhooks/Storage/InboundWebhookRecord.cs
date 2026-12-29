// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Storage;

/// <summary>
/// 存储里的一条报文
/// </summary>
/// <remarks>
/// 原始报文连同最近一次的验签结果与处理结果
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record InboundWebhookRecord
{
    /// <summary>
    /// 原始报文
    /// </summary>
    public required InboundWebhook Webhook { get; init; }

    /// <summary>
    /// 最近一次的验签结果
    /// </summary>
    /// <remarks>
    /// 还没有验签时为 <see langword="null"/>
    /// </remarks>
    public WebhookVerificationResult? Verification { get; init; }

    /// <summary>
    /// 最近一次的处理结果
    /// </summary>
    /// <remarks>
    /// 还没有处理（验签不通过、交给后台还没处理完、进程停止时还在队列里）时为 <see langword="null"/>
    /// </remarks>
    public WebhookProcessingResult? Processing { get; init; }
}
