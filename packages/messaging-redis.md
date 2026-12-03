来源：https://framework.docs.xihanfun.com/packages/messaging-redis

# XiHan.Framework.Messaging.Redis

`messaging.queue@1` 与 `messaging.delayed@1` 的 Redis Streams Provider：每个主题一条流，竞争订阅用消费组，广播订阅每个实例一个组，处理成功才确认，超时未确认的条目由别的实例回收，延迟投递用与流同槽的有序集合。适合部署里只有 Redis、不想再运维 RabbitMQ 或 Kafka 的多实例应用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Messaging.Redis` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `messaging.queue@1` 与 `messaging.delayed@1`（`role: provider`），不提供 `messaging.stream@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `RedisMessagingFeature`（清单 ID `xihan.messaging.redis`） |
| 配置节 | `XiHan:Messaging:Redis`、`XiHan:Messaging`；可选绑定 `queue`（类型 `cache:distributed`） |
| 依赖 | `XiHan.Framework.Messaging.Abstractions`；`StackExchange.Redis` |
| Redis | 6.2 或更高（用到 `XAUTOCLAIM` 与 `XGROUP CREATECONSUMER`） |
| AOT | 不兼容（`IsAotCompatible=false`，StackExchange.Redis 未声明 AOT 兼容） |
| 稳定性 | Preview |

## 概念

Redis Streams 是 Redis 里的只追加日志：`XADD` 追加条目，**消费组**用 `XREADGROUP` 读，读到的条目进组的**待确认列表**（PEL），处理完 `XACK` 才移出；消费者崩溃时，别的消费者可以把空闲太久的待确认条目认领过去（`XAUTOCLAIM`）。这给了工作队列要的「至少一次」与故障接管。通用概念见[消息队列](/concepts/message-queue)与 [Redis Streams 官方文档](https://redis.io/docs/latest/develop/data-types/streams/)。

> 图：每个主题一条流，竞争组的实例分摊条目、确认才移出待确认列表，空闲太久的由别的实例回收；延迟集合到期搬进流，用完次数的进死信流

| 框架概念 | Redis 上的对象 |
| --- | --- |
| 主题 `orders` | 流 `<KeyPrefix>orders`（前缀缺省 `xihan:messaging:`），条目字段 `envelope` 是 CloudEvents 结构化 JSON |
| 竞争订阅 | 消费组 `ConsumerGroup`（缺省 `xihan`），组内实例分摊条目；消费者名带实例标识 |
| 广播订阅 | 本实例独占的组 `<ConsumerGroup>@<InstanceId>` |
| 尝试号 | 待确认列表里的投递次数，实例崩溃后接手的实例接着计数 |
| 死信 | 流 `<KeyPrefix>orders<DeadLetterSuffix>`，另带字段 `attempt` 与 `error`；订阅主题 `orders.dlq` 就能消费死信 |
| 延迟投递 | 有序集合 `{<KeyPrefix><topic>}:delayed` |

取舍：语义与 RabbitMQ 的工作队列相同，少运维一个代理；代价是消费靠轮询（StackExchange.Redis 的多路复用连接不支持阻塞读）、积压受 `MaxLength` 限制、持久性取决于 Redis 的持久化与主从配置。竞争组把条目轮流分给组内的消费者，做不到同键有序，所以不提供 `messaging.stream@1`。四者对比见[队列与流](/messaging/streams#怎么选-provider)。

## 快速开始

```bash
dotnet add package XiHan.Framework.Messaging.Redis
docker run -d -p 6379:6379 redis
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上，`AddXiHan` 里多一行：

```csharp
using XiHan.Framework.Messaging.Redis;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<RedisMessagingFeature>());
```

```json
{ "XiHan": { "Messaging": { "Redis": { "Configuration": "localhost:6379" } } } }
```

装了 `Caching.Redis` 或连得上 Redis 都不会自动启用本包，要显式 `UseFeature`。与 `RabbitMQMessagingFeature` 或 `KafkaMessagingFeature` 同时装配时能力求解报 `KERNEL_CAPABILITY_004`，用 `XiHan:Providers:messaging.queue` 写 `xihan.messaging.redis` 指定它。启动时先连接、为全部订阅建好组再开始消费，连不上即启动失败（`MESSAGING_UNAVAILABLE_001`），不退回内存代理。

## 详细用法

### 发布

- 流只由订阅方建立：订阅方启动时建消费组（带 `MKSTREAM`，从 `$` 开始）与自己的消费者。所以订阅方第一次启动之前发布的消息不投递；之后订阅方离线期间的消息留在流里。
- 发布：`XADD ... NOMKSTREAM MAXLEN ~ <MaxLength>`，Redis 应答了条目 ID 才算成功。流不存在（没有订阅者）时消息丢弃、发布照常成功，记一条 Debug 日志。
- 批量发布在一个 `MULTI` / `EXEC` 事务里，一次往返，整批写入或整批不写入，主题内保持入参顺序。

### 消费与重试

- 每个订阅（主题加方式）一个消费循环，`XREADGROUP` 每次最多取 `BatchSize` 条，单线程依次派发，成功即 `XACK`。没取到就等 `PollIntervalSeconds` 再取。
- 处理失败在原位立即重试到 `MaxAttempts`，不重新入流（一条流上挂着全部组，重新写入会让每个组再收一遍）。每次重试前先把条目 `XCLAIM` 给自己，待确认列表因此记下投递次数，尝试号就是它。每次尝试前都等应用进入服务状态。
- 死信：竞争订阅到上限时写进死信流，写入得到应答后才确认原条目；广播订阅到上限时确认掉并记 Warning，不进死信。无法解码的条目不重试，竞争订阅原样进死信流，广播订阅丢弃；没有 `envelope` 字段的条目同样算无法解码，死信条目的 `envelope` 字段是空串、`error` 字段是 `MESSAGING_VALIDATION_002`。

### 回收、整理与清理

每个消费循环每过 `min(ClaimIdleTimeSeconds, 10)` 秒维护一次：

- **回收**：用 `XAUTOCLAIM` 认领组里空闲超过 `ClaimIdleTimeSeconds` 的条目，按投递次数接着投递（认领让次数加一），已超过 `MaxAttempts` 的直接进死信（不等应用进入服务状态）。这些条目来自崩溃或停止时没处理完的实例，以及死信写入、确认失败的投递。崩溃与被强行终止的实例来不及退回次数，那一次照旧计入，让进程崩溃的消息在上限次之后进死信。
- **整理**：删除竞争组里空闲超时、没有待确认条目的消费者（实例标识每次启动不同，重启会留下旧消费者）；删除没有消费者或消费者全部空闲超时的 `<ConsumerGroup>@*` 广播组（实例崩溃会留下旧组）。
- **裁剪**：按全部组的下限 `XTRIM MINID ~`，去掉全部组都确认过的条目，流里只留积压。

组与消费者的数量、流的长度都因此不会无界增长。

### 停止

- 收到停止信号之后不再发起新的回收与读取：没读走的条目留在流里，别的实例下一次读取就读到、从第 1 次尝试起。
- 正在处理的条目不确认，留给别的实例回收。被打断的那一条、已经读到或认领到却还没派发的条目，都把投递次数退回一次：一段 Lua 先核对条目仍在本消费者名下、次数与本实例看到的相同，再以 `XCLAIM … IDLE <max(原来的空闲, ClaimIdleTimeSeconds)> RETRYCOUNT … JUSTID` 设回，归属不变、空闲时间设到回收阈值，别的实例下一次维护就回收它们；只有一个实例时，它重启后的第一次维护就回收。条目已被别的实例认领或已确认时不碰。退回不随停止信号取消，失败（Redis 不可达、超时）只记一条 Warning，那一次照旧计入。
- 之后清理本实例的痕迹：广播订阅删除自己的组，流上不剩组时连流一起删除；竞争订阅在没有待确认条目时删除自己的消费者。

### 延迟投递

延迟集合的键是 `{<KeyPrefix><topic>}:delayed`，分数是最早投递时刻的 Unix 毫秒数；消费循环每次读取前用 Lua 按 Redis 的 `TIME` 把到期的条目搬进流，整段原子。集群部署要让前缀带合法的哈希标签，保证集合与流在同一个槽。细节见[延迟投递](/messaging/delayed#redis)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Messaging:Redis:Configuration` | 字符串 | — | StackExchange.Redis 连接字符串；有绑定 `queue` 时被绑定的主值覆盖，两者都没有时装配失败；绑定的属性 `username` / `password` 覆盖连接字符串里的 `user` / `password`（连接时设置，不改写字符串） |
| `XiHan:Messaging:Redis:KeyPrefix` | 字符串 | `xihan:messaging:` | 流键的前缀；发布方与订阅方要一致；有孤立的代理项时启动失败 |
| `XiHan:Messaging:Redis:ConsumerGroup` | 字符串 | `xihan` | 竞争订阅的消费组名，1 到 64 个字母、数字、`.`、`_`、`-`，字母或数字开头（不含 `@`）；要分摊同一主题的实例要一致 |
| `XiHan:Messaging:Redis:BatchSize` | 1–1000 | 10 | 每次最多取的条目数 |
| `XiHan:Messaging:Redis:PollIntervalSeconds` | 正数 | 0.2 | 没取到新条目时再取之前的等待 |
| `XiHan:Messaging:Redis:ClaimIdleTimeSeconds` | 至少 0.001 | 60 | 待确认条目空闲多久后可被回收，也是清理空闲消费者与遗留广播组的阈值 |
| `XiHan:Messaging:Redis:MaxLength` | 正整数 | 100000 | 每条流（主题与死信）的近似长度上限 |
| `XiHan:Messaging:Redis:MaxScheduledMessages` | 正整数 | 100000 | 每个主题延迟集合的条目上限，加上这一批超过时整批返回 `MESSAGING_UNAVAILABLE_006` |
| `XiHan:Messaging:Redis:HealthProbeIntervalSeconds` | 正数 | 15 | 健康项的重探间隔，也是单次探测的超时 |

各 Provider 共用的 `XiHan:Messaging:MaxAttempts`、`DeadLetterSuffix` 与 `InstanceId` 见 [Messaging.Abstractions](/packages/messaging-abstractions#配置)。在本包里，`DeadLetterSuffix` 是死信流键的后缀，`InstanceId` 在消费者名与广播组名里；两个同时在线的实例配了同一个 `InstanceId`，它们共用同一个广播组，广播静默退化成竞争。

```json
{
  "XiHan": {
    "Messaging": {
      "MaxAttempts": 5,
      "Redis": {
        "Configuration": "localhost:6379",
        "ConsumerGroup": "orders-api",
        "ClaimIdleTimeSeconds": 120
      }
    }
  }
}
```

::: warning `ClaimIdleTimeSeconds` 要大于一批条目的最长处理时间
条目在被取到时就记进本消费者的待确认列表。一批（`BatchSize` 条）处理得比 `ClaimIdleTimeSeconds` 更久，别的实例会把还在处理的条目认领去，同一条消息被处理两次。处理器慢时调大它，或者调小 `BatchSize`。
:::

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `RedisMessagingFeature` | 特性入口（`IHostedFeature`）；常量 `ConnectionBinding`（`queue`）、`HealthName`（`messaging.redis.connection`） |
| `RedisMessagingOptions` | `Configuration`、`UserName`、`Password`、`KeyPrefix`、`ConsumerGroup`、`BatchSize`、`PollInterval`、`ClaimIdleTime`、`MaxLength`、`MaxScheduledMessages`、`HealthProbeInterval`；常量 `ConfigurationSection`、`MaxBatchSize`；`FromConfiguration(configuration, binding)`；`ToString()` 遮蔽连接字符串与凭据 |
| `RedisMessageBroker` | 代理与延迟投递；连接与健康探测由特性在内部调用 |

| 健康项 | 状态 |
| --- | --- |
| `messaging.redis.connection` | 启动后按 `HealthProbeIntervalSeconds` 在后台 `PING` 并缓存结果；连不上或超时时 Degraded（`KERNEL_UNAVAILABLE_005`），应用仍在服务 |

## 使用示例

处理器与内存代理下完全相同。下面的服务把死信流里的消息重新发回原主题，修复处理器的缺陷之后用；死信流就是主题 `<topic>.dlq` 的流，这里直接用 StackExchange.Redis 读取：

```csharp
using StackExchange.Redis;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

public sealed class DeadLetterReplayer(IConnectionMultiplexer redis, IMessagePublisher publisher)
{
    // 读出死信流里最早的 count 条，解码后批量发回原主题，成功后删掉这些死信
    public async ValueTask<Result> ReplayAsync(string topic, int count, CancellationToken cancellationToken)
    {
        var database = redis.GetDatabase();
        var key = $"xihan:messaging:{topic}.dlq";
        var entries = await database.StreamRangeAsync(key, count: count);
        var envelopes = entries.Select(static e => CloudEventsFormat.Decode((byte[])e["envelope"]!))
            .Where(static r => r.IsSuccess)
            .Select(static r => r.ValueOrThrow())
            .ToList();

        foreach (var result in await publisher.PublishManyAsync(topic, envelopes, cancellationToken))
        {
            if (result.IsFailure)
            {
                return result;
            }
        }

        await database.StreamDeleteAsync(key, [.. entries.Select(static e => e.Id)]);
        return Result.Success();
    }
}
```

`IConnectionMultiplexer` 由应用自己登记，本包不把内部的连接登记进容器。解不开的死信（`envelope` 为空串）在这里被跳过、随后一起删除，要保留就先过滤掉它们的 ID。

## 大型项目建议

- **专用实例与淘汰策略**：消息用的 Redis 不能淘汰流的键，`maxmemory-policy` 要是 `noeviction` 或 `volatile-*`（流的键没有过期时间，不会被淘汰），连接时检查到 `allkeys-*` 记 Warning。缓存用的 Redis 常配 `allkeys-lru`，所以本包不读缓存的 `cache` 绑定；要共用一台 Redis 时让 `queue` 与 `cache` 两个绑定指向它，并按消息的要求配淘汰策略。
- **持久性**：发布成功只表示主节点收下了条目，框架不等副本，主从切换时刚写入的条目可能丢失；Redis 重启后数据是否还在取决于 AOF / RDB。消息不能丢的场景开 AOF，或者换 RabbitMQ / Kafka。
- **容量**：消费者落后超过 `MaxLength` 时，最旧的条目在投递前被 `MAXLEN ~` 裁掉，这些消息丢失；回收时发现待确认的条目被裁掉会记 Warning。按最长停机期间的积压设 `MaxLength`。
- **重复投递**：处理成功但确认失败、死信写入成功但确认失败、处理时间超过 `ClaimIdleTimeSeconds` 被别的实例认领，都会重复投递。处理器按 `Id` + `Source` 去重。
- **顺序**：组内有多个实例时条目轮流分给它们，主题内没有全局顺序；同一个消费循环里后面的条目等前面的重试完。
- **监控**：用 `XINFO GROUPS <流键>` 看各组的 `pending` 与 `lag`，`XLEN` 看流长度，死信流有内容即告警；延迟集合用 `ZCARD` 看排期条数。
- **组被外部删除或 Redis 丢了数据**（`NOGROUP`）：消费循环重新建组，从 `$` 开始，这期间写入的条目不再投递。
- **遗留的广播组**：实例崩溃留下的广播组，要等还订阅这个主题的实例在维护时删除；没有实例再订阅这个主题时它会一直留着，流也留着，最多 `MaxLength` 条。

## 扩展与二次开发

- 处理器与发布者不感知 Redis，扩展消息行为的通用做法见[发布与订阅](/messaging/pubsub#扩展与二次开发)。
- 本包通过 `Messaging.Conformance` 的 `MessageBrokerConformance` 与 `MessageSchedulerConformance`。在本仓库运行需要真实 Redis：设置环境变量 `XIHAN_TEST_REDIS`（如 `localhost:6379`，与 `Caching.Redis` 的测试同一个变量），未设置时跳过；选项与装配的用例不需要 Redis。
- 想基于别的存储（如另一种流式数据库）写 Provider，要点见 [Messaging.Abstractions](/packages/messaging-abstractions#扩展与二次开发)：尝试号靠存储计数时，被停止打断要把这一次退回。

## 常见问题

### 发布成功，订阅方什么都没收到

订阅方还没启动过，流不存在，`NOMKSTREAM` 让消息被丢弃；或者两边的 `KeyPrefix` 不一致。订阅方启动一次之后再发布。

### 同一条消息被两个实例各处理了一次

多半是处理时间超过了 `ClaimIdleTimeSeconds`，条目被别的实例认领。调大 `ClaimIdleTimeSeconds` 或调小 `BatchSize`，并让处理器能去重。

### 日志里有 `maxmemory-policy` 的 Warning

这台 Redis 配了 `allkeys-*` 淘汰策略，内存满时流连同未投递的消息会被淘汰。改成 `noeviction` 或 `volatile-*`，或者给消息单独一台 Redis。

### 积压的消息不见了

消费者落后超过 `MaxLength`，最旧的条目被裁掉。调大 `MaxLength`，并监控各组的 `lag`。

## 延伸阅读

- [发布与订阅](/messaging/pubsub)、[队列与流](/messaging/streams)、[延迟投递](/messaging/delayed)
- [Messaging.Abstractions](/packages/messaging-abstractions)、[Messaging.InMemory](/packages/messaging-inmemory)、[Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.Kafka](/packages/messaging-kafka)、[Caching.Redis](/packages/caching-redis)
- [资源绑定](/configuration/bindings)：绑定 `queue` 的来源
- 规范：RFC-0009《消息、CloudEvents 信封与发件箱》
- Redis 官方文档：[Redis Streams](https://redis.io/docs/latest/develop/data-types/streams/)、[XAUTOCLAIM](https://redis.io/docs/latest/commands/xautoclaim/)、[Key eviction](https://redis.io/docs/latest/develop/reference/eviction/)
