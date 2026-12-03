来源：https://framework.docs.xihanfun.com/packages/domain

# XiHan.Framework.Domain

领域契约包：实体协议、值对象标记、领域事件与规约。只有接口与零依赖的组合器，没有实体基类，供定义聚合的应用与持久化子系统共同引用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Domain` |
| 环层 | Ring 2（抽象） |
| 能力 | —（纯编译期契约，没有清单） |
| 特性入口 | — |
| 配置节 | — |
| 依赖 | `XiHan.Framework.Primitives` |
| AOT | 兼容 |
| 稳定性 | Stable（全部公开类型） |

## 概念

实体按需实现协议接口，持久化 Provider 按实体实现的接口维护对应字段：`IHasCreationTime` 的创建时间、`IHasModificationTime` 的修改时间、`IHasConcurrencyStamp` 的并发戳、`ISoftDeletable` 的删除标记、`IMultiTenant` 的租户。聚合根 `IAggregateRoot<TKey>` 用组合方式持有 `DomainEventBuffer` 收集领域事件，提交前由 Transaction 阶段派发。`Specification<T>` 把条件表示成表达式，同一条件既能在内存判定，也能交给查询提供器翻译。

> 图：Domain 只有协议接口、有界的事件缓冲与规约组合器，只依赖 Primitives；持久化与消息按这些接口工作

本包刻意只放契约：

- 不提供实体基类、审计基类：C# 单继承，协议接口按需组合不占用继承链；需要基类时应用自己写，见[领域模型的扩展与二次开发](/persistence/domain#扩展与二次开发)。
- 不提供仓储与查询：它们在 [Persistence.Abstractions](/packages/persistence-abstractions)，领域项目不必为了写实体就引用持久化。
- 不依赖任何 ORM 或框架运行时：同一个实体类在内存、EF Core、SqlSugar 三个 Provider 上原样运行。

实体、聚合、值对象这些概念的一般解释见[领域驱动设计](/concepts/ddd)，框架里的写法与取舍见[领域模型](/persistence/domain)。

## 何时使用

定义实体、聚合、值对象与查询条件时引用它。只用持久化的应用不必单独引用：`Persistence.Abstractions` 与 `Profiles.Standard` 已传递引用本包。

把领域层拆成单独项目时，领域项目只引用本包（需要写 `EntityQuery` 时再加 `Persistence.Abstractions`），不引用任何 Provider 包。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Domain
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包没有特性，不需要 `UseFeature`，也没有配置项。

## 主要类型

| 类型 | 命名空间 | 说明 |
| --- | --- | --- |
| `IEntity<TKey>` | `XiHan.Framework.Domain.Entities` | 有标识的实体，成员 `TKey Id { get; }`，`TKey : notnull` |
| `IAggregateRoot<TKey>` | `XiHan.Framework.Domain.Entities` | 聚合根：`IEntity<TKey>` + `IHasDomainEvents` |
| `IHasCreationTime` | `XiHan.Framework.Domain.Entities` | `DateTimeOffset CreatedAt`，新增时写入 |
| `IHasModificationTime` | `XiHan.Framework.Domain.Entities` | `DateTimeOffset? ModifiedAt`，更新时写入 |
| `IHasConcurrencyStamp` | `XiHan.Framework.Domain.Entities` | `string ConcurrencyStamp`，新增与更新时刷新，更新时比对；新增前用 `string.Empty` 占位 |
| `ISoftDeletable` | `XiHan.Framework.Domain.Entities` | `bool IsDeleted`、`DateTimeOffset? DeletedAt`，删除只打标 |
| `IMultiTenant` | `XiHan.Framework.Domain.Entities` | `string TenantId`，新增时写入当前租户，查询按当前租户过滤；调用方给的值不生效 |
| `IDomainEvent` | `XiHan.Framework.Domain.Events` | 领域事件，成员 `DateTimeOffset OccurredAt`（UTC） |
| `IHasDomainEvents` | `XiHan.Framework.Domain.Events` | `DomainEvents`（尚未派发的事件）与 `ClearDomainEvents()` |
| `DomainEventBuffer` | `XiHan.Framework.Domain.Events` | 有界事件缓冲：`Add`、`Items`、`Clear`，缺省容量 `DefaultCapacity`（256） |
| `IValueObject` | `XiHan.Framework.Domain.ValueObjects` | 值对象标记，配合 `record` 取得值相等 |
| `ISpecification<T>` | `XiHan.Framework.Domain.Specifications` | `Criteria` 表达式与 `IsSatisfiedBy` |
| `Specification<T>` | `XiHan.Framework.Domain.Specifications` | 规约实现：`And`、`Or`、`Not`，可继承 |
| `Specification` | `XiHan.Framework.Domain.Specifications` | 工厂：`All<T>()`（恒真，按类型缓存）、`Of<T>(criteria)` |

各接口由持久化 Provider 怎样维护，见[领域模型的实体协议](/persistence/domain#实体协议)。

## 使用示例

带软删除、创建时间与领域事件的聚合：

```csharp
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Events;

namespace SimpleApp.Payments;

public sealed class Payment : IAggregateRoot<Guid>, IHasCreationTime, ISoftDeletable
{
    // 一笔支付的事件很少，容量给小一些也够
    private readonly DomainEventBuffer _events = new(capacity: 16);

    public Guid Id { get; init; }

    public decimal Amount { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public bool IsDeleted { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    public IReadOnlyList<IDomainEvent> DomainEvents => _events.Items;

    public void Refund(DateTimeOffset now) => _events.Add(new PaymentRefunded(Id, Amount, now));

    public void ClearDomainEvents() => _events.Clear();
}

public sealed record PaymentRefunded(Guid PaymentId, decimal Amount, DateTimeOffset OccurredAt) : IDomainEvent;
```

规约的组合与内存判定：

```csharp
using SimpleApp.Payments;
using XiHan.Framework.Domain.Specifications;

var large = Specification.Of<Payment>(p => p.Amount >= 1000m);
var recent = Specification.Of<Payment>(p => p.CreatedAt >= DateTimeOffset.UtcNow.AddDays(-7));
var largeOrOld = large.Or(recent.Not());

var payment = new Payment { Amount = 50m, CreatedAt = DateTimeOffset.UtcNow.AddDays(-30) };
var matched = largeOrOld.IsSatisfiedBy(payment);   // true：不是近 7 天的
```

同一条规约也能传给仓储：`EntityQuery.All<Payment>().Where(largeOrOld)`，见[仓储读写](/persistence/repositories)。

## 行为与限制

- `DomainEventBuffer` 的容量小于 1 时构造抛出 `ArgumentOutOfRangeException`；已达容量时 `Add` 抛出 `InvalidOperationException`，不丢弃事件。缓冲不是线程安全的，聚合在一个调用里使用。
- `Specification<T>` 第一次 `IsSatisfiedBy` 时编译 `Criteria` 并缓存委托；只交给查询提供器的规约不编译。`And` / `Or` 把右侧表达式的参数替换为左侧参数，组合结果只有一个参数，能被 EF Core 等 LINQ 提供器翻译。
- 规约里只用目标 Provider 能翻译的成员与运算；可空值类型与 `null` 的比较在三个持久化 Provider 上都按是否有值判定。
- 接口只描述字段，不含行为：字段何时写入、怎样过滤由持久化 Provider 按 RFC-0005 执行，见[持久化与 Provider](/persistence/overview)。
- `IValueObject` 不参与任何持久化映射：值对象落库按所用 Provider 的方式配置。
- 实体必须是类（`class` 或 `record class`）：仓储约束 `TEntity : class`，值类型的实体会被生成器以 `XHP004` 拒绝。

## 扩展点

本包没有需要实现的服务接口，扩展发生在应用自己的领域层：

| 扩展 | 做法 |
| --- | --- |
| 公共字段的基类 | 写一个实现若干协议接口的 `abstract` 类，实体继承它；框架只看接口 |
| 起名的规约 | 继承 `Specification<T>`，或实现 `ISpecification<T>` 给出 `Criteria` 与 `IsSatisfiedBy` |
| 事件的容量 | 用 `DomainEventBuffer(capacity)` 按聚合给出上限 |
| 事件的去处 | 实现 `Persistence.Abstractions` 的 `IDomainEventDispatcher`，见[工作单元与事务](/persistence/unit-of-work#扩展与二次开发) |

## 常见问题

### 为什么没有 `Entity<TKey>` 基类

基类会占用 C# 唯一的继承位，并把用不到的字段带给每个实体。协议接口让实体按需组合，Provider 按接口维护字段；想少写样板时，在应用里写自己的基类即可，框架不关心继承关系。

### 规约在内存里判定和翻译成 SQL 的结果会不一样吗

表达式本身相同，但执行者不同：字符串比较的大小写规则由数据库决定，内存实现按 .NET 自身的语义比较。跨库一致的写法见[仓储读写的字符串匹配](/persistence/repositories#规约里的字符串匹配)。

## 相关

- [领域模型](/persistence/domain)、[持久化与 Provider](/persistence/overview)、[工作单元与事务](/persistence/unit-of-work)、[领域驱动设计](/concepts/ddd)
- 相关包：[Persistence.Abstractions](/packages/persistence-abstractions)、[Persistence.Generators](/packages/persistence-generators)、[Primitives](/packages/primitives)
- 规范：RFC-0005《领域协议与持久化》
- 外部：[设计面向 DDD 的微服务](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/ddd-oriented-microservice)
