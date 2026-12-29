// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions;

/// <summary>
/// 消息错误码
/// </summary>
/// <remarks>
/// 登记在 <c>spec/conventions/error-codes.md</c>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class MessagingErrors
{
    /// <summary>
    /// 主题不合法
    /// </summary>
    public const string InvalidTopic = "MESSAGING_VALIDATION_001";

    /// <summary>
    /// 信封不合法或无法解码
    /// </summary>
    public const string InvalidEnvelope = "MESSAGING_VALIDATION_002";

    /// <summary>
    /// 领域事件类型未登记（<c>AddDomainEvent</c>）
    /// </summary>
    public const string DomainEventUnregistered = "MESSAGING_VALIDATION_003";

    /// <summary>
    /// 领域事件类型重复登记或登记表已满（以异常抛出）
    /// </summary>
    public const string DomainEventRegistration = "MESSAGING_VALIDATION_004";

    /// <summary>
    /// 代理不可达或操作失败
    /// </summary>
    public const string BrokerUnavailable = "MESSAGING_UNAVAILABLE_001";

    /// <summary>
    /// 队列已满
    /// </summary>
    public const string QueueFull = "MESSAGING_UNAVAILABLE_002";

    /// <summary>
    /// 延迟投递的排期已满
    /// </summary>
    /// <remarks>
    /// 内存实现排着的消息达到上限，或 Redis 上一个主题的延迟集合加上这一批超过上限；整批每一项同一个错误，不写入半批
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public const string ScheduleFull = "MESSAGING_UNAVAILABLE_006";

    /// <summary>
    /// 发件箱的积压超过健康阈值（未投递的行数，或最老一条等待的时间）
    /// </summary>
    /// <remarks>
    /// 健康项 <c>messaging.outbox.backlog</c> 降级的原因
    /// </remarks>
    public const string OutboxBacklog = "MESSAGING_UNAVAILABLE_004";

    /// <summary>
    /// 发件箱的死信行数超过健康阈值
    /// </summary>
    /// <remarks>
    /// 健康项 <c>messaging.outbox.backlog</c> 降级的原因
    /// </remarks>
    public const string OutboxDeadLettered = "MESSAGING_UNAVAILABLE_005";

    /// <summary>
    /// 发件箱消息不存在（重投死信时哪个库里都没有这一行）
    /// </summary>
    public const string OutboxMessageNotFound = "MESSAGING_NOTFOUND_001";

    /// <summary>
    /// 发件箱消息不在死信里（重投只对死信行）
    /// </summary>
    public const string OutboxNotDeadLettered = "MESSAGING_CONFLICT_001";

    /// <summary>
    /// 处理器抛出未处理异常（代理侧记录）
    /// </summary>
    public const string HandlerFailed = "MESSAGING_UNEXPECTED_001";
}
