来源：https://framework.docs.xihanfun.com/packages/messaging-kafka

# XiHan.Framework.Messaging.Kafka

`messaging.queue@1`、`messaging.stream@1` 与 `messaging.delayed@1` 的 Kafka Provider：幂等生产者、按消费组提交位点、分区键有序、按时刻重放、原位重试与死信主题，按档位的延迟主题做延迟投递。适合同一业务对象的事件要按顺序处理、修复后要重放历史的多实例部署。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Messaging.Kafka` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `messaging.queue@1`、`messaging.stream@1`、`messaging.delayed@1`（`role: provider`）；依赖 `kernel.hosting@1` |
| 特性入口 | `KafkaMessagingFeature`（清单 ID `xihan.messaging.kafka`） |
| 配置节 | `XiHan:Messaging:Kafka`、`XiHan:Messaging`；可选绑定 `stream`（类型 `stream`） |
| 依赖 | `XiHan.Framework.Messaging.Abstractions`；`Confluent.Kafka`（自带 librdkafka） |
| AOT | 不兼容（`IsAotCompatible=false`，librdkafka 是本机库） |
| 稳定性 | Preview |

## 概念

Kafka 不是「取走即删」的队列，而是按分区写成的只追加日志：消息按键落到某个分区，分区内有严格顺序；消费者以**消费组**为单位读，组内每个分区同一时刻只分给一个消费者，组记住每个分区读到的**位点**；消息按保留期清理，与有没有人读过无关，所以可以把位点拨回去重读。日志、分区与位点的通用概念见[消息队列](/concepts/message-queue)与 [Kafka 官方文档](https://kafka.apache.org/documentation/)。

本包把框架的消息模型映射到这套日志上：

> 图：一个 Kafka 主题被几个消费组各读一遍：竞争订阅的组在实例间分摊分区，广播订阅每个实例一个组，重放用临时组；死信与延迟各是另外的主题

| 框架概念 | Kafka 上的对象 |
| --- | --- |
| 主题 `orders` | Kafka 主题 `<TopicPrefix>orders`（前缀缺省 `xihan.`） |
| 分区键 | 信封扩展 `xihankey`（`EnvelopeExtensions.PartitionKey`）作为消息键：同键进同一分区，按发布顺序投递 |
| 竞争订阅 | 消费组 `ConsumerGroup`（缺省 `xihan`），组内实例分摊分区；没有已提交位点时从最早位点开始 |
| 广播订阅 | 本实例独占的消费组 `<ConsumerGroup>@<InstanceId>`，从最新位点开始、不提交位点 |
| 重放 | 临时消费组 `<ConsumerGroup>.replay.<随机后缀>`，从某个时刻读到调用时的高水位 |
| 死信 | 主题 `<TopicPrefix>orders<DeadLetterSuffix>`（缺省 `.dlq`） |
| 尝试号 | 消息头 `x-xihan-attempt` |

取舍：同键有序与按时刻重放是另外三个 Provider 没有的；代价是重试在原位、会阻塞所在分区，主题与分区要事先规划，关了自动建主题的集群要预建主题。只要工作队列、不在意顺序时 [Messaging.RabbitMQ](/packages/messaging-rabbitmq) 运维更简单。四者对比见[队列与流](/messaging/streams#怎么选-provider)。

## 快速开始

```bash
dotnet add package XiHan.Framework.Messaging.Kafka
docker run -d -p 9092:9092 apache/kafka
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上，`AddXiHan` 里多一行：

```csharp
using XiHan.Framework.Messaging.Kafka;

// Kafka 顶替内存代理提供 messaging.queue，并提供 messaging.stream
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<KafkaMessagingFeature>());
```

```json
{ "XiHan": { "Messaging": { "Kafka": { "BootstrapServers": "localhost:9092" } } } }
```

启动时向集群取一次元数据，连不上即启动失败（`MESSAGING_UNAVAILABLE_001`），不退回内存代理。用分区键与重放的服务见[使用示例](#使用示例)。

## 详细用法

### 能力的登记

`KafkaMessageBroker` 同时实现 `IMessageBroker`、`IMessageReplayer` 与 `IDelayedMessageBroker`，特性只为被选中的能力登记接口：选中 `messaging.queue` 时登记 `IMessageBroker`，选中 `messaging.stream` 时登记 `IMessageReplayer`，选中 `messaging.delayed` 时登记 `IDelayedMessageBroker`。所以用到重放的特性要在清单里声明 `messaging.stream@1`。

### 发布

- 消息值是 CloudEvents 结构化 JSON，头 `content-type` 为 `application/cloudevents+json`、`x-xihan-attempt` 为尝试号；消息键取 `xihankey`，没有键时由 Kafka 分配分区，只在主题只有一个分区时全局有序。
- 生产者幂等（`EnableIdempotence`）且 `acks=all`。
- 批量发布连续交给客户端本地队列、合并成批次发出，再一次等待全部投递报告，任一失败整批抛出 `MESSAGING_UNAVAILABLE_001`。
- 没有订阅者时消息照常写进主题，按主题的保留期清理；没有消费组就没有积压。

### 消费、重试与死信

- 每个订阅（主题加方式）一个消费者，单线程按分区顺序派发。
- 处理失败在原位重试到 `MaxAttempts`，不重新入队，分区内顺序不变；重试之间不等待，但每次尝试前都等应用进入服务状态。竞争订阅仍失败就发布到死信主题；无法解码的消息直接进死信。
- 竞争订阅投递完成（成功或进死信）后才提交位点；停止时未完成的消息在重启后重新投递。被停止取消的处理器不重试、不进死信、不提交位点。
- 死信发布没有得到确认（或投递因其他异常没有完成）时不提交，消费者回退到这条消息，等 `RedeliveryDelaySeconds` 后重新投递（处理器重新执行），期间这个分区不往后读，每次记一条 Error 日志。消费者本身出错同样等一会儿再取，消费循环只在停止时退出。
- 广播订阅：消费组里只有本实例、分到全部分区，从最新位点开始、不提交位点，重启时不回放历史。分区分配是异步的，启动后要等分到分区（通常几秒）才开始收。重试耗尽或无法解码时丢弃并记 Warning，不发布死信。按前缀授权消费组的集群，`ConsumerGroup` 前缀的 ACL 同样覆盖广播消费组。
- 两个同时在线的实例配了同一个 `InstanceId` 时，它们进同一个广播消费组，广播退化成竞争。

### 重放

`ReplayAsync(topic, since, cancellationToken)` 只投给竞争订阅：用一个新的独立消费组，从各分区该时刻的位点读到调用时的高水位，经同样的派发、重试与死信规则再投递一遍，调用等读完才返回。不提交位点、不影响正常消费；重放期间新到的消息由正常消费投递。主题不存在或该时刻之后没有消息时成功返回；代理还没启动、集群报错或死信发布没有得到确认时返回 `MESSAGING_UNAVAILABLE_001`。

### 延迟投递

延迟主题是 `<TopicPrefix>_delay.<毫秒数>`，每个实例以消费组 `<ConsumerGroup>:delay` 按正则订阅它们，档位消息在时间戳加档位之前暂停它的分区，到了按剩余延迟转发到目标主题或下一个档位。档位与时钟见[延迟投递](/messaging/delayed#kafka)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Messaging:Kafka:BootstrapServers` | 字符串 | — | 引导地址，逗号分隔的 `host:port`；有绑定 `stream` 时被绑定的主值覆盖，两者都没有时装配失败。绑定的属性 `security.protocol`、`sasl.mechanism`、`sasl.username`、`sasl.password` 各自覆盖 `Properties` 里的同名键，其余绑定属性不透传 |
| `XiHan:Messaging:Kafka:ConsumerGroup` | 字符串 | `xihan` | 竞争订阅的消费组，同一组的实例分摊分区；不能为空，有孤立的代理项时启动失败 |
| `XiHan:Messaging:Kafka:TopicPrefix` | 字符串 | `xihan.` | 主题前缀；有孤立的代理项时启动失败 |
| `XiHan:Messaging:Kafka:HealthProbeIntervalSeconds` | 正数 | 15 | 健康项的重探间隔，也是单次探测的超时 |
| `XiHan:Messaging:Kafka:RedeliveryDelaySeconds` | 正数 | 5 | 投递没有完成（死信发布失败等）时重新投递前的等待 |
| `XiHan:Messaging:Kafka:DelayTiersSeconds` | 整秒数组，每项 1–86400，1 到 32 项 | 1、5、10、30、60、300、600、1800、3600、7200、21600、43200、86400 | 延迟投递的档位，每个档位一个延迟主题 |
| `XiHan:Messaging:Kafka:Properties:<key>` | 字符串 | — | 原样透传给 librdkafka（生产者与消费者共用），如 `security.protocol`、`sasl.mechanism`、`sasl.username`、`ssl.ca.location` |

各 Provider 共用的 `XiHan:Messaging:MaxAttempts`、`DeadLetterSuffix` 与 `InstanceId` 见 [Messaging.Abstractions](/packages/messaging-abstractions#配置)。在本包里，`DeadLetterSuffix` 是死信主题名的后缀，`InstanceId` 在广播消费组名里。

```json
{
  "XiHan": {
    "Messaging": {
      "Kafka": {
        "BootstrapServers": "localhost:9092",
        "ConsumerGroup": "orders",
        "Properties": {
          "security.protocol": "SASL_SSL",
          "sasl.mechanism": "PLAIN",
          "sasl.username": "dev-user",
          "sasl.password": "dev-password"
        }
      }
    }
  }
}
```

凭据只作开发示例，生产环境从密钥来源注入，见[配置与选项](/configuration/options)。

## 主题

框架不建主题，也不管理分区数与副本数。主题由谁建出来取决于集群的 `auto.create.topics.enable`：

- **开启**（Kafka 缺省）：发布或订阅到不存在的主题时由集群按缺省的分区数与副本数建出来。
- **关闭**（生产集群常见）：主题不存在是部署错误，框架不替你建，也不当作「没有订阅者」丢弃，免得主题名或 `TopicPrefix` 写错时消息无声丢失。表现是：
  - 发布在客户端判定主题不存在后失败（`MESSAGING_UNAVAILABLE_001`，等待时长由 librdkafka 的 `topic.metadata.propagation.max.ms` 决定），批量发布整批抛出；直接发布的把异常抛给发布方，经发件箱的按发件箱规则计入尝试、退避重试、到上限进死信。
  - 订阅的消费者每次取消息都报主题不存在，记 Warning 日志后继续等，主题建好之后才开始收。
  - 死信主题不存在时死信发布失败，消息回退重投（`RedeliveryDelaySeconds`），这个分区停在原地。

关闭自动建主题的集群要在部署时预先建好下面这些主题，名字都带 `TopicPrefix`（缺省 `xihan.`）：

| 主题 | 什么时候需要 |
| --- | --- |
| 应用发布与订阅的主题 | 总是 |
| 被竞争订阅的主题加 `DeadLetterSuffix`（缺省 `.dlq`） | 有竞争订阅时；广播订阅不发布死信 |
| `_delay.<毫秒数>`，每个档位一个 | 用到延迟投递时；保留期要大于最大的档位 |
| `scheduling.job.scheduled`、`scheduling.job.unscheduled`、`scheduling.job.paused`、`scheduling.job.resumed`、`scheduling.run.started`、`scheduling.run.succeeded`、`scheduling.run.failed`、`scheduling.run.canceled`、`scheduling.run.lost` | 装配了调度（`SchedulingTopics`，[调度作业](/scheduling/jobs)），没人订阅也要建 |
| `workflow.instance.started`、`.completed`、`.faulted`、`.canceled`、`.terminated`、`.suspended`、`.resumed`、`.jumped`、`.migrated`、`.timedout`；`workflow.node.executing`、`.executed`、`.faulted`；`workflow.task.created`、`.completed`、`.transferred`、`.claimed`、`.released`、`.returned`、`.urged`、`.reminder`；`workflow.external.created`、`.completed`、`.failed`；`workflow.custom` | 装配了工作流（`WorkflowTopics`，[工作流定义](/workflow/definitions)），没人订阅也要建 |

重放用临时消费组读已有的主题，不建主题；广播订阅只多出消费组，不多出主题。用 Kafka 自带的脚本建主题（分区数与副本数按集群定）：

```bash
for topic in scheduling.job.scheduled scheduling.job.unscheduled scheduling.job.paused scheduling.job.resumed \
             scheduling.run.started scheduling.run.succeeded scheduling.run.failed scheduling.run.canceled scheduling.run.lost; do
  kafka-topics.sh --bootstrap-server kafka:9092 --create --if-not-exists \
    --topic "xihan.$topic" --partitions 3 --replication-factor 3
done
```

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `KafkaMessagingFeature` | 特性入口（`IHostedFeature`）；常量 `ConnectionBinding`（`stream`）、`HealthName`（`messaging.kafka.connection`） |
| `KafkaMessagingOptions` | `BootstrapServers`、`ConsumerGroup`、`TopicPrefix`、`Properties`、`HealthProbeInterval`、`RedeliveryDelay`、`DelayTiers`；常量 `ConfigurationSection`；`FromConfiguration(configuration, binding)` |
| `KafkaMessageBroker` | 代理、重放器与延迟投递；连接与健康探测由特性在内部调用 |

| 健康项 | 状态 |
| --- | --- |
| `messaging.kafka.connection` | 启动后按 `HealthProbeIntervalSeconds` 在后台以生产者的连接描述集群（从属管理客户端，不另开连接）并缓存结果；集群不可达或超时时 Degraded（`KERNEL_UNAVAILABLE_005`），应用仍在服务 |

## 使用示例

按账户 ID 设分区键，保证同一账户的流水按发布顺序被处理；处理器的逻辑出错修复后，从某个时刻重放：

```csharp
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

public sealed class LedgerStream(IMessagePublisher publisher, IMessageReplayer replayer)
{
    public const string Topic = "ledger";

    public ValueTask<IReadOnlyList<Result>> AppendAsync(string accountId, IReadOnlyList<MessageEnvelope> entries, CancellationToken cancellationToken)
        => publisher.PublishManyAsync(Topic, [.. entries.Select(e => e.WithExtension(EnvelopeExtensions.PartitionKey, accountId))], cancellationToken);

    // 调用会等到重放读完调用时的高水位才返回
    public ValueTask<Result> ReplaySinceAsync(DateTimeOffset since, CancellationToken cancellationToken)
        => replayer.ReplayAsync(Topic, since, cancellationToken);
}
```

所在特性的清单要声明 `messaging.stream@1`（`MessagingCapabilities.Stream`），否则容器里没有 `IMessageReplayer`。

## 大型项目建议

- **分区数**：一个消费组里同时干活的实例数不超过主题的分区数，多出来的实例空闲。按目标并发定分区数，并留出余量；分区数事后只能加不能减，加了之后同一个键可能落到别的分区，加分区前后的顺序不再连续。
- **分区键**：用业务对象的标识（订单 ID、账户 ID），让同一对象的事件进同一分区；避免热点键（所有消息同一个键会让一个分区承担全部流量）。没有顺序要求的事件不设键。
- **毒消息与阻塞**：原位重试会阻塞所在分区，一条一直失败的消息要等 `MaxAttempts` 次用完、写进死信才放行后面的；死信主题建不出来时这个分区会一直停着。死信主题一定要预建，处理器对永久性错误尽快了结。
- **监控**：看各消费组的延迟（lag）、死信主题的写入量、`<ConsumerGroup>:delay` 的延迟；Error 日志「did not complete; it was not committed」持续出现说明某个分区卡住了。
- **保留期**：重放只能回到保留期之内；按需要回溯的时长设主题的 `retention.ms`。
- **安全**：`Properties` 与绑定的 SASL / TLS 设置同时作用于生产者与消费者；按前缀授权消费组时，`ConsumerGroup` 前缀要覆盖广播（`@`）、重放（`.replay.`）与延迟（`:delay`）的组名。

## 扩展与二次开发

- 处理器与发布者不感知 Kafka，扩展消息行为的通用做法见[发布与订阅](/messaging/pubsub#扩展与二次开发)；需要的 librdkafka 设置都经 `Properties` 透传，不必改代码。
- 本包通过 `Messaging.Conformance` 的 `MessageStreamConformance`（队列用例之外还有同键有序与按时刻重放）与 `MessageSchedulerConformance`。在本仓库运行需要真实 Kafka：设置环境变量 `XIHAN_TEST_KAFKA`（如 `localhost:9092`），未设置时跳过；重投与广播的路径另有打桩的用例，不需要 Kafka。
- 写别的日志型 Provider（流能力）时，照本包的做法按 `IsSelectedFor` 登记 `IMessageReplayer`，要点见 [Messaging.Abstractions](/packages/messaging-abstractions#扩展与二次开发)。

## 常见问题

### 发布一直卡几十秒然后报 `MESSAGING_UNAVAILABLE_001`

集群关了自动建主题、主题不存在，客户端等主题元数据超时。按[主题](#主题)一节预建，核对 `TopicPrefix` 与主题名。

### 某个分区不往后消费了

常见原因是死信主题不存在或写不进去：投递没有完成就不提交位点，消费者每隔 `RedeliveryDelaySeconds` 重投同一条。日志里有对应的 Error，建好死信主题即恢复。

### 广播订阅刚启动的几秒收不到消息

广播消费组从最新位点开始，分区分配完成之前发布的消息它收不到。广播本来就是尽力而为，要不丢用竞争订阅。

### 重放之后处理器收到了重复的消息

重放是有意的重复投递，与正常消费互不影响。处理器按 `Id` + `Source` 去重。

## 延伸阅读

- [队列与流](/messaging/streams)、[发布与订阅](/messaging/pubsub)、[延迟投递](/messaging/delayed)
- [Messaging.Abstractions](/packages/messaging-abstractions)、[Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.InMemory](/packages/messaging-inmemory)、[Messaging.Redis](/packages/messaging-redis)
- [资源绑定](/configuration/bindings)：绑定 `stream` 的来源
- 规范：RFC-0009《消息、CloudEvents 信封与发件箱》
- Kafka 官方文档：[Introduction](https://kafka.apache.org/intro)、[Documentation](https://kafka.apache.org/documentation/)
