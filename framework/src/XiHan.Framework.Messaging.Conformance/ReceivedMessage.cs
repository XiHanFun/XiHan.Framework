// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Conformance;

/// <summary>
/// 套件记录的一次到达：投递、Baggage 快照、追踪 ID 与调用来源
/// </summary>
/// <param name="Delivery">处理器收到的投递</param>
/// <param name="Baggage">到达时调用上下文里 Baggage 的快照</param>
/// <param name="TraceId">到达时调用的追踪 ID</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record ReceivedMessage(MessageDelivery Delivery, IReadOnlyDictionary<string, string> Baggage, string TraceId)
{
    /// <summary>
    /// 派发时调用上下文里的来源（RFC-0003）
    /// </summary>
    /// <remarks>
    /// 没有时为 <see langword="null"/>
    /// </remarks>
    public InvocationOrigin? Origin { get; init; }

    /// <summary>
    /// 派发时调用上下文里的 W3C 采样标志（RFC-0003 规则 7）
    /// </summary>
    /// <remarks>
    /// 信封没有合法的 <c>traceparent</c> 时为 <see langword="null"/>
    /// </remarks>
    public ActivityTraceFlags? TraceFlags { get; init; }

    /// <summary>
    /// 处理器收到这次投递时的系统时钟
    /// </summary>
    /// <remarks>
    /// 延迟投递的用例拿它与最早投递时刻比较（ADR-0366）；套件之外构造的记录没有时为 <see langword="null"/>
    /// </remarks>
    public DateTimeOffset? ReceivedAt { get; init; }
}
