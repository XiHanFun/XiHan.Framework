// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.RabbitMQ;

/// <summary>
/// RabbitMQ 上的延迟投递
/// </summary>
/// <remarks>
/// 按档位的 TTL 队列加死信交换机（RFC-0009「延迟投递」，ADR-0366）：剩余延迟不大于 0 的照发布；否则定向发布到不超过剩余延迟的最大档位（<see cref="RabbitMQMessagingOptions.DelayTiers"/>），档位到期回到路由队列，由启动了消费的实例按新的剩余延迟发到主题或下一个档位。
/// 与 <see cref="RabbitMQMessageBroker"/> 共用连接与发布通道；剩余延迟按应用的时钟算，档位里的停留由 RabbitMQ 计时。队列与消息都持久，重启不丢
/// </remarks>
/// <param name="broker">发出消息的代理</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class RabbitMQMessageScheduler(RabbitMQMessageBroker broker) : IDelayedMessageBroker
{
    /// <summary>
    /// 发出消息的代理
    /// </summary>
    private readonly RabbitMQMessageBroker _broker = broker ?? throw new ArgumentNullException(nameof(broker));

    /// <inheritdoc />
    public async ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return (await ScheduleManyAsync(topic, [message], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    /// <remarks>
    /// 已到期的一次批量发到交换机，其余在发布通道上连续发到各自的档位、一次等待全部确认；逐项结果与发布相同，连接或通道异常整批抛出
    /// </remarks>
    public ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken)
        => _broker.ScheduleManyAsync(topic, messages, cancellationToken);
}
