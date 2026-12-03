来源：https://framework.docs.xihanfun.com/messaging/delayed

# 延迟投递

这一页讲怎样让一条消息在某个时刻之后才投递：`IMessageScheduler` 的用法、它保证什么不保证什么、在工作单元里怎样随事务提交，以及内存、RabbitMQ、Kafka、Redis 四个 Provider 各自怎么做、要配什么。读完你能把「订单 30 分钟未支付即失效」「推送失败按退避重试」这类逻辑写成一条排期消息，而不是自己维护一张记录表加一个轮询循环。前置知识是[发布与订阅](/messaging/pubsub)与[领域事件与发件箱](/messaging/domain-events)。

## 概念

到期失效、退避重试、定时提醒，本质都是「这条消息某个时刻之后再处理」。自己写记录表加后台循环，要处理多实例抢同一行、进程重启、积压告警；用调度的一次性作业，每个业务对象都建一个触发器。消息子系统已经有至少一次投递、重试、死信与多实例分摊，缺的只是「不早于某个时刻」。框架把它定成独立的能力 `messaging.delayed@1`（RFC-0009「延迟投递」）：信封不加字段，排期走单独的接口 `IMessageScheduler`；到期之后消息进入主题，此后与直接发布的消息完全相同。消息队列的通用概念见[消息队列](/concepts/message-queue)。

> 图：排期经 IMessageScheduler 交给 Provider 保管，不早于 NotBefore 进入主题，之后与直接发布的消息走同一条投递路径

没有提供这项能力的 Provider 时容器里没有 `IMessageScheduler`，依赖它的特性启动即失败，不会悄悄变成立即投递。四个 Provider 都提供它：内存代理随 Standard 装配，RabbitMQ、Kafka、Redis 装上即顶替。

### 延迟投递还是调度作业

| 需求 | 选择 | 理由 |
| --- | --- | --- |
| 每个业务对象一个到期时刻（订单超时、试用到期、退避重试） | 延迟投递 | 一条消息一个时刻，量再大也只是消息；多实例分摊、失败重试、死信都现成 |
| 按日历周期执行（每天凌晨对账、每小时汇总） | [调度作业](/scheduling/jobs) | Cron 与时区、错过的触发怎么补、同一时刻只跑一份，作业管这些 |
| 要能随时取消、改期、查看还剩多久 | 调度作业，或业务表加状态 | 延迟投递不提供取消与查询，只能在到期时判断还要不要做 |

## 快速开始

下单时排一条 30 分钟后的失效检查；处理器到期收到，判断订单是否还在待支付。用 Standard 组合包时内存实现已经在了，不用装别的包。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

public sealed class OrderTimeouts(IMessageScheduler scheduler, TimeProvider clock)
{
    public const string Topic = "orders.expiry";

    // 在操作里调用时，装配了发件箱就随业务事务一起提交
    public ValueTask<Result> ScheduleExpiryAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var envelope = new MessageEnvelope
        {
            Id = Guid.CreateVersion7().ToString("N"),
            Source = "/orders",
            Type = "orders.expiry-due",
            Subject = $"order/{orderId:N}",
        };
        return scheduler.ScheduleAsync(Topic, new ScheduledMessage(envelope, clock.GetUtcNow().AddMinutes(30)), cancellationToken);
    }
}

public sealed class OrderExpiryHandler(ILogger<OrderExpiryHandler> logger) : IMessageHandler
{
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        // 到期时订单可能已经支付：用条件更新只把还在「待支付」的订单改成「已失效」，已经不需要的投递当作成功了结
        logger.LogInformation("Expiry check for {Subject}.", delivery.Envelope.Subject);
        return ValueTask.FromResult(Result.Success());
    }
}

public sealed class OrderExpiryFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.acme.order-expiry",
        Package = "Acme.Orders",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(MessagingCapabilities.Queue, MessagingCapabilities.Version),
            // 用到 IMessageScheduler 就声明它：装配的 Provider 不提供时启动即失败（KERNEL_CAPABILITY_001）
            new CapabilityRequirement(MessagingCapabilities.Delayed, MessagingCapabilities.Version),
        ],
        Entry = typeof(OrderExpiryFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        // 排期入口是作用域服务，依赖它的服务也登记成作用域
        context.Services.AddScoped<OrderTimeouts>();
        context.Services.AddMessageHandler<OrderExpiryHandler>(OrderTimeouts.Topic);
    }
}
```

`AddXiHan` 里 `UseStandardProfile()` 之后 `UseFeature<OrderExpiryFeature>()`，在下单操作里注入 `OrderTimeouts` 调用 `ScheduleExpiryAsync`，30 分钟后日志里出现 `Expiry check for order/<订单 ID>.`。测试里不必等真实时间：内存实现按宿主的 `TimeProvider` 判定到期，注入可推进的时钟即可，见[时钟](#时钟)。

多条一起排用 `ScheduleManyAsync(topic, messages, cancellationToken)`：逐项结果与入参同序、等长，空集合不触代理，重复的 `Id` 照排，主题不合法时每一项都是 `MESSAGING_VALIDATION_001`。

## 保证什么

- **不早于 `NotBefore`，不保证准点**：到期之后进入主题，此后与发布的消息完全相同（订阅方式、重试、死信、至少一次）。`NotBefore` 已经过去的尽快投递；`NotBefore` 按时刻比较，偏移只是写法。
- **不保证顺序**：同一时刻到期的消息之间、与直接发布的消息之间都没有先后。
- **不提供取消**：用条件更新判断消息是否还有效。
- **到期时没有订阅者**：内存、RabbitMQ 与 Redis 与发布一样丢弃，Kafka 照常写进主题。
- **成功表示已收下**：内存放进了排期，RabbitMQ、Kafka、Redis 得到了代理的确认，发件箱随事务提交。排期满（内存与 Redis 有上限）时整批每一项都是 `MESSAGING_UNAVAILABLE_006`，不写入半批；代理不可达时整批抛出 `MESSAGING_UNAVAILABLE_001`。
- **补齐扩展**：在调用内排期时，与发布一样从当前调用补齐 `traceparent`、租户、主体、关联与区域。

## 工作单元与发件箱

装配了 `OutboxFeature` 时 `IMessageScheduler` 是 `OutboxScheduler`：在有活动工作单元的调用里，排期写进发件箱表，与业务写入同一个事务。行的 `NotBefore` 与 `NextAttemptAt` 都是最早投递时刻与写入时刻中较晚的那个，投递循环到了这个时刻才取到它、按主题成批发布，失败照常退避、进死信、可重投。没有活动工作单元（后台循环、管道外）时直接交给 Provider。发件箱只在 Provider 提供了延迟投递时才替换排期入口，不替不提供它的 Provider 补上这项能力。

发件箱的健康项只把该投递的行算作积压：排在以后的行在到期之前不计条数、不计等待时间，到了之后从 `NotBefore` 起算；失败退避中的行照样算。见[积压、死信与重投](/messaging/domain-events#积压、死信与重投)。

## 各 Provider 的做法

| Provider | 做法 | 判定到期的时钟 | 重启不丢 | 上限 |
| --- | --- | --- | --- | --- |
| `Messaging.InMemory` | 一个有上限的最小堆加一个计时器，到期按主题成批交给内存代理 | 宿主的 `TimeProvider` | 否 | `XiHan:Messaging:InMemory:MaxScheduledMessages`（全部主题共用，缺省 10000） |
| `Messaging.RabbitMQ` | 按档位的 TTL 队列加死信交换机，到期回到路由队列再分档 | 应用的时钟（档位停留由 RabbitMQ 计时） | 是 | 无 |
| `Messaging.Kafka` | 按档位的延迟主题，转发消费者暂停未到期的分区 | 应用的时钟（档位停留按消息时间戳） | 是 | 无 |
| `Messaging.Redis` | 每个主题一个与流同槽的有序集合，消费循环读取前用 Lua 把到期的搬进流 | Redis 服务端时间 | 是 | `XiHan:Messaging:Redis:MaxScheduledMessages`（每个主题，缺省 100000） |

选择建议：跟着消息 Provider 走，不必单独选。内存实现进程退出即丢，只用于单进程与测试；要求「排期不丢」的生产部署用另三个之一。

### 档位

RabbitMQ 与 Kafka 没有「任意时刻投递」的原生能力，框架用一组固定的延迟档位拼出来：配置 `DelayTiersSeconds`（整秒，1 秒到 1 天，1 到 32 个，各不相同），缺省 1、5、10、30 秒，1、5、10、30 分钟，1、2、6、12 小时，1 天。

> 图：剩余延迟每次进不超过它的最大档位，出来按新的剩余延迟再分档：95 秒经 1 分钟、30 秒、5 秒三档后投递

剩余延迟进不超过它的最大档位，到期按新的剩余延迟再分档；剩余不到最小档位时进最小档位，所以投递最多晚一个最小档位加各段的转发耗时，不会提前。比如 95 秒的延迟先进 1 分钟档，出来剩 35 秒进 30 秒档，再剩 5 秒进 5 秒档，到期投递。超过 1 天的延迟在 1 天档里转多轮。

```json
{
  "XiHan": {
    "Messaging": {
      "RabbitMQ": { "DelayTiersSeconds": [ 1, 10, 60, 600, 3600, 86400 ] }
    }
  }
}
```

档位越密，到期越准、转发次数越少，代理上的队列或主题越多；档位越稀则相反。延迟大多集中在几个固定值（如 30 分钟、1 天）时，把这几个值放进档位能一步到位。

### RabbitMQ

第一次排期时声明路由队列 `<QueuePrefix>delay:route` 与每个档位的持久队列 `<QueuePrefix>delay:<毫秒数>`：档位队列的 `x-message-ttl` 是档位，到期经默认交换机回到路由队列。每个实例启动消费时多一个通道消费路由队列：到期的发到目标主题，未到期的按剩余延迟再进档位。改了档位之后，旧档位队列里的消息照旧到期回到路由队列，排空的旧队列由运维删除。

### Kafka

延迟主题是 `<TopicPrefix>_delay.<毫秒数>`，每个实例以消费组 `<ConsumerGroup>:delay` 按正则订阅它们；档位消息在时间戳加档位之前暂停它的分区，到了按剩余延迟转发到目标主题或下一个档位。关闭了自动建主题的集群要预建全部档位主题，且保留期（`retention.ms`）要大于最大的档位；开着自动建主题时，档位主题在第一次写入时建出，转发消费者最迟半分钟后接上。

### Redis

延迟集合的键是 `{<KeyPrefix><topic>}:delayed`，分数是最早投递时刻的 Unix 毫秒数。前缀自带花括号时它是流键加 `:delayed`，集群部署要让前缀带合法的哈希标签，保证集合与流在同一个槽。排期时主题的流不存在（还没有订阅者）就与发布一样丢弃；消费循环每次读取前用 Lua 按 Redis 的 `TIME` 把到期的条目搬进流，整段原子，几个实例同时搬也每条只搬一次。订阅方都走了、流被删掉之后，集合照留着，有订阅方回来时接着搬。

## 时钟

内存实现、发件箱、RabbitMQ 与 Kafka 用应用的时钟判定到期：时钟回拨让投递推迟，不会提前；时钟向前跳会让到期提前同样的量。Redis 用服务端时间，客户端的时钟不影响。多台机器的时钟要用 NTP 对齐。

测试里注入 `TimeProvider` 推进时钟，不必等真实时间。时钟回拨的用例用 `Messaging.Conformance` 的 `RewindableTimeProvider`（`FakeTimeProvider` 不能往回拨）。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Messaging:InMemory:MaxScheduledMessages` | 正整数 | 10000 | 内存排期的条目上限，全部主题共用 |
| `XiHan:Messaging:RabbitMQ:DelayTiersSeconds` | 整秒数组 | 见[档位](#档位) | 每个档位一个 TTL 队列 |
| `XiHan:Messaging:Kafka:DelayTiersSeconds` | 整秒数组 | 见[档位](#档位) | 每个档位一个延迟主题 |
| `XiHan:Messaging:Redis:MaxScheduledMessages` | 正整数 | 100000 | 每个主题延迟集合的条目上限，加上这一批超过时整批返回 `MESSAGING_UNAVAILABLE_006` |

档位的数组写错（不是整秒、越界、重复、个数不在 1 到 32 之间）时装配失败。

## 大型项目建议

- **到期时再判断**：延迟投递不能取消，处理器要写成「到期检查」而不是「到期执行」：读出当前状态，只在仍然满足条件时动手（条件更新、比较版本号）。业务对象被删除、状态已变的，直接返回成功。
- **退避重试**：处理器遇到下游暂时不可用，返回成功了结这次投递，再排一条带尝试次数（写在数据或扩展属性里）的消息到稍后，间隔按次数翻倍；次数用尽时转人工处理。比直接返回失败好：失败的重试之间不等待，很快就会进死信。
- **容量**：内存与 Redis 的排期有上限，排满时返回 `MESSAGING_UNAVAILABLE_006`，调用方要处理这个失败。大促这类集中排期的场景，提前估算峰值条数。
- **监控**：RabbitMQ 看各档位队列与路由队列的深度，Kafka 看 `<ConsumerGroup>:delay` 的延迟，Redis 看各主题 `:delayed` 集合的 `ZCARD`；装了发件箱的看健康项里的积压。

## 扩展与二次开发

提供延迟投递的 Provider 在特性里登记 `IDelayedMessageBroker`，并且要在调用 `MessagingRegistration.Configure(context)` 之前登记：公共装配看到它才注册排期入口 `DirectScheduler`。清单里同时声明 `messaging.delayed@1`。实现时：

- 排期按信封、主题与 `NotBefore` 记下消息，到期后按与 `PublishManyAsync` 相同的路径发布。
- 有上限的实现整批判定，装不下就整批返回 `MESSAGING_UNAVAILABLE_006`。
- 档位类的实现可以复用 `MessageDelayTiers`：`Default`、`Select`（按剩余延迟选档）、`Normalize`、`FromConfiguration`。

然后继承 `Messaging.Conformance` 的 `MessageSchedulerConformance`，按 Provider 的性质覆写 `UsesHostClock`（只看宿主时钟的另跑推进与回拨时钟的用例）、`IsDurable`（跑重启后照样投递的用例）、`Capacity` 与 `CapacityConfiguration`（跑排满的用例），见[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 启动报 `KERNEL_CAPABILITY_001`，缺 `messaging.delayed`

特性声明了 `messaging.delayed@1`，但装配的消息 Provider 不提供它。四个内置 Provider 都提供；自己写的 Provider 要登记 `IDelayedMessageBroker` 并在清单里声明能力。

### 消息比预期晚到了几秒

RabbitMQ 与 Kafka 按档位转发，最多晚一个最小档位加转发耗时；Redis 由消费循环搬运，晚一个轮询间隔；内存实现的计时器最长等一段时间就重新核对时钟。只保证不早于，不保证准点。

### 进程重启之后排期的消息没了

内存实现没有持久性。生产环境换 RabbitMQ、Kafka 或 Redis，或装发件箱让排期随事务落库。

### Kafka 上排期一直不投递

先看档位主题是否存在（关了自动建主题的集群要预建 `<TopicPrefix>_delay.<毫秒数>`），再看它们的保留期是否大于最大的档位，否则消息在到期前就被清掉。

## 延伸阅读

- [发布与订阅](/messaging/pubsub)、[领域事件与发件箱](/messaging/domain-events)、[队列与流](/messaging/streams)、[调度作业](/scheduling/jobs)
- 包参考：[Messaging.Abstractions](/packages/messaging-abstractions)、[Messaging.InMemory](/packages/messaging-inmemory)、[Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.Kafka](/packages/messaging-kafka)、[Messaging.Redis](/packages/messaging-redis)
- [RabbitMQ：Time-To-Live and Expiration](https://www.rabbitmq.com/docs/ttl)、[RabbitMQ：Dead Letter Exchanges](https://www.rabbitmq.com/docs/dlx)
- [Redis：Sorted sets](https://redis.io/docs/latest/develop/data-types/sorted-sets/)
