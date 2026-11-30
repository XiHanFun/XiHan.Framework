// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Inbound;

/// <summary>
/// 后台队列里的一条报文
/// </summary>
/// <param name="Registration">报文类型登记的接收方</param>
/// <param name="Webhook">验过的原始报文</param>
internal sealed record DeferredWebhook(WebhookReceiverRegistration Registration, InboundWebhook Webhook);
