// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 流能力（<c>messaging.stream@1</c>）在队列之上多出的操作
/// </summary>
/// <remarks>
/// 按时刻重放。Provider 同时实现 <see cref="IMessageBroker"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IMessageReplayer
{
    /// <summary>
    /// 用独立的消费位点把主题上自 <paramref name="since"/> 起的消息重新投递给当前订阅的处理器
    /// </summary>
    /// <remarks>
    /// 经完整管道、按同样的重试与死信规则，不影响正常消费的位点。主题不存在或该时刻之后没有消息时成功返回；代理不可达返回 <see cref="MessagingErrors.BrokerUnavailable"/>。重放是有意的重复投递，去重由处理器自理
    /// </remarks>
    /// <param name="topic">主题</param>
    /// <param name="since">起始时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>重放完成为成功；代理不可达时为失败</returns>
    ValueTask<Result> ReplayAsync(string topic, DateTimeOffset since, CancellationToken cancellationToken);
}
