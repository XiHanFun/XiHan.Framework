来源：https://framework.docs.xihanfun.com/packages/persistence-generators

# XiHan.Framework.Persistence.Generators

持久化的 Roslyn 源生成器：从本项目实现 `IEntity<TKey>` 的实体类生成仓储登记、EF Core 实体登记与软删除 / 租户过滤规约。以分析器形式引用，只在编译期运行，不进入运行时依赖。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Persistence.Generators` |
| 环层 | 工具链 |
| 能力 | — |
| 特性入口 | — |
| 配置节 | —（读取 MSBuild 属性 `RootNamespace`） |
| 依赖 | `Microsoft.CodeAnalysis.CSharp`（仅编译期）；生成的代码引用 `XiHan.Framework.Domain` 与 `XiHan.Framework.Persistence.Abstractions`，引用了 EF Core 时还引用 `Microsoft.EntityFrameworkCore` |
| AOT | 生成器本身不适用（`IsAotCompatible` 为 `false`，以 `netstandard2.0` 发布，在编译器里运行）；生成的代码是显式的闭合泛型登记，不含反射，可用于 Native AOT 应用 |
| 稳定性 | —（编译期组件，不标注 `[ApiLevel]`）；生成代码调用的 `AddRepository<TEntity, TKey>`、`Specification<T>` 为 Stable |

## 概念

实体多了以后，逐个写 `AddRepository<TEntity, TKey>()` 与 `modelBuilder.Entity<T>()` 容易漏：漏了仓储登记，运行时解析不到 `IRepository<TEntity, TKey>`；漏了模型登记，EF Core 不建表。生成器在编译期扫描本项目的实体类，把这些登记写成普通的 C# 代码：

- 不用运行时反射扫描程序集，启动不变慢，裁剪与 Native AOT 不受影响；
- 新加一个实体类，下次编译登记就自动出现；
- 实体写错（多个键类型、嵌套类、值类型）在编译期就报错，而不是运行时才发现没有登记。

> 图：生成器在编译期找出本项目实现 IEntity&lt;TKey&gt; 的实体，写出一个 GeneratedEntities.g.cs；EF Core 的登记与过滤规约按条件出现

### 生成物

全部输出写进一个文件 `GeneratedEntities.g.cs`：

| 生成物 | 何时生成 | 命名空间与可访问性 | 内容 |
| --- | --- | --- | --- |
| `GeneratedEntities.AddGeneratedRepositories(this IServiceCollection)` | 至少有一个合格的实体 | 项目的根命名空间，`public` | 为每个实体调用一次 `AddRepository<TEntity, TKey>()`，返回 `services` |
| `GeneratedEntities.ApplyGeneratedEntities(this ModelBuilder)` | 编译能看到 EF Core 的 `Microsoft.EntityFrameworkCore.ModelBuilder` | 同上 | 为每个实体 `modelBuilder.Entity<T>()`，返回 `modelBuilder` |
| `GeneratedEntities.ApplyGeneratedEntities(this ModelBuilder, DatabaseFacade database)` | 还能看到 `Persistence.EntityFrameworkCore` 的 `ModelBuilderExtensions`（取代上一行的无参版本） | 同上 | 登记全部实体后调用 `ApplyPersistenceConventions(modelBuilder, database)`：并发戳设为并发令牌，租户与软删除列建索引，`[EntityIndex]` 声明的索引照建，软删除实体的唯一索引按数据库加条件，多租户实体加租户查询过滤器，SQLite 上的时刻存成 UTC ticks 整数 |
| `<实体>Filters` 静态类 | 实体实现 `ISoftDeletable` 或 `IMultiTenant`，且实体所在命名空间里没有同名类型 | 实体所在命名空间；实体是 `public` 时为 `public`，否则 `internal` | `NotDeleted`（属性，软删除实体）、`ForTenant(tenantId)`（多租户实体）、两者都实现时还有 `ActiveFor(tenantId)`，都是 `Specification<T>` |

生成的类带 `[GeneratedCode]` 与 `[ExcludeFromCodeCoverage]`。生成的登记与手写的 `AddRepository` 完全等价，仍是逐个闭合泛型的显式注册。

### 用不用生成器

| | 手写登记 | 生成器 |
| --- | --- | --- |
| 实体少（一两个） | 简单直观 | 多一个包，收益不大 |
| 实体多、分散在多个功能区 | 容易漏，漏了运行时才发现 | 新实体编译后自动登记 |
| 按条件登记（某些实体只在某个特性里登记、登记到命名连接） | 可以 | 生成的方法登记本项目全部实体、不带命名连接，这类实体放到不引用生成器的项目里手写 |
| 实体写错 | 运行时或建表时才暴露 | 编译期诊断 `XHP001`–`XHP004` |

## 何时使用

实体超过几个，或分散在多个功能区时用它代替手写登记。只有一两个实体的项目手写 `AddRepository` 即可，效果相同。实体要登记到命名连接（`AddRepository<TEntity, TKey>(connection)`）时手写，生成的登记不带连接。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Persistence.Generators
```

包是开发依赖（`DevelopmentDependency`），生成器只在编译期运行。建议在引用上写 `PrivateAssets="all"`，不让它传递给引用你项目的项目：

```xml
<PackageReference Include="XiHan.Framework.Persistence.Generators" PrivateAssets="all" />
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。以项目引用接入源码时写成分析器引用：

```xml
<ProjectReference Include="../../src/XiHan.Framework.Persistence.Generators/XiHan.Framework.Persistence.Generators.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

然后在特性的 `Configure` 里调用生成的登记方法（SimpleApp 的 `OrdersFeature`）：

```csharp
public void Configure(FeatureContext context)
{
    // 登记代码由 Persistence.Generators 从实体类生成（Order : IAggregateRoot<Guid>）
    context.Services.AddGeneratedRepositories();
}
```

`GeneratedEntities` 在项目的根命名空间里，调用处所在的命名空间不在它之下时加上对应的 `using`。

EF Core 应用在 `OnModelCreating` 里调用生成的模型登记：

```csharp
using Microsoft.EntityFrameworkCore;

namespace SimpleApp;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    // 登记本程序集全部实体，并应用持久化约定
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyGeneratedEntities(Database);
}
```

## 生成规则

### 哪些类型是实体

生成器只看本项目的源码，不看引用的程序集。一个类型声明成为候选要同时满足：

1. 是 `class`、`record`（`record class`）或 `struct` / `record struct` 声明，并且写了基类列表（`: …`）；
2. 不是 `abstract`，也不是 `static`；
3. 直接或间接（经 `IAggregateRoot<TKey>`，或经实现了它的基类）实现 `XiHan.Framework.Domain.Entities.IEntity<TKey>`。

候选再逐个校验：值类型报 `XHP004`，键类型不唯一报 `XHP001`，嵌套类型或不是 `public` / `internal` 报 `XHP002`，有问题的不登记。分部类型的多个声明只登记一次。

继承自抽象基类的实体照常登记：`Customer : AuditedAggregate` 的基类列表只写了基类，但基类实现了 `IAggregateRoot<Guid>`，`Customer` 就是候选；抽象的 `AuditedAggregate` 本身不登记。

::: warning 泛型实体类要声明成 abstract
非抽象的泛型类（`class Box<T> : IEntity<Guid>`）也是候选，生成的 `AddRepository<Box<T>, Guid>` 里的 `T` 无法解析，编译报 `CS0246`。泛型类只用作实体基类时声明成 `abstract`，由具体的子类作实体。
:::

### 输出

- 实体按完整类型名的序数顺序输出，结果稳定，便于在差异里审阅。
- 没有合格的实体时（或编译看不到 `IEntity<TKey>`）不生成任何文件，项目里也就没有 `GeneratedEntities`。
- 根命名空间取 MSBuild 属性 `RootNamespace`；为空时取程序集名；两者都没有时用 `Generated`。名字会整理成合法的命名空间：去掉标识符里不能有的字符，数字开头或空段补 `_`，C# 关键字段加 `@`，例如 `My-App.2nd` 生成在 `MyApp._2nd` 里。

想看生成了什么，在项目里打开 `EmitCompilerGeneratedFiles`：

```xml
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
</PropertyGroup>
```

编译后文件在 `obj/<配置>/<目标框架>/generated/XiHan.Framework.Persistence.Generators/XiHan.Framework.Persistence.Generators.EntityGenerator/GeneratedEntities.g.cs`。SimpleApp 的输出节选（省去特性与注释，`Order` 是软删除、多租户的聚合）：

```csharp
namespace SimpleApp
{
    public static class GeneratedEntities
    {
        public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddGeneratedRepositories(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)
        {
            global::XiHan.Framework.Persistence.Abstractions.Repositories.RepositoryServiceCollectionExtensions.AddRepository<global::SimpleApp.Billing.Invoice, long>(services);
            global::XiHan.Framework.Persistence.Abstractions.Repositories.RepositoryServiceCollectionExtensions.AddRepository<global::SimpleApp.Orders.Order, global::System.Guid>(services);
            return services;
        }

        public static global::Microsoft.EntityFrameworkCore.ModelBuilder ApplyGeneratedEntities(this global::Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder, global::Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade database)
        {
            modelBuilder.Entity<global::SimpleApp.Billing.Invoice>();
            modelBuilder.Entity<global::SimpleApp.Orders.Order>();
            return global::XiHan.Framework.Persistence.EntityFrameworkCore.ModelBuilderExtensions.ApplyPersistenceConventions(modelBuilder, database);
        }
    }
}

namespace SimpleApp.Orders
{
    public static class OrderFilters
    {
        public static global::XiHan.Framework.Domain.Specifications.Specification<global::SimpleApp.Orders.Order> NotDeleted { get; } = new global::XiHan.Framework.Domain.Specifications.Specification<global::SimpleApp.Orders.Order>(static entity => !entity.IsDeleted);

        public static global::XiHan.Framework.Domain.Specifications.Specification<global::SimpleApp.Orders.Order> ForTenant(string tenantId) => new global::XiHan.Framework.Domain.Specifications.Specification<global::SimpleApp.Orders.Order>(entity => entity.TenantId == tenantId);

        public static global::XiHan.Framework.Domain.Specifications.Specification<global::SimpleApp.Orders.Order> ActiveFor(string tenantId) => NotDeleted.And(ForTenant(tenantId));
    }
}
```

## 使用示例

仓储查询已经自动按当前租户与软删除过滤，生成的规约用于内存判定，或在 Provider 原生查询里补上同一条件：

```csharp
using Microsoft.EntityFrameworkCore;
using SimpleApp.Orders;

// 内存里筛一批已经取出的订单
var active = loaded.Where(OrderFilters.ActiveFor("acme").IsSatisfiedBy).ToList();

// 直接查 DbContext 时没有仓储的过滤，用同一条规约补上
var count = await db.Set<Order>().Where(OrderFilters.ActiveFor("acme").Criteria).CountAsync(cancellationToken);
```

`loaded` 是一组 `Order`，`db` 是应用的 `AppDbContext`。`OrderFilters.NotDeleted` 也能直接传给 `EntityQuery<T>.Where`，在设了 `IncludeDeleted = true` 的查询里再按需收窄。

## 诊断

诊断类别都是 `XiHan`，帮助链接指向包内 README。有错误的实体不进生成的登记；`XHP001`、`XHP002`、`XHP004` 是错误，项目编译失败，改正后自动恢复登记。

| 诊断 | 级别 | 触发条件 | 处理 |
| --- | --- | --- | --- |
| `XHP001` | Error | 实体类经多个 `IEntity<TKey>` 声明了不同的键类型（如同时实现 `IEntity<int>` 与 `IEntity<long>`） | 只实现一个 `IEntity<TKey>` |
| `XHP002` | Error | 实体类是嵌套类型，或可访问性不是 `public` / `internal`，生成的登记代码访问不到它 | 换成顶层的 `public` 或 `internal` 类 |
| `XHP003` | Warning | 要生成的 `<实体>Filters` 与实体所在命名空间里已有的类型同名 | 该实体的过滤规约不生成，仓储与模型登记照常生成；改名已有类型，或保留自己写的那个 |
| `XHP004` | Error | 值类型（`struct`、`record struct`）实现了 `IEntity<TKey>`，而仓储要求实体是类 | 改成 `class` 或 `record class` |

编译输出的样子：

```text
E.cs(4,15): error XHP004: 'Point' implements IEntity<TKey> but is a value type; repositories require a class or record class
E.cs(7,21): warning XHP003: Filters for entity 'Item' were not generated because type 'Demo.ItemFilters' already exists
```

## 进阶与大型项目

- **按项目分登记**：生成器只看本项目的源码。实体分在多个项目里时，每个项目各自引用生成器、各自得到一个 `GeneratedEntities`，由该项目的特性调用自己的 `AddGeneratedRepositories()`。
- **根命名空间不要重名**：两个项目的 `RootNamespace` 相同时，各自生成的 `GeneratedEntities` 同名，宿主项目同时引用二者会撞类型。每个项目保持自己的根命名空间。
- **特殊登记放在别处**：要登记到命名连接、或只在某个条件下登记的实体，放到不引用生成器的项目里手写 `AddRepository`。留在同一个项目里时，生成的方法已把它登记到缺省连接，再手写登记到命名连接会抛出 `ArgumentException`：一个实体只能有一个落点。
- **审阅生成结果**：大的重构（改命名空间、拆项目）前后各打开一次 `EmitCompilerGeneratedFiles` 比对输出，确认登记的实体集合没有意外变化。

## 扩展点

生成器没有配置项与扩展接口：输入只有实体类与 `RootNamespace`。想调整的通常是下面几处：

- 某个实体的过滤规约想自己写：在实体所在命名空间放一个同名的 `<实体>Filters` 类，生成器报 `XHP003` 并让出这个名字；不想看到警告时用 `.editorconfig` 把 `dotnet_diagnostic.XHP003.severity` 设为 `none`。
- 某些实体不想被登记：把它们放到不引用生成器的项目，或声明成抽象基类由子类作实体。
- 写自己的源生成器：参照 `EntityGenerator` 的增量写法（`IIncrementalGenerator` + `SyntaxProvider`），见[写一个特性](/extending/feature)与 [Roslyn 源生成器（Microsoft 文档）](https://learn.microsoft.com/zh-cn/dotnet/csharp/roslyn-sdk/source-generators-overview)。

## 常见问题

### 引用了生成器，却找不到 `AddGeneratedRepositories`

依次检查：项目里有没有合格的实体（抽象类、静态类不算）；有没有 `XHP001`、`XHP002`、`XHP004` 错误让唯一的实体被排除；调用处是否 `using` 了项目的根命名空间。没有合格实体时生成器不输出文件。

### 加了 EF Core，`ApplyGeneratedEntities` 却要一个 `DatabaseFacade` 参数

项目同时引用了 `Persistence.EntityFrameworkCore`，生成的版本会应用持久化约定，约定按数据库决定软删除实体唯一索引的条件，所以要 `Database`。在 `OnModelCreating` 里传 `Database` 即可。

### 生成的代码报 `CS0246`，找不到类型 `T`

项目里有非抽象的泛型实体类。把它声明成 `abstract`，用具体子类作实体。

### 为什么实体已经登记了，`<实体>Filters` 却没有生成

实体既不是软删除也不是多租户时不生成规约；有同名类型时报 `XHP003` 后不生成。

## 相关

- [持久化与 Provider](/persistence/overview)、[领域模型](/persistence/domain)、[EF Core Provider](/persistence/entity-framework-core)、[项目结构](/getting-started/project-structure)
- 相关包：[Persistence.Abstractions](/packages/persistence-abstractions)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[Domain](/packages/domain)、[Kernel.Generators](/packages/kernel-generators)
- 规范：RFC-0005《领域协议与持久化》的「实体登记」一节
- 外部：[源生成器概述](https://learn.microsoft.com/zh-cn/dotnet/csharp/roslyn-sdk/source-generators-overview)
