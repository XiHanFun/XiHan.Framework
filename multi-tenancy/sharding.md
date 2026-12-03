来源：https://framework.docs.xihanfun.com/multi-tenancy/sharding

# 租户分片与分库

这一页讲怎样把每个租户的数据落到租户自己的数据库：分片契约 `ITenantShardResolver` 与 `TenantShard`，缺省实现怎样从租户属性推出分片，持久化 Provider 怎样按分片选连接，以及不经管道的代码怎样用 `TenantShardScope` 显式绑定分片。读完你能给某个租户配一条独立连接串，让它的多租户实体读写都落到独立库，而平台表仍在默认库。阅读前先读[租户解析与隔离](/multi-tenancy/resolution)与[持久化与 Provider](/persistence/overview)。

## 概念

行级隔离（每张表一列 `TenantId`）对大多数租户够用，但大客户往往要求数据物理分开：独立备份、独立容量、独立合规审计，甚至放在客户自己的数据库实例里。如果让业务代码自己按租户挑连接，每个仓储、每个作业都要重复这段逻辑，漏掉一处就会把租户数据写进平台库。框架把「这个租户用哪条连接」做成能力 `multitenancy.sharding@1`：Tenant 阶段解析一次分片写进调用上下文，持久化 Provider 创建客户端时读它；解析失败就让调用失败，不降级为共库。

分片叠加在行级隔离之上，不取代它：分片库里的多租户实体照样带 `TenantId`、照样按租户过滤，所以几个租户可以共用一个分片库。几种布局的取舍：

> 图：同一个应用里可以混用：大多数租户共库，大客户各自一库，中等租户几家合用一个分片库；行级过滤在每种布局里都照常生效

- 框架内建的是共库与库级（含分组分库）两种。Schema 级隔离由应用自行处理：把 Schema 名写进租户属性 `Shard.<key>`，它会随分片绑定交给持久化 Provider 的配置回调，由回调设置。
- 隔离模型更一般的利弊见[多租户](/concepts/multi-tenancy)；租户开通时怎样分配库、套餐与容量这类 SaaS 业务流程由基础应用提供，见[基础应用文档](https://basicapp.docs.xihanfun.com/concepts/)。
- 分片的契约与类型都是 Preview 级：签名可能在次版本里调整，升级时看更新日志。

## 分片契约

| 类型 | 说明 |
| --- | --- |
| `ITenantShardResolver` | `ResolveAsync(tenantId)` 返回 `Result<Maybe<TenantShard>>`：共库租户与未知租户是成功且无值；租户存储不可达返回 `MULTITENANCY_UNAVAILABLE_002`。`Invalidate(tenantIds)` 丢弃这些租户缓存的分片，`InvalidateAll()` 丢弃全部；自己缓存的解析器靠它们失效 |
| `TenantShard` | 一个分片：`TenantId`、`ConnectionString`、可选的 `Provider`（提供者名，转成小写，如 `postgresql`）与透传属性 `Properties`；`ToString()` 只打印遮蔽后的连接串 |
| `TenantStoreShardResolver` | 缺省解析器，每次从 `ITenantStore` 里租户的 `Properties` 推出分片，自己不缓存 |
| `TenantShardKeys` | 租户属性键与分片绑定属性键的常量 |
| `TenantShardScope` | 作用域服务，给不经管道的作用域显式绑定分片 |
| `TenantShardBinding` | 持久化 Provider 用：按作用域取分片，换成交给配置回调的绑定 |
| `context.FindTenantShard()` | 读调用上下文里的分片，`Maybe<TenantShard>` |

两个多租户 Provider（`MultiTenancy.InMemory`、`MultiTenancy.Database`）在分片能力被选中时都注册 `TenantStoreShardResolver`，它按下面的租户属性推出分片：

| 租户属性键 | 常量 | 含义 |
| --- | --- | --- |
| `ConnectionString` | `TenantShardKeys.ConnectionString` | 有值即该租户分库；没有或为空白是共库租户 |
| `DatabaseProvider` | `TenantShardKeys.DatabaseProvider` | 数据库提供者名，可选，转成小写放进 `TenantShard.Provider` |
| `Shard.<key>` | `TenantShardKeys.PropertyPrefix` | 去掉前缀后作为 `<key>` 透传给持久化 Provider；用点不用冒号，因为属性来自配置时冒号是节分隔符 |

其余租户属性（配额、等级之类）不进分片。

> 图：分片从租户属性推出，经调用上下文或 TenantShardScope 交给持久化 Provider；SqlSugar 按实体落点分库，EF Core 整个 DbContext 切到分片库

## 最小示例

给内存租户目录里的 `acme` 配一条独立连接，`beta` 不配就是共库租户：

```json
{
  "XiHan": {
    "Bindings": { "db": "Host=localhost;Database=app" },
    "MultiTenancy": {
      "Tenants": {
        "acme": {
          "DisplayName": "Acme Corp",
          "Properties": {
            "ConnectionString": "Host=localhost;Database=acme",
            "DatabaseProvider": "postgresql"
          }
        },
        "beta": { "DisplayName": "Beta" }
      }
    }
  }
}
```

装配一个关系型持久化 Provider，下面用 `Persistence.SqlSugar`，默认连接来自绑定 `db`。接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上，`AddXiHan` 多一个特性，`app.UseXiHan()` 之后多一个端点：

```csharp
using SqlSugar;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.Persistence.SqlSugar;

// Standard 组合包已含内存多租户；SqlSugar 顶替其中的内存持久化，并以可选依赖接上分片能力
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    })));

// 分片在 Tenant 阶段解析一次，写进调用上下文；共库租户与无租户的调用没有分片
app.MapGet("/shard", (HttpContext http) =>
    http.FindXiHanContext().ValueOrThrow().FindTenantShard().TryGetValue(out var shard)
        ? $"{shard.TenantId} -> {shard.Provider ?? "default provider"}"
        : "shared");
```

用租户为 `acme` 的主体调用 `/shard`，响应 `acme -> postgresql`；租户为 `beta` 的主体响应 `shared`。此后在 `acme` 的调用里，实现 `IMultiTenant` 的实体经仓储读写都落到 `Database=acme`，不实现它的平台表仍落 `Database=app`。分片库里的表要先建好，见下文[怎样给新租户建表](#怎样给新租户建表)。

## 解析与缓存

Tenant 阶段在租户解析、核对通过之后解析分片，写进调用上下文；容器里没有 `ITenantShardResolver`（没有选中分片能力）时跳过这一步。解析失败即调用失败（`MULTITENANCY_UNAVAILABLE_002`，HTTP 503），不降级为共库，因为降级会把租户数据写进平台库。分片解析成功而租户库连不上时，工作单元开不起来，调用同样失败。无租户的调用没有分片。

`TenantStoreShardResolver` 自己不缓存：每次解析读租户存储，再从属性推出分片，开销是一次字典遍历。缓存与失效只在租户存储一处：内存目录本来就在内存里，数据库目录经 `ICache` 缓存、写入时失效所有共用缓存的实例。所以租户换库、改连接串、删除经租户管理 `ITenantAdministration` 写入后，下一次解析就用上新结果；多实例部署装了 `Caching.Redis` 与 `Caching.Hybrid` 时，所有实例一起生效，见[数据库租户目录](/multi-tenancy/database)。它的 `Invalidate` 与 `InvalidateAll` 什么也不做，只校验入参。

## 持久化 Provider 按分片选连接

持久化 Provider（`Persistence.SqlSugar`、`Persistence.EntityFrameworkCore`）以可选依赖声明 `multitenancy.sharding@1`，在作用域内创建客户端时经 `TenantShardBinding.Resolve` 取分片：`TenantShardScope` 显式绑定的优先，否则取调用上下文里的；不访问存储、不阻塞。取到分片时，Provider 把它换成一个绑定交给应用的配置回调，回调与默认连接用的是同一个：

| 绑定成员 | 值 |
| --- | --- |
| `Value` | 租户的连接串 |
| `Properties["tenant"]` | 租户 ID（`TenantShardKeys.TenantProperty`） |
| `Properties["provider"]` | `TenantShard.Provider`，没有时不写这一项（`TenantShardKeys.ProviderProperty`） |
| `Properties[<key>]` | 租户属性 `Shard.<key>` 的值 |
| 其余属性 | `db` 绑定原有的属性，同名时以分片的为准 |

数据库种类由回调决定，框架不替你选驱动。默认库与租户库种类不同时，在回调里按 `provider` 属性选：

```csharp
using SqlSugar;
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.Persistence.SqlSugar;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        var value = binding.ValueOrThrow();
        config.ConnectionString = value.Value;
        // 带分片的调用：provider 是租户属性 DatabaseProvider（已转小写）；其余调用与没写它的租户按默认库的种类
        config.DbType = value.Property(TenantShardKeys.ProviderProperty).TryGetValue(out var provider) && provider == "sqlserver"
            ? DbType.SqlServer
            : DbType.PostgreSQL;
    })));
```

分片是实体级的落点还是整个作用域的切换，两个 Provider 不同：

| Provider | 带分片的调用 |
| --- | --- |
| `Persistence.SqlSugar` | 客户端同时持有默认连接与分片连接（`ConfigId` 为 `shard`）：实现 `IMultiTenant` 的实体走分片连接，平台表（租户目录、授予、发件箱）仍走默认连接。工作单元在触及的连接上开事务、依次提交或回滚（不是两阶段提交），跨库一致性由应用的补偿或发件箱保证，见 [SqlSugar Provider](/persistence/sqlsugar#多库落点) |
| `Persistence.EntityFrameworkCore` | 一个 `DbContext` 一个连接，整个上下文切到分片连接；平台表要另起 `DbContext`，由应用处理，见 [EF Core Provider](/persistence/entity-framework-core#租户分库) |

::: warning 分片库的表结构由应用管理
框架的建表开关（SqlSugar 的 `InitTables`、EF Core 的 `EnsureCreated`）只作用于默认连接。租户库的建表与升级由应用自己执行，下一节的 `TenantShardScope` 用于在管道外连到租户库。EF Core 在 SQLite 上的时间列核对对分片库在首次绑定时执行：分片库里这类列是文本时，这个租户的工作单元开不起来，经管道的调用是 `KERNEL_UNEXPECTED_001`（HTTP 500，原因 `PERSISTENCE_VALIDATION_008`），修好库之后下一次绑定即恢复，见 [Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore#已有-sqlite-库的时间列)。
:::

## 管道外绑定分片

后台写入、调度作业、租户库初始化这类代码不经 `App.InvokeAsync`，它们的服务作用域里没有调用上下文，也就没有分片。作用域服务 `TenantShardScope` 给这类作用域显式绑定分片：

| 成员 | 说明 |
| --- | --- |
| `BindTenantAsync(tenantId, cancellationToken)` | 经 `ITenantShardResolver` 解析并绑定，返回解析结果；不看租户是否启用，也不受应用是否在服务状态（启动、排空）影响；共库租户、未知租户与没有装配分片解析器时成功且不绑定；解析失败返回错误、不绑定 |
| `Bind(shard)` | 直接绑定一个分片 |
| `Shard` | 已绑定的分片，没有绑定为无值 |
| `IsConnected` | 作用域的持久化客户端是否已经取过连接 |

绑定必须发生在作用域内首次创建持久化客户端之前。客户端建好之后再绑定，或改绑到另一个分片，抛出 `InvalidOperationException`；同一个分片（租户、连接串与提供者都相同）重复绑定没有副作用。显式绑定优先于调用上下文里的分片。下面用 `UnitOfWorkScope.RunAsync` 带 `prepare` 的重载，它保证绑定发生在取工作单元之前：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;

// Invoice 见上一页，仓储已经登记
public sealed class InvoiceCounter(IServiceProvider services, ILogger<InvoiceCounter> logger)
{
    public async Task<Result<long>> CountAsync(string tenantId, CancellationToken cancellationToken)
        => await UnitOfWorkScope.RunAsync<long>(
            services,
            // 先绑定再取工作单元：客户端在作用域里只建一次，建好后改不了连接；解析失败时不开工作单元，失败原样返回
            async (scope, ct) => (await scope.GetRequiredService<TenantShardScope>().BindTenantAsync(tenantId, ct)).ToResult(),
            // 没有 Transaction 阶段代劳，租户由调用方给出，与绑定的租户一致
            new UnitOfWorkOptions { TenantId = tenantId, IsReadOnly = true },
            async (scope, ct) => await scope.GetRequiredService<IRepository<Invoice, Guid>>().CountAsync(EntityQuery.All<Invoice>(), ct),
            logger,
            cancellationToken);
}
```

工作单元的租户不会从绑定推导出来，两者都由调用方给出，必须一致：客户端建在分片上时，开始工作单元即核对，不一致（含不带租户）抛出 `PERSISTENCE_VALIDATION_010`，工作单元保持未开始；管道外开工作单元的收尾规则与派发领域事件的写法见[工作单元与事务](/persistence/unit-of-work#在管道外开工作单元)。两个多租户 Provider 都登记 `TenantShardScope`，与是否选中分片能力无关。

## 发件箱与分片库

经发件箱发布时，发件箱行随调用的事务写入：EF Core Provider 写进分片库，SqlSugar Provider 写进默认库。投递循环、发件箱健康探针与死信重投不在任何调用里，它们每轮先处理默认库，再逐个处理分片库：

- 分片清单从租户目录逐页读出全部租户（含停用的，停用之前写进发件箱的消息照常发出），逐个解析分片，按连接串与提供者去重，几个租户共用的库只处理一次。
- 清单每 `XiHan:Messaging:Outbox:ShardRefreshIntervalSeconds`（缺省 60 秒）重读一次；重读失败记警告、沿用上一次的清单。新开的分片库最迟在下一次重读后纳入。
- `XiHan:Messaging:Outbox:IncludeShards`（缺省 `true`）设为 `false` 时只处理默认库。用 SqlSugar Provider 时分片库里没有发件箱行，可以关掉它省去多余的查询。

发件箱的其余配置见[领域事件与发件箱](/messaging/domain-events)。

## 进阶与大型项目

- **分组分库**：租户很多时不要一家一库。让几家租户的 `ConnectionString` 写同一条连接串，组内仍靠 `TenantId` 过滤；库数可控，按组扩容。规则复杂时（按地区、按等级挑组）自己实现解析器，见下文[扩展与二次开发](#扩展与二次开发)。
- **连接池**：ADO.NET 连接池按连接串区分，数据库端的总连接数大约是「分片库数 × 每池上限 × 实例数」。分片库多时调小每个连接串的池上限（如 Npgsql 的 `Maximum Pool Size`），或用分组分库减少库数。
- **表结构演进**：每个分片库都要执行同一套迁移。把「列出租户 → `TenantShardScope` 绑定 → 执行迁移」做成部署脚本或运维作业，逐库执行、逐库记录结果，失败的库单独重试；迁移期间新旧结构要能共存。SqlSugar 应用自己建表用 `SqlSugarConventions.InitTables(client, entityTypes)`，这样软删除实体的部分唯一索引也一起建好。
- **换库**：把一个租户挪到新库，先在运维流程里复制数据，再经 `ITenantAdministration.UpsertAsync` 改写它的 `ConnectionString`；下一次解析即用上新库。复制期间可以先把租户停用（`IsEnabled = false`），让它的调用以 `MULTITENANCY_DENIED_001` 结束，避免两边各写一半。
- **健康与监控**：持久化 Provider 的健康项只探默认连接，分片库不在探测范围内。分片库多时，用 `TenantShardScope` 写一个按租户分批的探测作业，或在数据库侧监控。
- **SQLite 分片很多（EF Core）**：时间列核对通过的分片记在进程内，至多 `XiHan:Persistence:EntityFrameworkCore:VerifiedShardCapacity` 条（缺省 1024），超出的分片下次绑定时重新核对一次，分片多时调大它。

## 扩展与二次开发

分片规则不是「租户属性里写连接串」时（按地区分组、从独立的分片表读、调用外部的库分配服务），实现 `ITenantShardResolver`。下面按租户属性 `ShardGroup` 选组，组名到连接串的对照放在配置里：

```csharp
using Microsoft.Extensions.Configuration;
using XiHan.Framework.MultiTenancy.Abstractions;
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.Primitives;

// 租户属性 ShardGroup 指向配置 Shop:ShardGroups:<组名> 里的一条连接串，几个租户共用一个库
public sealed class GroupShardResolver(ITenantStore store, IConfiguration configuration) : ITenantShardResolver
{
    public async ValueTask<Result<Maybe<TenantShard>>> ResolveAsync(string tenantId, CancellationToken cancellationToken)
    {
        var read = await store.FindAsync(tenantId, cancellationToken);
        if (!read.TryGetValue(out var found))
        {
            // 存储不可达：调用失败，不降级为共库
            return Error.Unavailable(MultiTenancyErrors.ShardUnavailable, MultiTenancyMessages.ShardUnavailable);
        }

        if (!found.TryGetValue(out var tenant) || !tenant.Properties.TryGetValue("ShardGroup", out var group))
        {
            // 未知租户与没分组的租户：共库
            return Result.Success(Maybe.None<TenantShard>());
        }

        var connectionString = configuration[$"Shop:ShardGroups:{group}"];
        return string.IsNullOrWhiteSpace(connectionString)
            ? Error.Unavailable(MultiTenancyErrors.ShardUnavailable, MultiTenancyMessages.ShardUnavailable)
            : Result.Success(Maybe.Some(new TenantShard(tenantId, connectionString, "postgresql")));
    }

    // 不缓存，没有要丢弃的
    public void Invalidate(IReadOnlyList<string> tenantIds)
    {
    }

    public void InvalidateAll()
    {
    }
}
```

在 `AddXiHan` 之前登记：多租户 Provider 用 `TryAdd` 登记缺省解析器，先登记的生效。

```csharp
builder.Services.AddSingleton<ITenantShardResolver, GroupShardResolver>();
```

要点：

- 解析器是单例，每次调用都会被调用一次，要快、不阻塞。可以缓存，但要实现 `Invalidate` 与 `InvalidateAll`：租户管理写入租户后会调用它们（只作用于本实例）；多实例要一致就把缓存放进 `ICache`，参考[按范围失效的缓存区](/caching/basics#按范围失效的缓存区)。
- 存储或分配服务不可达时返回失败，不要返回无值：无值表示共库，会把租户数据写进默认库。
- 中间件、持久化 Provider、发件箱与 `TenantShardScope` 只认契约，换了解析器这些照常工作。自带持久化 Provider 的应用在创建客户端时调 `TenantShardBinding.Resolve` 取分片，并保证容器里有 `TenantShardScope`（两个多租户 Provider 都会登记）。
- 用 MultiTenancy.Conformance 的 `TenantShardResolverConformance` 验证：继承它并实现 `CreateResolverAsync(tenants)`，用套件给的租户建出被测解析器，见[一致性套件](/packages/conformance#multitenancy)。

## 常见问题

### 租户配了连接串但数据还是写进了默认库

先确认装配的持久化 Provider 是 `Persistence.SqlSugar` 或 `Persistence.EntityFrameworkCore`：`Persistence.InMemory` 不接分片能力。再确认实体实现了 `IMultiTenant`：分片只作用于多租户实体，SqlSugar 下平台表始终走默认连接。最后看 `/shard` 这样的端点能不能读到分片；读不到说明调用里没有租户；用数据库目录时，也可能是连接串绕过租户管理直接改表写入、目录缓存还是旧值，调用 `DatabaseTenantStore.InvalidateAsync([tenantId], ct)` 或等存活时间。

### 怎样给新租户建表

在建租户的流程里用 `TenantShardScope.BindTenantAsync` 绑到新库，再用 Provider 自己的建表能力（SqlSugar 的 `SqlSugarConventions.InitTables`、EF Core 的迁移）执行；或者在数据库运维流程里完成，再把连接串写进租户属性。先建库建表、后写连接串，租户就不会在表还没建好时被路由过去。

### 带分片的调用发的消息怎样投递

发件箱行跟着业务事务写：EF Core 下在分片库，SqlSugar 下在默认库。投递循环每轮先投递默认库，再逐个投递分片库，所以两种 Provider 下消息都会发出；EF Core 下分片库要建发件箱表。见上文[发件箱与分片库](#发件箱与分片库)。

### 几个租户可以共用一个分片库吗

可以。给它们写同一条 `ConnectionString`（和同一个 `DatabaseProvider`），库里的多租户实体照样按 `TenantId` 过滤，发件箱按连接串去重、只处理一次。注意每个租户的 `TenantShard.TenantId` 仍是它自己，工作单元的租户必须与之一致。

### 停用的租户还能在后台作业里访问它的库吗

可以。`TenantShardScope.BindTenantAsync` 不看租户是否启用，停用只拦经管道的调用（`MULTITENANCY_DENIED_001`）。所以数据导出、清理与换库这类运维作业可以在停用期间照常连到租户库。

## 延伸阅读

- 多租户的隔离模型与取舍：[多租户](/concepts/multi-tenancy)
- 包参考：[MultiTenancy.Abstractions](/packages/multitenancy-abstractions)、[MultiTenancy.InMemory](/packages/multitenancy-inmemory)、[MultiTenancy.Database](/packages/multitenancy-database)、[Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)
- 规范：RFC-0007《多租户》
- 相关章节：[连接与运行时数据源](/persistence/connections)、[工作单元与事务](/persistence/unit-of-work)、[作业与计划](/scheduling/jobs)
- 下一步：[数据库租户目录](/multi-tenancy/database)
