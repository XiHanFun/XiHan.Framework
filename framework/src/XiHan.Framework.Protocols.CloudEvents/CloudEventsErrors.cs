// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.CloudEvents;

/// <summary>
/// CloudEvents 协议适配器的错误码
/// </summary>
/// <remarks>
/// 登记在 <c>spec/conventions/error-codes.md</c>。信封本身不合法用消息子系统的 <c>MESSAGING_VALIDATION_002</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class CloudEventsErrors
{
    /// <summary>
    /// 请求不是 CloudEvent
    /// </summary>
    /// <remarks>
    /// 内容类型既不是结构化或批量格式，也没有 binary 模式的 <c>ce-specversion</c> 头
    /// </remarks>
    public const string UnsupportedContentType = "PROTOCOLS_VALIDATION_008";

    /// <summary>
    /// 事件类型得不到主题
    /// </summary>
    /// <remarks>
    /// 类型没有映射，而 <see cref="CloudEventsProtocolOptions.AcceptUnmappedTypes"/> 关闭（缺省）；或打开了，但类型本身不是合法主题
    /// </remarks>
    public const string TopicUnresolved = "PROTOCOLS_VALIDATION_009";

    /// <summary>
    /// 入站请求体超过 <see cref="CloudEventsProtocolOptions.MaxRequestBodyBytes"/>
    /// </summary>
    public const string BodyTooLarge = "PROTOCOLS_VALIDATION_013";

    /// <summary>
    /// 入站 batch 的事件数超过 <see cref="CloudEventsProtocolOptions.MaxBatchSize"/>
    /// </summary>
    public const string BatchTooLarge = "PROTOCOLS_VALIDATION_014";

    /// <summary>
    /// 派发模式下主题没有处理器
    /// </summary>
    public const string NoSubscriber = "PROTOCOLS_NOTFOUND_003";

    /// <summary>
    /// 主题没有配置 Webhook
    /// </summary>
    public const string WebhookMissing = "PROTOCOLS_NOTFOUND_004";

    /// <summary>
    /// Webhook 返回了非 2xx 状态
    /// </summary>
    public const string WebhookFailed = "PROTOCOLS_UNAVAILABLE_001";

    /// <summary>
    /// Webhook 无法连接或没有及时作答
    /// </summary>
    /// <remarks>
    /// 连接失败、地址被出站地址策略拒绝，以及调用方没有取消时请求被取消（如 <see cref="HttpClient.Timeout"/> 到期）；调用方取消照常抛出 <see cref="OperationCanceledException"/>
    /// </remarks>
    public const string WebhookUnreachable = "PROTOCOLS_UNAVAILABLE_002";
}
