来源：https://framework.docs.xihanfun.com/packages/messaging-rabbitmq

# XiHan.Framework.Messaging.RabbitMQ

`messaging.queue@1` 与 `messaging.delayed@1` 的 RabbitMQ Provider：发布到一个 direct 交换机，订阅方为每个主题声明持久队列，手动确认、重试与死信队列，按档位的 TTL 队列做延迟投递。适合多实例部署下的工作队列。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Messaging.RabbitMQ` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `messaging.queue@1` 与 `messaging.delayed@1`（`role: provider`）；依赖 `kernel.hosting@1` |
| 特性入口 | `RabbitMQMessagingFeature`（清单 ID `xihan.messaging.rabbitmq`） |
| 配置节 | `XiHan:Messaging:RabbitMQ`、`XiHan:Messaging`；可选绑定 `queue`（类型 `queue`） |
| 依赖 | `XiHan.Framework.Messaging.Abstractions`；`RabbitMQ.Client` |
| AOT | 不兼容（`IsAotCompatible=false`，RabbitMQ.Client 未声明 AOT 兼容） |
| 稳定性 | Stable；延迟投递（`RabbitMQMessageScheduler`、`DelayTiers`）为 Preview |

## 概念

RabbitMQ 是基于 AMQP 0-9-1 的消息代理：生产者把消息发到**交换机**，交换机按**路由键**把消息复制到绑定的**队列**，消费者从队列取消息、处理后确认。队列里的消息被确认才删除，消费者断开时未确认的消息重新投递，这正是工作队列要的「至少一次」。通用概念见[消息队列](/concepts/message-queue)与 [RabbitMQ 官方文档](https://www.rabbitmq.com/docs)。

本包把框架的主题映射到这套模型上：

> 图：主题 orders 在 RabbitMQ 上：交换机按路由键把消息复制给竞争队列与每个实例的广播队列，竞争队列由各实例轮流消费，用完次数的进死信队列

| 框架概念 | RabbitMQ 上的对象 |
| --- | --- |
| 发布到主题 `orders` | 发到持久的 direct 交换机 `Exchange`（缺省 `xihan`），路由键 `<QueuePrefix>orders`（前缀缺省 `xihan.`） |
| 竞争订阅 | 持久队列 `<QueuePrefix>orders`，以同名路由键绑定；订阅了主题的实例都消费它，RabbitMQ 轮流分给各消费者 |
| 广播订阅 | 每个实例一个独占、非持久、随连接删除的队列 `<QueuePrefix>orders@<InstanceId>`，绑定同一个路由键 |
| 死信 | 持久队列 `<QueuePrefix>orders<DeadLetterSuffix>`（缺省 `.dlq`），即这个主题加后缀的竞争队列 |
| 尝试号 | 消息头 `x-xihan-attempt` |

取舍：持久队列、发布确认与成熟的管理界面让它成为多实例工作队列的稳妥选择；它不承诺同一主题内的顺序（重试排到队尾），也没有按时刻重放，需要这两样用 [Messaging.Kafka](/packages/messaging-kafka)。四者对比见[队列与流](/messaging/streams#怎么选-provider)。

## 快速开始

```bash
dotnet add package XiHan.Framework.Messaging.RabbitMQ
docker run -d -p 5672:5672 -p 15672:15672 rabbitmq:management
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上，`AddXiHan` 里多一行：

```csharp
using XiHan.Framework.Messaging.RabbitMQ;

// RabbitMQ 顶替内存代理，处理器与发布代码不变
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<RabbitMQMessagingFeature>());
```

```json
{ "XiHan": { "Messaging": { "RabbitMQ": { "Configuration": "amqp://guest:guest@localhost:5672" } } } }
```

启动后在管理界面（`http://localhost:15672`）能看到交换机 `xihan`，以及每个被订阅的主题一个 `xihan.<主题>` 队列。启动时先连接并开好发布通道、再开始消费，连不上即启动失败（`MESSAGING_UNAVAILABLE_001`），不退回内存代理。

## 详细用法

### 发布

- 发布方只声明交换机，不声明队列。消息持久化投递，`content_type` 为 `application/cloudevents+json`，`message_id` 为事件 ID，消息体是 CloudEvents 结构化 JSON。
- 发布共用一条发布通道，用信号量串行化。通道开启发布确认，消息以 `mandatory` 发出：代理确认后发布才返回成功，代理拒绝（nack）返回 `MESSAGING_UNAVAILABLE_001`。
- 发布通道被代理单独关闭时（消息超过代理的大小上限、声明的队列与已有的参数不一致等），引起关闭的那次发布抛 `MESSAGING_UNAVAILABLE_001`，下一次发布换一个新通道，不影响之后的消息。整条连接断开由客户端自动恢复。
- 批量发布在这条通道上连续写出整批（一次持锁），再一次等待全部确认，结果逐项对应。
- 没有订阅者：消息因路由键上没有队列绑定被退回时丢弃，发布照常成功（批量逐项成功），记一条 Debug 日志；发件箱不为它重试，也不记进死信。
- 发布成功表示代理已确认收下（持久队列上的持久消息已落盘），或者没有任何订阅者、消息已丢弃。

### 消费、重试与死信

- 队列只由订阅方声明：订阅方启动时声明持久队列并绑定到交换机，已有的同名队列照常可用、积压照常消费。订阅方第一次启动之后，它离线期间的消息留在队列里；第一次启动之前发布的消息没有队列可进。
- 每个订阅（主题加方式）一个通道与一个消费者，预取 `PrefetchCount`（缺省 16），手动确认，单线程派发。
- 消费通道被代理单独关闭时（最常见的是处理时间超过代理的 `consumer_timeout`，缺省 30 分钟），没确认的消息由代理重投；队列被删掉时代理取消消费者，队列里的消息随它丢失。两种情况下本实例隔 5 秒重新声明队列并订阅，不成功就接着试，每次记 Warning；期间健康项 Degraded。
- 处理失败：尝试号小于 `MaxAttempts` 时经默认交换机重新发布到所消费队列的队尾（不经主题的交换机，免得同一路由键上的其他队列再收一遍），否则发布到死信队列。重新发布同样等确认：确认了才确认原消息；未被确认、被退回（队列已不存在）或发布失败时把原消息 nack 并重新入队，由 RabbitMQ 再投递。
- 无法解码的消息不重试，竞争订阅原样进死信队列（同样等确认）。
- 广播订阅：重试定向发回本实例的广播队列，到上限或无法解码时确认掉并记 Warning，不进死信。实例与代理断开时队列随连接删除（客户端自动恢复连接时重新声明），断开期间的消息收不到；实例下线不留下队列。
- 停止时取消消费者；正在处理的消息不确认，连接关闭后由 RabbitMQ 重新投递。被停止取消的处理器不算一次失败，不重新发布、不进死信。

### 延迟投递

第一次排期时声明路由队列 `<QueuePrefix>delay:route` 与每个档位的持久队列 `<QueuePrefix>delay:<毫秒数>`（`x-message-ttl` 是档位，到期经默认交换机回到路由队列）；每个实例多一个通道消费路由队列，到期的发到目标主题，未到期的按剩余延迟再进档位。档位与时钟见[延迟投递](/messaging/delayed#rabbitmq)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Messaging:RabbitMQ:Configuration` | 字符串 | — | AMQP URI（`amqp://` 或 `amqps://`）；`amqps://` 会核对证书的主机名，证书里要有 URI 上的那个主机名或 IP；有绑定 `queue` 时被绑定的主值覆盖，两者都没有时装配失败；绑定的属性 `username` / `password` 覆盖 URI 里的用户名与密码（连接时设置，不改写 URI，特殊字符不必转义） |
| `XiHan:Messaging:RabbitMQ:QueuePrefix` | 字符串 | `xihan.` | 队列名与路由键的前缀；有孤立的代理项时启动失败 |
| `XiHan:Messaging:RabbitMQ:Exchange` | 字符串 | `xihan` | 发布用的 direct 交换机，不能为空、不能以 `amq.` 开头、不能有孤立的代理项 |
| `XiHan:Messaging:RabbitMQ:PrefetchCount` | 1–65535 | 16 | 每个消费者的预取数 |
| `XiHan:Messaging:RabbitMQ:DelayTiersSeconds` | 整秒数组，每项 1–86400，1 到 32 项 | 1、5、10、30、60、300、600、1800、3600、7200、21600、43200、86400 | 延迟投递的档位，每个档位一个 TTL 队列 |
| `XiHan:Messaging:RabbitMQ:HealthProbeIntervalSeconds` | 正数 | 15 | 健康项的重探间隔，也是单次探测的超时 |

各 Provider 共用的 `XiHan:Messaging:MaxAttempts`、`DeadLetterSuffix` 与 `InstanceId` 见 [Messaging.Abstractions](/packages/messaging-abstractions#配置)。在本包里，`DeadLetterSuffix` 是死信队列名的后缀；`InstanceId` 在广播队列名里，两个同时在线的实例配了同一个值时，后启动的那个声明同名独占队列被代理拒绝（`RESOURCE_LOCKED`），启动失败（`MESSAGING_UNAVAILABLE_001`）。

```json
{
  "XiHan": {
    "Messaging": {
      "MaxAttempts": 5,
      "RabbitMQ": {
        "Configuration": "amqp://guest:guest@localhost:5672",
        "QueuePrefix": "orders.",
        "PrefetchCount": 32
      }
    }
  }
}
```

凭据只作开发示例，生产环境用绑定或密钥来源注入，见[资源绑定](/configuration/bindings)。凭据不进日志与错误消息（选项的 `ToString()` 遮蔽连接与密码）。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `RabbitMQMessagingFeature` | 特性入口（`IHostedFeature`）；常量 `ConnectionBinding`（`queue`）、`HealthName`（`messaging.rabbitmq.connection`） |
| `RabbitMQMessagingOptions` | `Configuration`、`UserName`、`Password`、`QueuePrefix`、`Exchange`、`PrefetchCount`、`HealthProbeInterval`、`DelayTiers`；常量 `ConfigurationSection`；`FromConfiguration(configuration, binding)` |
| `RabbitMQMessageBroker` | 代理；连接与健康探测由特性在内部调用 |
| `RabbitMQMessageScheduler` | 延迟投递（Preview）：按档位的 TTL 队列加路由队列，与代理共用连接 |

| 健康项 | 状态 |
| --- | --- |
| `messaging.rabbitmq.connection` | 启动后按 `HealthProbeIntervalSeconds` 在后台检查连接、发布通道与各消费通道是否打开并缓存结果；断开时 Degraded（`MESSAGING_UNAVAILABLE_001`，`reason` 是代理给出的关闭原因，或此刻没人消费的队列名），应用仍在服务。发布通道关闭后要到下一次发布才重建，在那之前一直 Degraded |

## 使用示例

处理器与内存代理下完全相同。下面的处理器在外部依赖暂时不可用时返回失败，交给 RabbitMQ 重试，并在最后一次尝试时记一条日志（之后进死信队列 `xihan.payments.dlq`）：

```csharp
using Microsoft.Extensions.Logging;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

// 应用自己的下游网关：成功，或带错误码的失败
public interface IPaymentGateway
{
    ValueTask<Result> ForwardAsync(MessageEnvelope envelope, CancellationToken cancellationToken);
}

public sealed class PaymentCapturedHandler(IPaymentGateway gateway, MessagingOptions options, ILogger<PaymentCapturedHandler> logger) : IMessageHandler
{
    public async ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        var outcome = await gateway.ForwardAsync(delivery.Envelope, context.CancellationToken);
        if (outcome.IsFailure && delivery.Attempt >= options.MaxAttempts)
        {
            logger.LogError("Payment event {MessageId} goes to the dead-letter queue after {Attempt} attempts.", delivery.Envelope.Id, delivery.Attempt);
        }

        // 返回失败即交给代理：未到上限重新发布到队尾，到了上限进死信队列
        return outcome;
    }
}
```

```csharp
context.Services.AddMessageHandler<PaymentCapturedHandler>("payments");
```

`MessagingOptions` 由 `MessagingRegistration.Configure` 注册为单例，可以注入。

## 部署与运维

- **部署顺序**：队列由订阅方声明，所以一个主题的订阅方没有启动过之前，发到这个主题的消息按「没有订阅者」丢弃。滚动发布一个新增了订阅的版本时，先发布订阅方，或让一个新版本的订阅实例先启动一次建好队列与绑定；同一个应用的实例既发布又订阅时，第一个新版本实例启动即建好。
- **先于订阅方留存消息**：由运维预先声明持久队列 `<QueuePrefix><topic>`，并以同名路由键绑定到交换机。
- **前缀一致**：发布方与订阅方的 `QueuePrefix`、`Exchange` 要一致，否则消息到不了订阅方的队列。同一个 RabbitMQ 给几个应用用时，用不同的 `QueuePrefix` 或 `Exchange` 隔开。
- **没有消费者的队列**：框架不删除队列。确认某个主题已经没有消费者后由运维删除：`rabbitmqctl list_queues name messages consumers` 找出 `consumers` 为 0 的队列，再 `rabbitmqctl delete_queue <队列>`（或在管理界面删除）。
- **交换机被外部删除**：发布每次都以通道错误失败，健康项转为 Degraded，要重启实例重新声明。框架不自动补建：各队列的绑定随交换机一起没了，补建后发布会成功，消息却没有人收到。
- **监控**：看各主题队列的深度与消费者数、死信队列的深度（有内容即告警）、延迟投递的档位队列与路由队列的深度。

## 大型项目建议

- **吞吐**：每个订阅在一个实例里是单线程派发，`PrefetchCount` 决定一个消费者手里最多压着多少条未确认的消息。处理器快的调大预取，慢的调小，避免一个实例囤住大量消息而别的实例空闲；吞吐不够时加实例。
- **重复投递**：失败时先重新发布再确认原消息，确认前崩溃会让消息再到一次；连接断开也会让未确认的消息重投。处理器按 `Id` + `Source` 去重。
- **顺序**：重试排到队尾，同一队列后面的消息先于重试被处理；多个消费者之间也没有全局顺序。业务要顺序就换 Kafka 并设分区键。
- **高可用**：本包声明的是不带额外参数的持久队列；集群、复制与网络分区的处理按 RabbitMQ 官方文档在集群层面规划。

## 扩展与二次开发

- 处理器、发布者、发件箱都不感知 RabbitMQ，扩展消息行为的通用做法（中间件、自定义序列化、路由）见[发布与订阅](/messaging/pubsub#扩展与二次开发)。
- 本包通过 `Messaging.Conformance` 的 `MessageBrokerConformance` 与 `MessageSchedulerConformance`。在本仓库运行这些用例需要真实 RabbitMQ：设置环境变量 `XIHAN_TEST_RABBITMQ`（如 `amqp://guest:guest@localhost:5672`），未设置时跳过；发布确认、拓扑与重新发布的确认另有打桩的用例，不需要 RabbitMQ。
- 想换一种拓扑（主题交换机、每租户虚拟主机）时，按 [Messaging.Abstractions](/packages/messaging-abstractions#扩展与二次开发) 写自己的 Provider，并跑同一套一致性套件。

## 常见问题

### 发布成功了，订阅方却什么都没收到

订阅方还没启动过，队列不存在，消息被退回后丢弃；或者两边的 `QueuePrefix`、`Exchange` 不一致。打开代理类别的 Debug 日志能看到丢弃记录，管理界面里看交换机的绑定。

### 第二个实例启动失败，报 `RESOURCE_LOCKED`

两个实例配了同一个 `XiHan:Messaging:InstanceId`，后启动的那个声明同名的独占广播队列被拒绝。每个同时在线的实例用不同的标识，或者不配、让它每次启动生成。

### 死信队列里的消息怎么重新处理

修好处理器之后，用 RabbitMQ 的 Shovel 插件（管理界面的「Move messages」也靠它）把 `<QueuePrefix><topic>.dlq` 里的消息移回 `<QueuePrefix><topic>`。死信带着最后一次的尝试号（消息头 `x-xihan-attempt`），移回后再失败一次就回到死信队列。

### 管理界面里看到一堆 `delay:` 开头的队列

那是延迟投递的档位队列与路由队列，每个档位一个，见[延迟投递](/messaging/delayed#rabbitmq)。改了档位之后，旧档位队列排空后由运维删除。

## 延伸阅读

- [发布与订阅](/messaging/pubsub)、[延迟投递](/messaging/delayed)、[队列与流](/messaging/streams)
- [Messaging.Abstractions](/packages/messaging-abstractions)、[Messaging.InMemory](/packages/messaging-inmemory)、[Messaging.Kafka](/packages/messaging-kafka)、[Messaging.Redis](/packages/messaging-redis)
- [资源绑定](/configuration/bindings)：绑定 `queue` 的来源
- 规范：RFC-0009《消息、CloudEvents 信封与发件箱》
- RabbitMQ 官方文档：[AMQP 0-9-1 模型](https://www.rabbitmq.com/tutorials/amqp-concepts)、[消费者确认与发布确认](https://www.rabbitmq.com/docs/confirms)、[死信交换机](https://www.rabbitmq.com/docs/dlx)
