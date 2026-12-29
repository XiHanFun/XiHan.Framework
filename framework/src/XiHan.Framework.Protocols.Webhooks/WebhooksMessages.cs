// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks;

/// <summary>
/// 入站 Webhook 协议适配器的消息键
/// </summary>
/// <remarks>
/// 各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>，特性装配时注册 <see cref="Catalog"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class WebhooksMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "protocols.webhooks";

    /// <summary>
    /// 类型没有登记接收方
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>
    /// </remarks>
    public const string ReceiverUnknown = "protocols.webhooks.receiver_unknown";

    /// <summary>
    /// 来源地址钩子不放行
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>
    /// </remarks>
    public const string AddressDenied = "protocols.webhooks.address_denied";

    /// <summary>
    /// 请求体超过接收方的上限
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>、<c>max</c>
    /// </remarks>
    public const string BodyTooLarge = "protocols.webhooks.body_too_large";

    /// <summary>
    /// 验签不通过
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>。供接收方使用
    /// </remarks>
    public const string SignatureInvalid = "protocols.webhooks.signature_invalid";

    /// <summary>
    /// 存储写不下收到的报文
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>
    /// </remarks>
    public const string StoreUnavailable = "protocols.webhooks.store_unavailable";

    /// <summary>
    /// 重放时存储读不出报文
    /// </summary>
    /// <remarks>
    /// 没有参数：底层原因只记日志
    /// </remarks>
    public const string StoreUnreadable = "protocols.webhooks.store_unreadable";

    /// <summary>
    /// 后台队列满
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>、<c>capacity</c>
    /// </remarks>
    public const string DeferredFull = "protocols.webhooks.deferred_full";

    /// <summary>
    /// 重放的标识在存储里找不到
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>
    /// </remarks>
    public const string RecordNotFound = "protocols.webhooks.record_not_found";

    /// <summary>
    /// 一次重放的标识数超过上限
    /// </summary>
    /// <remarks>
    /// 参数：<c>count</c>、<c>max</c>
    /// </remarks>
    public const string ReplayTooLarge = "protocols.webhooks.replay_too_large";

    /// <summary>
    /// 接收方在验签或派发时抛出异常
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>、<c>stage</c>（<c>verify</c> 或 <c>dispatch</c>）；错误码是内核的 <c>KERNEL_UNEXPECTED_001</c>
    /// </remarks>
    public const string ReceiverFailed = "protocols.webhooks.receiver_failed";

    /// <summary>
    /// 本包的消息目录
    /// </summary>
    public static MessageCatalog Catalog => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(WebhooksMessages));
}
