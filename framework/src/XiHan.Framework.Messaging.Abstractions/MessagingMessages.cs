// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions;

/// <summary>
/// 消息子系统的消息键
/// </summary>
/// <remarks>
/// 各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>，Provider 装配时注册 <see cref="Catalog"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class MessagingMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "messaging";

    /// <summary>
    /// 文档不是合法的 CloudEvents JSON
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>，出错的路径：语法错误与顶层不是对象为 <c>$</c>，重复的成员或类型不对的属性为它的路径
    /// </remarks>
    public const string EnvelopeInvalidJson = "messaging.envelope.invalid_json";

    /// <summary>
    /// <c>specversion</c> 不符
    /// </summary>
    /// <remarks>
    /// 参数：<c>specVersion</c>
    /// </remarks>
    public const string EnvelopeSpecVersion = "messaging.envelope.spec_version";

    /// <summary>
    /// 缺少必需属性
    /// </summary>
    public const string EnvelopeAttributesRequired = "messaging.envelope.attributes_required";

    /// <summary>
    /// <c>time</c> 不是 RFC 3339 时间戳
    /// </summary>
    /// <remarks>
    /// 参数：<c>time</c>
    /// </remarks>
    public const string EnvelopeInvalidTime = "messaging.envelope.invalid_time";

    /// <summary>
    /// <c>data_base64</c> 不是合法 Base64
    /// </summary>
    public const string EnvelopeInvalidBase64 = "messaging.envelope.invalid_base64";

    /// <summary>
    /// 扩展属性名不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>
    /// </remarks>
    public const string EnvelopeInvalidExtension = "messaging.envelope.invalid_extension";

    /// <summary>
    /// 扩展属性的值是对象或数组
    /// </summary>
    /// <remarks>
    /// 参数：<c>name</c>
    /// </remarks>
    public const string EnvelopeInvalidExtensionValue = "messaging.envelope.invalid_extension_value";

    /// <summary>
    /// <c>data</c> 与 <c>data_base64</c> 同时出现
    /// </summary>
    public const string EnvelopeDataConflict = "messaging.envelope.data_conflict";

    /// <summary>
    /// 信封不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string EnvelopeInvalid = "messaging.envelope.invalid";

    /// <summary>
    /// 主题不合法
    /// </summary>
    /// <remarks>
    /// 参数：<c>topic</c>
    /// </remarks>
    public const string InvalidTopic = "messaging.topic.invalid";

    /// <summary>
    /// 领域事件类型未登记
    /// </summary>
    /// <remarks>
    /// 参数：<c>event</c>
    /// </remarks>
    public const string DomainEventUnregistered = "messaging.domain_event.unregistered";

    /// <summary>
    /// 内存队列已满
    /// </summary>
    /// <remarks>
    /// 参数：<c>topic</c>、<c>capacity</c>
    /// </remarks>
    public const string QueueFull = "messaging.queue.full";

    /// <summary>
    /// 延迟投递的排期已满
    /// </summary>
    /// <remarks>
    /// 参数：<c>topic</c>、<c>capacity</c>
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public const string ScheduleFull = "messaging.schedule.full";

    /// <summary>
    /// 处理器抛出未处理异常
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string HandlerFailed = "messaging.handler.failed";

    /// <summary>
    /// 消息代理不可达
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string BrokerUnavailable = "messaging.broker.unavailable";

    /// <summary>
    /// 发件箱的积压超过健康阈值
    /// </summary>
    /// <remarks>
    /// 参数：<c>pending</c>、<c>maxPending</c>、<c>oldestSeconds</c>、<c>maxOldestSeconds</c>
    /// </remarks>
    public const string OutboxBacklog = "messaging.outbox.backlog";

    /// <summary>
    /// 发件箱的死信行数超过健康阈值
    /// </summary>
    /// <remarks>
    /// 参数：<c>deadLettered</c>、<c>maxDeadLettered</c>
    /// </remarks>
    public const string OutboxDeadLettered = "messaging.outbox.dead_lettered";

    /// <summary>
    /// 发件箱消息不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>
    /// </remarks>
    public const string OutboxMessageNotFound = "messaging.outbox.message_not_found";

    /// <summary>
    /// 发件箱消息不在死信里
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>
    /// </remarks>
    public const string OutboxNotDeadLettered = "messaging.outbox.not_dead_lettered";

    /// <summary>
    /// 延迟装载的目录
    /// </summary>
    /// <remarks>
    /// 首次访问时读嵌入的语言文件，之后复用同一实例
    /// </remarks>
    private static readonly Lazy<MessageCatalog> _catalog = new(static () => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(MessagingMessages)));

    /// <summary>
    /// 目录实例
    /// </summary>
    /// <remarks>
    /// 首次访问时从嵌入资源装载
    /// </remarks>
    public static MessageCatalog Catalog => _catalog.Value;
}
