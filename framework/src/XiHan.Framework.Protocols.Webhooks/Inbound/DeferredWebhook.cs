// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Inbound;

/// <summary>
/// 后台队列里的一条报文
/// </summary>
/// <param name="Registration">报文类型登记的接收方</param>
/// <param name="Webhook">验过的原始报文</param>
internal sealed record DeferredWebhook(WebhookReceiverRegistration Registration, InboundWebhook Webhook);
