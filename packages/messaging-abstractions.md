来源：https://framework.docs.xihanfun.com/packages/messaging-abstractions

# XiHan.Framework.Messaging.Abstractions

消息子系统的契约包：CloudEvents 信封、发布与排期入口、处理器订阅、经内核管道的派发、领域事件派发与事务性发件箱。发布或订阅消息、写消息 Provider 时引用它；能力 `messaging.queue@1`、`messaging.stream@1`、`messaging.delayed@1` 由 Provider 提供。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Messaging.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `messaging.queue@1`、`messaging.stream@1`、`messaging.delayed@1`（`MessagingCapabilities`），本包不提供；`OutboxFeature` 依赖 `kernel.hosting@1`、`messaging.queue@1`、`persistence.relational@1` |
| 特性入口 | `OutboxFeature`（清单 ID `xihan.messaging.outbox`，可选） |
| 配置节 | `XiHan:Messaging`（由 Provider 读取）、`XiHan:Messaging:Outbox` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Persistence.Abstractions`、`XiHan.Framework.Localization.Abstractions`、`XiHan.Framework.MultiTenancy.Abstractions`；`Microsoft.Extensions.Configuration.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions`、`Microsoft.Extensions.Logging.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Stable；延迟投递（`IMessageScheduler` 等）、`IMessageReplayer`、`MessageDeliveryAttempt` 与发件箱（`Outbox` 命名空间）为 Preview |

## 概念

本包只有契约与公共装配，没有传输：消息怎么存、怎么投，由 [Messaging.InMemory](/packages/messaging-inmemory)、[Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.Kafka](/packages/messaging-kafka) 或 [Messaging.Redis](/packages/messaging-redis) 决定。消息队列与发布订阅的通用概念见[消息队列](/concepts/message-queue)，用法见[发布与订阅](/messaging/pubsub)。

> 图：业务代码只用应用一侧的类型；框架一侧负责派发与启停；Provider 包实现契约，换哪个都不动业务代码

类型分三组：

- **应用一侧**：信封 `MessageEnvelope`，发布入口 `IMessagePublisher`，排期入口 `IMessageScheduler`，处理器 `IMessageHandler` 与订阅登记 `AddMessageHandler`，领域事件登记 `AddDomainEvent`。业务代码只碰这一组，换 Provider 不改一行。
- **框架一侧**：`MessageDispatcher` 把每条投递变成一次经完整[执行管道](/startup/pipeline)的内核调用；`MessagingRegistration` 是 Provider 共用的装配；`MessagingRuntime` 在启停时把订阅交给代理；`MessageDeliveryAttempt` 替代理得出每次投递的了结方式。
- **Provider 一侧**：`IMessageBroker`（发布、按订阅消费），流 Provider 另实现 `IMessageReplayer`，延迟投递的 Provider 另实现 `IDelayedMessageBroker`。

发件箱 `OutboxFeature` 也在本包里：它只依赖 `messaging.queue@1` 与 `persistence.relational@1`，任何消息 Provider 与关系型持久化 Provider 的组合都能用，见[领域事件与发件箱](/messaging/domain-events)。

### 怎么选 Provider

| 场景 | 选择 |
| --- | --- |
| 单进程、开发与测试 | `Messaging.InMemory`，随 `Profiles.Standard` 装配 |
| 多实例的工作队列 | `Messaging.RabbitMQ`；只有 Redis 时用 `Messaging.Redis` |
| 同键有序、按时刻重放 | `Messaging.Kafka`（唯一提供 `messaging.stream@1` 的） |
| 事件与业务数据同事务 | 任一 Provider，再装本包的 `OutboxFeature` |

四者的完整对比见[队列与流](/messaging/streams#怎么选-provider)。

## 快速开始

```bash
dotnet add package XiHan.Framework.Messaging.Abstractions
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。用 `Profiles.Standard` 时本包与内存代理都已在依赖里。特性在清单里声明 `messaging.queue@1`，在 `Configure` 里订阅；发件箱按需装配，接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上：

```csharp
using XiHan.Framework.Messaging.Abstractions.Outbox;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OutboxFeature>());
```

发布、订阅、领域事件的完整可运行示例见[发布与订阅](/messaging/pubsub#快速开始)与[领域事件与发件箱](/messaging/domain-events#快速开始)。

## 配置

公共键由装配的消息 Provider 读取（`MessagingOptions.FromConfiguration`），发件箱的键由 `OutboxFeature` 读取（`OutboxOptions`）。非法值在装配时抛 `ArgumentException`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Messaging:MaxAttempts` | 正整数 | 3 | 一条消息最多投递次数（含首次），用尽后竞争订阅进死信、广播订阅丢弃 |
| `XiHan:Messaging:DeadLetterSuffix` | 字符串 | `.dlq` | 死信队列、主题或流的名字后缀；只有空白或有孤立的代理项时启动失败 |
| `XiHan:Messaging:InstanceId` | 字符串 | 不写，每次启动生成 | 本实例在代理上的标识，广播订阅的队列名、消费组名里带它；1 到 64 个字母、数字、`.`、`_`、`-`，字母或数字开头，不合文法装配失败；同时在线的实例必须各不相同 |
| `XiHan:Messaging:DataSchemas:<序号>:Type` / `:DataSchema` | 字符串 | 空 | 按 CloudEvents `type` 登记框架事件的数据模式，与 `AddMessageDataSchema` 进同一张表、同一套规则，见[数据模式](/messaging/domain-events#数据模式) |
| `XiHan:Messaging:Outbox:PollIntervalSeconds` | 正数 | 1 | 投递循环的轮询间隔 |
| `XiHan:Messaging:Outbox:BatchSize` | 1 到 1000 的整数 | 100 | 每轮每个库最多投递的条数，也是每轮最多删除的已投递行数 |
| `XiHan:Messaging:Outbox:MaxAttempts` | 正整数 | 10 | 一条消息最多尝试投递到代理的次数（含首次），用尽进死信 |
| `XiHan:Messaging:Outbox:RetryDelaySeconds` | 正数 | 5 | 第一次失败后的重试间隔，之后每失败一次翻倍 |
| `XiHan:Messaging:Outbox:MaxRetryDelaySeconds` | 正数 | 300 | 重试间隔的上限，翻倍到它之后一直是它 |
| `XiHan:Messaging:Outbox:DispatchedRetentionSeconds` | 非负数 | 86400 | 投递成功的行保留多久，0 为投递成功即删除 |
| `XiHan:Messaging:Outbox:IncludeShards` | 布尔 | `true` | 装配了租户分片时也投递各分片库里的行；SqlSugar 把发件箱行留在默认库，可设为 `false` |
| `XiHan:Messaging:Outbox:ShardRefreshIntervalSeconds` | 正数 | 60 | 分片库清单多久从租户目录重读一次 |
| `XiHan:Messaging:Outbox:HealthProbeIntervalSeconds` | 正数 | 15 | 健康项 `messaging.outbox.backlog` 的探测间隔，也是单次探测的超时 |
| `XiHan:Messaging:Outbox:HealthMaxPending` | 非负整数 | 1000 | 未投递的行数超过它时健康项以 `MESSAGING_UNAVAILABLE_004` 降级 |
| `XiHan:Messaging:Outbox:HealthMaxPendingAgeSeconds` | 正数 | 300 | 最老一条未投递的行等过这么久时健康项以 `MESSAGING_UNAVAILABLE_004` 降级 |
| `XiHan:Messaging:Outbox:HealthMaxDeadLettered` | 非负整数 | 0 | 死信行数超过它时健康项以 `MESSAGING_UNAVAILABLE_005` 降级 |

```json
{ "XiHan": { "Messaging": { "MaxAttempts": 5, "Outbox": { "PollIntervalSeconds": 0.5 } } } }
```

两个 `MaxAttempts` 各管一段：`XiHan:Messaging:MaxAttempts` 是代理把消息投给处理器的次数，`XiHan:Messaging:Outbox:MaxAttempts` 是发件箱把消息发到代理的次数。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `MessageEnvelope` | CloudEvents 信封：`Id`、`Source`、`Type`（必填）、`Time`、`Subject`（`null` 是没有，空串抛 `ArgumentException`）、`DataSchema`（`null` 是没有，空串或只有空白抛 `ArgumentException`，不核对 URI 语法）、`DataContentType`（缺省 `application/json`）、`Data`、`Extensions`；`WithExtension`、`Extension`、`IsJsonData` |
| `EnvelopeExtensions` | 扩展属性名常量 `Tenant`（`xihantenant`）、`Principal`（`xihanprincipal`）、`Correlation`（`xihancorrelation`）、`Locale`（`xihanlocale`）、`TraceParent`、`PartitionKey`（`xihankey`）；扩展与 Baggage 键的对应 `BaggageMappings`；保留名 `ReservedNames`；`IsValidName`（小写字母与数字、1 到 20 个字符，且不是保留名） |
| `TopicName` | 主题文法 `^[a-z0-9][a-z0-9._-]{0,127}$`；`IsValid`、`Validate`、`MaxLength`（128） |
| `CloudEventsFormat` | 结构化 JSON 编解码：`Encode`、`Decode`（返回 `Result<MessageEnvelope>`）、`ContentType`（`application/cloudevents+json`），规则见[行为与限制](#行为与限制) |
| `IMessagePublisher`、`DirectPublisher` | 应用发布入口（作用域服务）：`PublishAsync`、`PublishManyAsync`；在调用内发布时从当前调用补齐缺失的扩展 |
| `IMessageScheduler`、`ScheduledMessage`、`DirectScheduler`、`OutboxScheduler` | 延迟投递的排期入口（Preview，作用域服务）：`ScheduleAsync`、`ScheduleManyAsync`；装配了发件箱时是 `OutboxScheduler`，见[延迟投递](/messaging/delayed) |
| `IMessageBroker` | Provider 实现的传输：`PublishAsync`、`PublishManyAsync`、`StartAsync(subscriptions, dispatch, cancellationToken)`（每个订阅一份消费）、`StopAsync` |
| `IDelayedMessageBroker` | Provider 一侧的延迟投递（Preview）：`ScheduleAsync`、`ScheduleManyAsync`；排满整批返回 `MESSAGING_UNAVAILABLE_006` |
| `IMessageReplayer` | 流能力（Preview）：`ReplayAsync(topic, since, cancellationToken)` 按时刻重放 |
| `MessageDelayTiers` | RabbitMQ 与 Kafka 的延迟档位（Preview）：`Default`、`Select`（按剩余延迟选档）、`Normalize`、`TryParse`、`FromConfiguration` |
| `IMessageHandler`、`MessageDelivery`、`MessageDispatch` | 处理器契约 `HandleAsync(delivery, context)`（取消与截止时间在 `context.CancellationToken` 上）；一次投递的 `Topic`、`Envelope`、`Attempt`、`Mode`；代理调用的派发委托 |
| `MessageSubscriptions`、`MessageSubscription`、`SubscriptionMode` | 按（主题，方式）分组的订阅表（`All`、`Topics`、`HandlersFor(topic, mode)`、`Add(topic, handlerType, mode)`）；一个订阅（`Topic`、`Mode`）；订阅方式 `Competing` / `Broadcast` |
| `MessageDispatcher` | 把投递变成一次内核调用；`FindDelivery(context)` 取当前投递 |
| `MessageDeliveryAttempt` | 代理一侧的一次投递尝试（Preview）：`RunAsync(dispatch, delivery, options, app, logger, cancellationToken)` 等应用进入服务状态、派发一次并给出结论；`Exhausted(delivery, error, logger)` 给出用完次数的结论；`Undecodable(subscription, error, logger)` 给出无法解码的消息的结论 |
| `MessageDeliveryOutcome`、`DeliveryDisposition` | 结论（`Disposition`、`Error`）与了结方式（Preview）：`Complete`、`Retry`、`DeadLetter`、`Discard`、`Abandon`（也是 `default`） |
| `MessagingServiceCollectionExtensions` | `AddMessageHandler<THandler>(topic, mode = Competing)`、`AddDomainEvent<TEvent>(topic, type, info, subject)`、`AddMessageDataSchema(type, dataSchema)`（Preview）、`GetMessageSubscriptions` |
| `MessageDataSchemas` | 按 CloudEvents `type` 登记的数据模式（Preview）：`Find(type)`、`Count`；没有登记任何模式时容器里没有它 |
| `MessagingOptions`、`MessagingInstance` | 公共选项（`MaxAttempts`、`DeadLetterSuffix`、`InstanceId`、`DataSchemas`，单例，可注入）；本实例标识 `Id`（单例） |
| `MessagingRegistration`、`MessagingRuntime` | Provider 共用的装配 `Configure(context)`；启停消费 `StartAsync`、`StopAsync`、`IsRunning` |
| `OutboxFeature`、`OutboxPublisher`、`OutboxDispatcher`、`OutboxMessage`、`OutboxOptions` | 事务性发件箱（Preview）：特性（常量 `HealthName` = `messaging.outbox.backlog`）、发布者、投递循环（`RunOnceAsync`、`RunAsync`）、实体、选项（`RetryDelayAfter(attempts)`） |
| `OutboxDeadLetters` | 死信重投（Preview，单例）：`RedriveManyAsync(ids, cancellationToken)`，逐项结果与入参同序 |
| `MessagingCapabilities`、`MessagingErrors`、`MessagingMessages` | 能力 ID 与版本、错误码、消息键与消息目录 `Catalog` |

领域事件的登记表、映射与派发器（`IDomainEventDispatcher` 的实现）是内部类型，应用经 `AddDomainEvent` 使用。

## 使用示例

在中间件里区分消息投递与普通请求，给重试的投递记一条日志（`MessageDispatcher.FindDelivery` 只在消息投递的调用里有值）：

```csharp
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

public sealed class DeliveryLoggingMiddleware(ILogger<DeliveryLoggingMiddleware> logger) : IPipelineMiddleware
{
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        if (MessageDispatcher.FindDelivery(context).TryGetValue(out var delivery) && delivery.Attempt > 1)
        {
            logger.LogWarning("Retrying {MessageId} on {Topic}, attempt {Attempt}.", delivery.Envelope.Id, delivery.Topic, delivery.Attempt);
        }

        await nextStep(context);
    }
}
```

中间件在特性的 `Configure` 里用 `context.AddMiddleware<DeliveryLoggingMiddleware>(PipelineStage.Observe)` 登记，见[执行管道](/startup/pipeline)。

## 行为与限制

**投递与重试**

- 处理器返回失败或抛出异常都算一次失败的投递；同一主题、同一方式的多个处理器按订阅顺序执行，第一个失败即为结果；同一处理器类型以同一方式重复订阅同一主题只记一次；没有处理器的订阅直接成功。竞争订阅失败到上限进死信，广播订阅丢弃。
- 派发抛出的异常记为 `MESSAGING_UNEXPECTED_001`，`reason` 是异常类型全名（框架异常是它的错误码），完整异常记一条 Warning。
- 被代理的停止信号打断的投递不算失败：不计尝试、不重试、不进死信，原消息留给代理重新投递，再到达时尝试号不变，最后一次尝试上被打断的消息照样再处理一次。靠代理一侧的计数（投递次数、重投次数）得出尝试号的 Provider，要在放弃时把这一次从计数里退掉；进程被强行终止、来不及退的照旧计入。取消只认停止信号，处理器自己的超时照常是一次失败。原位重试的代理（Kafka、Redis）每次尝试前都等应用进入服务状态。
- 被管道拒绝的派发不计尝试：应用开始排空的那一刻，派发遇到管道入口抛出的 `KERNEL_HOSTING_004`（处理器没有执行）时，投递等 10 毫秒后回到等待，应用再进入服务状态时以原尝试号重新派发，停止信号到来即放弃。只认派发抛出的这个错误码，处理器自己返回的同码失败照常算一次失败；同一次尝试里第 10 次被拒绝按派发抛出的异常计一次失败。
- 无法解码的消息没有信封，不是一次投递：不派发、不重试，竞争订阅把收到的字节原样写进死信，广播订阅丢弃，各记一条 Warning。
- 派发不写幂等键，重试必须重新执行处理器；去重由处理器按 `Id` + `Source` 自理。

**调用上下文与扩展**

- 派发器按 `EnvelopeExtensions.BaggageMappings` 把 `xihantenant`、`xihanprincipal`、`xihancorrelation`、`xihanlocale` 放进 Baggage，`traceparent` 成为追踪 ID、父跨度与采样标志（上游「不采样」原样保留）。
- `DirectPublisher` 与 `OutboxPublisher` 在调用内发布时补齐缺失的扩展：`traceparent` 取当前追踪与采样标志（与调用同一 trace 的当前 Activity 优先），租户与主体先看安全上下文再看 Baggage，关联与区域取 Baggage；信封已有的扩展不变，不在调用内时不补。
- `PublishManyAsync`：结果与入参等长同序，空集合不触代理，主题不合法时每一项都是 `MESSAGING_VALIDATION_001`；代理不可达整批抛出 `MESSAGING_UNAVAILABLE_001`。
- 实例标识必须每个同时在线的实例唯一：重复时 Kafka 与 Redis 的广播退化成竞争，RabbitMQ 后启动的实例启动失败。

**信封的编解码**

- `CloudEventsFormat.Decode` 先过 JSON 文本的共同检查：任何一层重复的成员（含 `data` 内部）、孤立的代理项转义都不合法，`messaging.envelope.invalid_json` 的 `reason` 是出错的路径（语法错误为 `$`，重复的成员为它的路径，如 `$.id`）。
- `time` 必须有 `T`、秒与偏移，读出 UTC 时刻，比 100 纳秒细的小数截断，不合文法即 `messaging.envelope.invalid_time`。
- `data` 与 `data_base64` 同时出现是 `messaging.envelope.data_conflict`；带 `data_base64` 而不写 `datacontenttype` 时内容类型是 `application/octet-stream`。
- 扩展属性的值是字符串、数字或布尔（数字与布尔保留 JSON 原文），`null` 视为没有，对象与数组是 `messaging.envelope.invalid_extension_value`；名字不合文法或是保留名是 `messaging.envelope.invalid_extension`。
- `dataschema` 读成 `DataSchema`、不进扩展属性：空串或只有空白是 `messaging.envelope.invalid`，不是字符串是 `messaging.envelope.invalid_json`（`reason` 为 `$.dataschema`）。
- 以上都是 `MESSAGING_VALIDATION_002`，经代理收到时按无法解码的消息了结。
- `Encode` 写完自己再过一遍检查：写出带重复成员或孤立代理项的 JSON 数据、超过 64 层的文档、JSON 数据的字符串里有不合法的 UTF-8 字节时，抛出携带 `MESSAGING_VALIDATION_002` 的 `FrameworkException`。规范属性（`id`、`source`、`type`、`subject`、`dataschema`、`datacontenttype`）与扩展属性的字符串值里有孤立的代理项时，在序列化之前抛出同一个异常，消息带属性名，不写成 U+FFFD。RabbitMQ、Kafka、Redis、发件箱与 CloudEvents HTTP 绑定的写出都经 `Encode`，发布时即拒绝；内存代理不经线上编码。

**领域事件与发件箱**

- 领域事件映射成信封：`id` 为 UUID v7、`source` 为 `/{topic}`、`time` 为事件发生时间、`xihantenant` 取工作单元的租户，追踪、主体、关联与区域由发布者补齐；同一主题的事件一次批量发布，全部成功后清空缓冲。未登记的事件类型让调用以 `MESSAGING_VALIDATION_003` 结束；重复登记或超过 10000 种时 `AddDomainEvent` 抛 `FrameworkException`（`MESSAGING_VALIDATION_004`）。
- 发件箱投递至少一次，每轮按创建时间取 `BatchSize` 条到期的消息，首次投递按主题批量发布、重试逐条发布，失败按指数退避，用尽 `MaxAttempts` 或载荷无法解码进死信；退避中与死信的消息不占批次。一次发布抛出时这次调用的每条计一次尝试、本轮停止发布；宿主停止的一轮回滚、不计尝试。行的状态、表结构与索引见[领域事件与发件箱](/messaging/domain-events#事务性发件箱)。
- 死信重投 `RedriveManyAsync`：逐项结果与入参同序；哪个库里都没有的行是 `MESSAGING_NOTFOUND_001`，不在死信里的行是 `MESSAGING_CONFLICT_001`；一个库的存储失败不挡其他库，还有标识没有着落时抛出（多个库失败抛 `AggregateException`）。
- 健康项 `messaging.outbox.backlog` 在默认库与每个分片库上计数、各库相加，积压降级是 `MESSAGING_UNAVAILABLE_004`，死信降级是 `MESSAGING_UNAVAILABLE_005`，任何一个库读不出时以 `KERNEL_UNAVAILABLE_005` 降级。细节见[积压、死信与重投](/messaging/domain-events#积压、死信与重投)。

## 错误码

常量在 `MessagingErrors`：

| 错误码 | 常量 | 含义 |
| --- | --- | --- |
| `MESSAGING_VALIDATION_001` | `InvalidTopic` | 主题不合法，发布者逐项返回 |
| `MESSAGING_VALIDATION_002` | `InvalidEnvelope` | 信封不合法或无法解码 |
| `MESSAGING_VALIDATION_003` | `DomainEventUnregistered` | 领域事件类型没有用 `AddDomainEvent` 登记，调用以它结束并回滚 |
| `MESSAGING_VALIDATION_004` | `DomainEventRegistration` | 领域事件类型重复登记或登记表已满（装配时以 `FrameworkException` 抛出） |
| `MESSAGING_UNAVAILABLE_001` | `BrokerUnavailable` | 代理不可达或操作失败；发布时以 `FrameworkException` 抛出，重放时作为失败结果返回 |
| `MESSAGING_UNAVAILABLE_002` | `QueueFull` | 内存代理的主题队列已满（批量整批返回，不写入半批） |
| `MESSAGING_UNAVAILABLE_004` | `OutboxBacklog` | 发件箱积压超过健康阈值 |
| `MESSAGING_UNAVAILABLE_005` | `OutboxDeadLettered` | 发件箱死信行数超过健康阈值 |
| `MESSAGING_UNAVAILABLE_006` | `ScheduleFull` | 延迟投递的排期已满（内存实现的全部主题，或 Redis 的一个主题），整批每一项同一个错误 |
| `MESSAGING_NOTFOUND_001` | `OutboxMessageNotFound` | 重投死信时哪个库里都没有这一行 |
| `MESSAGING_CONFLICT_001` | `OutboxNotDeadLettered` | 重投的行不在死信里 |
| `MESSAGING_UNEXPECTED_001` | `HandlerFailed` | 处理器抛出未处理异常，代理记为一次失败的投递 |

错误怎样变成 HTTP 状态码与 Problem Details 见[结果与错误处理](/web/errors)。

## 大型项目建议

- **契约放在哪**：事件数据类型、主题常量与 `[JsonSerializable]` 上下文放在发布方的契约程序集里，订阅方引用它；跨语言的订阅方按 CloudEvents `type` 与数据模式（`AddMessageDataSchema`）对接，不共享 .NET 类型。
- **只依赖能力**：业务特性在清单里声明 `messaging.queue@1`（用到排期再加 `messaging.delayed@1`，用到重放再加 `messaging.stream@1`），不引用任何 Provider 包；Provider 在宿主的 `Program.cs` 里选，测试里用内存代理。
- **幂等与毒消息**：处理器按 `Id` + `Source` 去重，永久性错误尽快了结或进死信，见[发布与订阅](/messaging/pubsub#大型项目建议)。
- **两段重试分开调**：处理器那段看 `XiHan:Messaging:MaxAttempts`，发件箱那段看 `XiHan:Messaging:Outbox:MaxAttempts` 与退避上限，按代理可能停机的时长定。

## 扩展与二次开发

### 写消息 Provider

通用做法见[写 Provider](/extending/provider)。消息 Provider 的要点：

- 特性实现 `IHostedFeature`，清单 `Kind = ManifestKind.Provider`、`Role = ManifestRole.Provider`，`Provides` 声明实际提供的能力。
- `Configure` 里先登记消息目录 `MessagingMessages.Catalog`、自己的 `IMessageBroker`（提供延迟投递的再登记 `IDelayedMessageBroker`），再调用 `MessagingRegistration.Configure(context)`：它注册公共选项、实例标识、派发器、`MessagingRuntime`、缺省的 `DirectPublisher`，看到 `IDelayedMessageBroker` 时再注册 `DirectScheduler`。
- 一个包提供几项能力时，按 `context.Node.IsSelectedFor(能力)` 只登记被选中的接口，见 [Messaging.Kafka](/packages/messaging-kafka) 的特性。
- `StartAsync` 先连接代理（连不上就抛出，不降级），再 `MessagingRuntime.StartAsync`；`StopAsync` 反过来。没有 `worker` 角色的节点，运行时交给代理的订阅为空。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace Acme.Messaging;

public sealed class AcmeMessagingFeature : IHostedFeature
{
    private MessagingRuntime? _runtime;

    public Manifest Manifest { get; } = new()
    {
        Id = "acme.messaging.acmemq",
        Package = "Acme.Messaging.AcmeMQ",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(MessagingCapabilities.Queue, MessagingCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions { Config = new ConfigContribution("XiHan:Messaging") },
        Entry = typeof(AcmeMessagingFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.Services.AddMessageCatalog(MessagingMessages.Catalog);
        // AcmeMessageBroker 是你实现的 IMessageBroker，连接、发布与消费循环都在它里面
        context.Services.AddSingleton<AcmeMessageBroker>();
        context.Services.TryAddSingleton<IMessageBroker>(static sp => sp.GetRequiredService<AcmeMessageBroker>());
        // 先登记代理，再走公共装配
        MessagingRegistration.Configure(context);
    }

    public async Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await services.GetRequiredService<AcmeMessageBroker>().ConnectAsync(cancellationToken);
        _runtime = services.GetRequiredService<MessagingRuntime>();
        await _runtime.StartAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_runtime is not null)
        {
            await _runtime.StopAsync(cancellationToken);
        }
    }
}
```

代理的 `StartAsync(subscriptions, dispatch, cancellationToken)` 为每个订阅（主题加方式）开一份消费：竞争订阅在实例之间分摊，广播订阅每个实例各一份（名字里带 `MessagingInstance.Id`）。收到消息之后，等服务状态、派发、归类都交给 `MessageDeliveryAttempt`，代理只把结论翻译成自己的确认、重投与死信：

> 图：自写 Provider 的消费循环只做收发与了结：解码交给 CloudEventsFormat，等服务状态、派发与归类交给 MessageDeliveryAttempt，再把了结方式翻译成代理上的动作

```csharp
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

namespace Acme.Messaging;

// 代理客户端里收到的一条消息：消息体、尝试号（读自消息头或代理的投递计数），以及确认、重投、写死信的动作
public interface IAcmeReceived
{
    ReadOnlyMemory<byte> Body { get; }

    int Attempt { get; }

    ValueTask AckAsync(CancellationToken cancellationToken);

    ValueTask RequeueAsync(int attempt, CancellationToken cancellationToken);

    ValueTask DeadLetterAsync(string topic, Error? error, CancellationToken cancellationToken);
}

public static class AcmeDelivery
{
    // 消费循环对每条收到的消息调用一次
    public static async ValueTask SettleAsync(MessageSubscription subscription, IAcmeReceived received, MessageDispatch dispatch, MessagingOptions options, App app, ILogger logger, CancellationToken stopping)
    {
        var decoded = CloudEventsFormat.Decode(received.Body);
        var outcome = decoded.TryGetValue(out var envelope)
            ? await MessageDeliveryAttempt.RunAsync(dispatch, new MessageDelivery { Topic = subscription.Topic, Envelope = envelope, Attempt = received.Attempt, Mode = subscription.Mode }, options, app, logger, stopping)
            : MessageDeliveryAttempt.Undecodable(subscription, decoded.Error, logger);

        // 了结动作不随停止信号取消：做到一半被打断会留下重复或丢失
        switch (outcome.Disposition)
        {
            case DeliveryDisposition.Complete:
            case DeliveryDisposition.Discard:
                await received.AckAsync(CancellationToken.None);
                break;
            case DeliveryDisposition.Retry:
                // 先让下一次尝试被代理确认收下，再确认原消息；顺序反过来，崩溃时会丢消息
                await received.RequeueAsync(received.Attempt + 1, CancellationToken.None);
                await received.AckAsync(CancellationToken.None);
                break;
            case DeliveryDisposition.DeadLetter:
                await received.DeadLetterAsync(subscription.Topic + options.DeadLetterSuffix, outcome.Error, CancellationToken.None);
                await received.AckAsync(CancellationToken.None);
                break;
            case DeliveryDisposition.Abandon:
                // 被停止打断：不确认、不计尝试，留给代理重新投递
                break;
        }
    }
}
```

`App` 与 `MessagingOptions` 都在容器里，代理从构造函数注入即可。再按这几条核对：

- 发布：`PublishAsync` 得到代理的确认才返回成功；`PublishManyAsync` 用代理的原生批量，结果与入参同序，容量不足整批返回失败、不写入半批，基础设施失败整批抛出携带 `MESSAGING_UNAVAILABLE_001` 的 `FrameworkException`。没有订阅者时怎么处理（丢弃或留存）写进包页。
- 线上编码一律经 `CloudEventsFormat.Encode` / `Decode`，不自己拼 JSON。
- 尝试号靠代理计数得出的，在 `Abandon` 时把这一次退回。
- 重试时只发回所消费的那个队列（或原位重试），不要经主题的路由再发一次，否则同一主题上的其他订阅会再收到一份。

### 跑一致性套件

`XiHan.Framework.Messaging.Conformance` 是 xUnit 套件，新 Provider 继承它即得到全部用例，见[一致性套件与门禁](/testing/conformance)：

| 基类 | 覆盖 | 必须实现 / 可覆写 |
| --- | --- | --- |
| `MessageBrokerConformance` | 信封与数据原样到达、主题内顺序、主题隔离、重试到上限、异常算失败、租户与追踪流入调用、批量发布、无订阅者照常成功、竞争与广播、死信、停止打断不进死信 | 必须：`CreateFeature()`、`ReadDeadLettersAsync(host, topic, ct)`；可覆写：`Configuration`、`DeliveryTimeout`、`RedeliveryTimeout`、`SupportsMultipleInstances` |
| `MessageStreamConformance` | 在上一行之外：同键有序、按时刻重放 | 同上 |
| `MessageSchedulerConformance` | 延迟投递 | 见[延迟投递](/messaging/delayed#扩展与二次开发) |
| `OutboxConformance` | 发件箱在你的持久化 Provider 上的投递行为 | `CreateFeature()` 返回持久化 Provider 的特性 |

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Conformance;
using XiHan.Framework.Testing;

namespace Acme.Messaging.Tests;

public sealed class AcmeMessageBrokerConformanceTests : MessageBrokerConformance
{
    protected override IEnumerable<KeyValuePair<string, string?>> Configuration =>
        [new("XiHan:Messaging:Acme:Configuration", Environment.GetEnvironmentVariable("ACME_TEST_URL"))];

    protected override IFeature CreateFeature() => new AcmeMessagingFeature();

    // 读出 <topic>.dlq 里的信封，用代理客户端直接读
    protected override ValueTask<IReadOnlyList<MessageEnvelope>> ReadDeadLettersAsync(TestHost host, string topic, CancellationToken cancellationToken)
        => host.Services.GetRequiredService<AcmeMessageBroker>().ReadDeadLettersAsync(topic, cancellationToken);
}
```

### 其他扩展点

- **管道中间件**：用 `MessageDispatcher.FindDelivery(context)` 识别消息投递，见[使用示例](#使用示例)。
- **替换发布者**：`IMessagePublisher` 由公共装配以 `TryAddScoped` 登记，先登记自己的实现即可替换（例如给所有信封统一加扩展）；`OutboxFeature` 用 `Replace` 把它换成 `OutboxPublisher`，装了发件箱时自己的实现会被顶掉。
- **替换领域事件派发**：`IDomainEventDispatcher` 是持久化定义的端口，不调用 `AddDomainEvent`、自己登记一个作用域实现，就能把领域事件交给别的总线。

## 常见问题

### 引用了本包，启动时却说没有 `IMessageBroker`

本包没有传输。装配一个提供 `messaging.queue@1` 的 Provider：`UseStandardProfile()` 自带内存代理，或 `UseFeature` 一个显式 Provider。

### 自己写的 Provider，处理器收不到租户、追踪断了

收到的字节要经 `CloudEventsFormat.Decode` 还原信封，扩展属性原样交给 `MessageDispatcher`（经 `dispatch` 委托），不要只取 `data`。发布时同样经 `CloudEventsFormat.Encode` 写出完整信封。

### `MaxAttempts` 改了没效果

看改的是哪一段：处理器的重试是 `XiHan:Messaging:MaxAttempts`，发件箱到代理的重试是 `XiHan:Messaging:Outbox:MaxAttempts`。键名写错不会报错，只是读不到；注入 `MessagingOptions`（单例）看实际生效的值。

### 想在测试里断言发布了哪些消息

用内存代理订阅这个主题、在处理器里记录，或在测试宿主里替换 `IMessagePublisher`；死信可以直接读 `InMemoryMessageBroker.DeadLetters(topic)`，见 [Messaging.InMemory](/packages/messaging-inmemory#使用示例)。

## 延伸阅读

- [发布与订阅](/messaging/pubsub)、[领域事件与发件箱](/messaging/domain-events)、[延迟投递](/messaging/delayed)、[队列与流](/messaging/streams)
- [Messaging.InMemory](/packages/messaging-inmemory)、[Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.Kafka](/packages/messaging-kafka)、[Messaging.Redis](/packages/messaging-redis)、[Protocols.CloudEvents](/packages/protocols-cloudevents)
- [Persistence.Abstractions](/packages/persistence-abstractions)：工作单元与 `IDomainEventDispatcher` 端口
- [Conformance](/packages/conformance)、[写 Provider](/extending/provider)
- 规范：RFC-0009《消息、CloudEvents 信封与发件箱》
- [CloudEvents 官网](https://cloudevents.io/)
