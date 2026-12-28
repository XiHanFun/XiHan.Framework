来源：https://framework.docs.xihanfun.com/persistence/unit-of-work

# 工作单元与事务

这一页讲 `IUnitOfWork`：它的状态与成员、Transaction 阶段怎样为每次调用开启、提交与回滚、数据库事务为什么延迟到第一次写入、领域事件在提交前怎样派发，以及在管道之外自己开工作单元的写法。读完它，你能判断一次调用里哪些写入会一起提交、失败时会回滚什么，并能在后台任务里正确地读写数据。前置知识是[仓储读写](/persistence/repositories)与[执行管道](/startup/pipeline)。

## 概念

没有工作单元时，每个操作都要自己开事务、决定何时提交、异常时记得回滚，忘了任何一步都会留下半截数据；领域事件发早了事务可能回滚，发晚了又可能丢。框架把事务边界放进管道的 Transaction 阶段：

- 每次调用一个工作单元，处理器只决定成败；
- 提交与回滚由中间件按固定顺序执行，领域事件在提交前派发；
- 数据库事务延迟到第一次写入才开，只读调用不占事务。

工作单元这个模式的一般介绍见[领域驱动设计](/concepts/ddd)；读写分开处理的思路见 [CQRS](/concepts/cqrs)。

> 图：一次写调用的工作单元：开始时不开事务，第一次写入才开；处理器成功返回后先派发领域事件，再提交

工作单元是作用域生命周期：同一个服务作用域里，仓储取到的是同一个 `IUnitOfWork`。它有四个状态，只能向前走一次：

> 图：工作单元的状态只能向前走一次；HasTransaction 是 Active 期间的另一条轴，第一次写入前为假

| 做法 | 好处 | 代价 |
| --- | --- | --- |
| 一次调用一个工作单元，事务延迟到首次写入（框架的做法） | 只读调用不占事务与连接锁；SQLite 这类单写者数据库上多个只读调用能与一个写入调用并存；操作代码不碰事务 | 事务边界与调用边界绑定，跨调用的一致性要靠领域事件或发件箱 |
| 调用一开始就开事务 | 读与写在同一个快照里 | 只读调用也占事务；长查询拖长锁持有时间 |
| 操作自己开、自己提交 | 边界可以任意划 | 每个操作都要写对提交、回滚与事件派发的顺序，漏一步就留半截数据 |

## 最小示例

一个操作里既读又写，看 Transaction 阶段替它做了什么。`SampleMessages.ResourceMissing` 是 SimpleApp 自己的消息键。

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace SimpleApp.Orders;

public sealed record AdjustAmountRequest(Guid Id, int Delta);

[Operation("orders.adjust", Permission = "orders.write")]
public sealed class AdjustAmount(IRepository<Order, Guid> orders) : IOperation<AdjustAmountRequest, OrderResponse>
{
    public async ValueTask<Result<OrderResponse>> HandleAsync(AdjustAmountRequest request, InvocationContext context)
    {
        // 读：不开数据库事务
        var found = await orders.FindAsync(request.Id, context.CancellationToken);
        if (!found.TryGetValue(out var order))
        {
            return Error.NotFound("SAMPLES_NOTFOUND_001", SampleMessages.ResourceMissing);
        }

        order.Amount += request.Delta;
        // 写：第一次写入时开事务；失败作为结果返回，中间件回滚；成功则中间件派发领域事件（如有）并提交
        var updated = await orders.UpdateAsync(order, context.CancellationToken);
        return updated.IsFailure ? updated.Error! : new OrderResponse(order.Id, order.Name, order.Amount, order.CreatedAt);
    }
}
```

时间线：

1. Transaction 阶段以当前租户开可写工作单元；
2. `FindAsync` 不开事务；
3. `UpdateAsync` 开事务并立即写入（EF Core 与 SqlSugar），或进覆盖层（内存）；
4. 处理器返回成功，中间件提交。

更新失败（如并发戳过期）时处理器返回失败，中间件回滚，存储里不留痕迹。

## 详细用法

### 成员

| 成员 | 说明 |
| --- | --- |
| `State` | 当前状态（`UnitOfWorkState`：`NotStarted`、`Active`、`Committed`、`RolledBack`） |
| `Options` | 开启时给的 `UnitOfWorkOptions`；未开启时为 `UnitOfWorkOptions.Default`。租户、只读、命名连接与读主库都从这里读 |
| `HasTransaction` | 此刻是否已开数据库事务：第一次写入时开启，提交或回滚后复位 |
| `DomainEvents` | 本工作单元写过的聚合（`DomainEventTracker`），按首次写入顺序、同一实例只记一次 |
| `BeginAsync(options, ct)` | 开始，只能调用一次 |
| `CommitAsync(ct)` | 提交，返回 `Result`；并发冲突、标识重复、容量已满以失败结果返回，不抛异常 |
| `RollbackAsync(ct)` | 回滚 |

三个方法返回 `ValueTask`（`CommitAsync` 是 `ValueTask<Result>`），与仓储一样只能消费一次，要交给只收 `Task` 的接口时先 `.AsTask()`。违反状态顺序（重复开始、未开始或已结束时提交）抛出携带 `PERSISTENCE_VALIDATION_002` 的 `FrameworkException`。仓储只在 `Active` 状态下工作，否则抛出携带 `PERSISTENCE_UNAVAILABLE_001` 的 `FrameworkException`。

`UnitOfWorkOptions` 是不可变的 `record`，用对象初始化器给值：

| 属性 | 缺省 | 说明 |
| --- | --- | --- |
| `TenantId` | `null` | 当前租户；多租户实体据此写入与过滤，`null` 时看不到任何多租户实体 |
| `IsReadOnly` | `false` | 开只读工作单元：不开事务、拒绝写入 |
| `Connection` | `null` | 绑定一个命名连接，只在它上面读写、开事务；空白字符串抛出 `ArgumentException`。见[连接与运行时数据源](/persistence/connections) |
| `ReadsPrimary` | `false` | 配了从库时让只读工作单元读主库 |

`UnitOfWorkOptions.Default` 是无租户、可写、不绑定连接。工作单元由持久化 Provider 实现并注册，Provider 的特性同时把 `UnitOfWorkMiddleware` 登记到 Transaction 阶段。

### 管道里的工作单元

经管道的每次调用（HTTP、gRPC、MCP、命令行、消息派发）都经过 Transaction 阶段，`UnitOfWorkMiddleware` 按下面的顺序处理：

1. 从调用的作用域取 `IUnitOfWork`。它已经开始过（同一个服务作用域里的嵌套调用）时，以 `PERSISTENCE_VALIDATION_002` 结束本次调用，不执行处理器。
2. 以 Tenant 阶段写入安全上下文的租户开始它：操作契约只读（动词 `get` / `list`，或 `ReadOnly = true`）时开只读工作单元，其余开可写工作单元。不带操作描述的调用（消息处理器、作业）开可写工作单元。
3. 调用 Handle 阶段的处理器。
4. 处理器抛出异常：用 `CancellationToken.None` 回滚；下表列出的三种异常转为结果，其余原样抛出，由内核转为 Unexpected 结果。
5. 调用结果是失败：回滚，保留原失败结果。
6. 有聚合带着未派发的领域事件：没有派发器时以 `PERSISTENCE_VALIDATION_003` 结束并回滚；派发失败时回滚，调用以该失败结束；派发成功清空登记。
7. 提交；提交失败时用它覆盖调用结果，调用方看到真实的持久化错误。

所以操作代码不调用提交，只决定成败：返回 `Result` 失败或抛出异常，本次调用的全部写入都回滚，包括批量方法里已通过校验的项。在操作里手动 `CommitAsync` 会让中间件随后的提交撞上 `PERSISTENCE_VALIDATION_002`。

### 提交与失败

| 情况 | 工作单元 | 调用结果 |
| --- | --- | --- |
| 处理器成功，没有待派发事件 | 提交 | 处理器的结果 |
| 处理器返回失败 | 回滚 | 原失败 |
| 处理器抛出异常（下面三种以外） | 回滚 | 异常原样抛出，成为 `KERNEL_UNEXPECTED_001` |
| 查询的 `Take` 超过上限 | 回滚 | `PERSISTENCE_VALIDATION_005`（参数 `take`、`max`，HTTP 400） |
| 实体过滤器给不出条件 | 回滚 | 过滤器返回的错误 |
| 只读工作单元里 `EnsureTransactionAsync` 抛出 | 回滚 | `PERSISTENCE_UNEXPECTED_001` |
| 有待派发事件但没有派发器 | 回滚 | `PERSISTENCE_VALIDATION_003`（参数 `aggregate`、`count`） |
| 派发器返回失败 | 回滚 | 派发器的失败 |
| 提交时并发冲突 / 标识重复 / 内存表超出容量 | 回滚 | `PERSISTENCE_CONFLICT_001` / `PERSISTENCE_CONFLICT_002` / `PERSISTENCE_UNAVAILABLE_002` |
| 只读工作单元里仓储拒绝过写入、EF Core 有未保存的跟踪变更 | 回滚 | `PERSISTENCE_UNEXPECTED_001` |
| 同一服务作用域里再经管道的嵌套调用 | 不动外层的工作单元 | `PERSISTENCE_VALIDATION_002`（只结束内层） |

标识重复通常在 `AddAsync` 时就按项返回，只有并发新增同一标识的后到者在内存实现上于提交时得到它，见[仓储读写](/persistence/repositories#并发新增同一标识)。

::: tip HTTP 响应在提交之后写出
经 `MapXiHanOperations()` 映射的操作端点在 Handle 阶段执行操作、编码响应，`UseXiHan()` 等 Transaction 阶段的派发与提交都结束、调用仍是成功时才写出成功响应（`create` 为 201，其余 200）。派发或提交失败时写入已回滚，调用方收到的是上表对应错误码的 Problem Details。自己映射的 ASP.NET Core 端点在 Handle 阶段内自己写响应，写出之后的提交失败改不了它，要随事务提交的写入放进操作里。
:::

### 是否已开数据库事务

EF Core 与 SqlSugar Provider 在第一次写入时才开事务，只读过数据的调用不开事务，提交时也无事可做。写操作的工作单元从调用开始就是 `Active`，但事务要到第一次写入才开，`State` 说明不了这一点，`IUnitOfWork.HasTransaction` 报告此刻是否开着数据库事务：

| 时刻 | `HasTransaction` |
| --- | --- |
| 查找、查询、计数、空集合的批量方法之后 | 假 |
| 仓储的单条写入或非空批量写入之后（不论成败）、`EnsureTransactionAsync` 之后 | 真 |
| 提交（成功或返回失败）与回滚之后、未开始、只读工作单元里 | 假 |

多连接时一个值，任一连接开着即为真；绑定命名连接的工作单元只报告那个连接；内存实现没有数据库事务，第一次写入调用起同样为真（覆盖层从此可能有随回滚丢弃的变更）。不经仓储、也不经 `EnsureTransactionAsync` 直接对客户端执行的写入不在事务里，也不让它变真。

调用里要立即对外产生、不随回滚撤回的副作用（立即推送、调用外部系统）之前据此判断：为假时本工作单元还没有可能回滚的写入，可以先推送、最后写库；为真时改用随提交生效的做法（发件箱、提交之后再发）。`HasTransaction` 只在 `Active` 时为真，不必再判 `State`。

### 各 Provider 的事务

- 内存：写入进本工作单元的覆盖层，覆盖层叠在已提交的表上实现读己之写；提交时给涉及的表依次加锁、逐表校验首次读到的状态后应用覆盖层，一次提交涉及的全部表原子；回滚丢弃覆盖层。见 [Persistence.InMemory](/packages/persistence-inmemory)。
- EF Core：第一次写入时 `BeginTransaction`，每次写入立即 `SaveChanges`，同一事务内可见；提交先保存残余变更再提交事务，回滚同时清空变更跟踪器；一个 `DbContext` 一个连接。
- SqlSugar：第一次写入时经 `AsTenant()` 在客户端的连接上开事务，此后首次取用的连接再补开，每次写入立即执行；提交逐连接顺序提交，回滚逐连接回滚。每个连接各自原子，跨连接是顺序提交，不是两阶段提交：后一个连接提交失败时前一个已经提交，需要严格原子性的写入放在同一个库。

两个关系型 Provider 都用数据库的缺省隔离级别开事务，选项里不能指定；例外是 SqlSugar Provider 登记了分表实体时，MySQL 上用读已提交，见[分表](/persistence/sqlsugar#分表)。作用域结束时事务仍未提交（中间件之外直接使用），释放即回滚。

### 领域事件在提交前派发

仓储在新增、更新、删除（单条与批量里通过校验的项）成功后，把实现 `IHasDomainEvents` 的实体登记到 `IUnitOfWork.DomainEvents`。处理器成功后、提交前，中间件取出带有未派发事件的聚合（`DomainEventTracker.Pending()`），连同工作单元的租户交给 `IDomainEventDispatcher.DispatchAsync`。

派发器由 Messaging 子系统实现：`AddDomainEvent<TEvent>(topic, type, jsonTypeInfo, subject)` 登记一种事件的主题、CloudEvents 类型、源生成的 `JsonTypeInfo` 与可选的 `subject`，第一次调用时注册派发器；[最小示例](/persistence/overview#最小示例)的 `OrdersFeature` 就这样登记 `OrderPlaced`。派发发生在提交之前，事件去向取决于是否装配了发件箱：

| 装配 | 事件的去向 | 与业务写入的关系 |
| --- | --- | --- |
| `OutboxFeature` | 写进发件箱表，与业务写入在同一事务；提交后由投递循环发到代理 | 一起提交、一起回滚 |
| 没有发件箱 | 直接发布到代理 | 发布失败回滚业务写入；发布成功而随后提交失败时，事件已经发出 |

要让事件只随成功的写入发出，装配发件箱（命名空间 `XiHan.Framework.Messaging.Abstractions.Outbox`）：

```csharp
builder.AddXiHan(x => x.UseStandardProfile().UseFeature<OutboxFeature>());
```

发件箱表、投递循环、事件到消息的映射与消费端的写法见[领域事件与发件箱](/messaging/domain-events)。

## 在管道外开工作单元

单例服务、`IHostedFeature` 的启动与停止、后台循环、定时清理这些代码不经管道，没有 Transaction 阶段替它们开工作单元。用 `UnitOfWorkScope.RunAsync`：它在根服务提供者的新作用域里取工作单元、按选项开始、执行动作，再按结果收尾。框架自己的发件箱投递循环、审计落库、租约读写都走它。

| 重载 | 用途 |
| --- | --- |
| `RunAsync<T>(root, options, body, logger, ct)` | 动作返回 `Result<T>` |
| `RunAsync(root, options, body, logger, ct)` | 动作返回 `Result` |
| `RunAsync<T>(root, options, body, fault, logger, ct)` | 同第一个，另把异常经 `fault` 映射成你自己的错误 |
| `RunAsync(root, options, body, fault, logger, ct)` | 同第二个，带 `fault` |
| `RunAsync<T>(root, prepare, options, body, logger, ct)` | 取工作单元之前先执行 `prepare`（如绑定租户分片） |

`root` 是根服务提供者，`body` 收到新作用域的服务提供者与取消令牌。收尾规则：

| 情况 | 收尾 |
| --- | --- |
| 动作返回成功 | 提交；提交返回的失败原样返回 |
| 动作返回失败 | 回滚，失败原样返回 |
| 开始、动作或提交抛出 | 回滚后原样抛出；带 `fault` 的重载把异常交给它映射成你自己的错误，作为失败结果返回 |
| 调用方取消 | 只认「取消异常且你传入的令牌已取消」：回滚后抛出，不经 `fault`。令牌没取消的取消异常（驱动把命令超时报成取消）按上一行处理 |
| 容器里没有 `IUnitOfWork`、`prepare` 抛出 | 原样抛出，不经 `fault` |
| 回滚、释放作用域自身失败 | 只记警告（记在你传入的 `ILogger` 上），不盖掉已经确定的结果或异常 |

回滚只在工作单元仍是 `Active` 时执行，用 `CancellationToken.None` 保证一定执行。

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;

namespace SimpleApp.Orders;

// 单例：每次清理在新作用域的工作单元里执行，不经管道
public sealed class OrderPurger(IServiceProvider services, TimeProvider clock, ILogger<OrderPurger> logger)
{
    public async Task<Result<int>> PurgeAsync(string tenantId, CancellationToken cancellationToken)
        => await UnitOfWorkScope.RunAsync<int>(
            services,
            // 订单是多租户实体：工作单元不带租户就既看不到也写不了
            new UnitOfWorkOptions { TenantId = tenantId },
            async (scope, ct) =>
            {
                var orders = scope.GetRequiredService<IRepository<Order, Guid>>();
                var cutoff = clock.GetUtcNow().AddDays(-30);
                var stale = await orders.ListAsync(EntityQuery.All<Order>().Where(Specification.Of<Order>(o => o.CreatedAt < cutoff)), ct);
                foreach (var removed in await orders.RemoveRangeAsync(stale, ct))
                {
                    if (removed.IsFailure)
                    {
                        // 返回失败即整次回滚，一条也不删
                        return removed.Error!;
                    }
                }

                return stale.Count;
            },
            logger,
            cancellationToken);
}
```

登记为单例：`builder.Services.AddSingleton<OrderPurger>();`。动作收到的 `scope` 是新作用域的服务提供者，仓储从它取；一次 `RunAsync` 一个作用域、一个工作单元。`ListAsync` 一次最多取 1000 行，清理更多时按批循环调用 `PurgeAsync`。

存储不可达时不想让异常冒到调用方，用带 `fault` 的重载把它映射成自己的错误。异常的消息是驱动写的，可能带连接串与主机名，不要放进错误，完整异常记日志：

```csharp
var count = await UnitOfWorkScope.RunAsync<long>(
    services,
    new UnitOfWorkOptions { IsReadOnly = true },
    async (scope, ct) => await scope.GetRequiredService<IRepository<Order, Guid>>().CountAsync(EntityQuery.All<Order>(), ct),
    exception =>
    {
        logger.LogWarning(exception, "The order store cannot be reached.");
        return Error.Unavailable(OrdersErrors.StoreUnavailable, OrdersMessages.StoreUnavailable);
    },
    logger,
    cancellationToken);
```

按租户分库时，绑定分片必须在作用域里第一次创建持久化客户端之前完成，用带 `prepare` 的重载：`prepare` 在取工作单元之前执行，它返回失败时不开工作单元、失败原样返回。绑定只选连接，工作单元的 `TenantId` 仍由 `UnitOfWorkOptions` 给出，两者应一致。写法见[租户分片与分库](/multi-tenancy/sharding#管道外绑定分片)。

::: warning 管道外的写入不自动派发领域事件
领域事件只由 Transaction 阶段的中间件派发。管道外写入带事件的聚合时，调用方在动作返回之前自己派发，否则事件留在聚合的缓冲里，不会发出。
:::

管道外需要派发时，按中间件的做法在动作的最后、提交之前调用派发器：

```csharp
public async Task<Result> PlaceOutsidePipelineAsync(string tenantId, Order order, CancellationToken cancellationToken)
    => await UnitOfWorkScope.RunAsync(
        services,
        new UnitOfWorkOptions { TenantId = tenantId },
        async (scope, ct) =>
        {
            var added = await scope.GetRequiredService<IRepository<Order, Guid>>().AddAsync(order, ct);
            if (added.IsFailure)
            {
                return added;
            }

            // 动作里，写入之后
            var unitOfWork = scope.GetRequiredService<IUnitOfWork>();
            var pending = unitOfWork.DomainEvents.Pending();
            if (pending.Count > 0)
            {
                // 派发器由 AddDomainEvent 注册；派发成功会清空各聚合的缓冲
                var dispatched = await scope.GetRequiredService<IDomainEventDispatcher>().DispatchAsync(pending, unitOfWork.Options.TenantId, ct);
                if (dispatched.IsFailure)
                {
                    // 派发失败即回滚这次写入
                    return dispatched;
                }
            }

            return Result.Success();
        },
        logger,
        cancellationToken);
```

要自己控制工作单元的每一步（比如同一个作用域里先后开多个命名连接的工作单元）时仍可直接用 `IUnitOfWork`：`BeginAsync`、`CommitAsync`，任何一步抛出且工作单元仍是 `Active` 时用 `CancellationToken.None` 回滚；回滚与释放作用域自身的失败要自己拦住，否则会盖掉先抛出的那个异常。

## 只读操作与只读工作单元

只读操作，也就是动词是 `get` / `list`，或以 `[Operation(..., ReadOnly = true)]` 声明的查询变体（`departments.tree`、`users.list-online`），在 Transaction 阶段得到只读工作单元。`create`、`update`、`delete` 三个动词不能声明只读，构造契约时抛出 `ArgumentException`。管道外用 `new UnitOfWorkOptions { IsReadOnly = true }` 开启的也一样：

- 不开数据库事务；查找、查询、计数照常。
- 仓储的新增、更新、删除与批量形式在写入时就拒绝、不碰后端，返回 `PERSISTENCE_UNEXPECTED_001`，并把工作单元记为失败：处理器忽略这个失败、照常返回成功时，提交回滚并返回同一错误，误写不会被悄悄吞掉。
- 直接用 `DbContext` 或 SqlSugar 客户端写入之前要调用工作单元的 `EnsureTransactionAsync`：只读工作单元里它抛出同码的 `FrameworkException`，Transaction 阶段转为结果。不经它直接执行的写入不在守卫之内，也不在事务里。
- EF Core 提交时还查变更跟踪器：只读操作里把读出的实体改了却没保存，同样以 `PERSISTENCE_UNEXPECTED_001` 回滚。只读操作里要变换就映射成响应对象，不要把读出的实体当草稿改。
- SqlSugar 配了从库时，只读工作单元读从库（设了 `ReadsPrimary` 的除外）。

`PERSISTENCE_UNEXPECTED_001` 是操作实现的缺陷，不是调用方能改正的输入：HTTP 500、gRPC `Internal`。修正的办法是去掉操作里的写入，或者它本来就要写，就换一个非只读的动词，或把写入放进新服务作用域里的另一次调用。

框架读取租户目录与权限授予、审计查询、探测租约时自己开只读工作单元；后台的统计、报表这类只读路径也建议用它，配了从库又要读主库时设 `ReadsPrimary`：`UnitOfWorkScope.RunAsync(services, new UnitOfWorkOptions { IsReadOnly = true, ReadsPrimary = true }, …)`。

## 嵌套调用

一次调用一个工作单元，各调用按自己的契约开自己的。在操作里经管道再调另一个操作（`IOperationInvoker.InvokeAsync`），要新建服务作用域，内层才有自己的工作单元：

```csharp
// 在 orders.get 的处理器里：记一次查看，写入交给 order-views.create（scopes 是注入的 IServiceScopeFactory）
await using var scope = scopes.CreateAsyncScope();
var call = App.CreateContext(scope.ServiceProvider, context.CancellationToken);
call.SetSecurity(context.GetSecurity());   // 以调用方的身份执行，Authorize 阶段照常按契约判定
var recorded = await scope.ServiceProvider.GetRequiredService<IOperationInvoker>()
    .InvokeAsync<RecordViewRequest, RecordViewResponse>(call, RecordView.Id, new RecordViewRequest(request.Id));
```

只读不向内、也不向外传播：只读操作里调用的写操作在自己的可写工作单元里提交，外层随后失败也不会把它回滚；要与外层同进退的写入不应拆成嵌套调用。用同一个服务作用域再经管道（传入外层的 `context`）时，内层以 `PERSISTENCE_VALIDATION_002` 结束，处理器不执行，外层不受影响。AI 工具与 MCP 的每次 `tools/call` 都按这个方式执行。

## 进阶与大型项目

- **事务保持短**：事务从第一次写入开到提交，期间持有行锁。先读、先算、先调外部服务，最后再写；不要在写入之后再做慢的远程调用。几万行以上的导入或清理拆成多次调用或多次 `RunAsync`，每次一批。
- **对外副作用排在提交之后**：发短信、调第三方接口这类不能撤回的动作，要么在第一次写入之前做（`HasTransaction` 为假），要么经发件箱随提交生效，不要夹在写入与提交之间。
- **跨库写入不是原子的**：SqlSugar 的多连接提交是顺序提交。必须同成同败的数据放在同一个库；跨库的一致性用领域事件与发件箱做最终一致。
- **读多写少的服务**：查询操作声明只读，配合 SqlSugar 的从库把读压力从主库挪走；需要读到自己刚写的数据时（写后立即读的页面）设 `ReadsPrimary`，或放在同一个可写调用里读。
- **后台任务的租户**：每个租户各开一个带 `TenantId` 的工作单元，逐个处理，不要在一个工作单元里切换租户；按租户分库时用带 `prepare` 的重载先绑定分片。
- **监控**：提交失败会成为调用结果，在日志与追踪里能看到错误码；`PERSISTENCE_VALIDATION_003` 与 `PERSISTENCE_UNEXPECTED_001` 都是装配或实现缺陷，出现即应修代码而不是重试。

## 扩展与二次开发

- **换掉领域事件的去处**：实现 `IDomainEventDispatcher.DispatchAsync(aggregates, tenantId, ct)` 并在 `AddXiHan()` 之前注册（Messaging 用 `TryAddScoped` 注册它的实现，先注册的优先）。派发成功时中间件清空登记；实现里要自己清空各聚合的缓冲（`ClearDomainEvents()`），否则事件会在下次写入时再派发一次。返回失败时中间件回滚。
- **自己的 Provider 的工作单元**：实现 `IUnitOfWork`（作用域注册），在特性里 `context.AddMiddleware<UnitOfWorkMiddleware>(PipelineStage.Transaction)` 并在清单的 `Contributes.Pipeline` 里声明；事务延迟到第一次写入、只读工作单元拒绝写入并记为失败、提交失败以 `Result` 返回而不抛异常。`RepositoryConformance` 覆盖了这些行为，给出 `EnsureTransaction` 时还会核对 `HasTransaction` 的时机，见 [Persistence.Abstractions 的扩展点](/packages/persistence-abstractions#扩展点)。
- **在测试里观察派发**：一致性套件带一个记录型派发器 `RecordingDomainEventDispatcher`，测试里注册它就能断言派发了哪些事件，见[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 后台服务里调用仓储抛出 `PERSISTENCE_UNAVAILABLE_001`

后台服务不经管道，没有工作单元。用 `UnitOfWorkScope.RunAsync` 包起来，仓储从动作收到的 `scope` 里取，不要从单例的构造函数注入仓储。

### 调用返回了 `PERSISTENCE_VALIDATION_003`

聚合记了领域事件，却没有任何派发器。为这种事件登记 `AddDomainEvent<TEvent>(...)`；不打算发消息就在写入前 `ClearDomainEvents()`。HTTP 上要注意：响应可能已经以成功写出，见上文[提交与失败](#提交与失败)。

### 只读操作里返回 `PERSISTENCE_UNEXPECTED_001`

只读操作写了数据：经仓储写入、直接用客户端写入前调用了 `EnsureTransactionAsync`，或在 EF Core 上改了读出的实体。把写入挪到非只读的操作里，或把变换映射成新的响应对象。

### 同一个请求里调另一个操作得到 `PERSISTENCE_VALIDATION_002`

用了外层的 `context` 再经管道调用：同一个服务作用域里工作单元只能开始一次。按上文[嵌套调用](#嵌套调用)新建服务作用域与调用上下文。

## 延伸阅读

- 下一页：[EF Core Provider](/persistence/entity-framework-core)，讲怎样让应用自己的 `DbContext` 接入仓储与工作单元
- 相关页：[仓储读写](/persistence/repositories)、[执行管道](/startup/pipeline)、[领域事件与发件箱](/messaging/domain-events)、[租户分片与分库](/multi-tenancy/sharding)、[CQRS](/concepts/cqrs)
- 相关包：[Persistence.Abstractions](/packages/persistence-abstractions)、[Persistence.InMemory](/packages/persistence-inmemory)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Messaging.Abstractions](/packages/messaging-abstractions)、[MultiTenancy.Abstractions](/packages/multitenancy-abstractions)
- 错误码：[Persistence.Abstractions 的错误码表](/packages/persistence-abstractions#错误码)
- 规范：RFC-0005《领域协议与持久化》
- 外部：[设计基础结构持久性层](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/infrastructure-persistence-layer-design)、[领域事件：设计和实现](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/domain-events-design-implementation)
