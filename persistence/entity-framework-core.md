来源：https://framework.docs.xihanfun.com/persistence/entity-framework-core

# EF Core Provider

这一页讲 `XiHan.Framework.Persistence.EntityFrameworkCore`：怎样让应用自己的 `DbContext` 接入框架的仓储与工作单元，约定替你做了什么、直接用 `DbContext` 时要自己补什么，以及迁移、连接池、命名连接与租户分库在大型项目里怎么安排。读完它，你能把在内存实现上跑通的应用切到 EF Core。前置知识是[持久化与 Provider](/persistence/overview)与[工作单元与事务](/persistence/unit-of-work)。

## 概念

EF Core 是 .NET 上最常用的对象关系映射（ORM），自带迁移、变更跟踪与完整的 LINQ 翻译（见 [EF Core 官方文档](https://learn.microsoft.com/zh-cn/ef/core/)）。框架不重新发明这些，而是在应用自己的 `DbContext` 之上补三样东西：

- **仓储**：`IRepository<TEntity, TKey>` 按实体协议维护公共字段（创建时间、修改时间、并发戳、租户、删除标记），并施加软删除与租户过滤。
- **事务型工作单元**：Transaction 阶段开工作单元，第一次写入才开数据库事务，处理器成功后提交、失败回滚。
- **建表约定**：`ApplyPersistenceConventions(Database)` 把并发戳、租户索引、`[EntityIndex]` 等协议映射进模型，索引名与 SqlSugar Provider 建出的相同。

模型、迁移与复杂查询仍是应用自己的 EF Core 代码；操作代码只依赖 `IRepository`，从内存实现换过来时一行不改。

### EF Core 还是 SqlSugar

两个关系型 Provider 实现同一份仓储与工作单元契约，差别在接入方式与多库能力：

> 图：三个持久化实现提供同一个能力 persistence.relational@1，操作代码不变；差别在建模方式、多库能力与数据库覆盖面

选择建议：

- 新项目、团队熟悉 EF Core、表结构想用迁移管理、一次调用只读写一个库：选 EF Core。
- 一次业务事务要同时写平台库与租户分片库、要在业务事务里读写命名连接上的表、要按时间分表、读写分离、差异日志，或要运行时数据源与读库结构（代码生成器、零代码平台）：选 [SqlSugar Provider](/persistence/sqlsugar)。
- 要 Native AOT 发布：两个关系型 Provider 都不兼容，标注为 AOT 兼容的持久化实现只有内存实现。

### 一个作用域一个 DbContext

> 图：一个作用域只有一个应用的 DbContext：仓储、工作单元与应用注入的上下文是同一个实例，连接在工作单元开始时定下，第一次写入才开事务

特性以 `AddDbContext<TContext>` 注册应用的 `DbContext`（作用域生命期）。同一作用域里的仓储、`EntityFrameworkCoreUnitOfWork.Context` 与应用注入的 `TContext` 是同一个实例、同一个事务。连接在工作单元开始时选定，建出后不换：工作单元绑定了命名连接就建在命名连接上；否则调用带租户分片就建在分片库上；再否则用绑定 `db`。

| 优点 | 代价 |
| --- | --- |
| 模型、关系、值对象与迁移都是 EF Core 的常规写法 | 一个 `DbContext` 一个连接：一次调用要么全在默认库、要么全在分片库 |
| LINQ 翻译完整，复杂查询直接写在 `DbContext` 上 | 命名连接上的实体只能在绑定那个连接的单独工作单元里读写 |
| 各数据库的 EF Core Provider 与迁移工具成熟 | 没有读写分离、分表、运行时数据源与读库结构 |
| 只读调用不开事务，适合 SQLite 这类单写者数据库 | 不兼容 Native AOT |

## 最小示例

### 安装

```bash
dotnet add package XiHan.Framework.Persistence.EntityFrameworkCore
dotnet add package Microsoft.EntityFrameworkCore.Sqlite
```

本包不依赖任何数据库驱动，按所用数据库引用 EF Core 的数据库 Provider（`Microsoft.EntityFrameworkCore.Sqlite`、`Npgsql.EntityFrameworkCore.PostgreSQL`、`Microsoft.EntityFrameworkCore.SqlServer` 等，见 [EF Core 数据库提供程序](https://learn.microsoft.com/zh-cn/ef/core/providers/)）。SQLite 用较新的 `Microsoft.EntityFrameworkCore.Sqlite`：它带来的 `Microsoft.Data.Sqlite.Core` 修复了并发打开连接时两个连接可能共用一个原生连接的竞态（dotnet/efcore#39008）。

### 定义 DbContext 并装配特性

接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上，多三处：登记实体、`AddXiHan` 链上一个 `UseFeature`（其余特性照旧）、一个 `DbContext`：

::: code-group

```csharp [Program.cs]
using Microsoft.EntityFrameworkCore;
using SimpleApp;
using SimpleApp.Orders;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.EntityFrameworkCore;

builder.Services.AddRepository<Order, Guid>();
builder.AddXiHan(x => x
    .UseStandardProfile()
    // 显式 Provider 顶替 Standard 里的内存默认实现
    .UseFeature(new EntityFrameworkCorePersistenceFeature<AppDbContext>(
        static (binding, options) => options.UseSqlite(binding.ValueOrThrow().Value))));
```

```csharp [AppDbContext.cs]
using Microsoft.EntityFrameworkCore;
using SimpleApp.Orders;
using XiHan.Framework.Persistence.EntityFrameworkCore;

namespace SimpleApp;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>();
        // 在登记全部实体、配置完表名之后调用
        modelBuilder.ApplyPersistenceConventions(Database);
    }
}
```

```json [appsettings.json]
{
  "XiHan": {
    "Bindings": {
      "db": "Data Source=app.db"
    },
    "Persistence": {
      "EntityFrameworkCore": {
        "EnsureCreated": true
      }
    }
  }
}
```

:::

回调的第一个参数是 `Maybe<BindingValue>`：配置里有 `XiHan:Bindings:db` 时它的 `Value` 是连接串，缺失时为空，由回调自己决定连接；上例的 `ValueOrThrow()` 在缺失时抛出。

### 运行结果

启动时特性取一次模型（建模错误在这里失败），`EnsureCreated` 在 `app.db` 里建出 `Order` 表。`POST /orders` 的写入进入 SQLite，重启后数据仍在；`GET /orders` 只看到当前租户、未删除的订单。操作代码与内存实现时完全相同。

::: warning EnsureCreated 只用于开发与测试
`EnsureCreated` 只在库里一张表都没有时建表，不会给已有的表补列。生产环境不开它，表结构用 EF Core 迁移管理，见下文[表结构与迁移](#表结构与迁移)。
:::

## 应用自有 DbContext 与约定

特性以 `AddDbContext<TContext>` 注册应用的 `DbContext`，所以模型完全由应用定义：表名、列类型、关系、值对象的 `OwnsOne`、迁移，都按 EF Core 的常规做法。框架只要求在 `OnModelCreating` 末尾调用一次 `ApplyPersistenceConventions(Database)`，它对模型里已有的每个实体：

| 约定 | 内容 |
| --- | --- |
| `ConcurrencyStamp` | 设为并发令牌，最大长度 32 |
| `TenantId`、`IsDeleted` | 建索引 |
| 租户查询过滤器 | 多租户实体的继承根加名为 `xihan:tenant` 的查询过滤器：上下文在 XiHan 工作单元里时只看到工作单元租户的行，不在工作单元里的不过滤；实体已有匿名过滤器时建模抛出，给它起名即可 |
| `[EntityIndex]` | 映射为 `HasIndex(列).IsUnique(…).HasDatabaseName(名字)`，名字与 SqlSugar 建出的相同；软删除实体的唯一索引加 `HasFilter`，条件按 `Database.ProviderName` 写方言（Npgsql、SQLite、SQL Server），其余 Provider 建模时抛出 `PERSISTENCE_UNAVAILABLE_008` |
| `DateTimeOffset`（SQLite） | 与可空 `DateTimeOffset` 属性存成 UTC ticks 整数，应用已配转换的不动 |
| 字符串匹配（SQLite） | `Contains` / `StartsWith` / `EndsWith` 一律译成 `LIKE … ESCAPE '\'`，按字面匹配、只对 ASCII 字母不区分大小写 |

索引名取调用时的 `GetTableName()`，所以 `ToTable` 要在它之前配置；从属类型与共享类型实体跳过。索引的声明方式与各数据库的差异见[建表约定与索引](/persistence/schema)。

引用了 [Persistence.Generators](/packages/persistence-generators) 时，`OnModelCreating` 里换成生成的 `ApplyGeneratedEntities(Database)`，它登记本程序集的全部实体并接着调用 `ApplyPersistenceConventions(Database)`。生成的扩展方法在项目的根命名空间（`RootNamespace`）里：

```csharp
using Microsoft.EntityFrameworkCore;

namespace SimpleApp;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    // 登记本程序集全部实体，并应用持久化约定
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyGeneratedEntities(Database);
}
```

需要额外配置（值对象、关系、表名）时，先写自己的配置，最后再调 `ApplyGeneratedEntities(Database)`。

装配了用数据库存储的框架特性时，它们的记录类型也要登记进这个模型，迁移才会建出这些表：如 MultiTenancy.Database 的 `TenantRecord`、发件箱的 `OutboxMessage`、Workflow.Database 与 Scheduling.Database 的记录。生成器只登记本程序集的实体，框架记录要自己写 `modelBuilder.Entity<T>()`；没登记进模型的，第一次读写它时 EF Core 抛出 `InvalidOperationException`。

整数主键按 EF Core 约定由数据库生成；应用自己用 `IIdGenerator<long>` 生成整数标识时，在模型里配 `ValueGeneratedNever()`，见[标识生成](/persistence/identifiers)。

## 事务与仓储的行为

- **延迟开启事务**：只读过数据的调用不开事务，多个只读调用与一个写入调用能在 SQLite 这类单写者数据库上并存；第一次写入才开事务，用数据库的缺省隔离级别。
- **读己之写**：每次写入立即 `SaveChanges`，在本事务内可见，提交前对其他连接不可见。批量方法用一次 `IN` 查询取回目标行、逐项校验后一次 `SaveChanges`。
- **过滤**：软删除与租户过滤由仓储用 `EF.Property` 显式施加在每个查询上；应用直接用 `DbContext` 查询时只有租户查询过滤器，见下文[直接使用 DbContext](#直接使用-dbcontext)。
- **受保护的字段**：创建时间、租户与删除标记只由仓储写入。游离实例更新先比对并发戳，通过后把值复制到跟踪实例上，再把这几个字段恢复为原值。
- **按条件写入**：`UpdateWhereAsync`、`PurgeWhereAsync` 译成 `ExecuteUpdateAsync` / `ExecuteDeleteAsync`，一条语句写完；变更跟踪器里还没保存的改动先写入。它不经 `SaveChanges`，应用登记的 `SaveChangesInterceptor` 不触发，靠它填的修改人要在 `set` 里自己写。
- **锁行读取**：`FindForUpdateAsync`、`FindManyForUpdateAsync` 先发一条不改值的更新把行锁住，再重新读取；没有别的数据库专属写法。
- **提交与回滚**：提交时若还有绕过仓储改了而未保存的跟踪实体，先保存再提交；回滚即回滚事务并清空变更跟踪器。作用域结束时事务仍未提交，释放即回滚。
- **冲突**：并发戳冲突（`PERSISTENCE_CONFLICT_001`）、标识重复（`PERSISTENCE_CONFLICT_002`）、唯一键重复（`PERSISTENCE_CONFLICT_003`）与只读工作单元里的写入（`PERSISTENCE_UNEXPECTED_001`）各在什么情况下返回、之后工作单元处于什么状态，见 [Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore#行为与限制)。

## 直接使用 DbContext

仓储覆盖不了的查询直接注入应用的 `DbContext`。它与仓储共享同一个实例和同一个事务；多租户实体由全局查询过滤器 `xihan:tenant` 按工作单元的租户过滤，软删除不过滤，要自己加（或用生成的 `<实体>Filters` 规约）：

```csharp
using Microsoft.EntityFrameworkCore;

namespace SimpleApp.Orders;

public sealed class OrderReports(AppDbContext db)
{
    // 租户由全局查询过滤器按工作单元的租户过滤；软删除条件要自己写
    public Task<int> TotalAmountAsync(CancellationToken cancellationToken)
        => db.Set<Order>()
            .Where(static o => !o.IsDeleted)
            .SumAsync(static o => o.Amount, cancellationToken);
}
```

用 `builder.Services.AddScoped<OrderReports>()` 注册后在操作里注入。

::: warning 直接写入前先开事务
直接用 `DbContext` 写入之前，先调用本作用域 `EntityFrameworkCoreUnitOfWork` 的 `EnsureTransactionAsync`：写入这才在事务里，只读工作单元里也才会被拒绝。EF Core 的 `ExecuteUpdateAsync` / `ExecuteDeleteAsync` 同样绕过仓储：不维护修改时间与并发戳，`ExecuteDeleteAsync` 是物理删除；要按条件写入用仓储的 [`UpdateWhereAsync` 与 `PurgeWhereAsync`](/persistence/repositories#常用方法与按条件写入)。在管道外使用时要先开工作单元，见[在管道外开工作单元](/persistence/unit-of-work#在管道外开工作单元)。
:::

应用自己 `new` 出来、不在工作单元里的上下文不过滤租户；在工作单元里有意跨租户查询时，用 `IgnoreQueryFilters([ModelBuilderExtensions.TenantQueryFilter])` 只忽略这一个过滤器。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Bindings:db` | 字符串 | — | 连接绑定的主值，作为 `BindingValue.Value` 交给回调；绑定可选 |
| `XiHan:Persistence:EntityFrameworkCore:EnsureCreated` | 布尔 | `false` | 启动时对默认连接调用 `EnsureCreated` 建表，登记了实体的每个命名连接也各执行一次；只用于开发与测试 |
| `XiHan:Persistence:EntityFrameworkCore:HealthProbeIntervalSeconds` | 正数 | `15` | 健康项 `persistence.entityframeworkcore.database` 的重探间隔，也是单次探测的超时 |
| `XiHan:Persistence:EntityFrameworkCore:VerifiedShardCapacity` | 正整数 | `1024` | SQLite 上核对通过的租户分片库最多记多少个，见[已有 SQLite 库的时间列](/packages/persistence-entityframeworkcore#已有-sqlite-库的时间列) |
| `XiHan:Persistence:EntityFrameworkCore:Connections:<name>` | 字符串 | — | 命名连接，值是连接串，见下文[命名连接](#命名连接) |

命令超时、数据库 Provider 自己的选项都写在回调里，与直接用 EF Core 时一样：

```csharp
builder.AddXiHan(x => x
    .UseStandardProfile()
    .UseFeature(new EntityFrameworkCorePersistenceFeature<AppDbContext>(
        static (binding, options) => options.UseSqlite(
            binding.ValueOrThrow().Value,
            // 数据库 Provider 自己的选项照常写在这里
            static sqlite => sqlite.CommandTimeout(60)))));
```

::: danger 不要开重试执行策略
`EnableRetryOnFailure` 这类重试执行策略不支持用户发起的事务（见 [EF Core 连接复原](https://learn.microsoft.com/zh-cn/ef/core/miscellaneous/connection-resiliency)），而工作单元正是自己开事务：开了它，工作单元开出事务后的数据库操作会抛出 `InvalidOperationException`。瞬时故障的重试放在调用方，见[弹性](/common/resilience)。
:::

## 命名连接

在 `XiHan:Persistence:EntityFrameworkCore:Connections:<name>` 声明命名连接，值是连接串。EF Core 的规则是一个 `DbContext` 一个连接、建出后不换：`UnitOfWorkOptions { Connection = name }` 开启的工作单元把本作用域的 `DbContext` 建在那个连接上，事务只开在那个库上，回调收到的绑定主值换成那个连接串、属性沿用 `db` 绑定。所以登记到命名连接的实体（`AddRepository<TEntity, TKey>(connection)`）只能在绑定那个连接的工作单元里读写，普通工作单元里取用它的仓储抛出携带 `PERSISTENCE_UNAVAILABLE_008` 的 `FrameworkException`；要在业务事务里一起读写命名连接上的实体，用 [SqlSugar Provider](/persistence/sqlsugar)。

名字的规则与各种误用的结果见 [Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore#命名连接)。典型用途是 SQLite 上把工作流的租约表放到另一个库文件，见 [Workflow.Database](/packages/workflow-database)；配置与代码示例见[连接与运行时数据源](/persistence/connections#命名连接)。

## 租户分库

装配了 `multitenancy.sharding@1` 时，`DbContext` 选项按作用域构建：带分片的调用把分片绑定交给同一个回调，整个 `DbContext` 连到分片库，其余调用用默认连接。分片绑定的主值是租户的连接串，属性含 `tenant`、`provider`、租户的 `Shard.<key>` 透传属性，以及 `db` 绑定原有的属性：

```csharp
builder.AddXiHan(x => x
    .UseStandardProfile()
    .UseFeature(new EntityFrameworkCorePersistenceFeature<AppDbContext>(static (binding, options) =>
    {
        // 带分片的调用：Value 是租户的连接串，Properties 含 tenant、provider 与分片透传属性
        // 其余调用：Value 是 XiHan:Bindings:db
        var value = binding.ValueOrThrow();
        options.UseSqlite(value.Value);
    })));
```

EF Core 没有 SqlSugar Provider 那样按实体分库的落点规则：一次调用要么全在默认库，要么全在分片库。所以平台级的表（租户目录、权限授予等）不要放进分片调用要用的同一个 `DbContext` 里期待它们落回平台库。工作单元的租户必须是这个分片的租户，否则开始时抛出 `PERSISTENCE_VALIDATION_010`。分片库的表结构由应用管理，`EnsureCreated` 不建分片库的表；发件箱行也随带分片的调用落进分片库，分片库要建发件箱表。细节见[租户分片与分库](/multi-tenancy/sharding)。

## SQLite 注意事项

### 时间列存成 UTC ticks

EF Core 的 SQLite Provider 把 `DateTimeOffset` 存成文本，翻译不了大小比较与排序，而到期书签、按时间过滤与分页都要用到。`ApplyPersistenceConventions(Database)` 在 SQLite 上把模型里全部 `DateTimeOffset` 与可空 `DateTimeOffset` 属性存成 UTC ticks 整数：写入 `UtcTicks`、读回偏移为零的同一时刻，整数的比较与排序就是时刻的比较与排序。应用已配了值转换或存储类型的属性不动；其余数据库不动。

库是按 EF Core 缺省映射建出的（如接入框架之前已有的库），这类列还是文本，照整数读会被静默读成错误的时刻。特性启动时因此核对默认连接与每个命名连接上这类列的存储形式（租户分片库在首次绑定时核对），不符即启动失败（`PERSISTENCE_VALIDATION_008`，消息列出连接与不符的列）。核对的范围、分片库上失败的样子，以及怎么修（开发库删库重建；要留数据就重建表并把文本换算成 UTC ticks，附换算式与完整 SQL）见 [Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore#已有-sqlite-库的时间列)。

### 字符串匹配

EF Core 的 SQLite Provider 自己对 `Contains`、`StartsWith`、`EndsWith` 有三种大小写规则。特性只在 SQLite 上把这三个方法一律译成 `LIKE … ESCAPE '\'`：`%`、`_`、反斜杠按字面，只对 ASCII 字母不区分大小写，与 SqlSugar 在 SQLite 上同一套规则。范围是特性建出的 `DbContext` 上的全部 LINQ；不在范围内的情形与 `LIKE` 模式的长度上限见 [Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore#行为与限制)。

### 单写者

SQLite 只有一个写者：业务事务写过之后，同一个库文件上的另一个事务要等它结束。延迟开事务让只读调用不受影响；需要在业务事务进行中另行提交的数据（工作流租约）放到命名连接指向的另一个库文件。

## Native AOT 与不支持的能力

本包的 `IsAotCompatible` 是 `false`：EF Core 的运行时模型构建不满足 AOT 分析器。标注为 AOT 兼容的持久化实现只有内存实现；AOT 发布的整体要求见 [JSON 序列化与 Native AOT](/common/serialization)。

运行时数据源与库结构读取在 EF Core 上不支持，也不计划支持：`DataSourceRegistry` 的取用与测试连接、`ISchemaReader` 都返回 `PERSISTENCE_UNAVAILABLE_008`；实体目录 `IEntityCatalog` 取 `DbContext` 模型，可用。需要这两项的应用用 [SqlSugar Provider](/persistence/sqlsugar)。

## 错误码

| 错误码 | 什么时候出现 |
| --- | --- |
| `PERSISTENCE_CONFLICT_001` | 更新或删除时并发戳与库里不符 |
| `PERSISTENCE_CONFLICT_002` | 新增的标识已存在（含并发新增同一标识） |
| `PERSISTENCE_CONFLICT_003` | 撞上唯一索引，参数 `index` 是索引名 |
| `PERSISTENCE_UNEXPECTED_001` | 只读工作单元里写入 |
| `PERSISTENCE_VALIDATION_002` | 作用域里已经按别的连接建出 `DbContext` 再绑定命名连接 |
| `PERSISTENCE_VALIDATION_004` | 登记或绑定了没有声明的命名连接；绑定连接的工作单元里取用落在别处的实体 |
| `PERSISTENCE_VALIDATION_008` | SQLite 上时间列的存储形式不符 |
| `PERSISTENCE_VALIDATION_010` | 工作单元的租户与 `DbContext` 所在分片的租户不符 |
| `PERSISTENCE_UNAVAILABLE_003` | 健康探测连不上默认连接（健康项 Degraded） |
| `PERSISTENCE_UNAVAILABLE_008` | 不支持：普通工作单元里取用命名连接上的实体、Provider 不支持部分唯一索引、运行时数据源与读库结构 |

## 进阶与大型项目

### 表结构与迁移

生产环境用 EF Core 迁移（见 [EF Core 迁移概述](https://learn.microsoft.com/zh-cn/ef/core/managing-schemas/migrations/)）。约定是模型的一部分，`dotnet ef migrations add` 生成的迁移里已经有并发令牌、租户索引、`[EntityIndex]` 与 SQLite 上的整数时间列。迁移工具在设计期建 `DbContext`，给它一个设计期工厂最省心（见[设计时 DbContext 创建](https://learn.microsoft.com/zh-cn/ef/core/cli/dbcontext-creation)）：

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SimpleApp;

// 只给 dotnet ef 用：设计期建出 DbContext，连接串指向迁移的目标库
public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=app.db").Options);
}
```

多实例部署时不要让每个实例启动时各自执行迁移：在发布流水线里用 `dotnet ef database update` 或迁移包（`dotnet ef migrations bundle`）先把库升好，再滚动替换实例（见[应用迁移](https://learn.microsoft.com/zh-cn/ef/core/managing-schemas/migrations/applying)）。租户分片库要逐库执行同一份迁移：用租户目录列出带连接串的租户，对每个分片库各跑一次。

### 连接池与命令超时

`DbContext` 是作用域服务，每个调用一个实例；底层连接由 ADO.NET 连接池复用，池的大小写在连接串里（如 SQL Server 的 `Max Pool Size`，见 [SQL Server 连接池](https://learn.microsoft.com/zh-cn/dotnet/framework/data/adonet/sql-server-connection-pooling)）。连接池按连接串区分：每个租户分片库各有一个池，分片库越多，数据库端的总连接数越接近「分片数 × 每池上限 × 实例数」。租户很多时让几家租户共用一个分片库（分组分库），见[租户分片与分库](/multi-tenancy/sharding)。长查询的命令超时在回调里用数据库 Provider 的选项设置。

### 读写与一致性

EF Core Provider 只有一个连接，没有读写分离：读多写少、要把只读流量分给从库时用 [SqlSugar Provider 的读写分离](/persistence/sqlsugar#读写分离)。仓储的批量方法（`AddRangeAsync`、`UpdateRangeAsync`、`RemoveRangeAsync`）一次往返完成一批，循环调单条方法会让每条各 `SaveChanges` 一次。

### 监控

健康项 `persistence.entityframeworkcore.database` 启动时同步探一次，之后按 `HealthProbeIntervalSeconds` 在后台对默认连接 `CanConnect`；连不上为 Degraded，应用仍在服务。命名连接与分片库不在探测范围内，由各自的数据库监控覆盖。

## 扩展与二次开发

- **写自己的持久化 Provider**：实现 `IFeature` 与 `IRepositoryRegistrar`、在清单里提供 `persistence.relational@1`，再继承 Persistence.Conformance 的 `RepositoryConformance` 跑通一致性套件，见[写一个 Provider](/extending/provider)与[一致性套件](/packages/conformance#persistence)。本包自己的测试就是这样继承套件、在 SQLite 上跑的。
- **模型层扩展**：值转换、拦截器、`ConfigureConventions` 都在应用的 `DbContext` 与回调里照 EF Core 的做法写；已配了转换的 `DateTimeOffset` 列，约定不会再改它。

## 常见问题

### 我已经有一个 `DbContext` 了，要改多少

两处：`OnModelCreating` 末尾加一行 `modelBuilder.ApplyPersistenceConventions(Database)`；`Program.cs` 把自己的 `AddDbContext` 换成装配 `EntityFrameworkCorePersistenceFeature<AppDbContext>`，连接配置搬进回调。直接用 `DbContext` 的代码继续工作，只是写入前要经 `EnsureTransactionAsync`，才能与仓储在同一事务里。加约定后生成一次新的迁移（并发令牌、索引的变化会进迁移）；库是 SQLite 时还要过一遍上文[时间列存成 UTC ticks](#时间列存成-utc-ticks) 的核对。

### 查询里看不到别的租户的数据

这是租户查询过滤器在起作用：工作单元里的上下文只看到工作单元租户的行。平台管理功能确实要跨租户时，用 `IgnoreQueryFilters([ModelBuilderExtensions.TenantQueryFilter])` 只忽略这一个过滤器，应用自己的其余命名过滤器照常生效。仓储的查询不经这个过滤器，而是按工作单元的租户显式过滤，跨租户的读要直接用 `DbContext`。

### 启动报 `PERSISTENCE_UNAVAILABLE_008`，说 Provider 不支持部分唯一索引

模型里有软删除实体声明了唯一的 `[EntityIndex]`，而数据库 Provider 不是 Npgsql、SQLite、SQL Server。EF Core 的模型写不出函数索引，这类 Provider 上要唯一约束就把 `IsDeleted` 显式写进索引列，或换用 SqlSugar Provider，见[建表约定与索引](/persistence/schema)。

### 普通工作单元里读写命名连接上的实体报错

EF Core 一个 `DbContext` 一个连接，普通工作单元建在默认连接上。要么为这段读写单独开绑定那个连接的工作单元，要么换用 SqlSugar Provider，它能在一个业务事务里同时用多个连接。

## 延伸阅读

- [SqlSugar Provider](/persistence/sqlsugar)：多库、分表、读写分离与差异日志
- [建表约定与索引](/persistence/schema)、[连接与运行时数据源](/persistence/connections)
- [租户分片与分库](/multi-tenancy/sharding)
- 包页：[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[Persistence.Abstractions](/packages/persistence-abstractions)、[Persistence.Generators](/packages/persistence-generators)
- 规范：RFC-0005《领域协议与持久化》
- 官方文档：[EF Core](https://learn.microsoft.com/zh-cn/ef/core/)、[全局查询筛选器](https://learn.microsoft.com/zh-cn/ef/core/querying/filters)、[ExecuteUpdate 与 ExecuteDelete](https://learn.microsoft.com/zh-cn/ef/core/saving/execute-insert-update-delete)
