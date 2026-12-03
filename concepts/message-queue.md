来源：https://framework.docs.xihanfun.com/concepts/message-queue

# 消息队列

这一页讲消息队列的通用概念：队列与流的区别，竞争消费与广播，投递语义与顺序，重试、死信与背压；再对应到本框架的消息抽象，以及内存、RabbitMQ、Kafka、Redis 四个 Provider 怎么选。读完你能判断一项工作该不该放进队列、用哪种订阅方式，并为部署挑出合适的代理。

## 概念

消息队列是放在生产者与消费者之间的一个中转站：生产者把消息交给代理（broker）就返回，代理把消息保存下来，再按规则交给消费者。两边不必同时在线、不必知道对方是谁、也不必以同样的速度工作。事件驱动架构里的事件，大多就经消息队列传递，概念见[事件驱动](/concepts/event-driven)。

### 队列与流

| | 队列 | 流（分区日志） |
| --- | --- | --- |
| 存储模型 | 待处理的消息排成队，消费确认后删除 | 只追加的日志，消息按保留期保存，与是否被消费无关 |
| 消费位置 | 代理记录哪些消息已经被取走 | 每个消费组自己记位点（offset） |
| 顺序 | 一般不承诺，重试会打乱 | 分区内有序，同一个分区键的消息进同一个分区 |
| 回放 | 消费过的就没了 | 把位点拨回去就能重读 |
| 典型代表 | RabbitMQ | Kafka |

### 竞争消费与广播

- **竞争消费**：多个消费者订阅同一个队列，一条消息只交给其中一个。加消费者就能分摊负载，适合「这件事只该做一次」的工作。
- **广播（发布订阅）**：每个订阅者各收一份。适合「每个节点都要知道」的通知，例如清本地缓存、断开连在本节点上的会话。

> 图：队列里一条消息只给一个消费者，广播让每个实例各收一份，流把消息按分区记成日志、消费组各自记位点并能回到过去重读

### 投递语义与顺序

代理对一条消息被处理几次的承诺分为至多一次、至少一次与恰好一次，实际系统几乎都选**至少一次**，再由消费者做到幂等，原因与写法见[事件驱动](/concepts/event-driven#投递语义与幂等消费)。

顺序是另一个独立的问题。全局有序意味着只能有一个消费者串行处理，吞吐被锁死；实用的是**按键有序**：同一个订单的消息按发布顺序处理，不同订单之间并行。流用分区键实现它；队列在有重试、有多个消费者时一般做不到。

### 重试、死信与毒消息

处理失败的消息会被重新投递。暂时性的失败（下游超时、锁冲突）重试几次往往就好了；永久性的失败（数据不合法、引用的对象不存在）重试多少次都一样，这种消息叫**毒消息**。重试要有上限，到了上限把消息移进**死信**队列，让后面的消息继续流动，再由人排查原因、修复后重投。重试之间是否等待、等多久，决定了下游短暂故障时次数会不会很快耗尽。

### 背压

消费者跟不上时，消息在代理里积压。背压是让上游感知并适应下游速度的机制：

- 消费端限制一次拿多少：预取数、批量大小。消费者处理完一批才拿下一批，不会被淹没。
- 代理端限制存多少：队列长度上限、流的长度或保留期。超出时拒绝发布或丢弃最旧的消息，取舍要事先定好。
- 监控积压：队列深度、消费组的延迟（lag）。积压持续增长说明需要加消费者或优化处理器。

### 解决什么问题

- **削峰填谷**：突发的写入先进队列，消费者按自己的速度处理，后端不被瞬间压垮。
- **异步化**：把慢的、可以晚点做的工作从请求路径里拿走，响应更快。
- **解耦**：生产者与消费者独立部署、独立扩缩、独立故障。
- **可靠传递**：代理持久化消息、失败重试，消费者短暂下线不丢消息。

## 优缺点与适用场景

| 优点 | 缺点 |
| --- | --- |
| 生产者不受消费者速度与故障影响 | 结果是异步的，调用方拿不到处理结果 |
| 消费者可以水平扩展 | 至少一次带来重复，处理器必须幂等 |
| 突发流量被缓冲 | 顺序、重试、死信都要设计 |
| 失败可以重试、可以排查后重投 | 多一个要运维、监控、容量规划的中间件 |

适合：

- 发邮件、发短信、生成报表、刷新索引这类耗时又可以晚点完成的工作。
- 写入量有明显高峰、后端需要平稳负载的场景。
- 服务之间的事件传递与数据同步。

不适合：

- 调用方要当场拿到结果：用同步调用。
- 需要在同一事务里与业务写入一起成功：用数据库事务，跨系统时配合发件箱。
- 消息量极小、只有一个进程：一个后台任务就够了，不必引入代理。

## 怎么取舍

| 需求 | 选择 |
| --- | --- |
| 一件工作只该做一次 | 竞争消费 |
| 每个实例都要做一遍，丢一两次无妨 | 广播 |
| 每个实例都要做、且一次也不能丢 | 竞争消费到一个处理器，由它写进共享存储；不要依赖广播 |
| 同一对象的消息必须按顺序处理 | 流，按对象标识设分区键 |
| 修复缺陷后要把过去的消息重跑一遍 | 流的按时刻重放 |
| 只是工作队列，不在乎顺序 | 队列 |
| 稍后某个时刻再处理 | 延迟投递 |

选代理的建议：

- 单进程开发与测试：内存代理，零配置。
- 只需要工作队列：RabbitMQ，轻、成熟，死信就是一个队列。
- 需要按键有序、回放历史，或吞吐很高：Kafka，代价是运维更重，生产集群通常要预建主题。
- 部署里只有 Redis、不想再运维一个代理：Redis，语义与 RabbitMQ 的工作队列相同，但消费靠轮询、流有长度上限，持久性取决于 Redis 的持久化配置，消息用的 Redis 不能配会淘汰流的策略。

## 本框架怎么落地

### 三个能力

| 能力 | 承诺 | 默认实现 | 显式 Provider |
| --- | --- | --- | --- |
| `messaging.queue@1` | 按主题消费、至少一次、重试、死信 | `Messaging.InMemory`（单进程） | `Messaging.RabbitMQ`、`Messaging.Kafka`、`Messaging.Redis` |
| `messaging.stream@1` | 在队列之上：同分区键有序、按消费组保存位点、按时刻重放 | — | `Messaging.Kafka` |
| `messaging.delayed@1` | 不早于给定时刻投递 | `Messaging.InMemory`（单进程） | `Messaging.RabbitMQ`、`Messaging.Kafka`、`Messaging.Redis` |

`Profiles.Standard` 装配了内存代理，不加 Provider 也能收发；`UseFeature` 一个显式 Provider 就顶替它，发布与处理的代码不变。三个显式 Provider 连不上代理时启动失败，不退回内存代理。需要流的特性在清单里多声明一条 `new CapabilityRequirement(MessagingCapabilities.Stream, MessagingCapabilities.Version)`，没有装 Kafka 时启动即失败，不会悄悄退化成队列。

### 发布与订阅

应用经 `IMessagePublisher` 的 `PublishAsync` / `PublishManyAsync` 发布 CloudEvents 信封，写 `IMessageHandler` 处理，用 `AddMessageHandler<THandler>(topic, mode)` 订阅。订阅方式 `SubscriptionMode` 有 `Competing`（缺省）与 `Broadcast` 两种：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Handlers;

// 竞争消费（缺省）：每条消息只有一个实例处理
services.AddMessageHandler<InventoryHandler>("orders");
// 广播：每个在线实例各处理一份
services.AddMessageHandler<LocalCacheEvictHandler>("catalog.changed", SubscriptionMode.Broadcast);
```

每次投递在新的作用域里经完整的执行管道执行处理器：租户来自信封、追踪接着发布方、Transaction 阶段开着工作单元。广播是尽力而为的：只有当时在线的实例收到，没有死信，也不回放历史。分角色部署时只有带 `worker` 角色的节点消费消息。

要按键有序，发布时写上分区键：

```csharp
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

public sealed class OrderEvents(IMessagePublisher publisher)
{
    // 同一订单的消息用订单 ID 作分区键：在提供流能力的 Kafka 上按发布顺序投递
    public ValueTask<Result> PublishAsync(Guid orderId, MessageEnvelope envelope, CancellationToken cancellationToken)
        => publisher.PublishAsync("orders", envelope.WithExtension(EnvelopeExtensions.PartitionKey, orderId.ToString("N")), cancellationToken);
}
```

分区键是信封扩展 `xihankey`，只在流能力上起作用；Kafka 还提供 `IMessageReplayer.ReplayAsync(topic, since, ct)`，把某个时刻起的消息重新投给竞争订阅，用一个独立的消费组读、不影响正常消费。

### 重试与死信

- 处理器返回失败或抛出异常算一次失败。代理重试到 `XiHan:Messaging:MaxAttempts`（缺省 3，含首次），竞争订阅仍失败就进死信，名字是主题加 `XiHan:Messaging:DeadLetterSuffix`（缺省 `.dlq`）；广播订阅丢弃并记 Warning 日志。
- **重试之间不等待**：内存代理与 RabbitMQ 把失败的消息排回队尾，Kafka 与 Redis 在原位立即重试。需要退避的，处理器返回成功，再用 `IMessageScheduler` 排一条稍后的消息，自己掌握间隔与次数，见[延迟投递](/messaging/delayed)。
- 宿主停止打断的投递不计尝试、不进死信，留给代理重新投递。

### 选哪个 Provider

> 图：四个消息 Provider 的取舍：内存代理只用于单进程，RabbitMQ 是轻量的工作队列，Kafka 能保序与重放，Redis 适合部署里只有 Redis 的团队

几个数字都可以配置：内存代理每个主题（含它的死信列表）最多 `MaxQueuedMessages`（缺省 10000）条，RabbitMQ 每个消费者预取 `PrefetchCount`（缺省 16）条，Redis 每次取 `BatchSize`（缺省 10）条、每条流以 `MaxLength`（缺省 100000）近似封顶。每个订阅（主题加订阅方式）在一个实例里是一个消费循环，串行执行处理器，吞吐不够时加实例，或把慢的处理器拆到单独的主题。各 Provider 的配置节、主题与队列的命名、预建主题的要求见[队列与流](/messaging/streams)。

### 发件箱与监控

要让消息与业务写入同生共死，装 `OutboxFeature`，见[领域事件与发件箱](/messaging/domain-events)。消息子系统本身不出积压指标：每次处理是一次内核调用，计入 `xihan.invocations` 与 `xihan.invocation.duration`；队列深度、消费组延迟用代理自己的工具看，死信有了内容就告警。三个显式 Provider 各有一条连接健康项，发件箱另有积压健康项，见[发布与订阅](/messaging/pubsub#健康项与错误码)。

### 框架不提供的

| 框架不提供 | 应用可以这样做 |
| --- | --- |
| 恰好一次 | 至少一次 + 幂等处理器，见[事件驱动](/concepts/event-driven#至少一次与幂等处理器) |
| 重试之间的退避 | 返回成功并用延迟投递排一条稍后的消息 |
| 请求-应答（等处理器做完再返回） | 需要结果就写成操作直接调用；需要通知时让处理器再发一条消息 |
| 广播的离线补发 | 不丢的通知走竞争订阅，由处理器写进共享存储 |
| 死信的自动重投 | 发件箱死信有 `OutboxDeadLetters.RedriveManyAsync`；代理里的死信用代理的工具或自己写的消费者处理 |

## 常见问题

### 消息发布成功了，处理器却没收到

先查主题名、订阅方节点有没有 `worker` 角色、应用是否已进入服务状态。RabbitMQ 与 Redis 的队列和流由订阅方启动时创建，订阅方从没启动过时发布的消息按「没有订阅者」丢弃。排查步骤见[发布与订阅](/messaging/pubsub#常见问题)。

### 下游刚恢复，重试次数已经用完了

框架的重试之间不等待，几次失败转眼就耗尽。调大 `MaxAttempts` 只是多试几次；要按时间退避，用延迟投递自己排重试。已经进了死信的，排除原因后从死信里取出重新发布。

### Kafka 上一条消息卡住，后面的都不动

Kafka 在原位重试，同一分区后面的消息要等这条用完次数。处理器对永久性错误要尽快返回失败，让它进死信；对暂时性错误要快速失败，不要在处理器里长时间等待。

### 广播能不能代替竞争订阅做「每个实例都处理」的重要工作

不能。广播不保证送达：实例重启、断线期间的消息收不到，也没有死信。重要的工作走竞争订阅，处理一次后把结果写进所有实例都能读到的地方。

## 延伸阅读

- 站内：[发布与订阅](/messaging/pubsub)、[队列与流](/messaging/streams)、[延迟投递](/messaging/delayed)、[领域事件与发件箱](/messaging/domain-events)、[Messaging.Abstractions 包](/packages/messaging-abstractions)
- 相关概念：[事件驱动](/concepts/event-driven)、[CQRS](/concepts/cqrs)、[分布式锁](/concepts/distributed-lock)
- [竞争使用者模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/competing-consumers)、[基于队列的负载调节模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/queue-based-load-leveling)
- [RabbitMQ 文档](https://www.rabbitmq.com/docs)、[Apache Kafka 文档](https://kafka.apache.org/documentation/)、[Redis Streams](https://redis.io/docs/latest/develop/data-types/streams/)
- 维基百科：[消息队列](https://zh.wikipedia.org/wiki/消息队列)、[发布/订阅](https://zh.wikipedia.org/wiki/发布/订阅)
