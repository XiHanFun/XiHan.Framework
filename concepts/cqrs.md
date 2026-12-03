来源：https://framework.docs.xihanfun.com/concepts/cqrs

# CQRS

这一页讲命令查询职责分离（Command Query Responsibility Segregation，CQRS）：命令与查询为什么要分开、分离可以做到哪几级、读写模型分开之后的最终一致意味着什么、什么时候值得上；最后说清本框架实际提供了哪些部件（操作契约的只读标记、只读工作单元、SqlSugar 的读写分离、领域事件与发件箱），哪些不提供、应用可以怎样自己组合。读完你能判断自己的项目该停在哪一级，并且不会把框架没有的东西当成现成功能。

## 概念

### 从 CQS 到 CQRS

命令查询分离（CQS）是方法层面的原则：一个方法要么改变状态（命令），要么返回数据（查询），不要两者都做。这样调用查询永远不会意外改动什么，可以放心重复调用、缓存与并行。

CQRS 把同样的想法放大到架构层面：**写和读用两套模型**。写模型为「改得对」而设计，围绕聚合与业务规则；读模型为「查得快、查得方便」而设计，直接长成界面或接口要的样子。两套模型可以共用一个库，也可以各有各的存储。

| | 命令（写） | 查询（读） |
| --- | --- | --- |
| 意图 | 改变系统状态：下单、付款、取消 | 获取信息：订单详情、销售报表 |
| 副作用 | 有，要校验规则、开事务 | 没有，可以重复调用、缓存 |
| 模型 | 聚合、值对象、领域事件 | 扁平的响应对象、视图、宽表 |
| 一致性 | 强一致，事务内规则必须成立 | 可以接受秒级落后 |
| 扩展方式 | 一个主库，控制并发冲突 | 只读副本、缓存、专门的读库，按读量水平扩 |

### 分离的几级

CQRS 不是一个开关，而是一条可以停在任何位置的光谱：

1. **处理器分开**：命令与查询走不同的入口，但用同一个模型、同一个库。几乎没有成本。
2. **读写模型分开**：写经聚合与仓储，读不经聚合，直接用 SQL 或查询投影成响应对象，仍然是同一个库。
3. **读走只读副本**：主库承担写，数据库复制出的只读副本承担读。模型可以不变，代价是复制延迟。
4. **独立读模型**：写端提交后发出事件，投影处理器据此更新专门的读存储（反范式表、搜索索引、缓存、另一种数据库）。
5. **事件溯源**：写端不存当前状态，只存事件序列；当前状态与所有读模型都由重放事件得出。它常与 CQRS 搭配，但两者是独立的概念。

> 图：命令与查询的分离可以停在任何一级，越往下读写越独立，代价是更多的基础设施与更长的一致性延迟

### 最终一致

从第三级开始，读到的数据会比刚写入的落后一段时间：复制有延迟，投影处理器晚于提交执行。这叫**最终一致**：只要不再有新的写入，读端迟早会追上。它带来几个实际问题：

- **读不到自己刚写的**：用户提交表单后马上刷新列表，可能看不到新记录。常见对策是命令直接返回需要展示的结果、对「自己的数据」读主库、或在界面上显示「处理中」。
- **投影会失败、会重复**：投影处理器按消息的至少一次投递执行，必须幂等；失败要重试、进死信、可重投。
- **要能重建**：读模型的结构会变、会出错，需要从主库或事件重新算一遍。

### 解决什么问题

- **读写负载不对称**：大多数业务系统读远多于写。读写分开后，读可以单独加副本、加缓存，不拖累写。
- **读写需要的形状不同**：写要聚合守护规则；读要跨聚合拼装、联表、全文搜索、统计。一个模型两头都要照顾，结果两头都别扭：为了显示给实体加字段、加导航，聚合越来越重。
- **查询优化不影响领域模型**：读模型可以反范式、可以冗余，怎么快怎么来，不必顾及写端的规则。
- **权限与审计更清楚**：改变状态的入口集中在命令上，授权与审计按命令做。

## 优缺点与适用场景

**带来的好处**

- 读与写可以分别优化、分别扩容。
- 写模型只关心规则，读模型只关心展示，各自更简单。
- 配合事件，可以为同一份数据建多个读模型（列表、搜索、报表），互不干扰。

**要付出的代价**

- 从第三级起要接受最终一致，并在产品与界面上处理它。
- 第四级起多出消息、投影、重放、监控一整套基础设施，以及「读模型和主库对不上」这类新故障。
- 代码量与概念都变多，小团队与小项目得不偿失。

**适合**

- 读写比悬殊、读需要独立扩容的系统：电商商品与订单查询、内容平台。
- 查询形状与写模型差别很大：后台的多条件搜索、跨聚合的看板与报表。
- 已经在用事件驱动、需要把事件变成多个视图的系统。

**不适合**

- 以增删改查为主、读写形状几乎一样的后台管理。
- 用户必须立即看到自己刚写的数据、又没有办法绕开延迟的交互。
- 团队还没有能力运维消息代理与投影的项目。

## 怎么取舍

| 级别 | 什么时候值得 | 主要代价 |
| --- | --- | --- |
| 处理器分开 | 总是 | 几乎没有 |
| 读写模型分开 | 查询要跨聚合、要投影、要分页统计时 | 多写一些查询与响应类型 |
| 读走只读副本 | 读压力让主库吃紧，且读能接受复制延迟 | 复制延迟；要为「读自己刚写的」留出口 |
| 独立读模型 | 需要搜索、报表这类主库给不了的读形状，或读量大到主库与副本都撑不住 | 消息、投影、幂等、重建、监控 |
| 事件溯源 | 需要完整的变更历史、可审计、可按任意时刻重算的核心子域 | 事件版本演进、快照、重放成本，团队学习成本高 |

选择建议：

- 默认做到第二级。命令与查询分开写，查询直接投影成响应对象，不经过聚合，这在任何规模的项目上都划算。
- 读压力上来了，先加缓存（见[缓存](/concepts/caching)）或只读副本，再考虑独立读模型。前两者对代码几乎没有侵入。
- 上独立读模型之前确认三件事：读的形状确实是主库给不了的；业务能接受秒级延迟并且界面有办法表达；团队能运维消息代理、处理死信并重建读模型。任何一条不满足就先别上。
- 事件溯源只在确有需求的子域使用，不要因为用了 CQRS 就顺带上。

## 本框架怎么落地

### 框架提供的

**操作契约区分读写**。每个业务接口都是一个操作契约，契约自己说明是读还是写：动词是 `get` 或 `list` 的操作是只读的，其他动词的查询变体用 `[Operation(..., ReadOnly = true)]` 声明；`create`、`update`、`delete` 不能声明只读（`Kernel.Generators` 报 `XHG005`，契约构造时抛出）。协议据此推导：HTTP 让没有嵌套对象的只读自定义动词用 `GET`，MCP 给出只读、幂等的提示。这就是第一级的「处理器分开」，见[操作契约](/web/operations#只读操作)。

**只读工作单元**。装配了持久化时，管道的 Transaction 阶段为只读操作开只读工作单元：不开数据库事务；处理器里经仓储的新增、更新、删除在写入时就被拒绝，调用以 `PERSISTENCE_UNEXPECTED_001`（HTTP 500，属于实现缺陷）结束并回滚。查询因此不会悄悄改数据，见[工作单元与事务](/persistence/unit-of-work#只读操作与只读工作单元)。

```csharp
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

public sealed record OrderSummaryRequest(string Currency);

public sealed record OrderSummary(long Placed, long Paid);

// 查询：非标准动词声明只读，Transaction 阶段为它开只读工作单元，配了从库时读从库
[Operation("orders.summary", ReadOnly = true, Permission = "orders.read")]
public sealed class SummarizeOrders(IRepository<Order, Guid> orders) : IOperation<OrderSummaryRequest, OrderSummary>
{
    public async ValueTask<Result<OrderSummary>> HandleAsync(OrderSummaryRequest request, InvocationContext context)
    {
        var placed = await orders.CountAsync(EntityQuery.All<Order>().Where(Specification.Of<Order>(o => o.Currency == request.Currency && o.Status == OrderStatus.Placed)), context.CancellationToken);
        var paid = await orders.CountAsync(EntityQuery.All<Order>().Where(Specification.Of<Order>(o => o.Currency == request.Currency && o.Status == OrderStatus.Paid)), context.CancellationToken);
        return new OrderSummary(placed, paid);
    }
}
```

`Order` 是[领域驱动设计](/concepts/ddd#本框架怎么落地)一页里的订单聚合；请求与响应类型照常写进应用的 `JsonSerializerContext`。

**查询的两种写法**。常见查询用仓储的 `ListAsync`、`CountAsync` 配 `EntityQuery<T>` 与规约，软删除、租户与实体过滤器自动施加，单页最多 `EntityQuery.DefaultMaxTake`（1000）行。仓储表达不了的读取（多表连接、分组统计、直接投影成响应对象）用 Provider 自己的客户端：EF Core 的 `DbContext`、SqlSugar 的 `ISqlSugarClient`，它们与仓储共享同一个工作单元。这就是第二级的「读写模型分开」。直接用客户端时，仓储自动加的条件要自己补：SqlSugar 有直查入口 `VisibleAsync`，EF Core 的 `DbContext` 在工作单元里只按租户过滤，见[仓储读写](/persistence/repositories#软删除与租户过滤)。

**读写分离（SqlSugar Provider，Experimental）**。在配置回调里给连接配 `SlaveConnectionConfigs`，只读工作单元的读就走从库，其余工作单元的读写都走主库；只读路径要读主库时设 `UnitOfWorkOptions.ReadsPrimary`。从库按周期探测，不可读的摘除，全部不可读时读回到主库，健康项 `persistence.sqlsugar.replicas` 报告从库状态。框架不保证跨调用读己之写：写完马上发起的只读调用可能读到落后的从库。这是第三级，见 [SqlSugar Provider](/persistence/sqlsugar#读写分离)。EF Core 与内存 Provider 没有从库路由。

**异步更新读模型的通道**。聚合记录领域事件、`AddDomainEvent<TEvent>` 登记映射、`OutboxFeature` 让事件与业务写入同一事务提交，消息代理至少一次地投给订阅者，见[领域事件与发件箱](/messaging/domain-events)。装配 Kafka 时还有 `IMessageReplayer.ReplayAsync(topic, since, ct)`，把某个时刻起的消息重新投给竞争订阅，可以用来重跑投影，见[队列与流](/messaging/streams)。

> 图：写路径经可写工作单元与聚合落到主库，再由事件异步更新读模型；读路径经只读工作单元，读从库或读模型

### 框架不提供，应用可以这样组合

| 框架不提供 | 应用可以这样组合 |
| --- | --- |
| 命令总线、中介者 | 不需要另加一层：操作契约本身就是一个命令或查询的处理器，进程内经 `IOperationInvoker` 按操作 ID 调用，与 HTTP、gRPC、MCP 的调用走同一条管道（认证、授权、校验、幂等、事务） |
| 独立的命令类型与查询类型体系 | 用动词与 `ReadOnly` 区分读写，请求与响应就是普通的 `record` |
| 读模型投影 | 写一个 `IMessageHandler` 订阅领域事件的主题，把数据写进读表（经仓储或 Provider 客户端）；按信封的 `Id` 与 `Source` 去重，写法见[事件驱动](/concepts/event-driven#本框架怎么落地) |
| 读模型重建 | Kafka 上用 `IMessageReplayer` 从某个时刻重放；其他代理由应用从主库全量重算，再切换读表 |
| EF Core 读走从库 | 另建一个连向只读副本的 `DbContext` 专供查询，由应用决定哪些查询用它 |
| 事件溯源、事件存储 | 框架的聚合以当前状态落库；需要时由应用自行选型 |

## 常见问题

### 命令能不能返回数据

能。CQRS 要求的是查询没有副作用，不是命令必须返回空。框架的写操作照样有响应类型，例如创建后返回新的标识与创建时间；把命令的结果直接返回，还是绕开读端延迟的常用办法。

### 写完马上查，为什么查不到

配了 SqlSugar 从库时，只读操作读的是从库，复制有延迟。要立即读到刚写的数据，让那条只读路径设 `ReadsPrimary`（管道外开工作单元时传 `new UnitOfWorkOptions { IsReadOnly = true, ReadsPrimary = true }`），或把读和写放进同一个可写调用。用了独立读模型时，延迟来自投影处理器，同样要在界面或接口上为它留出口。

### 只读操作里要顺便记一次访问次数怎么办

不要把它声明成只读。只读工作单元会拒绝任何写入；要写就用非只读的动词，或者把写入交给另一次调用（新服务作用域里的嵌套调用，或发一条消息异步处理）。

## 延伸阅读

- 站内：[操作契约](/web/operations)、[工作单元与事务](/persistence/unit-of-work)、[仓储读写](/persistence/repositories)、[SqlSugar Provider](/persistence/sqlsugar)、[领域事件与发件箱](/messaging/domain-events)、[队列与流](/messaging/streams)
- 相关概念：[领域驱动设计](/concepts/ddd)、[事件驱动](/concepts/event-driven)、[消息队列](/concepts/message-queue)、[缓存](/concepts/caching)
- [CQRS 模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/cqrs)、[具体化视图模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/materialized-view)、[事件溯源模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/event-sourcing)
- [在微服务中应用简化的 CQRS 和 DDD 模式](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/apply-simplified-microservice-cqrs-ddd-patterns)
- [维基百科：命令查询分离（英文）](https://en.wikipedia.org/wiki/Command%E2%80%93query_separation)
