来源：https://framework.docs.xihanfun.com/concepts/ddd

# 领域驱动设计

这一页讲领域驱动设计（Domain-Driven Design，DDD）：战略层面的子域、通用语言与限界上下文，战术层面的实体、值对象、聚合、领域事件、仓储与规约；它们各解决什么问题、什么项目值得用到哪一层；最后对照本框架的 `Domain` 包与持久化子系统，说清哪些概念框架已经给了类型、哪些要应用自己做。读完你能给自己的项目选一个合适的「DDD 程度」，并知道每个概念落到哪个类型上。

## 概念

DDD 是一套让代码模型贴着业务走的方法。它的出发点很朴素：软件之所以难改，多半是因为代码里的概念和业务里的概念对不上。DDD 要求开发者与业务专家一起把领域里的名词、规则和边界说清楚，再让代码直接用这些名词命名、按这些边界拆分。它分两层：战略设计回答「系统怎样切」，战术设计回答「切出来的一块里，模型怎样写」。

### 战略设计

| 概念 | 含义 |
| --- | --- |
| 领域与子域 | 业务要解决的问题空间。按对业务的重要程度分成核心子域（竞争力所在，值得投入最好的人和最多的建模）、支撑子域（业务特有但不是卖点）与通用子域（身份、通知这类各家都一样的问题，优先买或用现成的） |
| 通用语言 | 团队在一个边界内共用的一套词汇。同一个词在需求、对话、代码与数据库里意思一致，代码里的类名与方法名就是业务说的话 |
| 限界上下文 | 一套模型与它的通用语言成立的边界。「订单」在销售上下文里是一次结算的结果，在物流上下文里是一个待发的包裹，两边各建各的模型，不强求合成一个「万能订单」 |
| 上下文映射 | 上下文之间的关系与集成方式：共享内核、客户与供应方、遵奉者、防腐层（在边界上把对方的模型翻译成自己的）、开放主机服务与发布语言（对外提供稳定的协议与数据格式） |

### 战术设计

| 概念 | 含义 | 怎样辨认 |
| --- | --- | --- |
| 实体 | 有唯一标识、在生命周期里状态会变的对象 | 两个实体是否「同一个」看标识，不看属性 |
| 值对象 | 没有标识、只由属性值描述的对象，不可变 | 金额、地址、时间段；要改就换一个新值 |
| 聚合与聚合根 | 一组必须一起保持一致的对象，对外只通过一个根实体访问 | 一个事务只改一个聚合；聚合之间按标识引用，不持有对方的对象 |
| 领域事件 | 领域里已经发生、别处可能关心的事实 | 用过去式命名：`OrderPaid`，内容不可改 |
| 仓储 | 以聚合为单位存取的集合视图，把存储细节挡在领域之外 | 按标识取回整个聚合、整个存回去 |
| 规约 | 把一条业务条件封装成可命名、可组合的对象 | 同一条件既能判定一个对象，也能作为查询条件 |
| 领域服务 | 不自然地属于任何一个实体的领域操作 | 跨几个聚合的计算，如定价、额度核算 |
| 工厂 | 封装复杂聚合的创建过程 | 创建规则多、要保证对象一出生就是合法状态时 |

聚合是战术设计的核心。它划出一条一致性边界：边界内的规则（不变量）在每次修改后都必须成立，所以边界内的对象一起读、一起改、一起存；边界外的数据只能最终一致，靠领域事件通知。

> 图：聚合是一致性边界：边界内的对象随聚合根一起改、一起存，聚合之间只按标识引用，状态变化以领域事件告知外部

### 解决什么问题

- **业务规则散落**：贫血模型（实体只有属性）配事务脚本（服务方法里写全部逻辑）时，「只有待支付的订单能付款」这类规则会在五个服务方法里各写一遍，改一处漏一处。聚合把规则收进自己的方法，状态只能经方法改。
- **代码与业务对不上**：`Status = 3` 说不清是什么意思；`order.Pay(amount)` 与业务说的「付款」一字不差，命名本身就是文档。
- **模型越长越大**：一张「用户」表被十个功能共用，字段越加越多，谁都不敢动。限界上下文允许每个上下文按自己的需要建模，用翻译代替共享。
- **一致性边界不清**：哪些数据必须在同一事务里改、哪些可以晚一点对齐，没有说清就会出现要么锁得太多、要么数据对不上。聚合把这条线画在模型里。

## 优缺点与适用场景

**带来的好处**

- 业务规则集中在聚合与值对象里，单元测试不需要数据库就能覆盖。
- 通用语言降低沟通成本，需求变更能直接定位到要改的类与方法。
- 限界上下文让大系统能按团队拆分，各自演进；上下文之间以事件或协议集成，耦合可控。
- 小而清晰的聚合让并发冲突的范围变小，乐观并发足够应对大多数场景。

**要付出的代价**

- 前期建模成本高：要和业务专家反复讨论，团队要有人懂这套方法。
- 代码量更多：值对象、事件、仓储、映射，比直接写 SQL 多出不少类型。
- 聚合划错的代价大：划得太大锁冲突多、加载慢；划得太小一致性要靠事件补，复杂度转移到集成上。
- 跨聚合只能最终一致，需要接受「刚下单、库存还没扣」这样的短暂中间状态，并处理补偿。

**适合**

- 业务规则多、规则还会变的系统：交易、计费、排产、审批、保险核保。
- 生命周期长、多人协作、核心竞争力在业务逻辑上的产品。
- 规模大到需要按团队与上下文拆分的系统。

**不适合**

- 以增删改查为主的后台管理：表单进、表单出，规则很少。
- 报表、数据分析、批量导入导出：读的是宽表与聚合结果，不是领域对象。
- 原型、一次性脚本、只做协议转换的薄集成层。

## 怎么取舍

DDD 不是全有或全无。战略设计几乎对任何项目都有益（说清边界与用词不花多少成本），战术模式则按复杂度逐步加。

| 项目情况 | 建议 |
| --- | --- |
| 小项目、后台管理、原型 | 不刻意划聚合。操作契约里直接写事务脚本；实体实现需要的协议接口（创建时间、软删除、租户）就够了 |
| 中等规模，有几块规则密集的业务 | 只把规则密集的那几个实体做成聚合：状态经方法改、不变量在方法里检查、关键变化记领域事件；其余实体保持简单 |
| 大项目、多团队 | 先做战略设计：按限界上下文拆成独立的模块或包，上下文之间用消息集成、用防腐层翻译对方的模型；聚合尽量小，跨聚合最终一致 |

几条通用建议：

- 先画上下文边界，再写聚合；边界错了，聚合写得再漂亮也会被跨上下文的需求撕开。
- 聚合往小里划。判断标准是「哪些规则必须在一次修改后立即成立」，而不是「哪些数据经常一起显示」；一起显示的需求交给查询，见 [CQRS](/concepts/cqrs)。
- 一个事务只改一个聚合。确实要同时改两个时，先怀疑边界划错了；边界没错，就用领域事件让另一个聚合随后跟上。
- 读多写少、查询复杂的场景不必经过聚合：查询直接投影成响应对象，聚合只服务写路径。

## 本框架怎么落地

框架的做法是**接口组合而不是基类**：`XiHan.Framework.Domain` 包里只有实体协议接口、值对象标记、领域事件缓冲与规约组合器，没有实体基类，领域代码只依赖 `Primitives`。持久化子系统按实体实现了哪些接口来维护字段与派发事件，同一个实体类在内存、EF Core、SqlSugar 三个 Provider 上原样运行。

### 概念与类型的对照

| 概念 | 本框架 | 说明 |
| --- | --- | --- |
| 实体 | `IEntity<TKey>` | 只有 `Id`；仓储另要求 `TKey : IEquatable<TKey>` |
| 聚合根 | `IAggregateRoot<TKey>` | 即 `IEntity<TKey>` 加 `IHasDomainEvents`，是领域事件的来源 |
| 值对象 | `IValueObject` | 空的标记接口，配合 `record` 取得按值相等；持久化不识别它，落库方式见下文 |
| 领域事件 | `IDomainEvent`、`DomainEventBuffer`、`IHasDomainEvents` | 事件只有 `OccurredAt`；缓冲有界（缺省 `DefaultCapacity` 256），满了抛异常而不是丢事件 |
| 仓储 | `IRepository<TEntity, TKey>` | 按实体登记（`AddRepository<TEntity, TKey>()`，或用生成器的 `AddGeneratedRepositories()`）；可恢复的失败返回 `Result`；不暴露 `IQueryable` |
| 规约 | `ISpecification<T>`、`Specification<T>`、`Specification` | `And`、`Or`、`Not` 组合；`IsSatisfiedBy` 在内存判定，`EntityQuery<T>.Where` 交给 Provider 翻译成 SQL |
| 工作单元 | `IUnitOfWork` | 管道的 Transaction 阶段每次调用开一个，处理器只决定成败 |
| 乐观并发 | `IHasConcurrencyStamp` | 写回时戳不符返回 `PERSISTENCE_CONFLICT_001` |
| 审计字段、软删除、租户 | `IHasCreationTime`、`IHasModificationTime`、`ISoftDeletable`、`IMultiTenant` | 字段由 Provider 写入，不由领域代码赋值 |

下面的订单聚合把这些放在一起：状态只经 `Pay` 改，不变量在方法里检查，付款成功记一条 `OrderPaid`；登记时把仓储与事件映射一起声明。

```csharp
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Events;
using XiHan.Framework.Domain.ValueObjects;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Repositories;

// 值对象：没有标识，按值相等，不可变
public sealed record Money(decimal Amount, string Currency) : IValueObject;

public enum OrderStatus { Placed, Paid }

// 聚合根：外界只经它的方法改状态，不变量在方法里检查
public sealed class Order : IAggregateRoot<Guid>, IMultiTenant, IHasConcurrencyStamp
{
    private readonly DomainEventBuffer _events = new();

    public Guid Id { get; init; }
    public string TenantId { get; set; } = string.Empty;
    public string ConcurrencyStamp { get; set; } = string.Empty;

    // 持久化映射有公开 setter 的属性：值对象拆成两列落库
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "CNY";
    public OrderStatus Status { get; set; }

    public Money Total => new(Amount, Currency);
    public IReadOnlyList<IDomainEvent> DomainEvents => _events.Items;

    public bool Pay(Money paid, DateTimeOffset now)
    {
        // 不变量：只有待支付的订单能付款，金额与币种必须一致
        if (Status != OrderStatus.Placed || paid != Total)
        {
            return false;
        }

        Status = OrderStatus.Paid;
        _events.Add(new OrderPaid(Id, paid.Amount, now));
        return true;
    }

    public void ClearDomainEvents() => _events.Clear();
}

public sealed record OrderPaid(Guid OrderId, decimal Amount, DateTimeOffset OccurredAt) : IDomainEvent;

[JsonSerializable(typeof(OrderPaid))]
internal sealed partial class OrdersJsonContext : JsonSerializerContext;

public static class OrdersRegistration
{
    public static IServiceCollection AddOrders(this IServiceCollection services)
    {
        // 仓储按实体登记；聚合记录的 OrderPaid 在提交前发到 orders 主题
        services.AddRepository<Order, Guid>();
        services.AddDomainEvent<OrderPaid>("orders", "orders.paid", OrdersJsonContext.Default.OrderPaid, static paid => $"order/{paid.OrderId:N}");
        return services;
    }
}
```

在操作里 `FindAsync` 取出订单、调用 `Pay`、再 `UpdateAsync` 写回，处理器返回成功后 Transaction 阶段在提交之前把 `OrderPaid` 交给派发器；装配了发件箱时，事件与订单的修改落在同一个事务里。完整写法见[领域模型](/persistence/domain)、[仓储读写](/persistence/repositories)与[领域事件与发件箱](/messaging/domain-events)。

### 领域事件怎样流转

框架把领域事件当作**发给别的上下文的消息**来派发：`AddDomainEvent<TEvent>` 登记事件到主题与 CloudEvents 类型的映射，派发器把事件映射成信封、按主题批量发布。处理器是普通的消息处理器，在自己的调用、自己的工作单元里执行，与发出事件的那个事务分开。所以：

- 事件只随成功的写入发出：派发在提交之前，派发失败整次调用回滚；装配 `OutboxFeature` 后事件先写进发件箱表，与业务写入一起提交。
- 订阅方看到的是最终一致：处理器晚于原事务执行，失败按消息的重试与死信处理，要能承受重复投递，见[事件驱动](/concepts/event-driven)。
- 没有经仓储写入的聚合不会被登记，它的事件也不会派发；管道外（后台循环、单例服务）的写入没有 Transaction 阶段，要在提交前自己派发，见[工作单元与事务](/persistence/unit-of-work#在管道外开工作单元)。

### 需要应用自己做的

| 事项 | 怎么做 |
| --- | --- |
| 实体基类、审计基类 | 框架有意不提供。项目习惯基类时，在应用里定义一个实现若干协议接口的抽象类，框架只看接口 |
| 聚合边界的约束 | 框架不检查「一个事务只改一个聚合」，也不禁止给非聚合根登记仓储，边界靠约定与代码评审守住 |
| 用访问修饰符守护不变量 | 持久化按公开属性映射：SqlSugar Provider 只把有公开 setter 的非集合属性映射成列，EF Core 按它自己的约定。状态属性通常要保留公开 setter，「只经聚合方法修改」靠约定 |
| 值对象落库 | EF Core 在应用的 `DbContext` 里用 `OwnsOne` 或复杂类型配置；SqlSugar 拆成实体上的标量属性（如上例的 `Amount` 与 `Currency`），或序列化进一个 `[LongText]` 列 |
| 聚合内的子实体集合 | SqlSugar 与内存实现不映射集合属性。常见做法是把子实体也登记成实体，在聚合根所在的同一次调用（同一个工作单元、同一个事务）里一起写；用 EF Core 时可以在自己的 `DbContext` 里配导航 |
| 领域服务、工厂 | 没有专门的类型或标记接口，写成普通类登记进容器即可，见[依赖注入与控制反转](/concepts/dependency-injection) |
| 事件在同一事务里同步处理 | 框架的派发器只把事件发成消息。`IDomainEventDispatcher` 是持久化定义的契约（Preview），消息子系统用 `TryAddScoped` 登记它的实现，应用在 `AddDomainEvent` 之前登记自己的实现就能接管派发 |
| 限界上下文、防腐层 | 框架没有对应的类型。一个上下文通常对应一个特性或一组程序集（见[模块化](/concepts/modularity)与[特性与清单](/startup/features)），上下文之间经消息或操作契约集成，翻译层由应用自己写 |
| 事件溯源 | 框架不提供事件存储，聚合以当前状态落库 |

## 常见问题

### 一定要实现 `IAggregateRoot<TKey>` 吗

不是。实现 `IEntity<TKey>` 就能登记仓储、读写与查询；只有要记录领域事件的实体才需要 `IHasDomainEvents`，`IAggregateRoot<TKey>` 只是两者的组合，同时表达「这是聚合根」的意图。

### 仓储为什么不提供 `IQueryable`

`IQueryable` 会把 ORM 的翻译能力带进领域契约，换 Provider 时同一个查询的语义会变。仓储用规约与 `EntityQuery<T>` 表达常见查询；仓储表达不了的读取（多表连接、报表）直接用 Provider 的客户端（`DbContext`、`ISqlSugarClient`），这正是 [CQRS](/concepts/cqrs) 提倡的读写分开。

### 贫血模型就是错的吗

不是。规则少的实体用贫血模型配操作契约里的事务脚本，代码更短、更直接。问题只出在规则多起来以后仍然把规则散落在各个服务方法里。框架两种写法都支持，可以在同一个应用里按实体选择。

## 延伸阅读

- 站内：[领域模型](/persistence/domain)、[仓储读写](/persistence/repositories)、[工作单元与事务](/persistence/unit-of-work)、[领域事件与发件箱](/messaging/domain-events)、[Domain 包](/packages/domain)、[Persistence.Abstractions 包](/packages/persistence-abstractions)
- 相关概念：[CQRS](/concepts/cqrs)、[事件驱动](/concepts/event-driven)、[模块化](/concepts/modularity)、[多租户](/concepts/multi-tenancy)
- [设计面向 DDD 的微服务](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/ddd-oriented-microservice)、[设计微服务域模型](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/microservice-domain-model)、[实现值对象](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/implement-value-objects)、[领域事件的设计与实现](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/domain-events-design-implementation)
- [使用域分析为微服务建模](https://learn.microsoft.com/zh-cn/azure/architecture/microservices/model/domain-analysis)、[使用战术 DDD 设计微服务](https://learn.microsoft.com/zh-cn/azure/architecture/microservices/model/tactical-ddd)
- [维基百科：领域驱动设计](https://zh.wikipedia.org/wiki/领域驱动设计)
