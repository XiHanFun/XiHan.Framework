// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions;

/// <summary>
/// 消息子系统的能力 ID 与接口版本
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class MessagingCapabilities
{
    /// <summary>
    /// 工作队列：至少一次投递、重试与死信
    /// </summary>
    public const string Queue = "messaging.queue";

    /// <summary>
    /// 流：同一主题内同键的消息按发布顺序投递，位点按消费组保存，可按时刻重放
    /// </summary>
    public const string Stream = "messaging.stream";

    /// <summary>
    /// 延迟投递：消息不早于给定时刻投递
    /// </summary>
    /// <remarks>
    /// 提供它的 Provider 同时提供 <see cref="Queue"/>，并注册 <see cref="Publishing.IDelayedMessageBroker"/>；用到 <see cref="Publishing.IMessageScheduler"/> 的特性在清单里依赖它（RFC-0009「延迟投递」，ADR-0366）
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public const string Delayed = "messaging.delayed";

    /// <summary>
    /// 当前接口版本
    /// </summary>
    public const int Version = 1;
}
