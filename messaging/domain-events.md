来源：https://framework.docs.xihanfun.com/messaging/domain-events

# 领域事件与发件箱

这一页讲聚合里记录的领域事件怎样变成消息，以及事务性发件箱 `OutboxFeature` 怎样让「写业务数据」与「发消息」落进同一个事务。读完你能让下单这样的操作不写任何发布代码就发出 `orders.placed` 事件，并保证事件只随成功提交的写入发出；还能看懂发件箱的积压、死信，把死信重投出去。前置知识是[领域模型](/persistence/domain)、[工作单元与事务](/persistence/unit-of-work)与[发布与订阅](/messaging/pubsub)。

## 概念

操作里先写数据库再发消息，看上去只是两行代码，却藏着**双写问题**：写库成功、发消息失败，下游永远不知道这笔订单；发消息成功、随后提交失败，下游收到了一个并不存在的订单。把发布代码塞进每个操作还让领域逻辑与传输细节纠缠在一起。数据库与消息代理之间做分布式事务（两阶段提交）既重又不是每个代理都支持，常见的解法是事务性发件箱：消息先作为一行数据与业务写入一起提交，再由后台把行发出去。领域事件与事件驱动的通用概念见[事件驱动](/concepts/event-driven)，这里讲框架的做法：

- 聚合只负责记录「发生了什么」（领域事件），不知道消息、主题与代理。
- 特性在装配时用 `AddDomainEvent` 声明事件到主题与 CloudEvents `type` 的映射。
- Transaction 阶段在处理器成功之后、提交之前统一派发。
- 装配发件箱后，派发变成向发件箱表写行，与业务写入在同一个事务里提交或回滚；后台的投递循环再把行发到代理。

| 术语 | 说明 |
| --- | --- |
| `IDomainEvent` | 领域事件接口，只有 `OccurredAt`；事件通常写成 `record` |
| `IHasDomainEvents` / `DomainEventBuffer` | 聚合经 `DomainEvents` 暴露待派发的事件、`ClearDomainEvents()` 清空；`DomainEventBuffer` 是现成的缓冲，缺省最多 256 条，再记抛 `InvalidOperationException` |
| `AddDomainEvent<TEvent>(topic, type, info, subject)` | 登记一种事件的主题、CloudEvents `type`、源生成的 `JsonTypeInfo<TEvent>` 与可选的 `subject` 选择器；首次调用时注册 `IDomainEventDispatcher` |
| `IDomainEventDispatcher` | 持久化定义的派发契约，消息子系统实现它（作用域服务） |
| Transaction 阶段 | `UnitOfWorkMiddleware` 在处理器成功后、提交前，把工作单元登记的、带未派发事件的聚合连同工作单元的租户交给派发器 |
| `OutboxFeature` | 事务性发件箱：`IMessagePublisher` 换成 `OutboxPublisher`，后台 `OutboxDispatcher` 轮询 `OutboxMessage` 表投递 |

事件的数据用源生成的 JSON 序列化，不走反射、兼容 Native AOT，事件类型要写进 `[JsonSerializable]` 上下文，见[JSON 序列化与 Native AOT](/common/serialization)。

> 图：订单与发件箱行在同一个事务里提交；提交之后投递循环按轮把到期的行发到代理并写回结果，死信排除原因后经 OutboxDeadLetters 置回待投递

### 要不要装发件箱

| 装配 | 事件的去向 | 与业务写入的关系 | 适合 |
| --- | --- | --- | --- |
| `OutboxFeature` | 写进发件箱表，与业务写入同一事务；提交后由投递循环发到代理 | 一起提交、一起回滚 | 生产环境；下游依赖事件做账、发货这类不能丢也不能凭空多出的事 |
| 不装 | 提交前直接发布到代理 | 发布失败回滚业务写入；发布成功而随后提交失败时，事件已经发出 | 开发、单进程测试；事件只用于刷新缓存这类丢了也无妨的事 |

选择建议：上了多实例、接了 RabbitMQ / Kafka / Redis 的部署都装发件箱。它的代价是多一张表、事件晚一个轮询间隔（缺省 1 秒）到达，以及投递循环对数据库的轮询。

## 快速开始

下面的代码精简自 `framework/samples/SimpleApp`，放在[第一个应用](/getting-started/first-app)的 `HelloXiHan` 项目里（生成器产出的 `AddGeneratedOperations`、`AddGeneratedRepositories` 在项目的根命名空间下）：订单聚合在 `Place` 里记一条 `OrderPlaced`；`OrdersFeature` 登记事件映射与处理器；下单操作只写仓储；`Program.cs` 装配发件箱。

```csharp
// Order.cs
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Events;

namespace HelloXiHan;

public sealed record OrderPlaced(Guid OrderId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed class Order : IAggregateRoot<Guid>, IMultiTenant, IHasCreationTime
{
    // 待发布的领域事件缓冲：仓储写入成功后登记到工作单元，提交前交给派发器，发布成功后清空
    private readonly DomainEventBuffer _events = new();

    public Guid Id { get; init; }
    public string TenantId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Amount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public IReadOnlyList<IDomainEvent> DomainEvents => _events.Items;

    // 下单：记录一条 OrderPlaced，事件随订单写入一起在工作单元内发布
    public void Place(DateTimeOffset now) => _events.Add(new OrderPlaced(Id, now));

    public void ClearDomainEvents() => _events.Clear();
}
```

```csharp
// OrdersFeature.cs
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace HelloXiHan;

public sealed record PlaceOrderRequest(string Name, int Amount);

public sealed record OrderResponse(Guid Id, string Name, int Amount, DateTimeOffset CreatedAt);

[JsonSerializable(typeof(OrderPlaced))]
[JsonSerializable(typeof(PlaceOrderRequest))]
[JsonSerializable(typeof(OrderResponse))]
internal sealed partial class SampleJsonContext : JsonSerializerContext;

public sealed class OrderPlacedHandler(ILogger<OrderPlacedHandler> logger) : IMessageHandler
{
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        logger.LogInformation("Received {Type} for {Subject}.", delivery.Envelope.Type, delivery.Envelope.Subject);
        return ValueTask.FromResult(Result.Success());
    }
}

public sealed class OrdersFeature : IFeature
{
    public const string Topic = "orders";

    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.acme.orders",
        Package = "Acme.Orders",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(PersistenceCapabilities.Relational, PersistenceCapabilities.Version),
            new CapabilityRequirement(MessagingCapabilities.Queue, MessagingCapabilities.Version),
        ],
        Entry = typeof(OrdersFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        // 仓储登记由 Persistence.Generators 从实体类生成
        context.Services.AddGeneratedRepositories();
        // 聚合记录的 OrderPlaced 在工作单元提交前发到 orders 主题（类型 orders.placed，subject 是订单）
        context.Services.AddDomainEvent<OrderPlaced>(Topic, "orders.placed", SampleJsonContext.Default.OrderPlaced, static placed => $"order/{placed.OrderId:N}");
        context.Services.AddMessageHandler<OrderPlacedHandler>(Topic);
        // 操作登记由 Kernel.Generators 从 [Operation] 生成
        context.AddGeneratedOperations();
    }
}
```

```csharp
// CreateOrder.cs
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace HelloXiHan;

[Operation(Id, Stability = Stability.Experimental, Expose = Expose.Http)]
public sealed class CreateOrder(IRepository<Order, Guid> orders, IIdGenerator<Guid> ids, TimeProvider clock) : IOperation<PlaceOrderRequest, OrderResponse>
{
    public const string Id = "orders.create";

    public async ValueTask<Result<OrderResponse>> HandleAsync(PlaceOrderRequest request, InvocationContext context)
    {
        var order = new Order { Id = ids.NewId(), Name = request.Name, Amount = request.Amount };
        order.Place(clock.GetUtcNow());

        // 仓储把订单登记到工作单元，订单上的 OrderPlaced 在提交前由 Transaction 阶段派发；这里不发布任何消息
        var added = await orders.AddAsync(order, context.CancellationToken);
        return added.IsFailure ? added.Error! : new OrderResponse(order.Id, order.Name, order.Amount, order.CreatedAt);
    }
}
```

`Program.cs` 接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的那份上，`AddXiHan` 里把 `GreetingsFeature` 换成发件箱与 `OrdersFeature`，其余（`UseXiHan`、`MapXiHanOperations`）不变：

```csharp
using XiHan.Framework.Messaging.Abstractions.Outbox;

// 发件箱不在任何组合包里，按需装配；它需要 messaging.queue 与 persistence.relational，Standard 都有
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<OutboxFeature>()
    .UseFeature<OrdersFeature>());
```

```json
{ "XiHan": { "Messaging": { "Outbox": { "PollIntervalSeconds": 0.5, "BatchSize": 100 } } } }
```

```bash
curl -i -X POST http://localhost:5000/orders -H "Content-Type: application/json" -d '{"name":"Keyboard","amount":2}'
```

响应是 `201 Created`。订单写入与一行 `OutboxMessage` 在同一个事务里提交；最多半秒后 `OutboxDispatcher` 把这行发到 `orders` 主题，日志里出现 `Received orders.placed for order/<订单 ID>.`。把 `UseFeature<OutboxFeature>()` 去掉，事件改为在提交前直接发给代理，处理器几乎立刻收到，但事件与写入不再是原子的。示例应用里的请求类型还带 DataAnnotations 校验、操作还声明了权限码，这里为聚焦事件省去了；操作契约见[操作契约](/web/operations)，聚合与仓储见[领域模型](/persistence/domain)与[仓储读写](/persistence/repositories)。

## 事件到信封的映射

派发器把每个事件映射成一个信封：

| 信封属性 | 取值 |
| --- | --- |
| `Id` | 新的 UUID v7（`N` 格式，由 `IIdGenerator<Guid>` 生成） |
| `Source` | `/<topic>` |
| `Type` | 登记的类型 |
| `Subject` | 选择器的结果；没有选择器或选择器返回 `null` 时省略。信封不收空串，选择器返回 `""` 时派发抛 `ArgumentException`，没有对象时返回 `null` |
| `Time` | `IDomainEvent.OccurredAt` |
| `Data` | 用登记的 `JsonTypeInfo` 序列化的事件 |
| `DataSchema` | 应用为这个 `Type` 登记了数据模式时带上，没登记的省略 |
| `xihantenant` | 工作单元有租户时带上 |
| 其余扩展 | `traceparent`、`xihanprincipal`、`xihancorrelation`、`xihanlocale` 由发布者从当前调用补齐 |

同一主题的事件一次 `PublishManyAsync`，主题按首次出现的顺序；任一项失败即派发失败，工作单元回滚，聚合的缓冲保留；全部成功后清空每个聚合的缓冲，再提交。

| 情况 | 结果 |
| --- | --- |
| 事件类型没有登记 | 调用以 `MESSAGING_VALIDATION_003` 结束并回滚，一条也不发 |
| 同一事件类型登记两次，或登记表满（10000 种） | 装配时抛 `FrameworkException`（`MESSAGING_VALIDATION_004`） |
| 有事件但没有任何 `AddDomainEvent`（没有派发器） | 调用以 `PERSISTENCE_VALIDATION_003` 结束并回滚 |

### 数据模式

数据模式按 CloudEvents `type` 登记，领域事件、调度与工作流发布的信封共用这张表（`MessageDataSchemas`，Preview）：

```csharp
context.Services.AddMessageDataSchema("orders.placed", "https://schemas.example.com/orders/placed.json");
```

部署时只改配置也能登记：配置节 `XiHan:Messaging:DataSchemas` 是数组，每项 `Type` 与 `DataSchema`（`MessagingOptions.DataSchemas`），由消息 Provider 的特性装配时登记进同一张表。`type` 不进键名，带点号也写得进环境变量：

::: code-group

```json [appsettings.json]
{ "XiHan": { "Messaging": { "DataSchemas": [ { "Type": "orders.placed", "DataSchema": "https://schemas.example.com/orders/placed.json" } ] } } }
```

```bash [环境变量]
XiHan__Messaging__DataSchemas__0__Type=orders.placed
XiHan__Messaging__DataSchemas__0__DataSchema=https://schemas.example.com/orders/placed.json
```

:::

规则：

- `type` 与数据模式都不能为空、只有空白或有孤立的代理项，数据模式不核对 URI 语法。
- 同一个 `type` 再登记同一个值只记一次，另一个值抛 `ArgumentException`；配置与代码登记了同一个 `type` 而值不同时装配失败，不论谁先登记，配置不会悄悄顶掉代码里的登记。
- 最多 10000 个 `type`（配置的与代码的合计），满了再登记新的抛 `InvalidOperationException`。
- 配置项缺 `Type` 或 `DataSchema`、为空或有孤立的代理项时启动失败，消息带配置键。
- 表只作用于框架自己构造的信封；应用自己构造的信封照自己写的 `DataSchema` 发。

## 事务性发件箱

`OutboxFeature` 在 `Messaging.Abstractions` 包里（清单 ID `xihan.messaging.outbox`），依赖 `messaging.queue@1` 与 `persistence.relational@1`，不在任何组合包里。装配后：

- `IMessagePublisher` 被替换成 `OutboxPublisher`；Provider 提供延迟投递时 `IMessageScheduler` 被替换成 `OutboxScheduler`，见[延迟投递](/messaging/delayed#工作单元与发件箱)。
- 有活动工作单元时（操作与消息处理器的 Transaction 阶段都开着），发布写成 `OutboxMessage` 行：主题、补齐扩展后的 CloudEvents 结构化 JSON、创建时间，`NextAttemptAt` 等于创建时间。批量发布用仓储的 `AddRangeAsync` 一次写入，随业务事务提交或回滚。
- 没有活动工作单元时直接发布到代理。

后台的 `OutboxDispatcher` 每隔 `PollInterval` 跑一轮，每轮在每个库上一个工作单元：

1. 按创建时间取最多 `BatchSize` 条到期的消息：未投递、未进死信、`NextAttemptAt` 为空或已到。
2. 首次投递的按主题分组，各一次 `PublishManyAsync`；重试的（`Attempts` 不为 0）逐条各一次。代理整批抛出时分不出是哪一条，单独重试让「让整批失败的那条」只拖累它自己。
3. 把结果一次批量写回行上，再删掉超过保留期的已投递行（每轮最多 `BatchSize` 行）。工作单元只覆盖发件箱行，代理不在事务里。
4. 存储失败（读不出、写不回、提交失败）让这个库的本轮回滚，记日志后继续下一轮，只有停止才退出循环。

每条发布过的消息计一次尝试（`Attempts`），结果写回行上：

| 结果 | 行的变化 |
| --- | --- |
| 发布成功 | 记 `DispatchedAt`，清掉 `LastError`；`DispatchedRetentionSeconds` 为 0 时当场删除 |
| 发布失败，次数未用尽 | 记 `LastError`，`NextAttemptAt` 推后 `min(RetryDelay × 2^(Attempts − 1), MaxRetryDelay)`：翻倍到上限之后一直是上限 |
| 发布失败，次数达到 `MaxAttempts` | 记 `DeadLetteredAt` 进死信，日志 Error 级别 |
| 载荷无法解码 | 直接进死信（重试也解不开），`LastError` 是 `MESSAGING_VALIDATION_002` |
| 代理抛出（不可达，或某条消息让整批失败） | 这次调用里的每条按「发布失败」处理，`LastError` 是 `MESSAGING_UNAVAILABLE_001`，记一条 Warning；本轮停止发布，余下的不计尝试、留到下一轮 |
| 宿主停止（调用方取消） | 本轮回滚，不计尝试、不进死信，本轮已发出的下一轮重发 |

> 图：发件箱的一行从待投递出发：成功即已投递、过保留期删除；失败按退避回到待投递，用尽次数或解不开进死信，重投后再回到待投递

退避中与死信的消息不占批次，几条永久失败的消息不会挡住后面的消息。代理不可达时一轮只有一次调用抛出，积压的消息累计尝试比逐条失败慢；缺省参数下一条消息要连续失败约 20 分钟才进死信，代理短暂拒收不会把消息成批送进死信。要更长的停机容忍度，调大 `MaxAttempts` 或 `MaxRetryDelaySeconds`（如 15 次、3600 秒约 5.4 小时）。

投递循环在每个节点上运行，不看节点角色：它是发布的后半段，不消费任何主题，没有 `worker` 角色的节点同样把自己写进发件箱的消息发出去。

投递是至少一次：一轮发布之后、提交之前崩溃，下一轮会重发。死信留在表里不再投递，供排查；死信行不自动删除，由应用按 `DeadLetteredAt` 清理，或在排除原因后重投。处理器侧的死信（代理的死信队列、主题或流）由代理管理，见[队列与流](/messaging/streams)。

## 积压、死信与重投

`OutboxFeature` 带一条健康项 `messaging.outbox.backlog`，经健康端点（见[生命周期与健康](/startup/lifecycle)）看得到发件箱此刻的积压与死信：

- 每 `HealthProbeIntervalSeconds`（缺省 15 秒）在默认库与每个分片库上各开一个只读工作单元，数一遍、各库相加。
- 条目的数据：未投递的行数 `pending`（经延迟投递排在以后、还没到期的行不算，失败退避中的算）、最老一条等了多久 `oldestPendingSeconds`（排期的行从最早投递时刻起算）、死信行数 `deadLettered`、数过的库数 `databases`。
- 未投递的行数超过 `HealthMaxPending`（缺省 1000）或最老一条等过 `HealthMaxPendingAgeSeconds`（缺省 300）时以积压降级（`MESSAGING_UNAVAILABLE_004`）；死信行数超过 `HealthMaxDeadLettered`（缺省 0，有死信就降级）时以死信降级（`MESSAGING_UNAVAILABLE_005`）；都超过时报告积压，恰好等于阈值不算。
- 任何一个库读不出（连不上、没有发件箱表、探测超时）时条目以 `KERNEL_UNAVAILABLE_005` 降级，不报告不完整的数字。
- 条目降级时应用报告 Degraded，照常接收调用，就绪探针不受影响。

缺省阈值下发件箱表里只要有死信，条目就是 Degraded：重投或删除死信，或者调大 `HealthMaxDeadLettered`。用 SqlSugar 加租户分片时把 `IncludeShards` 设为 `false`，否则默认库的行按库数重复计数。

死信的原因排除之后（代理恢复、主题建好），用 `OutboxDeadLetters` 批量重投。它由 `OutboxFeature` 登记为单例，自己在每个库上开工作单元，不必在调用里：

```csharp
using XiHan.Framework.Messaging.Abstractions.Outbox;
using XiHan.Framework.Primitives;

public sealed class OutboxMaintenance(OutboxDeadLetters deadLetters)
{
    // 逐项结果与入参同序：成功、MESSAGING_NOTFOUND_001（没有这一行）或 MESSAGING_CONFLICT_001（不在死信里）
    public ValueTask<IReadOnlyList<Result>> RedriveAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        => deadLetters.RedriveManyAsync(ids, cancellationToken);
}
```

要重投的标识是 `OutboxMessage.Id`，在操作里用 `IRepository<OutboxMessage, Guid>` 按 `DeadLetteredAt` 不为空查出。重投的行 `DeadLetteredAt` 置空、`NextAttemptAt` 设为现在、`Attempts` 归零，由投递循环在下一轮与首次投递的消息一样按主题成批发出；`LastError` 留到下一次投递的结果覆盖它。不在死信里的行（待投递、退避中或已投递）不改动。重复的标识看见前一次的效果，空集合不触存储。某个库的存储失败不挡其他库，还有标识没有着落时才抛出（多个库失败抛 `AggregateException`）；已经在别的库里重投的行保持已重投，重试时它们是 `MESSAGING_CONFLICT_001`。

## 发件箱表

`OutboxMessage` 是普通实体：

| 列 | 说明 |
| --- | --- |
| `Id` | `Guid` 主键 |
| `Topic` | 主题，长 128 |
| `Payload` | CloudEvents 结构化 JSON 的 UTF-8 字节，二进制列 |
| `CreatedAt` | 写入时间 |
| `NextAttemptAt` | 下一次可投递的时刻；为空视为到期 |
| `NotBefore` | 排期消息的最早投递时刻；立即发布的为空 |
| `DispatchedAt` | 投递成功的时刻 |
| `DeadLetteredAt` | 进死信的时刻；为空视为未进死信 |
| `Attempts` | 已尝试次数 |
| `LastError` | 最后一次失败的原因，长文本 |

实体上的 `[EntityIndex]` 声明了索引 `(DispatchedAt, DeadLetteredAt, NextAttemptAt, CreatedAt)`：取到期消息在前三列上取范围，还没到期的排期行不被扫过，保留期清理共用它。用 EF Core 时 `OutboxMessage` 要像其他实体一样进应用 `DbContext` 的模型（`modelBuilder.Entity<OutboxMessage>()`），之后调用 `ApplyPersistenceConventions(Database)` 即得到索引，见 [EF Core Provider](/persistence/entity-framework-core) 与[建表约定与索引](/persistence/schema)。

租户分库时，发件箱行与业务写入同一个事务，落在哪个库由持久化 Provider 决定：

- EF Core Provider 在带分片的调用里整个 `DbContext` 连到租户库，发件箱行也在租户库。带分片的调用要发消息，租户库就要建发件箱表；没有建的库每轮投递失败、记日志，不影响别的库。
- SqlSugar Provider 把发件箱这类平台表留在默认库，可以把 `IncludeShards` 设为 `false` 省去多余的查询。

投递循环每轮先投递默认库，再逐个投递分片库（按连接去重，每个库各自一个工作单元），分片库的清单从租户目录读出、每 `ShardRefreshIntervalSeconds` 重读一次。

## 管道外派发

领域事件只由 Transaction 阶段的中间件派发。单例服务、后台循环这些不经管道的代码写入带事件的聚合时，要在提交前自己取出 `unitOfWork.DomainEvents.Pending()` 交给 `IDomainEventDispatcher.DispatchAsync`，否则事件留在聚合的缓冲里不会发出。代码与在管道外开工作单元（`UnitOfWorkScope`）的写法见[工作单元与事务](/persistence/unit-of-work#在管道外开工作单元)。

## 配置

配置节 `XiHan:Messaging:Outbox`，非法值在装配时抛 `ArgumentException`：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `PollIntervalSeconds` | 正数 | 1 | 投递循环的轮询间隔 |
| `BatchSize` | 1 到 1000 的整数 | 100 | 每轮每个库最多投递的条数，也是每轮最多删除的已投递行数 |
| `MaxAttempts` | 正整数 | 10 | 一条消息最多尝试投递的次数（含首次），用尽进死信 |
| `RetryDelaySeconds` | 正数 | 5 | 第一次失败后的重试间隔，之后每失败一次翻倍 |
| `MaxRetryDelaySeconds` | 正数 | 300 | 重试间隔的上限 |
| `DispatchedRetentionSeconds` | 非负数 | 86400 | 投递成功的行保留多久，0 为投递成功即删除 |
| `IncludeShards` | 布尔 | `true` | 装配了租户分片时也投递各分片库里的行 |
| `ShardRefreshIntervalSeconds` | 正数 | 60 | 分片库清单多久从租户目录重读一次 |
| `HealthProbeIntervalSeconds` | 正数 | 15 | 健康项的探测间隔，也是单次探测的超时 |
| `HealthMaxPending` | 非负整数 | 1000 | 未投递的行数超过它时健康项降级 |
| `HealthMaxPendingAgeSeconds` | 正数 | 300 | 最老一条未投递的行等过这么久时健康项降级 |
| `HealthMaxDeadLettered` | 非负整数 | 0 | 死信行数超过它时健康项降级 |

这个节里的 `MaxAttempts` 只管发件箱到代理这一段；处理器那一段的重试次数是 `XiHan:Messaging:MaxAttempts`，两者各自独立。

## 大型项目建议

- **事件设计**：事件是已经发生的事实，用过去时命名（`OrderPlaced`、`orders.placed`），只带下游需要的标识与少量快照数据，不把整个聚合塞进去；数据结构要兼容演进，加字段可以，改名与删字段要发新的 `type`。
- **表的容量**：投递成功的行保留 `DispatchedRetentionSeconds`，量大的系统可以调小或设为 0；死信行不自动删除，定期重投或清理。投递循环每轮每个库最多取 `BatchSize` 条，一轮结束后等 `PollIntervalSeconds` 再开下一轮，缺省下每个库每秒发出不到 100 条；写入速度长期高于它时积压会一直涨，健康项会报出来，这时调大 `BatchSize` 或调小轮询间隔。
- **多节点**：每个节点都运行投递循环，读的是同一张表、不互相加锁，同一行可能被两个节点在同一时刻各发一次。这仍在至少一次的范围内，处理器按 `Id` + `Source` 去重。
- **分库分片**：EF Core 下每个租户库都要建发件箱表；用健康项的 `databases` 核对投递覆盖的库数是否与预期一致。
- **监控**：把 `messaging.outbox.backlog` 接进告警，积压降级说明代理不可达或写入太快，死信降级说明有消息需要人工处理。

## 扩展与二次开发

- `IDomainEventDispatcher` 是持久化定义的端口：不用消息子系统、想把事件交给别的总线时，可以自己实现它并登记为作用域服务（不调用 `AddDomainEvent`）。
- 发件箱只依赖 `persistence.relational@1`：任何通过 `Persistence.Conformance` 的关系型 Provider 都能承载它；`Messaging.Conformance` 的 `OutboxConformance` 在你的持久化 Provider 上验证投递循环的行为，见[一致性套件与门禁](/testing/conformance)。
- 自己的后台任务要随事务发消息时，在管道外开工作单元，经 `IMessagePublisher` 发布即写进发件箱。

## 常见问题

### 事件没有发出去，也没有报错

先看聚合是不是经仓储写入的：只有仓储的新增、更新、删除会把聚合登记到工作单元。再看写入是不是在管道里：后台循环里的写入要自己派发，见[管道外派发](#管道外派发)。装了发件箱的，查发件箱表里这一行的 `DispatchedAt`、`NextAttemptAt` 与 `LastError`。

### 调用以 `MESSAGING_VALIDATION_003` 失败

聚合记了一种没有用 `AddDomainEvent` 登记的事件。每种事件类型都要登记一次，同一类型只能登记一次。

### 健康检查一直是 Degraded

条目的数据说明原因：`deadLettered` 大于阈值是有死信，重投或删除；`pending` 或 `oldestPendingSeconds` 超阈值是积压，查代理是否可达；没有数据而错误码是 `KERNEL_UNAVAILABLE_005` 的，是某个库读不出发件箱表。

### 处理器收到了重复的领域事件

投递循环在发布之后、提交之前崩溃，或者两个节点同时取到同一行，都会让事件再发一次。按信封的 `Id` + `Source` 去重。

## 延伸阅读

- [发布与订阅](/messaging/pubsub)、[延迟投递](/messaging/delayed)、[队列与流](/messaging/streams)
- [领域模型](/persistence/domain)、[工作单元与事务](/persistence/unit-of-work)、[仓储读写](/persistence/repositories)
- 包参考：[Messaging.Abstractions](/packages/messaging-abstractions)、[Domain](/packages/domain)、[Persistence.Abstractions](/packages/persistence-abstractions)
- 维基百科：[领域驱动设计](https://zh.wikipedia.org/wiki/领域驱动设计)、[两阶段提交](https://zh.wikipedia.org/wiki/二阶段提交)
