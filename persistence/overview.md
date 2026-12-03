来源：https://framework.docs.xihanfun.com/persistence/overview

# 持久化与 Provider

这一页讲持久化子系统的骨架：仓储与工作单元是什么、能力 `persistence.relational` 由谁提供、内存、EF Core、SqlSugar 三个 Provider 怎么选怎么启用、实体怎样登记，以及配置、健康项与错误码各在哪里查。读完它，你能让一个带实体的应用在内存实现上跑起来，并知道换成真实数据库要改哪几行。前置知识是上一页[领域模型](/persistence/domain)与[能力图谱与 Provider](/startup/capabilities)。

## 概念

业务代码直接依赖某个 ORM，会把查询、事务与审计字段的维护散落在每个操作里：换数据库要改一遍，写测试要先起数据库，多租户过滤漏写一处就是数据泄露。框架把这些收进一层稳定契约：

- 操作里只注入 `IRepository<TEntity, TKey>` 读写实体；
- 事务由管道的 Transaction 阶段自动开启与提交；
- 创建时间、租户、软删除、并发戳按实体实现的协议由 Provider 维护。

契约在 `Persistence.Abstractions` 里，三个 Provider 通过同一套一致性用例，业务代码换 Provider 不改。

> 图：操作只依赖 Persistence.Abstractions 的契约，Transaction 阶段管事务，Provider 把契约落到具体存储上

| 术语 | 类型 | 说明 |
| --- | --- | --- |
| 仓储 | `IRepository<TEntity, TKey>` | 聚合的集合视图：查找、查询、计数、新增、更新、删除，以及对应的批量方法。不暴露 `IQueryable` |
| 查询 | `EntityQuery<TEntity>` | 不可变的过滤、排序、分页描述，过滤条件是规约 |
| 工作单元 | `IUnitOfWork` | 一次调用的事务边界，作用域生命周期；仓储只在活动的工作单元里工作 |
| 标识生成 | `IIdGenerator<TKey>` | 应用侧生成主键；Provider 缺省注册 UUID v7 |
| 协议约定 | `PersistenceConventions` | Provider 共用的规则：按实体实现的接口写创建时间、修改时间、租户、并发戳，执行软删除与租户匹配 |
| 能力 ID | `persistence.relational@1` | 由 Provider 提供，业务特性在清单里声明依赖它；`persistence.document@1` 预留，框架没有它的 Provider |

仓储按实体实现的协议维护公共字段，可恢复的失败（标识重复、不存在、并发冲突、缺租户）以 `Result` 返回，不抛异常。仓储只在活动的工作单元里工作：管道的 Transaction 阶段为每次调用开启工作单元，操作契约里注入的仓储直接可用；在它之外使用仓储抛出携带 `PERSISTENCE_UNAVAILABLE_001` 的 `FrameworkException`，后台任务里怎样自己开工作单元见[工作单元与事务](/persistence/unit-of-work#在管道外开工作单元)。

### 仓储与 Provider 客户端怎么分工

仓储刻意只做聚合的读写，不暴露 `IQueryable`：`IQueryable` 把 ORM 的表达式翻译能力泄漏进业务契约，换 Provider 时查询语义会变。仓储覆盖不了的查询（连接多表的报表、聚合统计、全表导出）直接用 Provider 的客户端：EF Core 的 `DbContext`、SqlSugar 的 `ISqlSugarClient`，它们与仓储共享同一个工作单元与事务。

| | 仓储 | Provider 客户端 |
| --- | --- | --- |
| 适合 | 按聚合的增删改查、分页列表 | 多表连接、统计、投影、流式导出、按条件批量更新 |
| 换 Provider | 不改 | 要改 |
| 协议字段、软删除、租户、实体过滤器 | 自动维护与施加 | 要自己加（生成的 `<实体>Filters` 规约、直查入口可以帮忙） |
| 测试 | 内存实现即可 | 要真实数据库 |

这就是写模型与读模型分开的思路：写入走仓储保证规则一致，复杂读取按需直达存储。更完整的讨论见 [CQRS](/concepts/cqrs)。

## 选择 Provider

> 图：自上而下逐条判断，第一条符合的就是建议的 Provider；换 Provider 不改操作代码，只改装配与连接配置

| Provider | 包 | 清单角色 | 适用 | Native AOT |
| --- | --- | --- | --- | --- |
| 内存 | `XiHan.Framework.Persistence.InMemory` | `default` | 开发、原型与测试；进程退出即丢失 | 兼容 |
| EF Core | `XiHan.Framework.Persistence.EntityFrameworkCore` | `provider` | 新项目；应用持有自己的 `DbContext`，用 EF Core 迁移管理表结构 | 不兼容 |
| SqlSugar | `XiHan.Framework.Persistence.SqlSugar` | `provider` | 已有 SqlSugar 代码的项目；多库、按时间分表、差异日志、读写分离、运行时数据源 | 不兼容 |

`Profiles.Standard` 已包含内存实现。应用再 `UseFeature` 一个显式 Provider 就顶替它，被顶替的默认实现不装配、不启动。三个 Provider 通过同一套 `Persistence.Conformance` 用例，业务代码（实体、仓储调用、查询）换 Provider 时不改。两个关系型 Provider 的细节对比见 [EF Core Provider](/persistence/entity-framework-core) 与 [SqlSugar Provider](/persistence/sqlsugar)。

::: warning 内存仓储只用于开发与测试
内存实现每种实体一张有界的表（缺省 100000 条），数据只在进程内，多实例之间互不可见；读写交出与存入的都是浅复制的副本，引用类型字段不在隔离范围内。生产环境装配 EF Core 或 SqlSugar Provider。
:::

::: code-group

```csharp [内存]
// 什么都不用做：UseStandardProfile() 已经装配了 InMemoryPersistenceFeature。
// 不用 Standard 组合时单独装配：
using XiHan.Framework.Persistence.InMemory;
using XiHan.Framework.Profiles.Minimal;

builder.AddXiHan(x => x
    .UseMinimalProfile()
    .UseFeature<InMemoryPersistenceFeature>());
```

```csharp [EF Core]
// dotnet add package XiHan.Framework.Persistence.EntityFrameworkCore
// dotnet add package Microsoft.EntityFrameworkCore.Sqlite（或别的 EF Core 驱动）
using Microsoft.EntityFrameworkCore;
using XiHan.Framework.Persistence.EntityFrameworkCore;

builder.AddXiHan(x => x
    .UseStandardProfile()
    // 显式 Provider 顶替 Standard 里的内存默认实现
    .UseFeature(new EntityFrameworkCorePersistenceFeature<AppDbContext>(
        static (binding, options) => options.UseSqlite(binding.ValueOrThrow().Value))));
```

```csharp [SqlSugar]
// dotnet add package XiHan.Framework.Persistence.SqlSugar
using SqlSugar;
using XiHan.Framework.Persistence.SqlSugar;

builder.AddXiHan(x => x
    .UseStandardProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    })));
```

:::

EF Core 的 `AppDbContext` 是应用自己的 `DbContext`，在 `OnModelCreating` 里登记实体，写法见 [EF Core Provider](/persistence/entity-framework-core)。两个关系型 Provider 的连接串都来自绑定 `db`（配置键 `XiHan:Bindings:db`），见[连接与运行时数据源](/persistence/connections)。

## 最小示例

从零建一个能下单的应用：`Order` 聚合、一个下单操作、一个登记它们的特性，跑在 Standard 组合自带的内存实现上。新建项目并装包：

```bash
dotnet new web -n SimpleApp -f net10.0
cd SimpleApp
dotnet add package XiHan.Framework.Profiles.Standard
dotnet add package XiHan.Framework.Protocols.Http
dotnet add package XiHan.Framework.Kernel.Generators
dotnet add package XiHan.Framework.Persistence.Generators
```

两个生成器是开发期依赖，`dotnet add package` 自动给它们加上 `PrivateAssets`。`Order` 聚合照抄上一页[领域模型的快速开始](/persistence/domain#快速开始)，放进 `Orders/Order.cs`。再加下面几个文件：

::: code-group

```csharp [Orders/CreateOrder.cs]
using System.ComponentModel.DataAnnotations;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace SimpleApp.Orders;

public sealed record PlaceOrderRequest([Required, StringLength(64, MinimumLength = 1)] string Name, [Range(1, 1_000_000)] int Amount);

public sealed record OrderResponse(Guid Id, string Name, int Amount, DateTimeOffset CreatedAt);

[Operation(Id, Expose = Expose.Http | Expose.Grpc | Expose.Mcp, Permission = "orders.write")]
public sealed class CreateOrder(IRepository<Order, Guid> orders, IIdGenerator<Guid> ids, TimeProvider clock) : IOperation<PlaceOrderRequest, OrderResponse>
{
    public const string Id = "orders.create";

    public async ValueTask<Result<OrderResponse>> HandleAsync(PlaceOrderRequest request, InvocationContext context)
    {
        // 标识在应用侧生成，领域事件里就能带上它
        var order = new Order { Id = ids.NewId(), Name = request.Name, Amount = request.Amount };
        order.Place(clock.GetUtcNow());

        // 仓储返回 Result 而不是抛异常：失败直接作为操作结果，Transaction 阶段据此回滚
        var added = await orders.AddAsync(order, context.CancellationToken);
        return added.IsFailure ? added.Error! : new OrderResponse(order.Id, order.Name, order.Amount, order.CreatedAt);
    }
}
```

```csharp [Orders/OrdersFeature.cs]
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace SimpleApp.Orders;

public sealed class OrdersFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.simpleapp.orders",
        Package = "SimpleApp",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            // 按能力 ID 依赖持久化，不点名 Provider
            new CapabilityRequirement(PersistenceCapabilities.Relational, PersistenceCapabilities.Version),
            new CapabilityRequirement(MessagingCapabilities.Queue, MessagingCapabilities.Version),
        ],
        Contributes = new Contributions { Permissions = ["orders.read", "orders.write"] },
        Entry = typeof(OrdersFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        // 由 Persistence.Generators 生成：登记本程序集全部实体的仓储
        context.Services.AddGeneratedRepositories();
        // 订单记录的 OrderPlaced 在提交前发到 orders 主题；同时注册领域事件派发器
        context.Services.AddDomainEvent<OrderPlaced>("orders", "orders.placed", AppJsonContext.Default.OrderPlaced);
        context.AddPermission(new PermissionDefinition("orders.read", "Read orders"));
        context.AddPermission(new PermissionDefinition("orders.write", "Write orders"));
        context.AddGeneratedOperations();
    }
}
```

```csharp [AppJsonContext.cs]
using System.Text.Json.Serialization;
using SimpleApp.Orders;

namespace SimpleApp;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PlaceOrderRequest))]
[JsonSerializable(typeof(OrderResponse))]
[JsonSerializable(typeof(OrderPlaced))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
```

```csharp [Program.cs]
using SimpleApp.Orders;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(x => x
    .UseStandardProfile()             // 已含内存持久化，开箱即用
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<OrdersFeature>());

var app = builder.Build();

app.UseXiHan();
app.MapXiHanHealth();
app.MapXiHanOperations();

app.Run();
```

```json [appsettings.json]
{
  "XiHan": {
    "MultiTenancy": {
      "Tenants": {
        "acme": { "DisplayName": "Acme Corp" }
      }
    },
    "Security": {
      "InMemory": {
        "Principals": {
          "alice": { "ApiKey": "dev-alice-key", "Roles": "editor", "Tenant": "acme" }
        },
        "AnyTenantGrants": {
          "role": { "editor": "orders.read,orders.write" }
        }
      }
    }
  }
}
```

:::

几处要点：

- 特性按能力 ID 声明依赖 `persistence.relational@1`，不点名 Provider；`AddGeneratedRepositories()` 由生成器从 `Order : IAggregateRoot<Guid>` 生成，手写等价于 `context.Services.AddRepository<Order, Guid>()`。
- `Order.Place` 记录了领域事件，所以要用 `AddDomainEvent<OrderPlaced>(...)` 登记派发器；漏了它，调用以 `PERSISTENCE_VALIDATION_003` 结束、写入回滚，见[工作单元与事务](/persistence/unit-of-work#领域事件在提交前派发)。
- `appsettings.json` 里的租户、主体与授予给内存的多租户与安全实现用：`alice` 属于租户 `acme`、持有 `orders.write`。配置方式见[认证](/security/authentication)与[授权与权限](/security/authorization)。

运行并调用：

```bash
dotnet run --urls http://localhost:5000

curl -X POST http://localhost:5000/orders -H "Authorization: ApiKey dev-alice-key" \
     -H "Content-Type: application/json" -d '{"name":"VIP","amount":120}'
# 201 {"id":"01a23b0a-a499-7e41-84ad-32e89ae5851a","name":"VIP","amount":120,"createdAt":"2026-12-03T08:34:42.9708253+00:00"}

curl -X POST http://localhost:5000/orders -H "Content-Type: application/json" -d '{"name":"VIP","amount":120}'
# 401 SECURITY_DENIED_001：匿名调用到不了 Transaction 阶段
```

HTTP 适配器按操作 ID 推出 `POST /orders`。响应里的 `id` 是一个按时间递增的 UUID v7，`createdAt` 是 Provider 写入的当前 UTC 时间；订单的 `TenantId` 已被写成 `acme`。再加上[仓储读写](/persistence/repositories#最小示例)里的 `orders.search`，就能按租户查回它。

换成 EF Core 或 SqlSugar 时操作代码一行不改，只改 `Program.cs` 里的 `UseFeature` 与连接配置（上文[选择 Provider](#选择-provider)）。操作契约的声明方式见[操作契约](/web/operations)。

## 登记实体

Provider 不扫描程序集，也不注册开放泛型：应用逐个登记实体，Provider 在配置阶段为每个登记注册闭合泛型的 `IRepository<TEntity, TKey>`。这样换 Provider 不改登记代码，也不需要反射，Native AOT 可用。

1. 实体实现 `IEntity<TKey>`（或 `IAggregateRoot<TKey>`）。
2. 调用 `services.AddRepository<TEntity, TKey>()`。可以在 `AddXiHan()` 之前调用，也可以在特性的 `Configure` 里调用；Provider 装配之后再登记的实体立即注册。
3. 装配一个持久化 Provider 的特性。

| 登记方法 | 说明 |
| --- | --- |
| `AddRepository<TEntity, TKey>(services)` | 登记到默认连接；同一实体重复登记只记一次 |
| `AddRepository<TEntity, TKey>(services, connection)` | 登记到命名连接；连接名为空白，或同一实体再登记到另一个连接，抛出 `ArgumentException`。命名连接怎样配置见[连接与运行时数据源](/persistence/connections) |
| `AddGeneratedRepositories()` | `Persistence.Generators` 生成，为本程序集每个实体调用一次 `AddRepository`，见 [Persistence.Generators](/packages/persistence-generators) |

实体多了以后用生成器：它还生成 EF Core 的模型登记与软删除、租户过滤规约。内存实现不支持命名连接，登记到命名连接的实体在内存实现上启动即失败（`PERSISTENCE_UNAVAILABLE_008`）。

## 配置

本页的示例只用到一个键：关系型 Provider 的连接绑定 `XiHan:Bindings:db`，见[连接与运行时数据源](/persistence/connections)。其余的键各在所属包的参考页：

- 内存实现的容量上限：[Persistence.InMemory](/packages/persistence-inmemory#配置)
- 建表开关、健康探测间隔、命名连接，以及 SqlSugar 的命令超时与从库：[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[Persistence.SqlSugar](/packages/persistence-sqlsugar)
- 运行时数据源与雪花标识：[Persistence.Abstractions](/packages/persistence-abstractions#配置)

非法值在启动配置阶段抛出 `ArgumentException`，不回退到缺省值。配置模型本身见[配置模型与选项](/configuration/options)。

## 健康项

每个 Provider 登记一个健康项：

| Provider | 健康项 | 什么时候 Degraded |
| --- | --- | --- |
| 内存 | `persistence.inmemory.capacity` | 任一张表满 |
| EF Core | `persistence.entityframeworkcore.database` | 启动时探一次，之后按间隔在后台重探，连不上 |
| SqlSugar | `persistence.sqlsugar.database`（配了从库时另有 `persistence.sqlsugar.replicas`） | 同上 |

Degraded 时应用仍在服务。健康项的汇总见[生命周期与健康](/startup/lifecycle)。

## 进阶与大型项目

- **按聚合写、按需读**：写入一律走仓储，保证协议字段、租户与并发戳的规则一致；报表与统计用 Provider 客户端直查，并用生成的 `<实体>Filters` 规约或 Provider 的直查入口补上租户与软删除条件，见[仓储读写](/persistence/repositories#软删除与租户过滤)。
- **读调用声明只读**：动词为 `get` / `list` 的操作自动只读，自定义动词的查询在 `[Operation]` 上加 `ReadOnly = true`。只读调用开只读工作单元、不开数据库事务；SqlSugar 配了从库时只读工作单元读从库，见[只读操作与只读工作单元](/persistence/unit-of-work#只读操作与只读工作单元)。
- **事务保持短**：一次调用一个工作单元。大批量导入、全表清理这类长活拆成多次调用，或在后台任务里分批各开一个工作单元，不要在一个事务里写几十万行，见[工作单元与事务](/persistence/unit-of-work#进阶与大型项目)。
- **多库与分库**：按实体登记到命名连接、按租户落到分片库，见[连接与运行时数据源](/persistence/connections)与[租户分片与分库](/multi-tenancy/sharding)。
- **多实例部署**：内存实现的数据只在一个进程里，多实例必须换关系型 Provider；用雪花标识时机器位也要跨实例协调，见[标识生成](/persistence/identifiers)。
- **Native AOT**：两个关系型 Provider 都不兼容 AOT。要发布 AOT 的应用只能用内存实现，或自己写一个兼容 AOT 的 Provider。

## 扩展与二次开发

- **给某个实体加专用查询**：写一个注入 `IRepository<TEntity, TKey>` 的服务，把常用查询起名，操作注入它而不是到处拼 `EntityQuery`：

  ```csharp
  using SimpleApp.Orders;
  using XiHan.Framework.Domain.Specifications;
  using XiHan.Framework.Persistence.Abstractions.Queries;
  using XiHan.Framework.Persistence.Abstractions.Repositories;

  public sealed class OrderCatalog(IRepository<Order, Guid> orders)
  {
      // 金额不小于 minAmount 的前 20 条，按金额倒序；租户与软删除过滤由仓储施加
      public ValueTask<IReadOnlyList<Order>> LargestAsync(int minAmount, CancellationToken cancellationToken)
          => orders.ListAsync(
              EntityQuery.All<Order>()
                  .Where(Specification.Of<Order>(o => o.Amount >= minAmount))
                  .OrderBy(static o => o.Amount, descending: true)
                  .Page(0, 20),
              cancellationToken);
  }
  ```

  它是作用域服务（`services.AddScoped<OrderCatalog>()`），与仓储同在一次调用的工作单元里。
- **替换某个实体的仓储实现**：三个 Provider 都用 `TryAddScoped` 注册 `IRepository<TEntity, TKey>`，应用在 `AddXiHan()` 之前自己注册的实现优先。替换实现必须保持仓储契约的全部语义（协议字段、过滤、批量逐项结果），通常不值得，优先用上一条。
- **行级数据范围**：按实体登记实体过滤器，仓储自动施加，见[实体过滤器](/persistence/repositories#实体过滤器)。
- **写自己的 Provider**：实现一个提供 `persistence.relational@1` 的特性，要点见 [Persistence.Abstractions 的扩展点](/packages/persistence-abstractions#扩展点)与[写一个 Provider](/extending/provider)，再通过 `Persistence.Conformance` 的用例，见[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 为什么不暴露 `IQueryable`

`IQueryable` 把 ORM 的表达式翻译能力泄漏进业务契约，换 Provider 时查询语义会变。仓储用规约与 `EntityQuery` 表达常见查询；仓储覆盖不了的查询直接注入 `DbContext` 或 `ISqlSugarClient`，它们不带仓储施加的软删除与租户过滤，缺的条件要自己加，见[仓储读写](/persistence/repositories#软删除与租户过滤)。

### 装了 EF Core 包，解析出来的仓储还是内存实现

只装包不会生效，要在 `AddXiHan` 里 `UseFeature` 那个 Provider 的特性。启动日志的能力图谱里 `persistence.relational@1` 后面应当是 `xihan.persistence.entityframeworkcore`（或 `xihan.persistence.sqlsugar`），而不是 `xihan.persistence.inmemory`。

### 调用 `IRepository` 抛出 `PERSISTENCE_UNAVAILABLE_001`

没有活动的工作单元：仓储在 Transaction 阶段之外被使用了，常见于后台服务、`IHostedService` 或单例里直接注入仓储。改用 `UnitOfWorkScope.RunAsync` 在新作用域里开工作单元，见[在管道外开工作单元](/persistence/unit-of-work#在管道外开工作单元)。

### 解析不到 `IRepository<Order, Guid>`

依赖注入报找不到某个实体的仓储，说明这个实体没有登记：检查是否调用了 `AddRepository` 或 `AddGeneratedRepositories()`，以及生成器是否看得到这个实体（实体必须是非抽象的顶层类，诊断见 [Persistence.Generators](/packages/persistence-generators#诊断)）。

## 延伸阅读

- 下一页：[仓储读写](/persistence/repositories)，讲查找、查询、分页、写入与批量方法
- 相关页：[工作单元与事务](/persistence/unit-of-work)、[标识生成](/persistence/identifiers)、[领域事件与发件箱](/messaging/domain-events)、[租户解析与隔离](/multi-tenancy/resolution)、[CQRS](/concepts/cqrs)
- 相关包：[Persistence.Abstractions](/packages/persistence-abstractions)、[Persistence.InMemory](/packages/persistence-inmemory)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.Generators](/packages/persistence-generators)
- 错误码：[Persistence.Abstractions 的错误码表](/packages/persistence-abstractions#错误码)
- 规范：RFC-0005《领域协议与持久化》、`conventions/batch-first.md`《批量优先》
- 外部：[设计基础结构持久性层](https://learn.microsoft.com/zh-cn/dotnet/architecture/microservices/microservice-ddd-cqrs-patterns/infrastructure-persistence-layer-design)、[Entity Framework Core 文档](https://learn.microsoft.com/zh-cn/ef/core/)、[SqlSugar 官网](https://www.donet5.com/)
