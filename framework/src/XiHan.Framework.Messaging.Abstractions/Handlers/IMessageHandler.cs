// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Handlers;

/// <summary>
/// 消息处理器
/// </summary>
/// <remarks>
/// 返回失败或抛出异常都算投递失败
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IMessageHandler
{
    /// <summary>
    /// 处理
    /// </summary>
    /// <remarks>
    /// 取消与截止时间在 <see cref="InvocationContext.CancellationToken"/> 上，与操作的处理器、作业一样不另传令牌（ADR-0263）
    /// </remarks>
    /// <param name="delivery">这次投递，带主题、信封、尝试号与订阅方式</param>
    /// <param name="context">调用上下文</param>
    /// <returns>处理结果；返回失败即这次投递失败，由代理重试，到次数上限后进死信（广播则丢弃）</returns>
    ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context);
}
