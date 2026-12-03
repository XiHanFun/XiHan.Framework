来源：https://framework.docs.xihanfun.com/concepts/event-driven

# 事件驱动

这一页讲事件驱动的基本思路：领域事件与集成事件的分别，事件通知与事件携带状态两种风格，发件箱怎样解决「写库与发消息」的双写问题，以及为什么至少一次投递要配幂等消费。读完你能判断哪些交互适合改成事件，并知道在本框架里该装哪些特性、处理器要自己做什么。

## 概念

事件是一条已经发生的事实：「订单已支付」「库存已扣减」。事件驱动的系统里，一方只负责说出发生了什么，关心它的各方自己订阅、自己决定怎么做；发布方不认识订阅方，也不等它们做完。与之相对的是命令式调用：调用方明确要求另一方「去做某事」，并等待结果。

### 领域事件与集成事件

同样叫事件，范围不同：

| | 领域事件 | 集成事件 |
| --- | --- | --- |
| 谁关心 | 同一个限界上下文里的其他逻辑 | 别的上下文、别的服务、外部系统 |
| 在哪里产生 | 聚合在改变状态时记录 | 由领域事件转换，或由应用直接发布 |
| 怎么传递 | 通常在进程内，随事务处理 | 经消息代理或 HTTP，跨进程 |
| 契约 | 可以随领域模型一起改 | 是对外的公开契约，要兼容演进 |
| 命名 | 过去时，如 `OrderPaid` | 带领域前缀的类型名，如 `orders.paid` |

本框架没有在进程内、同一事务里执行的领域事件处理器：聚合记录的领域事件在提交前统一映射成 CloudEvents 信封发往主题，订阅方在自己的调用与事务里处理。也就是说，框架里的领域事件一经派发就成了集成事件，这一点在[本框架怎么落地](#本框架怎么落地)里细讲。

### 事件通知与事件携带状态

事件里放多少数据，有两种风格：

> 图：事件通知只说「发生了」，消费方回查发布方；事件携带状态把消费方要的数据一起带上，消费方存一份只读副本

| | 事件通知 | 事件携带状态 |
| --- | --- | --- |
| 事件里有什么 | 只有标识与类型 | 消费方处理所需的数据快照 |
| 消费方要不要回查 | 要，按标识调用发布方 | 一般不用 |
| 发布方下线时 | 消费方跟着停摆 | 消费方照常工作 |
| 数据新鲜度 | 回查时读到最新状态 | 是事件发生那一刻的快照，可能已经过时 |
| 契约负担 | 小，事件几乎不变 | 大，字段增减都影响下游 |

两者可以混用：事件带上下游最常用的几项数据，罕见的需要再回查。另有一种更彻底的做法叫事件溯源：写端只存事件，当前状态由事件重放得出，它属于存储方式的选择，见 [CQRS](/concepts/cqrs#分离的几级)。

### 双写问题与发件箱

一个写操作既要改数据库又要发消息时，这两件事落在两个系统里，任何一步都可能失败：

- 先提交再发消息：提交成功、发送失败，下游永远不知道这次变化。
- 先发消息再提交：消息已经发出、提交却失败，下游收到一件没有发生的事。

两阶段提交能把两边绑在一起，但它要求代理支持分布式事务，又重又慢，常见的消息代理大多不支持。实践中的标准解法是**事务性发件箱**：要发的消息先作为一行数据写进发件箱表，与业务写入在同一个本地事务里提交；后台循环再把已提交的行发到代理，成功后做标记。消息与业务数据从此同生共死，代价是消息晚一个轮询周期发出、数据库多一张表。

> 图：发件箱把发消息变成写一行数据，与业务写入一起提交；投递与消费两段都可能重来，所以消费方按事件标识去重

### 投递语义与幂等消费

消息系统对「一条消息被处理几次」有三种承诺：

| 语义 | 含义 | 代价 |
| --- | --- | --- |
| 至多一次 | 发出就算，失败不重试 | 会丢消息 |
| 至少一次 | 没有确认就重发 | 会重复 |
| 恰好一次 | 不丢不重 | 只在代理内部或特定组合里成立，跨越数据库与代理的端到端恰好一次做不到 |

发件箱的投递循环在发出之后、做标记之前崩溃会重发；消费方处理完、确认之前崩溃，代理会重投；多个节点的投递循环同时取到一行也会各发一次。所以实际可用的组合是**至少一次投递 + 幂等消费**：消费方保证同一条消息处理多次与处理一次的效果相同。常见写法：

- **去重表**：以事件标识为键记一行「已处理」，与业务写入同一个事务提交；先查后做。
- **天然幂等**：按主键 upsert、条件更新（「只把待支付改成已取消」）、状态机只接受合法的转移。
- **版本比较**：事件带聚合的版本或时间，消费方只接受比本地新的，顺带解决乱序。

### 解决什么问题

- **解耦**：发布方不知道有几个订阅方，加一个下游不用改发布方的代码。
- **削峰与隔离故障**：下游慢或宕机只让消息积压，不拖垮发起写入的请求。
- **独立扩展**：消费方按自己的负载加实例，与发布方的部署节奏无关。
- **留痕**：事件流本身记录了系统里发生过什么，便于审计、回放与重建读模型。

## 优缺点与适用场景

| 优点 | 缺点 |
| --- | --- |
| 模块与服务之间松耦合，扩展只需加订阅 | 最终一致：下游的更新晚于发布方的提交 |
| 发布方的响应时间不受下游影响 | 流程分散在多个处理器里，读代码看不出全貌 |
| 下游故障被消息积压吸收 | 要处理重复、乱序、毒消息与死信 |
| 事件流可以回放、审计 | 事件是公开契约，演进要兼容 |
| 天然适合一对多的通知 | 多一个要运维的消息代理与发件箱表 |

适合：

- 可以稍后完成的副作用：发通知、刷新搜索索引、更新报表、同步到外部系统。
- 一件事要通知多个下游，且下游会继续增加。
- 跨限界上下文、跨服务的状态同步。
- 每个节点都要响应的信号，例如清本地缓存、断开某个会话的连接。

不适合：

- 调用方必须当场拿到结果：用同步调用。
- 几个对象必须在同一事务里一起成功的规则：放进同一个聚合，或放在同一个操作里。
- 只有一个模块、一个下游、改动也不频繁的简单系统：事件带来的间接性大于收益。
- 要求严格全局顺序的场景：大多数代理只保证分区内或队列内有序。

## 怎么取舍

| 需求 | 建议 |
| --- | --- |
| 调用方要结果，或要在同一事务里保证规则 | 直接调用操作，不用事件 |
| 下游可以晚一点做，事件丢了会出业务问题 | 领域事件 + 发件箱 + 幂等处理器 |
| 下游可以晚一点做，丢了也无妨（刷新缓存） | 直接发布，不必上发件箱 |
| 每个实例都要做一遍 | 广播订阅 |
| 同一对象的事件必须按顺序处理，或需要回放 | 带分区键的有序流 |
| 推送给组织外部的系统 | CloudEvents over HTTP，即 Webhook |
| 跨几个服务、需要补偿的长流程 | 由一个编排者显式推进（工作流），不靠事件链隐式串联 |

建议：

- 先在单体里用模块与操作调用把业务做对，只在真正需要解耦或异步的地方引入事件；事件的粒度按业务事实，不按表的增删改。
- 一旦接入独立的消息代理、部署多个实例，就装上发件箱；从第一个处理器起就按幂等来写，不要等出现重复再补。
- 事件命名用过去时，只带标识与下游最常用的少量快照；加字段向后兼容，改名或删字段时发新的类型。
- 事件链超过两三跳、还带失败补偿时，改用显式编排，否则排查一个订单「卡在哪」会很困难。

## 本框架怎么落地

### 从聚合到消息

聚合实现 `IHasDomainEvents`，经 `DomainEvents` 暴露待派发的事件、`ClearDomainEvents()` 清空；现成的 `DomainEventBuffer` 缺省最多存 256 条。事件实现 `IDomainEvent`（只有 `OccurredAt`），通常写成 `record`。特性在装配时用 `AddDomainEvent<TEvent>(topic, type, info, subject)` 登记每种事件发往哪个主题、CloudEvents `type` 是什么、用哪个源生成的 `JsonTypeInfo` 序列化，以及可选的 `subject` 选择器。

执行管道的 Transaction 阶段在处理器成功之后、提交之前，把工作单元里登记过的聚合交给 `IDomainEventDispatcher`：每个事件变成一个信封，同一主题一次 `PublishManyAsync`，任何一项失败则整个调用回滚。聚合要经仓储写入才会登记到工作单元；后台循环这类不经管道的写入要自己派发。完整示例与事件到信封的映射见[领域事件与发件箱](/messaging/domain-events)，聚合的写法见[领域驱动设计](/concepts/ddd#本框架怎么落地)。

### 事务性发件箱

`OutboxFeature`（清单 ID `xihan.messaging.outbox`）在 `Messaging.Abstractions` 包里，依赖 `messaging.queue@1` 与 `persistence.relational@1`，不在任何组合包里，要显式 `UseFeature<OutboxFeature>()`。装配后：

- `IMessagePublisher` 换成 `OutboxPublisher`：有活动工作单元时，发布写成 `OutboxMessage` 行，随业务事务提交或回滚；领域事件的派发、处理器里的发布都走它。
- 后台的 `OutboxDispatcher` 每 `PollIntervalSeconds`（缺省 1 秒）一轮，按主题成批发出到期的行。发布失败按指数退避重试，到 `MaxAttempts`（缺省 10）进发件箱死信，排除原因后用 `OutboxDeadLetters.RedriveManyAsync` 重投。
- 健康项 `messaging.outbox.backlog` 报告积压与死信，接进告警即可。

配置节 `XiHan:Messaging:Outbox` 的全部键见[领域事件与发件箱](/messaging/domain-events#配置)。

### CloudEvents 信封

框架里所有消息都是 CloudEvents 1.0 信封 `MessageEnvelope`：`Id` 与 `Source` 一起唯一，`Type` 说明发生了什么，`Subject` 指向所涉的对象，`Data` 是字节。框架约定的扩展属性让上下文跨越代理继续传递：

| 扩展 | 作用 |
| --- | --- |
| `traceparent` | W3C Trace Context，处理器的调用接在发布方的追踪之后 |
| `xihantenant` | 租户，处理器里的仓储照常按租户过滤 |
| `xihanprincipal` | 发起者的 ID（不是凭据） |
| `xihancorrelation`、`xihanlocale` | 关联 ID 与区域，进入 Baggage |
| `xihankey` | 有序流的分区键 |

线上编码是 CloudEvents 结构化 JSON。同一份信封还能走 HTTP：`Protocols.CloudEvents` 的 `MapXiHanCloudEvents()` 接收外部推来的事件、交给同一个 `IMessageHandler`，`CloudEventsWebhookPublisher` 把信封推给外部的 Webhook，见 [CloudEvents 与 Webhook](/concepts/cloudevents-webhooks) 与 [CloudEvents 协议](/protocols/cloudevents)。

### 至少一次与幂等处理器

消息投递是至少一次：代理按 `XiHan:Messaging:MaxAttempts`（缺省 3，含首次）重试，竞争订阅用完次数进死信。每次投递在一个新作用域里经完整的执行管道执行处理器，Transaction 阶段开着工作单元，所以去重记录与业务写入天然在同一个事务里。执行管道的 Idempotency 阶段管的是带幂等键的请求，消息派发不写幂等键，消费端的去重由处理器自己做：

```csharp
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

// 已处理消息的登记：与业务写入在同一个工作单元里提交
public sealed class ProcessedMessage : IEntity<string>, IHasCreationTime
{
    public string Id { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class OrderPaidHandler(IRepository<ProcessedMessage, string> processed) : IMessageHandler
{
    public async ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        // CloudEvents 规定 id 与 source 一起唯一
        var key = $"{delivery.Envelope.Source} {delivery.Envelope.Id}";
        if ((await processed.FindAsync(key, context.CancellationToken)).HasValue)
        {
            // 重复投递：之前那次已经提交，直接确认
            return Result.Success();
        }

        // ……这里做业务写入，例如给积分账户记一笔……

        // 两次投递并发时，后提交的那次以标识重复失败、回滚，重投时走上面的分支
        var added = await processed.AddAsync(new ProcessedMessage { Id = key }, context.CancellationToken);
        return added;
    }
}
```

在特性的 `Configure` 里登记实体与处理器：

```csharp
context.Services.AddRepository<ProcessedMessage, string>();
context.Services.AddMessageHandler<OrderPaidHandler>("orders");
```

用 EF Core 时 `ProcessedMessage` 还要进应用 `DbContext` 的模型。已处理表会一直增长，按 `CreatedAt` 定期删除比代理最长重投窗口更早的行，可以写成一个[调度作业](/scheduling/jobs)。能写成条件更新或 upsert 的处理器不必建这张表。

### 顺序

工作队列不承诺顺序：RabbitMQ 与内存代理把失败的消息排回队尾，后面的消息先被处理。需要同一对象的事件按发布顺序处理时，用 Kafka 提供的 `messaging.stream@1`，发布时用 `WithExtension(EnvelopeExtensions.PartitionKey, …)` 写上分区键，同键有序；Kafka 还能用 `IMessageReplayer.ReplayAsync(topic, since, ct)` 从某个时刻重放，见[队列与流](/messaging/streams)与[消息队列](/concepts/message-queue)。

### 框架不提供的

| 框架不提供 | 应用可以这样组合 |
| --- | --- |
| 进程内、同一事务里的领域事件处理器 | 必须同事务完成的逻辑写在聚合方法或操作里；确实需要另一套派发时，自己实现 `IDomainEventDispatcher` 并登记为作用域服务（此时不调用 `AddDomainEvent`） |
| 消费端去重表（收件箱） | 按上面的 `ProcessedMessage` 写法，或把处理写成天然幂等的 |
| 事件溯源、事件存储 | 聚合以当前状态落库；需要时由应用自行选型 |
| 事件链式的 Saga | 长流程用[工作流](/workflow/activities#故障、重试与补偿)显式编排：重试、补偿、按信号等待外部事件 |
| 按模式校验事件数据 | `AddMessageDataSchema` 只把 `type` 映射到 `dataschema` 地址随信封发出，框架不按它校验，校验由消费方做 |

## 常见问题

### 订阅方能不能和发布方在同一个事务里处理

不能。订阅方在自己的调用里处理，发布方的事务早已提交。两件事必须一起成功或一起失败，说明它们属于同一个一致性边界，应该放进同一个聚合或同一个操作，而不是用事件连接。

### 事件里该放多少数据

放标识，加下游最常用、又不容易过时的几项（金额、币种、所属租户）。大对象、敏感数据与频繁变化的状态不要塞进事件；下游真需要时回查。

### 消息乱序了怎么办

先确认是否真的需要顺序：很多处理器只要「最终状态正确」，用版本比较就够了，版本号不比本地新的事件直接忽略。必须按序的，用有序流并按业务对象设分区键；同时注意 Kafka 的原位重试会让同分区后面的消息等待，处理器对永久性错误要尽快放弃。

### 发件箱表会不会越来越大

投递成功的行保留 `DispatchedRetentionSeconds`（缺省一天）后由投递循环删除，设为 0 即投递成功就删。发件箱里的死信行不自动删除，排查后重投或由应用清理。

## 延伸阅读

- 站内：[领域事件与发件箱](/messaging/domain-events)、[发布与订阅](/messaging/pubsub)、[队列与流](/messaging/streams)、[延迟投递](/messaging/delayed)、[CloudEvents 协议](/protocols/cloudevents)、[Messaging.Abstractions 包](/packages/messaging-abstractions)
- 相关概念：[领域驱动设计](/concepts/ddd)、[CQRS](/concepts/cqrs)、[消息队列](/concepts/message-queue)、[CloudEvents 与 Webhook](/concepts/cloudevents-webhooks)
- [事件驱动体系结构样式](https://learn.microsoft.com/zh-cn/azure/architecture/guide/architecture-styles/event-driven)、[发布者-订阅者模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/publisher-subscriber)
- [基于事件的微服务之间的通信（集成事件）](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/multi-container-microservice-net-applications/integration-event-based-microservice-communications)
- [CloudEvents 官网](https://cloudevents.io/)
- 维基百科：[事件驱动架构（英文）](https://en.wikipedia.org/wiki/Event-driven_architecture)、[二阶段提交](https://zh.wikipedia.org/wiki/二阶段提交)
