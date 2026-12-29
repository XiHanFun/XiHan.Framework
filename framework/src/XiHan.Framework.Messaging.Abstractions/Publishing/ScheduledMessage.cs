// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 一条排期的消息：信封与最早投递时刻
/// </summary>
/// <remarks>
/// 不早于 <see cref="NotBefore"/> 投递，不保证准点；不晚于现在的尽快投递（RFC-0009「延迟投递」）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record ScheduledMessage
{
    /// <summary>
    /// 创建一条排期的消息
    /// </summary>
    /// <param name="envelope">要投递的信封</param>
    /// <param name="notBefore">最早投递时刻</param>
    public ScheduledMessage(MessageEnvelope envelope, DateTimeOffset notBefore)
    {
        Envelope = envelope ?? throw new ArgumentNullException(nameof(envelope));
        NotBefore = notBefore;
    }

    /// <summary>
    /// 要投递的信封
    /// </summary>
    public MessageEnvelope Envelope { get; }

    /// <summary>
    /// 最早投递时刻
    /// </summary>
    /// <remarks>
    /// 按时刻比较，偏移只是写法
    /// </remarks>
    public DateTimeOffset NotBefore { get; }
}
