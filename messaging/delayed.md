来源：https://framework.docs.xihanfun.com/messaging/delayed

# 延迟投递

这一页讲怎样让一条消息在某个时刻之后才投递：`IMessageScheduler` 的用法、它保证什么不保证什么、在工作单元里怎样随事务提交，以及内存、Redis、RabbitMQ、Kafka 四个 Provider 各自怎么做、要配什么。读完你能把「订单 30 分钟未支付即失效」「推送失败按退避重试」这类逻辑写成一条排期消息，而不是自己维护一张记录表加一个轮询循环。前置知识是[发布与订阅](/messaging/pubsub)与[领域事件与发件箱](/messaging/domain-events)。

## 为什么需要

到期失效、退避重试、定时提醒，本质都是「这条消息某个时刻之后再处理」。自己写记录表加后台循环，要处理多实例抢同一行、进程重启、积压告警；用调度的一次性作业，每条业务对象都建一个触发器、还要轮询数据库。消息子系统已经有至少一次投递、重试、死信与多实例分摊，缺的只是「不早于某个时刻」。框架把它定成独立的能力 `messaging.delayed@1`（RFC-0009「延迟投递」）：信封不加字段，排期走单独的接口；没有提供这项能力的 Provider 时启动就失败，不会悄悄变成立即投递。

## 最小示例

```csharp
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

public sealed class OrderTimeouts(IMessageScheduler scheduler, TimeProvider clock)
{
    // 下单时排一条 30 分钟后的失效检查；在操作里调用时随业务事务一起提交（装配了发件箱）
    public async ValueTask<Result> ScheduleExpiryAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var envelope = new MessageEnvelope { Id = Guid.CreateVersion7().ToString("N"), Source = "/orders", Type = "orders.expiry-due", Subject = $"order/{orderId:N}" };
        return await scheduler.ScheduleAsync("orders.expiry", new ScheduledMessage(envelope, clock.GetUtcNow().AddMinutes(30)), cancellationToken);
    }
}
```

处理器照常订阅 `orders.expiry`。消息到达时订单可能已经支付，失效逻辑写成条件更新（只把还在「待支付」的订单改成「已失效」），已经不需要的投递当作成功了结：

```csharp
services.AddMessageHandler<OrderExpiryHandler>("orders.expiry");
```

多条一起排用 `ScheduleManyAsync(topic, messages, cancellationToken)`：逐项结果与入参同序、等长，空集合不触代理。用到延迟投递的特性在清单里依赖 `messaging.delayed@1`，装配的 Provider 不提供它时启动即失败（`KERNEL_CAPABILITY_001`）。

## 保证什么

- **不早于 `NotBefore`，不保证准点**：到期之后进入主题，此后与发布的消息完全相同（订阅方式、重试、死信、至少一次）。`NotBefore` 已经过去的尽快投递。
- **不保证顺序**：同一时刻到期的消息之间、与直接发布的消息之间都没有先后。
- **不提供取消**：用条件更新判断消息是否还有效。
- **到期时没有订阅者**：内存、Redis 与 RabbitMQ 与发布一样丢弃，Kafka 照常写进主题。
- **成功表示已收下**：内存放进了排期，Redis、RabbitMQ、Kafka 得到了代理的确认，发件箱随事务提交。排期满（内存与 Redis 有上限）时整批每一项都是 `MESSAGING_UNAVAILABLE_006`，不写入半批；代理不可达时整批抛出 `MESSAGING_UNAVAILABLE_001`。

## 工作单元与发件箱

与发布一样：装配了 `OutboxFeature` 时，在有活动工作单元的调用里排期写进发件箱表，与业务写入同一个事务；行的 `NotBefore` 与 `NextAttemptAt` 是最早投递时刻，投递循环到了这个时刻才取到它、按主题成批发布，失败照常退避、进死信、可重投。没有活动工作单元（后台循环、管道外）时直接交给 Provider。

发件箱的健康项只把该投递的行算作积压：排在以后的行在到期之前不计条数、不计等待时间，到了之后从 `NotBefore` 起算；失败退避中的行照样算。见[积压、死信与重投](/messaging/domain-events#积压、死信与重投)。

## 各 Provider 的做法

| Provider | 做法 | 判定到期的时钟 | 重启不丢 | 上限 |
| --- | --- | --- | --- | --- |
| `Messaging.InMemory` | 一个有上限的最小堆加一个计时器，到期按主题成批交给内存代理 | 宿主的 `TimeProvider` | 否 | `XiHan:Messaging:InMemory:MaxScheduledMessages`（缺省 10000） |
| `Messaging.Redis` | 每个主题一个与流同槽的有序集合，消费循环读取前用 Lua 把到期的搬进流 | Redis 服务端时间 | 是 | `XiHan:Messaging:Redis:MaxScheduledMessages`（每个主题，缺省 100000） |
| `Messaging.RabbitMQ` | 按档位的 TTL 队列加死信交换机，到期回到路由队列再分档 | 应用的时钟（档位停留由 RabbitMQ 计时） | 是 | 无 |
| `Messaging.Kafka` | 按档位的延迟主题，转发消费者暂停未到期的分区 | 应用的时钟（档位停留按消息时间戳） | 是 | 无 |

**档位**（RabbitMQ 与 Kafka）：配置 `DelayTiersSeconds`（整秒，1 秒到 1 天，1 到 32 个），缺省 1、5、10、30 秒，1、5、10、30 分钟，1、2、6、12 小时，1 天。剩余延迟进不超过它的最大档位，到期按新的剩余延迟再分档；剩余不到最小档位时进最小档位，所以投递最多晚一个最小档位加各段的转发耗时，不会提前。

```json
{
  "XiHan": {
    "Messaging": {
      "RabbitMQ": { "DelayTiersSeconds": [ 1, 10, 60, 600, 3600, 86400 ] }
    }
  }
}
```

**RabbitMQ**：第一次排期时声明路由队列 `<QueuePrefix>delay:route` 与每个档位的持久队列 `<QueuePrefix>delay:<毫秒数>`；每个实例启动消费时多一个通道消费路由队列。改了档位之后，旧档位队列里的消息照旧到期回到路由队列，排空的旧队列由运维删除。

**Kafka**：延迟主题是 `<TopicPrefix>_delay.<毫秒数>`，每个实例以消费组 `<ConsumerGroup>:delay` 按正则订阅它们。关闭了自动建主题的集群要预建全部档位主题，且保留期（`retention.ms`）要大于最大的档位；开着自动建主题时，档位主题在第一次写入时建出，转发消费者最迟半分钟后接上。

**Redis**：延迟集合的键是 `{<KeyPrefix><topic>}:delayed`。前缀自带花括号时它是流键加 `:delayed`，集群部署要让前缀带合法的哈希标签。排期时主题的流不存在（还没有订阅者）就与发布一样丢弃；订阅方都走了、流被删掉之后，集合照留着，有订阅方回来时接着搬。

## 时钟

内存实现、发件箱、RabbitMQ 与 Kafka 用应用的时钟判定到期：时钟回拨让投递推迟，不会提前；时钟向前跳会让到期提前同样的量。Redis 用服务端时间，客户端的时钟不影响。测试里注入 `TimeProvider` 推进时钟，不必等真实时间；时钟回拨的用例用 `Messaging.Conformance` 的 `RewindableTimeProvider`（`FakeTimeProvider` 不能往回拨）。

## 相关包与下一步

- 包参考：[Messaging.Abstractions](/packages/messaging-abstractions)、[Messaging.InMemory](/packages/messaging-inmemory)、[Messaging.Redis](/packages/messaging-redis)、[Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.Kafka](/packages/messaging-kafka)
- Provider 要通过的一致性套件 `MessageSchedulerConformance` 见[一致性套件与门禁](/testing/conformance)
- 下一步：[队列与流](/messaging/streams)，三个显式 Provider 的连接、主题与队列的布局
