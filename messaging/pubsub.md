来源：https://framework.docs.xihanfun.com/messaging/pubsub

# 发布与订阅

这一页讲消息子系统的基本用法：CloudEvents 信封长什么样，怎样用 `IMessagePublisher` 发布、写 `IMessageHandler` 订阅，竞争与广播两种订阅方式怎么选，失败之后怎样重试、进死信。读完你能让两个特性或两个服务通过消息解耦，并且在单进程与 RabbitMQ、Kafka、Redis 之间切换而不改业务代码。前置知识是[特性与清单](/startup/features)与[执行管道](/startup/pipeline)。

## 概念

订单创建后要通知库存、发邮件、更新报表。如果都写在下单操作里，任何一个下游变慢或出错都会拖垮下单本身，多一个下游还得改下单代码。消息把「发生了什么」发到一个主题，关心它的人各自订阅，发布方不知道也不等待订阅方。消息队列、发布订阅这些通用概念见[消息队列](/concepts/message-queue)与[事件驱动](/concepts/event-driven)，这里只讲框架里的做法。

框架把消息定义成一次跨进程的调用（规范 RFC-0009《消息、CloudEvents 信封与发件箱》）：

| 角色 | 类型 | 说明 |
| --- | --- | --- |
| 信封 | `MessageEnvelope` | CloudEvents 1.0 信封：事件 ID、来源、类型、时间、数据，以及带租户、追踪的扩展属性 |
| 主题 | `string` | 消息发往的地方，名字满足 `^[a-z0-9][a-z0-9._-]{0,127}$`（`TopicName`） |
| 发布者 | `IMessagePublisher` | 应用发布消息的入口，作用域服务 |
| 代理 | `IMessageBroker` | Provider 实现的传输：至少一次投递、重试、死信；应用不直接调用 |
| 处理器 | `IMessageHandler` | 应用写的消费逻辑，用 `AddMessageHandler<THandler>(topic)` 订阅 |
| 派发器 | `MessageDispatcher` | 把每条投递变成一次内核调用，经完整的[执行管道](/startup/pipeline)执行处理器 |

> 图：发布方经 IMessagePublisher 把信封交给代理，代理按订阅投递，派发器把每条投递变成一次经完整管道的内核调用

所以处理器里能用的东西与操作处理器一样：租户来自信封、追踪接着发布方的 Trace、Transaction 阶段开着工作单元。代价是投递只保证**至少一次**：重试、代理重投都会让同一条消息再到达，处理器要能承受重复。

适合用消息的场景：下游可以晚一点做完的通知与同步（发邮件、更新报表、刷新搜索索引）、削峰（把突发的写入排进队列慢慢处理）、跨服务的事件。不适合的场景：调用方要当场拿到结果（写成[操作](/web/operations)，经 HTTP 或 gRPC 调用）、要求恰好一次（框架不提供，靠处理器幂等）。

### 能力与 Provider

| 能力 | 含义 | 默认实现 | 显式 Provider |
| --- | --- | --- | --- |
| `messaging.queue@1` | 工作队列：发布、按主题消费、至少一次、重试、死信 | `Messaging.InMemory`（单进程） | `Messaging.RabbitMQ`、`Messaging.Kafka`、`Messaging.Redis` |
| `messaging.stream@1` | 有序分区流：同一分区键有序、按消费组保存位点、按时刻重放 | — | `Messaging.Kafka` |
| `messaging.delayed@1` | 延迟投递：不早于给定时刻投递，见[延迟投递](/messaging/delayed) | `Messaging.InMemory`（单进程） | `Messaging.RabbitMQ`、`Messaging.Kafka`、`Messaging.Redis` |

`Profiles.Standard` 装配了 `Messaging.InMemory`，不加 Provider 时消息只在本进程内流转、进程退出即丢失。再 `UseFeature` 一个显式 Provider 就顶替它，处理器与发布代码不变：

- `RabbitMQMessagingFeature`：队列与延迟投递。
- `KafkaMessagingFeature`：队列、流与延迟投递。
- `RedisMessagingFeature`：队列与延迟投递，用 Redis Streams 与消费组。

几个 Provider 在顺序、重放、持久性上的差别与选择建议见[队列与流](/messaging/streams#怎么选-provider)。Redis Provider 不会因为装了 `Caching.Redis` 或连得上 Redis 就自动启用，它和另两个一样要显式 `UseFeature`；三个显式 Provider 连不上代理时启动失败，不退回内存代理。两个显式 Provider 同时提供 `messaging.queue` 时能力求解报 `KERNEL_CAPABILITY_004`，用 `XiHan:Providers:messaging.queue` 写清单 ID（`xihan.messaging.rabbitmq`、`xihan.messaging.kafka`、`xihan.messaging.redis`）指定一个，规则见[能力图谱与 Provider](/startup/capabilities)。

## 快速开始

接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的项目上：加一个 `POST /shipments` 操作，它把「订单已发货」发到 `shipments` 主题；同一个特性里的处理器订阅这个主题、解码数据、记一条日志。内存代理随 Standard 装配，不用装别的包。

```csharp
// Shipping.cs
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace HelloXiHan;

// 事件数据：哪张订单、哪家承运
public sealed record OrderShipped(Guid OrderId, string Carrier);

public sealed record ShipOrderRequest(Guid OrderId, string Carrier);

public sealed record ShipOrderResponse(string MessageId, string TraceId);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(OrderShipped))]
[JsonSerializable(typeof(ShipOrderRequest))]
[JsonSerializable(typeof(ShipOrderResponse))]
internal sealed partial class ShippingJsonContext : JsonSerializerContext;

// 发布方：一个普通的操作，发布者从构造函数注入
[Operation(Id, Stability = Stability.Experimental, Expose = Expose.Http)]
public sealed class ShipOrder(IMessagePublisher publisher, TimeProvider clock) : IOperation<ShipOrderRequest, ShipOrderResponse>
{
    public const string Id = "shipments.create";

    public async ValueTask<Result<ShipOrderResponse>> HandleAsync(ShipOrderRequest request, InvocationContext context)
    {
        var envelope = new MessageEnvelope
        {
            Id = Guid.CreateVersion7().ToString("N"),
            Source = "/shipping",
            Type = "shipping.order-shipped",
            Time = clock.GetUtcNow(),
            Subject = $"order/{request.OrderId:N}",
            Data = JsonSerializer.SerializeToUtf8Bytes(new OrderShipped(request.OrderId, request.Carrier), ShippingJsonContext.Default.OrderShipped),
        };

        // 租户、关联 ID、区域与 traceparent 由发布者从当前调用补齐；成功只表示代理收下了，不等处理器
        var published = await publisher.PublishAsync(ShippingFeature.Topic, envelope, context.CancellationToken);
        return published.IsFailure ? published.Error! : new ShipOrderResponse(envelope.Id, context.TraceId);
    }
}

// 订阅方：每条消息在新的作用域里解析，经完整管道执行
public sealed class OrderShippedHandler(ILogger<OrderShippedHandler> logger) : IMessageHandler
{
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        if (JsonSerializer.Deserialize(delivery.Envelope.Data.Span, ShippingJsonContext.Default.OrderShipped) is not { } shipped)
        {
            // 抛出异常与返回失败一样算一次失败的投递：重试到上限后进死信
            throw new InvalidOperationException("The shipping.order-shipped event has no data.");
        }

        logger.LogInformation("Order {OrderId} shipped by {Carrier}, attempt {Attempt}, trace {TraceId}.", shipped.OrderId, shipped.Carrier, delivery.Attempt, context.TraceId);
        return ValueTask.FromResult(Result.Success());
    }
}

public sealed class ShippingFeature : IFeature
{
    public const string Topic = "shipments";

    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.hello.shipping",
        Package = "HelloXiHan",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            // 只依赖能力，不依赖某个 Provider：换成 RabbitMQ、Kafka 或 Redis 时这里不改
            new CapabilityRequirement(MessagingCapabilities.Queue, MessagingCapabilities.Version),
        ],
        Entry = typeof(ShippingFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.AddGeneratedOperations();
        // 订阅：同一主题可以订阅多个处理器，按登记顺序执行
        context.Services.AddMessageHandler<OrderShippedHandler>(Topic);
    }
}
```

`Program.cs` 把 `GreetingsFeature` 换成 `ShippingFeature`：

```csharp
using HelloXiHan;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);

// Standard 组合包已装配内存代理，提供 messaging.queue
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<ShippingFeature>());

var app = builder.Build();
app.UseXiHan();
app.MapXiHanOperations();
app.Run();
```

运行后调用操作：

```bash
curl -i -X POST http://localhost:5000/shipments -H "Content-Type: application/json" -d '{"orderId":"0193b0c8-6a1e-7c4f-9d2a-5b7e8f1a2c3d","carrier":"SF"}'
```

响应是 `201 Created`，带消息 ID 与这次调用的追踪 ID；紧接着应用日志里出现处理器的一行，`attempt` 为 1，`trace` 与响应里的 `traceId` 相同：处理器的调用接着发布方的 Trace，链路追踪里它的 Span 是发布调用的子 Span。

```text
info: HelloXiHan.OrderShippedHandler[0]
      Order 0193b0c8-6a1e-7c4f-9d2a-5b7e8f1a2c3d shipped by SF, attempt 1, trace <与响应相同的 traceId>.
```

把处理器改成抛出异常再试一次，同一条消息再到达两次（`attempt` 为 2、3），然后进死信。

要换成 RabbitMQ，装包、在 `AddXiHan` 里多一行、配一个连接，处理器与操作都不改：

::: code-group

```csharp [Program.cs]
using XiHan.Framework.Messaging.RabbitMQ;

// RabbitMQ 顶替内存代理；订阅与发布的代码不变
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<RabbitMQMessagingFeature>()
    .UseFeature<ShippingFeature>());
```

```json [appsettings.json]
{ "XiHan": { "Messaging": { "RabbitMQ": { "Configuration": "amqp://guest:guest@localhost:5672" } } } }
```

```bash [安装]
dotnet add package XiHan.Framework.Messaging.RabbitMQ
```

:::

领域事件不需要手写信封，聚合里记一条事件、登记映射即可，见[领域事件与发件箱](/messaging/domain-events)。

## 信封

`MessageEnvelope` 是 CloudEvents 1.0 信封，数据是字节：

| 属性 | 说明 |
| --- | --- |
| `Id` | 必填，事件 ID，与 `Source` 一起唯一；去重靠它 |
| `Source` | 必填，来源 URI 引用（如 `/orders`），不核对 URI 语法 |
| `Type` | 必填，事件类型（如 `orders.placed`） |
| `Time` | 可选，发生时间；从线上读出的一律是 UTC 时刻（`Offset` 为零），要别的时区自己换算 |
| `Subject` | 可选，事件所涉的对象（如 `order/42`），`null` 是没有。给了就不能是空串，构造时抛 `ArgumentException`（CloudEvents 规定它出现时必须非空）；只有空白的照收 |
| `DataSchema` | 可选，CloudEvents 的 `dataschema`：数据遵循的模式（如 `https://example.com/schemas/order.json`），`null` 是没有；给了就不能是空串或只有空白。框架原样收发，不按它取模式、校验数据 |
| `DataContentType` | 数据内容类型，缺省 `application/json` |
| `Data` | 数据字节；JSON 以外的内容（如 Protobuf）也可以，设好 `DataContentType` |
| `Extensions` | 扩展属性：名字只含小写字母与数字、1 到 20 个字符，且不是保留名（`EnvelopeExtensions.ReservedNames`，即 CloudEvents 的规范属性名与结构化 JSON 的成员名）；不合的在构造信封或 `WithExtension` 时就抛 `ArgumentException`。用 `WithExtension(name, value)` 派生、`Extension(name)` 读取 |

框架约定的扩展属性（常量在 `EnvelopeExtensions`）：

| 扩展 | 常量 | 投递时的作用 |
| --- | --- | --- |
| `xihantenant` | `Tenant` | 进入 Baggage `xihan.tenant`；装配了多租户 Provider 时 Tenant 阶段据此解析租户 |
| `xihanprincipal` | `Principal` | 进入 Baggage `xihan.principal`；只是发起者的 ID，不是凭据，处理器的调用仍是匿名主体 |
| `xihancorrelation` | `Correlation` | 进入 Baggage `xihan.correlation` |
| `xihanlocale` | `Locale` | 进入 Baggage `xihan.locale`，处理器里 `key.L()` 按这个区域取文案 |
| `traceparent` | `TraceParent` | W3C Trace Context，成为处理器调用的追踪 ID、父跨度与采样标志 |
| `xihankey` | `PartitionKey` | 流能力的分区键，见[队列与流](/messaging/streams) |

幂等键 `xihan.idempotency-key` 不进入消息：带上它会让同一请求发出的几条消息、同一条消息的重试被幂等中间件当成同一次调用。

线上编码是 CloudEvents 结构化 JSON（`CloudEventsFormat`，`application/cloudevents+json`）：JSON 数据内联在 `data`，别的数据按 Base64 放进 `data_base64`。死信目标是主题名加 `DeadLetterSuffix`（缺省 `.dlq`）。内存代理不经线上编码，其余三个代理、发件箱与 [CloudEvents 协议](/protocols/cloudevents)都经它。

::: details 结构化 JSON 的读写规则
`CloudEventsFormat.Decode` 读线上的文档，先过 JSON 文本的共同检查（任何一层都不能有重复的成员，含 `data` 内部），再按 RFC-0009「信封」读：

- `time` 只认带 `T`、秒与偏移的 RFC 3339 时刻（`2026-01-02T03:04:05Z`、`2026-01-02T11:04:05.5+08:00`）；空格代替 `T`、没有偏移、没有秒、只有日期、`+0800`、首尾空白都不合法。
- `data` 与 `data_base64` 不能同时出现；带 `data_base64` 而不写 `datacontenttype` 时，内容类型是 `application/octet-stream`。
- 扩展属性的值是字符串、数字或布尔，数字与布尔保留 JSON 原文；值为 `null` 视为没有这个扩展，对象与数组不合法。
- `dataschema` 是规范属性，读成 `DataSchema`、不进扩展属性；它是空串、只有空白或不是字符串时信封不合法。
- 规范属性之外的顶层成员是扩展属性，名字要合上表的规则。

不合这些的信封是 `MESSAGING_VALIDATION_002`，按无法解码的消息处理：竞争订阅原样进死信，广播订阅丢弃。自己写结构化 JSON 或 `ce-time` 头的发送方用带偏移的写法：JavaScript 的 `Date.prototype.toISOString()`、Go 的 `time.RFC3339Nano`、Java 的 `Instant.toString()`、.NET 带偏移的 `ToString("O")` 都合文法。

`Encode` 写完之后自己再过一遍读取的检查，写不出读得回来的文档时抛出携带 `MESSAGING_VALIDATION_002` 的 `FrameworkException`，发布的调用方当场得到：JSON 数据里有重复的成员或孤立的代理项转义、数据嵌套得让文档超过 64 层、JSON 数据的字符串里有不合法的 UTF-8 字节。规范属性（`id`、`source`、`type`、`subject`、`dataschema`、`datacontenttype`）与扩展属性的字符串值里有孤立的代理项时，`Encode` 在写出之前抛出同一个异常，消息带属性名，不写成 U+FFFD。内存代理不经线上编码，这类数据在它上面照样能发，换成别的代理或接上发件箱时在发布处抛出。
:::

## 发布消息

应用经 `IMessagePublisher` 发布。它是作用域服务：缺省是 `DirectPublisher`，直接交给代理；装配了发件箱时换成 `OutboxPublisher`，见[领域事件与发件箱](/messaging/domain-events)。

| 方法 | 结果 |
| --- | --- |
| `PublishAsync(topic, envelope, cancellationToken)` | `Result` |
| `PublishManyAsync(topic, envelopes, cancellationToken)` | 与入参等长、顺序一致的 `IReadOnlyList<Result>`；单条是它的特例 |

批量发布的行为：

- 同一主题内保持入参顺序，空集合不触代理，重复的 `Id` 照发（去重是消费端的事）。
- 主题不合法时每一项都是 `MESSAGING_VALIDATION_001`。
- 内存代理容量不足时整批返回 `MESSAGING_UNAVAILABLE_002`，不写入半批。
- 代理不可达时整批抛出携带 `MESSAGING_UNAVAILABLE_001` 的 `FrameworkException`。

发布到没人订阅的主题照常成功：内存代理、RabbitMQ 与 Redis 丢弃消息并记 Debug 日志，Kafka 的消息进主题、按保留期清理。调度、工作流等框架事件发到应用不一定订阅的主题，这是常态。

在调用内发布时（操作、消息处理器、作业里），发布者先从当前调用（`IInvocationAccessor`）给每个信封补上缺失的扩展：`traceparent` 取当前 Activity 或调用的追踪 ID、父跨度与采样标志，`xihantenant` 取安全上下文的租户，`xihanprincipal` 取已认证主体的 ID，`xihancorrelation` 与 `xihanlocale` 取同名 Baggage。信封上已有的扩展保持不变，要换成别的值就自己 `WithExtension`。不在调用内（单例的后台循环、自己建的作用域）发布时不补：在单例的后台服务里发布先 `CreateAsyncScope()` 再取发布者，要带租户就自己写 `xihantenant`。

## 订阅与处理

处理器实现 `IMessageHandler`，用 `AddMessageHandler<THandler>(topic)` 订阅，处理器注册为作用域服务，每条消息在新作用域里解析。`HandleAsync(delivery, context)` 不另收取消令牌：取消与截止时间在 `context.CancellationToken` 上，与操作的处理器一样，把它传给每一个下游调用。

`MessageDelivery` 带这次投递的四样东西：

| 属性 | 说明 |
| --- | --- |
| `Topic` | 主题 |
| `Envelope` | 信封 |
| `Attempt` | 第几次尝试，从 1 起 |
| `Mode` | 订阅方式，`Competing` 或 `Broadcast` |

`MessageDispatcher` 为每条消息开新的作用域，用信封的扩展属性构造调用上下文（四个 `xihan*` 扩展进 Baggage，`traceparent` 给出追踪 ID、父跨度与采样标志，调用来源的协议是 `InvocationProtocols.Messaging`、目标是主题），然后经执行管道的全部阶段，按订阅顺序依次执行该主题、与投递同一订阅方式的处理器，第一个失败即为调用结果。

所以：

- 装配了多租户的 Provider 时 `context.GetSecurity().Tenant` 是信封带来的租户，仓储自动按租户过滤，见[租户解析与隔离](/multi-tenancy/resolution)。
- Transaction 阶段开着工作单元，处理器里的写入与发布的消息随它提交或回滚。
- 消息没有凭据，Authenticate 阶段得到的是匿名主体；派发不写幂等键，Idempotency 阶段直接放行。
- 代理在应用进入服务状态之前不派发。中间件里可以用 `MessageDispatcher.FindDelivery(context)` 取当前投递。

分角色部署时，只有承担 `worker` 角色的节点消费消息：`XiHan:Hosting:Roles` 里没有 `worker` 的节点照常连接代理、发布消息，但不把订阅交给代理；装配了发件箱时投递循环照常运行，它是发布的后半段；不写这一节就是全部角色，见[按节点角色启动](/startup/lifecycle#按节点角色启动)。

## 订阅方式

订阅登记带订阅方式 `SubscriptionMode`：

> 图：竞争订阅的一条消息只交给订阅了主题的一个实例，广播订阅交给每个在线实例各一份

| 方式 | 谁收到 | 失败到上限 | 适合 |
| --- | --- | --- | --- |
| `Competing`（缺省） | 订阅了这个主题的实例里只有一个收到 | 进死信 | 业务事件、领域事件、只该处理一次的工作 |
| `Broadcast` | 每个在线实例各收到一份 | 丢弃并记 Warning 日志 | 断开本实例上的连接、清本地缓存这类每个节点都要做的事 |

```csharp
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Handlers;

// 竞争（缺省）：每条消息只有一个实例的处理器执行
context.Services.AddMessageHandler<OrderPlacedHandler>("orders");

// 广播：每个实例都执行，各自断开连在自己身上的会话连接
context.Services.AddMessageHandler<SessionRevokedHandler>("sessions.revoked", SubscriptionMode.Broadcast);
```

同一主题可以两种方式都订阅：订阅表按（主题，方式）分组，代理各消费一份。一条消息到达一个实例的竞争订阅与广播订阅是两次独立的投递，各自计尝试次数、各自重试，派发器只执行与投递同一方式的处理器。

广播的语义边界：

- 尽力而为：只有订阅时在线、与代理连着的实例收到；不在线、重启中、断开期间发布的消息收不到，上线后也不回放历史，Kafka 的重放也只投给竞争订阅。要不丢就用竞争订阅。
- 没有死信也不共享去重：在本实例内按 `MaxAttempts` 重试，到上限或无法解码时丢弃并记 Warning 日志；代理重投时同一实例可能收到重复的投递。

各 Provider 用实例标识 `MessagingInstance.Id` 区分广播订阅，标识的配置与唯一性要求见[队列与流](/messaging/streams#实例标识)。

## 重试与死信

处理器返回失败或抛出异常都算一次失败的投递。代理重试到 `XiHan:Messaging:MaxAttempts`（缺省 3，含首次），竞争订阅仍失败就进死信，广播订阅丢弃并记日志。**重试之间不等待**：内存代理与 RabbitMQ 把失败的消息以下一次尝试号重新排到队尾，Kafka 与 Redis 在原位立即重试。

> 图：代理收到一条消息先解码，再经 MessageDeliveryAttempt 派发一次，按得出的了结方式确认、重投、进死信、丢弃或留给代理

一次投递的了结方式（`DeliveryDisposition`）：

| 了结 | 什么时候 | 代理做什么 |
| --- | --- | --- |
| `Complete` | 处理器全部成功 | 确认 |
| `Retry` | 失败，尝试号小于 `MaxAttempts` | 以下一次尝试号重新投递 |
| `DeadLetter` | 竞争订阅用完尝试次数，或消息无法解码 | 写进死信（无法解码的原样写入字节），确认了死信才了结原消息 |
| `Discard` | 广播订阅用完尝试次数，或消息无法解码 | 了结原消息，记 Warning |
| `Abandon` | 投递被应用停止打断 | 不了结、不计尝试、不进死信，留给代理在下次启动或由别的实例重新投递 |

应用开始排空的那一刻正要派发的投递同样不计：管道以 `KERNEL_HOSTING_004` 拒绝这次派发、处理器没有执行，投递回到等待，应用再进入服务状态时以原尝试号重新派发，停止信号到来即放弃。处理器自己返回的 `KERNEL_HOSTING_004` 失败照常算一次失败。处理器自己的超时（令牌没有取消时抛出的 `OperationCanceledException`）也是一次失败。

各 Provider 的死信在哪里：内存代理是每个主题的有界列表 `DeadLetters(topic)`，RabbitMQ 是死信队列，Kafka 是死信主题，Redis 是死信流，都以主题名加 `DeadLetterSuffix` 命名，细节见[队列与流](/messaging/streams)。

::: warning 处理器必须能承受重复投递
投递是至少一次：重试、重放、代理重投与发件箱的崩溃恢复都会让同一条消息再到达处理器。派发不经过幂等键，去重由处理器自理：按信封的 `Id` + `Source` 记录已处理的消息，或把处理逻辑写成天然幂等的（按主键 upsert、状态机转移）。
:::

## 配置

各 Provider 共用的三个键：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Messaging:MaxAttempts` | 正整数 | 3 | 一条消息最多投递次数（含首次） |
| `XiHan:Messaging:DeadLetterSuffix` | 字符串 | `.dlq` | 死信队列、主题或流的名字后缀 |
| `XiHan:Messaging:InstanceId` | 字符串 | 每次启动生成 | 本实例在代理上的标识，广播订阅用它，见[实例标识](/messaging/streams#实例标识) |

```json
{ "XiHan": { "Messaging": { "MaxAttempts": 5 } } }
```

数据模式表 `XiHan:Messaging:DataSchemas` 见[领域事件与发件箱](/messaging/domain-events#事件到信封的映射)，发件箱的 `XiHan:Messaging:Outbox:*` 与全部键的取值范围见 [Messaging.Abstractions](/packages/messaging-abstractions#配置)，各 Provider 自己的配置节见各包页。

## 健康项与错误码

| 健康项 | 来源 | Degraded 的条件 |
| --- | --- | --- |
| `messaging.inmemory.capacity` | `Messaging.InMemory` | 任一主题的队列排满（`MESSAGING_UNAVAILABLE_002`） |
| `messaging.rabbitmq.connection`、`messaging.kafka.connection`、`messaging.redis.connection` | 三个显式 Provider | 连不上代理，见[队列与流](/messaging/streams#健康项) |
| `messaging.outbox.backlog` | `OutboxFeature` | 发件箱积压或有死信，见[积压、死信与重投](/messaging/domain-events#积压、死信与重投) |

常见错误码：

| 错误码 | 含义 |
| --- | --- |
| `MESSAGING_VALIDATION_001` | 主题不合法，发布者逐项返回 |
| `MESSAGING_VALIDATION_002` | 信封不合法或无法解码 |
| `MESSAGING_UNAVAILABLE_001` | 代理不可达或操作失败 |
| `MESSAGING_UNAVAILABLE_002` | 内存代理的主题队列已满 |
| `MESSAGING_UNEXPECTED_001` | 处理器抛出未处理异常，记为一次失败的投递 |

全部错误码见 [Messaging.Abstractions](/packages/messaging-abstractions#错误码)。

## 大型项目建议

**幂等消费**。把「这条消息处理过没有」落在与业务写入同一个事务里：处理器在工作单元里先查一张已处理表（键是 `Source` + `Id`），处理过就直接返回成功，没处理过就做业务写入并记一行，两者随 Transaction 阶段一起提交。能写成条件更新（「只把待支付的订单改成已取消」）或按主键 upsert 的，就不必另建表。

**毒消息**。处理器对永久性错误（数据不合法、引用的对象不存在）不要指望重试：要么记日志后返回成功了结它，要么返回失败让它尽快用完次数进死信，再由运维排查。重试之间不等待，下游暂时不可用时连续几次失败很快就耗尽次数；需要退避的，返回成功并用[延迟投递](/messaging/delayed)排一条稍后的消息，自己决定间隔与次数。Kafka 与 Redis 在原位重试，一条消息重试期间同分区（同一个消费循环）后面的消息都在等。

**消费者扩缩**。每个订阅（主题加方式）在一个实例里是一个消费循环，串行执行处理器。吞吐不够时加实例：竞争订阅在实例之间分摊；Kafka 上一个消费组里同时干活的实例数不超过主题的分区数；RabbitMQ 每个消费者预取 `PrefetchCount` 条；Redis 每次取 `BatchSize` 条。把慢的处理器拆到单独的主题，不让它拖住同一个循环里别的消息。

**主题设计**。主题名表达「哪类事件流」，CloudEvents `type` 表达「具体发生了什么」：一个聚合的事件发到同一个主题（`orders`），类型区分 `orders.placed`、`orders.canceled`，订阅方按 `Type` 分支；需要独立扩缩或独立保留期的事件才拆主题。主题名进了队列、主题与流的名字，定下来之后改名要两边一起迁，事先约定 `<领域>.<事件流>` 这类命名。同一个代理被几个应用共用时，用 Provider 的前缀（`QueuePrefix`、`TopicPrefix`、`KeyPrefix`）隔开。

**监控积压**。消息子系统本身不出积压指标，每次处理是一次内核调用，计入 `xihan.invocations` 与 `xihan.invocation.duration`（标签 `xihan.outcome`），见[日志与可观测性](/common/observability)。积压用代理自己的工具看：RabbitMQ 的队列深度、Kafka 消费组的延迟（lag）、Redis 的 `XPENDING` 与 `XLEN`；死信队列、主题或流有了内容就告警。装配了发件箱的，健康项 `messaging.outbox.backlog` 直接报告积压与死信。

## 扩展与二次开发

- **管道中间件**：在中间件里用 `MessageDispatcher.FindDelivery(context)` 区分消息投递与普通请求，给消息调用加日志、指标或限流，示例见 [Messaging.Abstractions](/packages/messaging-abstractions#使用示例)。
- **自定义序列化**：信封的数据就是字节，序列化由应用决定。用 JSON 以外的格式（如 Protobuf）时设好 `DataContentType`，线上编码会把它放进 `data_base64`，处理器按 `DataContentType` 解码。框架构造的信封（领域事件、调度、工作流）用源生成的 JSON。
- **自定义路由**：主题在发布时选；分区键写在 `xihankey`；Provider 的前缀决定主题映射到代理上的名字。外部系统经 HTTP 推来的 CloudEvent 按 `XiHan:Protocols:CloudEvents:Topics:<事件类型>` 映射到主题，见 [CloudEvents](/protocols/cloudevents)。
- **写消息 Provider**：实现 `IMessageBroker`，复用 `MessagingRegistration` 与 `MessagingRuntime`，用 `MessageDeliveryAttempt` 得出每次投递的了结方式，再跑 `Messaging.Conformance` 的一致性套件，要点见 [Messaging.Abstractions](/packages/messaging-abstractions#扩展与二次开发)，通用做法见[写 Provider](/extending/provider) 与[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 发布成功了，处理器却没收到

依次查：主题名是否一致（大小写、点号）；订阅方所在的节点有没有 `worker` 角色；应用是否已进入服务状态（启动之前不派发）；RabbitMQ 与 Redis 上订阅方是否启动过一次（队列、流由订阅方建，之前发布的按「没有订阅者」丢弃）；发布方与订阅方的前缀配置是否相同。打开代理类别的 Debug 日志能看到「没有订阅者、已丢弃」的记录。

### 同一条消息被处理了两次

这是至少一次投递的正常现象：重试、代理重投、Redis 的回收、Kafka 的重放、发件箱的崩溃恢复都会带来重复。按 `Id` + `Source` 去重，或把处理写成幂等的，见[大型项目建议](#大型项目建议)。

### 在后台服务里发布，处理器拿不到租户

不在调用内发布时发布者不补扩展。在后台服务里先 `CreateAsyncScope()` 取发布者，再用 `envelope.WithExtension(EnvelopeExtensions.Tenant, tenantId)` 自己带上租户；或者把这段逻辑写成[作业](/scheduling/jobs)，作业的调用里发布照常补齐。

### 下游还没恢复，三次重试就用完了

重试之间不等待。调大 `MaxAttempts` 只能多试几次；要按间隔退避，处理器在失败时返回成功，并用 `IMessageScheduler` 排一条带尝试次数的消息到稍后，见[延迟投递](/messaging/delayed)。

### 能不能等处理器做完再返回

不能，发布成功只表示代理收下了。调用方需要结果时写成[操作](/web/operations)直接调用；需要在事件处理之后通知调用方的，让处理器再发一条消息或回调。

## 延伸阅读

- [领域事件与发件箱](/messaging/domain-events)：让聚合里的事件随事务一起发出
- [延迟投递](/messaging/delayed)、[队列与流](/messaging/streams)
- 包参考：[Messaging.Abstractions](/packages/messaging-abstractions)、[Messaging.InMemory](/packages/messaging-inmemory)、[Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.Kafka](/packages/messaging-kafka)、[Messaging.Redis](/packages/messaging-redis)
- [调用上下文](/startup/invocation-context)、[日志与可观测性](/common/observability)、[CloudEvents 协议](/protocols/cloudevents)
- [CloudEvents 官网](https://cloudevents.io/)：规范全文与各语言 SDK 从这里进入
- 维基百科：[消息队列](https://zh.wikipedia.org/wiki/消息队列)、[发布/订阅](https://zh.wikipedia.org/wiki/发布/订阅)
