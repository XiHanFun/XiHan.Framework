来源：https://framework.docs.xihanfun.com/packages/messaging-inmemory

# XiHan.Framework.Messaging.InMemory

消息的默认实现：进程内的内存代理，每个主题一条有界通道、单消费者顺序投递、重试与死信，外加有上限的延迟投递。随 `Profiles.Standard` 装配，适合单进程部署、开发与测试；进程退出即丢失未投递的消息。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Messaging.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `messaging.queue@1` 与 `messaging.delayed@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemoryMessagingFeature`（清单 ID `xihan.messaging.inmemory`） |
| 配置节 | `XiHan:Messaging:InMemory`、`XiHan:Messaging` |
| 依赖 | `XiHan.Framework.Messaging.Abstractions`；无第三方依赖 |
| AOT | 兼容 |
| 稳定性 | Stable；延迟投递（`InMemoryMessageScheduler`、`MaxScheduledMessages`）为 Preview |

## 概念

内存代理把「代理」搬进了进程：发布就是往主题的通道里写一条投递，消费循环从通道里读出来交给派发器。没有网络、没有序列化（不经线上编码），也没有持久性。它的价值是让依赖 `messaging.queue@1` 的特性在不装任何外部基础设施时也能启动、能测，换成 RabbitMQ、Kafka 或 Redis 时业务代码一行不改。消息队列的通用概念见[消息队列](/concepts/message-queue)。

> 图：内存代理为每个被订阅的主题建一条有界通道和一个消费循环，失败的投递重新排到队尾，用完次数的进有界死信列表；没人订阅的主题直接丢弃

| 适合 | 不适合 |
| --- | --- |
| 单进程部署、开发、自动化测试 | 多实例部署：每个实例各有一份通道，彼此看不见 |
| 进程内解耦（下单后异步刷新缓存、写统计） | 消息不能丢：进程退出时通道、死信与排期全部丢失 |
| Native AOT 发布（三个远程 Provider 都不兼容 AOT） | 需要同键有序或按时刻重放：用 [Messaging.Kafka](/packages/messaging-kafka) |

选择建议：先用它把功能做出来，部署成多实例或消息不能丢之前换显式 Provider，四者对比见[队列与流](/messaging/streams#怎么选-provider)。

## 快速开始

用 `Profiles.Standard` 时什么都不用装，`UseStandardProfile()` 已经装配了它。不用组合包时单独装配：

```bash
dotnet add package XiHan.Framework.Messaging.InMemory
```

```csharp
using XiHan.Framework.Messaging.InMemory;

builder.AddXiHan(xihan => xihan.UseFeature<InMemoryMessagingFeature>());
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。发布与订阅的完整示例见[发布与订阅](/messaging/pubsub#快速开始)。

## 详细用法

### 通道与消费

- **建通道**：只为被订阅的主题（本进程用 `AddMessageHandler` 以任一订阅方式登记了处理器）建通道，首次发布或消费时创建，容量 `MaxQueuedMessages`，创建后不回收。订阅表在装配时定好、之后只读，所以通道数不随发布增长，不另设主题数上限。
- **发布**：不等待，通道满时立即返回 `MESSAGING_UNAVAILABLE_002`；批量发布先按剩余容量整批判定，装不下就一条都不写。
- **没有订阅者**：消息直接丢弃，发布照常成功（批量逐项成功），不建通道，每次记一条 Debug 日志 `Dropped {Count} message(s) published to topic '{Topic}' because nothing subscribes to it.`。调度、工作流等框架事件照常发到应用不一定订阅的主题，所以不按 Warning 记；主题名写错时打开 `XiHan.Framework.Messaging.InMemory.InMemoryMessageBroker` 类别的 Debug 日志排查。
- **消费**：应用启动时为每个订阅了的主题起一个消费循环，按入队顺序逐条交给派发器，处理器串行执行。应用进入服务状态之前不投递，启动前发布到被订阅主题的消息留在通道里、启动后投递。
- **订阅方式**：单进程就是一个实例。一条消息给主题的每种订阅方式各入队一份投递（各占通道的一个位置），竞争订阅与广播订阅各收到一次、各自重试。

### 重试、死信与停止

- 失败按 `XiHan:Messaging:MaxAttempts` 以下一次尝试号重新入队到队尾（只给失败的那种方式），重试之间不等待，同一主题后面的消息先于重试被处理。
- 达到上限、或重新入队时通道已满：竞争投递进该主题的死信列表，广播投递丢弃并记 Warning。死信列表同样有界，超过 `MaxQueuedMessages` 时丢弃最旧的。
- 处理器抛出的异常记为 `MESSAGING_UNEXPECTED_001`（`reason` 是异常类型全名），与返回失败同样计一次尝试。
- 停止时取消消费循环，把正在处理的那条与还在等应用进入服务状态的那条按原尝试号放回通道，并等循环结束；被停止取消的处理器不计尝试。
- 本包不使用 `DeadLetterSuffix`：死信留在内存列表里，不发布到死信主题。

### 延迟投递

`InMemoryMessageScheduler` 实现 `IDelayedMessageBroker`：一个有上限的最小堆加一个计时器，按宿主的 `TimeProvider` 判定到期，到期按主题成批交给内存代理。排满时整批返回 `MESSAGING_UNAVAILABLE_006`；代理拒收或抛出时，到期的消息留在排期里，稍后重试（记 Warning）。测试里注入可推进的时钟就不必等真实时间，见[延迟投递](/messaging/delayed#时钟)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Messaging:InMemory:MaxQueuedMessages` | 正整数 | 10000 | 每个主题的通道容量，也是该主题死信列表的容量 |
| `XiHan:Messaging:InMemory:MaxScheduledMessages` | 正整数 | 10000 | 延迟投递排期的条目上限（全部主题共用），排满时整批返回 `MESSAGING_UNAVAILABLE_006` |

```json
{ "XiHan": { "Messaging": { "MaxAttempts": 5, "InMemory": { "MaxQueuedMessages": 50000 } } } }
```

投递次数上限 `XiHan:Messaging:MaxAttempts` 是各 Provider 共用的键，见 [Messaging.Abstractions](/packages/messaging-abstractions#配置)。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemoryMessagingFeature` | 特性入口（`IHostedFeature`）；常量 `HealthName` 为 `messaging.inmemory.capacity` |
| `InMemoryMessagingOptions` | `MaxQueuedMessages`、`MaxScheduledMessages`；常量 `ConfigurationSection`；`FromConfiguration` |
| `InMemoryMessageBroker` | 内存代理（作为具体类型注册在容器里，可注入）；诊断方法 `QueuedCount(topic)`、`DeliveredCount(topic)`、`DeadLetters(topic)`（主题不存在时为 0 或空，不创建主题）与 `TopicCount`，健康检查 `Check()` |
| `InMemoryMessageScheduler` | 延迟投递（Preview）：`ScheduledCount`；`MaxWait`（计时器一次最长等 1 分钟，时钟向前跳时到期的消息最迟晚这么久发出）、`RetryDelay`（交给代理失败后 1 秒再试）、`PublishBatchSize`（一次交给代理最多 1000 条） |

| 健康项 | 状态 |
| --- | --- |
| `messaging.inmemory.capacity` | 任一主题的通道排满时 Degraded（`MESSAGING_UNAVAILABLE_002`，`topic` 是按序数顺序的第一个满主题），否则 Ready；同步计算 |

## 使用示例

测试里检查某个主题的死信，确认处理器的失败按预期进了死信列表：

```csharp
using XiHan.Framework.Messaging.InMemory;

public sealed class DeadLetterProbe(InMemoryMessageBroker broker)
{
    // 按进入死信的顺序返回事件 ID 与最后一次尝试号
    public IReadOnlyList<(string Id, int Attempt)> Of(string topic)
        => [.. broker.DeadLetters(topic).Select(static d => (d.Envelope.Id, d.Attempt))];

    public bool IsDrained(string topic) => broker.QueuedCount(topic) == 0;
}
```

## 大型项目建议

内存代理不是为大型部署设计的，但下面几条能让它在单进程里用得稳：

- **容量**：`MaxQueuedMessages` 按峰值突发估，排满时发布方会拿到 `MESSAGING_UNAVAILABLE_002`，要么处理这个失败，要么调大；把健康项 `messaging.inmemory.capacity` 接进告警。
- **慢处理器**：每个主题只有一个消费循环，一个慢处理器拖住整个主题，把它拆到单独的主题。
- **测试里的等待**：断言前轮询 `QueuedCount(topic) == 0` 与 `DeliveredCount(topic)`，不要固定 `Delay`。
- **上线前换 Provider**：部署成多实例、或消息不能丢之前换显式 Provider；处理器写成能承受重复投递的，换过去不出意外。

## 扩展与二次开发

本包是消息 Provider 的最小参考实现：特性怎样登记代理与延迟投递、消费循环怎样用 `MessageDeliveryAttempt` 得出了结方式，都可以照着它写自己的 Provider，要点见 [Messaging.Abstractions](/packages/messaging-abstractions#扩展与二次开发)。它通过 `Messaging.Conformance` 的 `MessageBrokerConformance`（`SupportsMultipleInstances` 覆写为 `false`）与 `MessageSchedulerConformance`，见[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 发布成功了，处理器却没收到

本进程里没有订阅这个主题的处理器时消息直接丢弃，之后再订阅也收不到。打开 `XiHan.Framework.Messaging.InMemory.InMemoryMessageBroker` 类别的 Debug 日志，看有没有 `Dropped ... because nothing subscribes to it.`；再看主题名是否一致、节点有没有 `worker` 角色。

### 两个实例之间收不到对方的消息

内存代理只在单进程内有效，每个实例各有一份通道。多实例部署换 [Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.Kafka](/packages/messaging-kafka) 或 [Messaging.Redis](/packages/messaging-redis)。

### 发布返回 `MESSAGING_UNAVAILABLE_002`

主题的通道排满了：处理器跟不上发布速度，或处理器一直失败在反复重试。看健康项 `messaging.inmemory.capacity` 指出的主题，调大 `MaxQueuedMessages` 或加快处理器。

### 装了 RabbitMQ 之后内存代理还在吗

不在。内存代理是 `role: default`，同一能力有显式 Provider 时让位、不装配，规则见[能力图谱与 Provider](/startup/capabilities)。

## 延伸阅读

- [发布与订阅](/messaging/pubsub)、[延迟投递](/messaging/delayed)、[队列与流](/messaging/streams)
- [Messaging.Abstractions](/packages/messaging-abstractions)、[Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.Kafka](/packages/messaging-kafka)、[Messaging.Redis](/packages/messaging-redis)
- [Profiles.Standard](/packages/profiles-standard)
- 规范：RFC-0009《消息、CloudEvents 信封与发件箱》
