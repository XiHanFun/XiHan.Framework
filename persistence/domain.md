来源：https://framework.docs.xihanfun.com/persistence/domain

# 领域模型

这一页讲怎样用 `XiHan.Framework.Domain` 定义实体与聚合：实体协议接口、值对象、领域事件缓冲与规约。读完它，你能写出一个多租户、带创建时间、可软删除、能记录领域事件的订单聚合，用规约表达查询条件，并知道聚合该划多大。写完实体之后怎样登记与读写，见下一页[持久化与 Provider](/persistence/overview)。

## 概念

实体、值对象、聚合、领域事件、规约这些词来自领域驱动设计，通用的解释见[领域驱动设计](/concepts/ddd)。这里只讲框架怎样落地它们：

| 概念 | 框架里的类型 | 一句话 |
| --- | --- | --- |
| 实体 | `IEntity<TKey>` | 有标识的对象，标识相同就是同一个实体，字段可以变 |
| 聚合根 | `IAggregateRoot<TKey>` | 一组实体的一致性边界与对外入口，也是领域事件的来源；仓储以聚合为单位读写 |
| 值对象 | `IValueObject` | 没有标识，按值相等，不可变；`record` 最合适 |
| 领域事件 | `IDomainEvent` | 聚合内已经发生的事实，提交前派发 |
| 规约 | `ISpecification<T>` | 一个能在内存里判定、也能翻译成 SQL 的条件 |

### 接口组合而不是基类

业务实体总要带一批公共字段：创建时间、修改时间、所属租户、并发戳、软删除标记。常见做法是让实体继承一个「什么都有」的基类，但 C# 只能单继承：不同组合要么拆成一串基类，要么每个实体都背着用不到的字段；基类如果来自某个 ORM，实体就和那个 ORM 绑死了。

框架把每一项能力拆成一个接口：要创建时间就实现 `IHasCreationTime`，要软删除就实现 `ISoftDeletable`。持久化 Provider 按实体实现了哪些接口维护对应字段、施加过滤，实体自己不写这些逻辑。

> 图：实体只声明实现哪些协议接口，对应字段由 Provider 按接口维护，实体不继承任何基类

| 做法 | 好处 | 代价 |
| --- | --- | --- |
| 协议接口组合（框架的做法） | 按需组合，不占用继承链；实体不依赖任何 ORM，同一个类在内存、EF Core、SqlSugar 上原样运行；Domain 包只依赖 Primitives | 每个实体都要声明这几个属性，样板多几行 |
| 继承一个审计基类 | 少写几行属性 | 占掉唯一的基类位；用不到的字段也带着；基类来自 ORM 时换不了 ORM |

样板嫌多时，在应用自己的领域层写一个抽象基类实现常用的几个接口，见下文[扩展与二次开发](#扩展与二次开发)。框架只看接口，不看继承关系。

### Domain 包里有什么

Domain 包里只有接口、一个有界的事件缓冲 `DomainEventBuffer` 和规约组合器 `Specification<T>`，没有实体基类，也没有审计基类：

| 包里有什么 | 命名空间 | 作用 |
| --- | --- | --- |
| 实体协议接口 | `XiHan.Framework.Domain.Entities` | 标识、聚合根、时间、租户、并发戳、软删除 |
| 领域事件 | `XiHan.Framework.Domain.Events` | `IDomainEvent`、`IHasDomainEvents`、`DomainEventBuffer` |
| 值对象 | `XiHan.Framework.Domain.ValueObjects` | 标记接口 `IValueObject` |
| 规约 | `XiHan.Framework.Domain.Specifications` | `ISpecification<T>`、`Specification<T>`、`Specification` |

## 快速开始

下面是 SimpleApp 的订单聚合：多租户、带创建时间、软删除，并在下单时记录一个领域事件。实体项目只需要 `dotnet add package XiHan.Framework.Domain`（引用了任何持久化包时它已经传递引入）。

```csharp
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Events;

namespace SimpleApp.Orders;

public sealed class Order : IAggregateRoot<Guid>, IMultiTenant, IHasCreationTime, ISoftDeletable
{
    // 事件缓冲以组合方式持有，容量缺省 256
    private readonly DomainEventBuffer _events = new();

    public Guid Id { get; init; }

    public string TenantId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public int Amount { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public bool IsDeleted { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    public IReadOnlyList<IDomainEvent> DomainEvents => _events.Items;

    public void Place(DateTimeOffset now) => _events.Add(new OrderPlaced(Id, now));

    public void ClearDomainEvents() => _events.Clear();
}

public sealed record OrderPlaced(Guid OrderId, DateTimeOffset OccurredAt) : IDomainEvent;
```

实体写好以后登记它（`AddRepository<Order, Guid>()`，或用生成器一次登记全部实体），并为 `OrderPlaced` 登记一个派发器；完整的 `Program.cs`、特性与调用结果见下一页的[最小示例](/persistence/overview#最小示例)。

登记并运行后，任何注入 `IRepository<Order, Guid>` 的操作都能读写订单：

- 新增时 `TenantId` 被写成当前租户、`CreatedAt` 被写成当前 UTC 时间；
- 删除只把 `IsDeleted` 置为 `true` 并写入 `DeletedAt`；
- 查询自动排除已删除与其他租户的订单；
- 订单上记录的 `OrderPlaced` 在提交前派发。

## 详细用法

### 实体协议

| 接口 | 成员 | 持久化子系统的行为 |
| --- | --- | --- |
| `IEntity<TKey>` | `TKey Id { get; }` | 标识。`TKey` 不能为 null；仓储另要求 `TKey : IEquatable<TKey>`（`Guid`、`long`、`int`、`string` 都满足） |
| `IAggregateRoot<TKey>` | 继承 `IEntity<TKey>` 与 `IHasDomainEvents` | 一致性边界与领域事件的来源；仓储写入成功后把它登记到工作单元，提交前派发它的事件 |
| `IHasCreationTime` | `DateTimeOffset CreatedAt` | 新增时写入当前 UTC 时间（取自容器里的 `TimeProvider`） |
| `IHasModificationTime` | `DateTimeOffset? ModifiedAt` | 更新时写入当前 UTC 时间 |
| `IHasConcurrencyStamp` | `string ConcurrencyStamp` | 新增与更新时刷新为新的 32 位十六进制串；更新游离实例时比对，不符返回 `PERSISTENCE_CONFLICT_001` |
| `ISoftDeletable` | `bool IsDeleted`、`DateTimeOffset? DeletedAt` | 删除只打标并写入删除时间；查询默认不返回已删除的实体 |
| `IMultiTenant` | `string TenantId` | 新增时写入当前租户；只对同一租户的调用可见；没有当前租户时新增返回 `PERSISTENCE_VALIDATION_001` |
| `IHasDomainEvents` | `DomainEvents`、`ClearDomainEvents()` | 尚未派发的事件与清空方法；通常经 `IAggregateRoot<TKey>` 获得 |

这些字段由持久化子系统写入，所以接口都声明了 `set`。应用不必、也不应自己赋值：

- 新增时 `TenantId` 被覆盖成当前租户，`CreatedAt` 与 `ConcurrencyStamp` 被重写；
- 更新时创建时间、租户与删除标记一律沿用存储里的值。

`ConcurrencyStamp` 与 `TenantId` 声明为非空 `string`：新增之前用 `string.Empty` 占位即可，Provider 会写入真实值。`Id` 建议用 `init`：标识在创建时由 `IIdGenerator<TKey>` 分配，之后不变，见[标识生成](/persistence/identifiers)。没有公开 setter 的属性（如 `DomainEvents`）不映射成列。

### 值对象

`IValueObject` 是一个空的标记接口。值对象用 `record` 声明，相等性按成员值比较，修改时用 `with` 派生新实例：

```csharp
using XiHan.Framework.Domain.ValueObjects;

namespace SimpleApp.Orders;

public sealed record Money(decimal Amount, string Currency) : IValueObject
{
    // 不同币种相加是编程错误，不做隐式换算
    public Money Add(Money other) => other.Currency == Currency
        ? this with { Amount = Amount + other.Amount }
        : throw new ArgumentException("The currencies must match.", nameof(other));
}
```

持久化约定不识别 `IValueObject`，也不自动展开值对象。值对象作为实体属性落库时，按所用 Provider 的方式配置映射：

- EF Core：在应用自己的 `DbContext.OnModelCreating` 里用 `OwnsOne` 或复杂类型配置，见 EF Core 文档的[从属实体类型](https://learn.microsoft.com/zh-cn/ef/core/modeling/owned-entities)。
- SqlSugar：把值对象拆成实体上的多个标量属性，或序列化成一个 `[LongText]` 列。

只在领域逻辑里使用、不落库的值对象不需要任何配置。

### 领域事件缓冲

领域事件实现 `IDomainEvent`（只有一个成员 `OccurredAt`，UTC 时间），建议用 `record`。聚合用 `DomainEventBuffer` 收集事件：

| 成员 | 说明 |
| --- | --- |
| `DomainEventBuffer()` / `DomainEventBuffer(int capacity)` | 无参构造用常量 `DomainEventBuffer.DefaultCapacity`（256）；容量小于 1 抛出 `ArgumentOutOfRangeException` |
| `Add(IDomainEvent)` | 按记录顺序追加；已达容量时抛出 `InvalidOperationException`，不静默丢弃 |
| `Items` | 尚未派发的事件，只读视图 |
| `Clear()` | 清空 |

缓冲不是线程安全的：聚合本来就只在一个调用里使用。容量上限防止聚合在一次事务里无界累积事件；超限是用法错误，通常是聚合一直在记事件却没有经过提交。

事件从记录到发出的路径：

1. 聚合方法调用 `DomainEventBuffer.Add` 记录事件。
2. 操作经仓储新增、更新或删除这个聚合；写入成功后，仓储把聚合登记到工作单元的 `DomainEvents`。
3. 处理器成功返回后、提交之前，Transaction 阶段把带有未派发事件的聚合交给 `IDomainEventDispatcher`。
4. 派发成功即清空各聚合的缓冲并提交；派发失败则回滚，调用以该失败结束。

没有经仓储写入的聚合不会被登记，它的事件也不会派发；管道之外的写入没有 Transaction 阶段，要在提交前自己派发，见[在管道外开工作单元](/persistence/unit-of-work#在管道外开工作单元)。

::: warning 记了事件就要有派发器
聚合记了事件、容器里却没有 `IDomainEventDispatcher` 时，调用以 `PERSISTENCE_VALIDATION_003` 结束、写入回滚。派发器由 Messaging 子系统的 `AddDomainEvent<TEvent>(...)` 注册（第一次调用时注册），事件到消息的映射见[领域事件与发件箱](/messaging/domain-events)。只在进程内使用缓冲、不想发消息的聚合，在写入之前自己 `ClearDomainEvents()`。
:::

### 规约

`ISpecification<T>` 把一个条件表示成表达式 `Criteria`：同一个条件既能用 `IsSatisfiedBy` 在内存里判定，也能交给查询提供器翻译成 SQL。`Specification<T>` 是它的实现，提供组合方法：

| 成员 | 说明 |
| --- | --- |
| `new Specification<T>(criteria)`、`Specification.Of<T>(criteria)` | 用表达式创建 |
| `Specification.All<T>()` | 恒真规约，按类型缓存同一实例 |
| `And(other)`、`Or(other)`、`Not()` | 组合成新规约；合并时把右侧表达式的参数替换成左侧参数，结果只有一个参数，EF Core 等 LINQ 提供器才能翻译 |
| `IsSatisfiedBy(candidate)` | 第一次调用时编译表达式并缓存委托；只交给提供器翻译的规约不付编译代价 |

```csharp
using XiHan.Framework.Domain.Specifications;

namespace SimpleApp.Orders;

public static class OrderSpecifications
{
    public static Specification<Order> AmountAtLeast(int amount) => Specification.Of<Order>(o => o.Amount >= amount);

    public static Specification<Order> Named(string name) => new(o => o.Name == name);
}

// 规约类也可以继承 Specification<T>，给常用条件起名字
public sealed class LargeOrders() : Specification<Order>(static o => o.Amount >= 1000);
```

组合后的规约既能判定单个对象，也能传给仓储查询：

```csharp
using SimpleApp.Orders;
using XiHan.Framework.Persistence.Abstractions.Queries;

var order = new Order { Name = "VIP", Amount = 120 };
var vip = OrderSpecifications.AmountAtLeast(100).And(OrderSpecifications.Named("VIP"));
var matched = vip.IsSatisfiedBy(order);   // true
var others = EntityQuery.All<Order>().Where(vip.Not());
```

#### 规约里能写什么

`Criteria` 最终由 Provider 执行：内存实现编译后在内存里判定，EF Core 与 SqlSugar 翻译成 SQL。所以表达式里只用 Provider 能翻译的成员与运算：相等、比较、`&&` / `||` / `!`、字符串的 `Contains` / `StartsWith` / `EndsWith`、集合的 `Contains`。两条经常用到的规则：

- 可空值类型与 `null` 的比较（`o.DeletedAt == null`）在三个 Provider 上都按是否有值判定。SqlSugar Provider 在翻译前会把它改写成能正确翻译的判空，并把逻辑非下推到叶子，判空与取反嵌套在 `&&` / `||` 里也照常翻译。
- 字符串的 `Contains`、`StartsWith`、`EndsWith` 按字面匹配，与 .NET 的语义一致：关键字里的 `%`、`_` 不是通配符。各库的大小写规则与通配写法见[仓储读写](/persistence/repositories#规约里的字符串匹配)。

仓储查询已经自动施加软删除与租户过滤，规约里只写业务条件。`Persistence.Generators` 会为实现 `ISoftDeletable` 或 `IMultiTenant` 的实体生成 `<实体>Filters` 规约（`NotDeleted`、`ForTenant(tenantId)`、`ActiveFor(tenantId)`），用于内存判定或在 Provider 原生查询里复用同一条件，见 [Persistence.Generators 包](/packages/persistence-generators)。

## 进阶与大型项目

### 聚合划多大

仓储以聚合为单位读写，工作单元以一次调用为单位提交，所以聚合的边界直接决定了锁的粒度与事务的大小：

- **一次调用只改一个聚合**是最稳的默认：并发冲突只发生在真正改同一个聚合的两个调用之间，回滚的范围也最小。跨聚合的一致性用领域事件做最终一致，见[事件驱动](/concepts/event-driven)。
- **聚合之间用标识引用**（`Guid CustomerId`），不持有对方的对象引用。仓储按聚合读写，不加载导航属性；对象引用在 EF Core 上还会被当成导航属性建关系，把两个聚合的写入缠在一起。
- **聚合保持小**：只把必须一起保持不变量的实体放进同一个聚合。一个订单有上万行明细时，明细通常应是独立聚合，而不是订单的集合属性。
- **事件缓冲的容量是信号**：一个聚合在一次调用里记了上百个事件，多半是聚合划得太大，或把批处理塞进了一次调用。确实需要时用 `DomainEventBuffer(capacity)` 调大，不要绕开上限。

### 并发戳给谁

`IHasConcurrencyStamp` 防的是「读出、改、写回」之间别人已经改过：

- 有人工编辑界面的聚合（表单打开几分钟再提交）实现它，并把 `ConcurrencyStamp` 随表单带到前端、提交时带回来。
- 只追加不修改的实体（日志、流水）、只由一个后台任务写的实体不需要它。
- 冲突不要在循环里重试覆盖，把 `PERSISTENCE_CONFLICT_001` 返给调用方，让对方重新加载。

### 领域层的项目组织

- 领域项目只引用 `XiHan.Framework.Domain`（以及需要时的 `Persistence.Abstractions` 来写规约查询），不引用任何 Provider 包。实体、值对象、事件、规约都放在这里，换 Provider 时不动。
- 规约按聚合集中在一个静态类（如 `OrderSpecifications`）或起名的规约类里，操作与后台任务复用同一条条件，不在各处重写表达式。
- 字符串属性用 `[StringLength]` / `[MaxLength]` 声明长度，建表时两个关系型 Provider 都按它定列宽，见[建表约定与索引](/persistence/schema)。

## 扩展与二次开发

Domain 包本身没有需要实现的扩展点，扩展都发生在应用的领域层：

- **应用自己的审计基类**：框架只看接口，所以可以写一个实现常用接口的抽象类，减少样板。下面的基类同时持有事件缓冲，子类用 `Raise` 记录事件：

  ```csharp
  using XiHan.Framework.Domain.Entities;
  using XiHan.Framework.Domain.Events;

  namespace SimpleApp.Common;

  // 应用自己的审计基类：框架只看实体实现了哪些协议接口，不关心继承关系
  public abstract class AuditedAggregate<TKey> : IAggregateRoot<TKey>, IHasCreationTime, IHasModificationTime, IHasConcurrencyStamp
      where TKey : notnull
  {
      private readonly DomainEventBuffer _events = new();

      public required TKey Id { get; init; }

      public DateTimeOffset CreatedAt { get; set; }

      public DateTimeOffset? ModifiedAt { get; set; }

      public string ConcurrencyStamp { get; set; } = string.Empty;

      public IReadOnlyList<IDomainEvent> DomainEvents => _events.Items;

      public void ClearDomainEvents() => _events.Clear();

      protected void Raise(IDomainEvent domainEvent) => _events.Add(domainEvent);
  }

  public sealed class Customer : AuditedAggregate<Guid>, IMultiTenant
  {
      public string TenantId { get; set; } = string.Empty;

      public string Name { get; set; } = string.Empty;

      public void Rename(string name, DateTimeOffset now)
      {
          Name = name;
          Raise(new CustomerRenamed(Id, name, now));
      }
  }

  public sealed record CustomerRenamed(Guid CustomerId, string Name, DateTimeOffset OccurredAt) : IDomainEvent;
  ```

  基类必须是 `abstract`：生成器把非抽象、非静态、实现了 `IEntity<TKey>` 的类都当成实体登记，非抽象的泛型基类会让生成代码编译失败，见 [Persistence.Generators](/packages/persistence-generators)。

- **起名的规约**：继承 `Specification<T>`（如上文的 `LargeOrders`），或实现 `ISpecification<T>` 自己给出 `Criteria` 与 `IsSatisfiedBy`。仓储查询只读 `Criteria`。
- **领域事件的去处**：缺省的派发器把事件发成消息；要换成别的去处（进程内处理、写审计表），实现 `IDomainEventDispatcher` 并注册，见[工作单元与事务](/persistence/unit-of-work#扩展与二次开发)。

## 常见问题

### 实体可以用 `record` 吗

可以。生成器与 Provider 都接受 `class` 与 `record class`；值类型（`struct`、`record struct`）不行，仓储要求实体是类，生成器对它报 `XHP004`。注意 `record` 的值相等语义与实体的标识相等语义不同：用 `record` 时不要依赖 `Equals` 判断「同一实体」，比较 `Id`。

### `IHasConcurrencyStamp` 一定要实现吗

不是。没有并发戳的实体更新时不做乐观并发比对，后写覆盖先写。需要「读出后改、写回时发现别人已改过」这种保护的实体才实现它，见上文[并发戳给谁](#并发戳给谁)。

### 新增时我给 `TenantId` 赋了值，为什么没生效

租户只由 Provider 写：新增时写成工作单元的当前租户，调用方实例上的值一律不生效；更新与删除沿用存储里的租户。这保证了一个调用不能把数据写进别的租户。要为指定租户写数据（如后台任务），开一个带 `TenantId` 的工作单元，见[在管道外开工作单元](/persistence/unit-of-work#在管道外开工作单元)。

### 领域事件为什么没有发出去

逐项检查：聚合是否经仓储写入（直接改了对象却没有调用 `UpdateAsync` 的不会被登记）；调用是否成功结束（失败即回滚，不派发）；是否用 `AddDomainEvent<TEvent>(...)` 登记了这种事件；写入是否发生在管道之外（那里要自己派发）。

## 延伸阅读

- 下一页：[持久化与 Provider](/persistence/overview)，讲仓储、工作单元与三个 Provider 的选择与启用
- 相关页：[仓储读写](/persistence/repositories)、[工作单元与事务](/persistence/unit-of-work)、[领域事件与发件箱](/messaging/domain-events)、[领域驱动设计](/concepts/ddd)
- 相关包：[Domain](/packages/domain)、[Persistence.Abstractions](/packages/persistence-abstractions)、[Persistence.Generators](/packages/persistence-generators)
- 规范：RFC-0005《领域协议与持久化》
- 外部：[设计面向 DDD 的微服务](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/ddd-oriented-microservice)、[领域事件：设计和实现](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/domain-events-design-implementation)、[领域驱动设计（维基百科）](https://zh.wikipedia.org/wiki/领域驱动设计)
