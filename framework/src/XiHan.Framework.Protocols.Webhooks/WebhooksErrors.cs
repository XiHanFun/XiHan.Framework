// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks;

/// <summary>
/// 入站 Webhook 协议适配器的错误码
/// </summary>
/// <remarks>
/// 登记在 <c>spec/conventions/error-codes.md</c>，含义见 <c>spec/protocol/webhooks.md</c>「错误码」。端点在交给接收方之前的拒绝写成 Problem Details，之后的失败按接收方的格式应答
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class WebhooksErrors
{
    /// <summary>
    /// 类型没有登记接收方
    /// </summary>
    /// <remarks>
    /// 端点 404；重放时是这一项的结果
    /// </remarks>
    public const string ReceiverUnknown = "PROTOCOLS_NOTFOUND_005";

    /// <summary>
    /// 重放的标识在存储里找不到
    /// </summary>
    public const string RecordNotFound = "PROTOCOLS_NOTFOUND_006";

    /// <summary>
    /// 来源地址钩子不放行
    /// </summary>
    /// <remarks>
    /// 端点 403，不读请求体、不进存储
    /// </remarks>
    public const string AddressDenied = "PROTOCOLS_DENIED_002";

    /// <summary>
    /// 接收方判定验签不通过
    /// </summary>
    /// <remarks>
    /// 供接收方的 <c>VerifyAsync</c> 使用，配消息键 <see cref="WebhooksMessages.SignatureInvalid"/>
    /// </remarks>
    public const string SignatureInvalid = "PROTOCOLS_DENIED_003";

    /// <summary>
    /// 请求体超过接收方的上限
    /// </summary>
    /// <remarks>
    /// 端点 400，读到的内容不留、不进存储
    /// </remarks>
    public const string BodyTooLarge = "PROTOCOLS_VALIDATION_017";

    /// <summary>
    /// 一次重放的标识数超过上限
    /// </summary>
    public const string ReplayTooLarge = "PROTOCOLS_VALIDATION_018";

    /// <summary>
    /// 存储写不下收到的报文
    /// </summary>
    /// <remarks>
    /// 端点 503，不验签、不处理；重放时存储读不出同样是这个码
    /// </remarks>
    public const string StoreUnavailable = "PROTOCOLS_UNAVAILABLE_003";

    /// <summary>
    /// 先存后应答方式的后台队列满
    /// </summary>
    public const string DeferredFull = "PROTOCOLS_UNAVAILABLE_004";
}
