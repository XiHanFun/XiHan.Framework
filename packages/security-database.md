来源：https://framework.docs.xihanfun.com/packages/security-database

# XiHan.Framework.Security.Database

授权的数据库 Provider：权限授予是数据库里的 `PermissionGrantRecord` 行，经 `persistence.relational@1` 的仓储读写，判定经 `ICache` 缓存，写入后所有共用缓存的实例立即失效。适用于授予由管理后台维护、多实例共享的生产应用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Security.Database` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `security.authorization@1`；依赖 `kernel.hosting@1`、`persistence.relational@1`、`caching.local@1` |
| 特性入口 | `DatabaseSecurityFeature`（清单 `xihan.security.database`，`role: provider`） |
| 配置节 | `XiHan:Security`（含 `Database` 子节） |
| 依赖 | `XiHan.Framework.Security.Abstractions`、`XiHan.Framework.Persistence.Abstractions`、`XiHan.Framework.Caching.Abstractions`；不引用数据库驱动 |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概念

本包只换授予存储：检查器、策略目录、`authenticated` 策略与 Authorize 阶段中间件与内存实现是同一套，`IPermissionFilter` 与 `IPermissionGrantSource` 照常生效，业务代码不用改。读写分成两个类型：

> 图：读写分开：单例存储经缓存读、未命中时开只读工作单元查主库，作用域的授予管理在调用的工作单元里写并按主体失效缓存

- **读**：`DatabasePermissionGrantStore` 是单例 `IPermissionGrantStore`。缓存未命中的主体一次查库，在根提供者的新作用域里直接开只读工作单元读仓储（配了从库也读主库），不经 `App.InvokeAsync`——授予在 Authorize 阶段被查询，嵌套调用会再过一遍 Tenant 与 Authorize 阶段。结果经 `ICache` 缓存（区 `security:grants`，范围是主体 `<种类>:<ID>`，条目是租户，平台为空字符串）；装了两级缓存时命中在本机一级缓存，判定不出进程。返回冻结集合，调用方改不了缓存。
- **写**：`PermissionGrantRecordStore` 是作用域服务，就是容器里的 `IPermissionGrantAdministration`。它在调用的 Transaction 阶段内用调用方的工作单元批量授予、撤销，逐项返回结果，写入后失效涉及主体的缓存。

授予是平台级数据：`PermissionGrantRecord` 不实现 `IMultiTenant`，不受当前调用租户过滤，不软删除，范围在它自己的 `TenantId` 列里。平台授予以空字符串（`PermissionGrantRecord.PlatformTenantId`）落库，因为唯一索引对 `NULL` 的语义各数据库不一致；契约边界仍以 `PermissionGrant.TenantId == null` 表示平台。每个租户的授予原样存 `*`。

本包不提供认证。与 `Security.InMemory` 同时装配时顶替它的授权部分，内存实现只剩 ApiKey 认证；认证也可以换成 `Security.Jwt` 或 `Security.OpenIdConnect`。与内存授予的对比见 [RBAC 授予与条件](/security/grants#两种授予存储)：授予在运行时由管理后台增删、多实例要共享、重启后要保留时用本包；开发与测试、授予随配置提交时用 [Security.InMemory](/packages/security-inmemory)。

## 快速开始

```bash
dotnet add package XiHan.Framework.Security.Database
dotnet add package XiHan.Framework.Persistence.SqlSugar
```

本包必须和一个持久化 Provider 一起装配。接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上：

```csharp
using SqlSugar;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Security.Database;

// 数据库授予；Standard 组合包里的内存持久化与内存授权被顶替，ApiKey 认证照常
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    }))
    .UseFeature<DatabaseSecurityFeature>());
```

```json
{
  "XiHan": {
    "Bindings": { "db": "Host=localhost;Database=app" },
    "Security": {
      "Database": { "CacheTimeToLiveSeconds": 30 }
    }
  }
}
```

表结构由应用管理（迁移脚本或开发期的 `InitTables`）。授予经授予管理写入，见下文「详细用法」；生产常见的组合是再加 `.UseFeature<JwtSecurityFeature>()` 换掉 ApiKey 认证，见 [RBAC 授予与条件](/security/grants#数据库授予)。

`Persistence.EntityFrameworkCore` 的应用在自己的 `DbContext` 里登记实体并应用协议约定，四列的联合唯一索引由实体上的 `[EntityIndex]` 建出：

```csharp
using Microsoft.EntityFrameworkCore;
using XiHan.Framework.Persistence.EntityFrameworkCore;
using XiHan.Framework.Security.Database.Grants;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    // 平台授予的 TenantId 是空字符串而不是 NULL，唯一索引在各数据库上语义一致；每个租户的授予是 *
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PermissionGrantRecord>();
        modelBuilder.ApplyPersistenceConventions(Database);
    }
}
```

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Security:Database:CacheTimeToLiveSeconds` | `double` | 30 | 每条缓存的存活时间（秒），必须为正，`0` 与负数让装配失败；授予与撤销经失效立即生效，存活时间只是兜底 |

缓存容量由提供 `caching.local` 的 Provider 管（`XiHan:Caching:InMemory:MaxEntries` 或 `XiHan:Caching:Hybrid:LocalCapacity`）。`XiHan:Security:RoleClaim` 决定检查器从哪类声明取角色，见 [Security.Abstractions](/packages/security-abstractions#配置)；数据库连接由持久化 Provider 的绑定决定。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `DatabaseSecurityFeature` | 特性入口：登记授予实体的仓储、授予存储、`PermissionChecker`、`authenticated` 策略、`PolicyCatalog` 与 `AuthorizationMiddleware`，经 `CacheSerializerRegistration.AddTypeInfo` 登记授予缓存的序列化类型；不声明健康项 |
| `DatabaseSecurityOptions` | `CacheTimeToLive`（`TimeSpan`，必须为正，缺省 30 秒） |
| `Grants.PermissionGrantRecord` | 授予行：`Id`、`SubjectKind`、`SubjectId`、`Permission`、`TenantId`、`CreatedAt`；`ToGrant()` 换算成 `PermissionGrant`；`TenantColumnOf(tenantId)` 给出租户列的值 |
| `Grants.DatabasePermissionGrantStore` | 单例 `IPermissionGrantStore`：`GetManyAsync`（数据库故障为 `SECURITY_UNAVAILABLE_001`）、`InvalidateAsync(subjects, ct)`、`InvalidateAllAsync(ct)`（作用于所有共用缓存的实例，缓存后端故障时抛出）；常量 `CacheRegion` = `security:grants` |
| `Grants.PermissionGrantRecordStore` | 作用域服务，实现 `IPermissionGrantAdministration` 与 `IAsyncDisposable`：`GrantAsync`、`RevokeAsync` 批量逐项结果，`ListAsync(PermissionGrantQuery)` 分页并计数，作用域释放时再失效一次 |

### 授予管理

管理操作在处理器里注入 `IPermissionGrantAdministration`，Transaction 阶段已经开了工作单元。批量授予与撤销的示例见 [RBAC 授予与条件](/security/grants#运行时增删授予)；分页列出：

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

// 作用域服务，在操作的处理器里使用
public sealed class GrantListing(IPermissionGrantAdministration grants)
{
    // 缺省不按租户过滤、第一页 100 条；返回 PermissionGrantPage（Items 与 Total）
    public ValueTask<Result<PermissionGrantPage>> ListAsync(string userId, CancellationToken cancellationToken)
        => grants.ListAsync(new PermissionGrantQuery { Subject = GrantSubject.ForUser(userId) }, cancellationToken);

    public ValueTask<Result<PermissionGrantPage>> ListTenantAsync(string tenantId, int page, CancellationToken cancellationToken)
        => grants.ListAsync(new PermissionGrantQuery { Tenant = GrantTenantFilter.Of(tenantId), Skip = page * 50, Take = 50 }, cancellationToken);
}
```

### 绕过授予管理改表之后

批量导入、迁移脚本这类直接改表的操作不会触发失效。改完之后按主体失效，或全部失效：

```csharp
using XiHan.Framework.Security.Abstractions.Permissions;
using XiHan.Framework.Security.Database.Grants;

public static class DatabaseGrants
{
    // 绕过授予管理直接改了表之后
    public static async Task AfterBulkImportAsync(DatabasePermissionGrantStore store, IReadOnlyList<GrantSubject> subjects, CancellationToken cancellationToken)
    {
        await store.InvalidateAsync(subjects, cancellationToken);
    }
}
```

`DatabasePermissionGrantStore` 是容器里的单例，可以直接注入；`InvalidateAllAsync(ct)` 作废整个区。不调用的话，旧授予最多保留 `CacheTimeToLiveSeconds`。

## 行为与限制

- **启动核对**：被选为授权能力时登记 `PolicyCatalog.EnforceOn`，操作契约按名引用的策略不存在（含 `permission:<code>` 的权限码未登记）即抛出 `SECURITY_VALIDATION_004`、宿主启动失败，不论失败策略；之后登记的操作（插件握手之后）在登记时核对。被别的显式授权 Provider 顶替时，本包只保留自己的类型，不登记检查器与中间件，也不核对策略引用。
- **授予**：一次查询取回已有行（主体种类、主体 ID、权限码、租户各取集合做 `IN`，再在内存里精确匹配），已存在的返回成功且不重复写，同一批里重复的项同样成功，没有的用一次 `AddRangeAsync` 写入。空集合直接返回空结果。
- **范围**：平台授予的 `TenantId` 用 `null`，每个租户的授予用 `PermissionGrant.AnyTenant`；遇到空白租户视为编程错误，在访问数据库前抛出 `ArgumentException`。
- **撤销**：一次 `RemoveRangeAsync`；不存在的授予与同一批里第二次出现的同一授予返回 `SECURITY_NOTFOUND_002`（消息键 `security.grant.not_found`，参数 `subject` / `permission` / `tenant`，每个租户的授予 `tenant` 为 `*`；平台授予用消息键 `security.grant.platform_not_found`，不带 `tenant`）。
- **列表**：按主体种类、主体 ID、权限码、租户排序；`Subject` 为 `null` 不按主体过滤；`Tenant` 缺省 `GrantTenantFilter.Any`，`Platform` 只列平台授予，`Of(tenantId)` 只列该范围的行；`Take` 缺省 100、最多 1000，`Skip` 为负或 `Take` 越界返回 `SECURITY_VALIDATION_005`。
- **缓存与失效**：条目按 `CacheTimeToLive` 过期，容量与淘汰由 `caching.local` 的 Provider 决定。`PermissionGrantRecordStore` 写入后对涉及的主体调用一次 `InvalidateAsync`，作用域释放时（调用已提交或回滚）再调用一次；失效按主体换代数，主体在所有租户下的条目一起作废，失效之前开始的读取写回的旧条目不会被当作命中，授予与撤销在提交之后立即生效。装了 `Caching.Redis` 与 `Caching.Hybrid` 时所有实例一起生效；只装 Redis 时 `ICache` 仍是进程内的，其他实例靠存活时间收敛。
- **数据库故障**：开启、读取、提交只读工作单元时的数据库故障（连接、命令超时、事务失败）返回 `SECURITY_UNAVAILABLE_001`（消息键 `security.grant_store.unavailable`），检查器原样返回，调用以 503 结束，不会落到 403。底层原因只记警告日志，不进响应。失败不进缓存，数据库恢复后下一次判定立即重新查库。调用方取消照常抛出；容器里缺工作单元或仓储是装配错误，照常抛出。
- **缓存后端故障**：判定直接查库、不写缓存，结果仍然正确，警告每 10 秒最多一条。写入时的失效遇到故障就抛出（`CACHING_UNAVAILABLE_001`），调用失败（内核转成 `KERNEL_UNEXPECTED_001`，HTTP 500）、事务回滚：撤销传不到其他实例时不报成功。作用域释放时的失效遇到故障只记错误日志，已提交的写入在存活时间内对所有实例生效。`PermissionGrantRecordStore` 的同步释放会阻塞到失效写完，宿主应异步释放作用域。
- **序列化**：跨进程缓存里的值类型由本包经 `AddTypeInfo` 登记；应用自己登记 `ICacheSerializer` 时要并进 `CacheTypeInfoSource`，见[缓存读写](/caching/basics#序列化器)。共用一个 Redis 的多个应用要用不同的 `KeyPrefix`。
- **表结构**：由应用管理，`InitTables` 只用于开发与测试。唯一索引 `UX_PermissionGrantRecord_SuKi_SuId_Pe_TeId`（`(SubjectKind, SubjectId, Permission, TenantId)`，实体上的 `[EntityIndex]`，SqlSugar 的 `InitTables` 与 EF Core 的 `ApplyPersistenceConventions(Database)` 都按它建），按主体的查询走它的 `(SubjectKind, SubjectId)` 前缀。列长度：`SubjectKind` 32、`SubjectId` 256、`Permission` 256、`TenantId` 128。
- **并发写入**：两个调用同时授予同一项时，后插入的那一批返回 `PERSISTENCE_CONFLICT_003`、调用回滚，重试即成功（已存在）。
- **一致性**：通过 `Security.Conformance` 的 `PermissionGrantStoreConformance`（含存储不可达用例）与 `PermissionGrantAdministrationConformance`（含两个宿主共用一个数据库与一个缓存的用例）；缓存故障可以用 [Testing](/packages/testing) 的 `FaultyCache` 复现。

## 进阶与大型项目

- **多实例同步**：装 `Caching.Redis` 与 `Caching.Hybrid`，一个实例写入后其他实例经 Redis 的变更通知立即失效；只装内存缓存的多实例部署，撤销要等 `CacheTimeToLiveSeconds` 才在其他实例生效，敏感权限的撤销要把它设短。
- **授予挂在角色上**：用户授予只用于例外，权限变动改角色；授予行数少，缓存命中率高。
- **读主库**：授予判定总读主库，不受从库延迟影响；它的查询量由缓存挡住，不需要为它单独扩从库。
- **迁移与上线**：表与唯一索引写进迁移脚本，与应用一起发布；生产不依赖 `InitTables`。
- **审计**：授予与撤销做成带权限码的操作，经授予管理批量写入，审计记录会写明谁改了谁的权限，见[审计](/common/auditing)。
- **最小权限**：`*` 授予只给极少数主体，并配合 `IPermissionFilter` 做套餐或显式拒绝。

## 扩展与二次开发

- **收窄与补充**：登记 `IPermissionFilter` 与 `IPermissionGrantSource`，检查器会全部应用，见 [RBAC 授予与条件](/security/grants#扩展与二次开发)。
- **换存储后端**：不想用关系库（例如授予来自外部 IAM 的快照）时，自己实现 `IPermissionGrantStore`，照本包的特性写一个提供 `security.authorization@1` 的 Provider，并跑一致性套件，见 [Security.Abstractions](/packages/security-abstractions#扩展与二次开发)。
- **管理界面**：授予管理接口与存储无关，管理后台只依赖 `IPermissionGrantAdministration`，换 Provider 不改界面代码。

## 常见问题

### 撤销了授予，别的实例还能用一会儿

缓存失效要靠共享缓存传播：装 `Caching.Redis` 与 `Caching.Hybrid`。只装内存缓存或只装 Redis 时，其他实例要等 `CacheTimeToLiveSeconds` 到期。

### 数据库挂了，调用返回 503 而不是 403

有意为之：读不到授予是 `SECURITY_UNAVAILABLE_001`，客户端与网关可以重试；当作「没有权限」会让客户端以为权限被收回。

### 启动报缺少 `caching.local@1` 或 `persistence.relational@1`

本包依赖这两项能力。Standard / Full 组合包已带内存缓存；自己挑特性的宿主加 `InMemoryCachingFeature`，并装配一个持久化 Provider（SqlSugar 或 EF Core）。

### 两个请求同时授予同一项，有一个报冲突

唯一索引拦下了重复行，后插入的那一批返回 `PERSISTENCE_CONFLICT_003` 并回滚；重试时该项已存在，返回成功。

## 延伸阅读

- 指南：[RBAC 授予与条件](/security/grants)、[授权与权限](/security/authorization)、[两级缓存与键管理](/caching/hybrid)、[仓储读写](/persistence/repositories)
- 包参考：[Security.Abstractions](/packages/security-abstractions)、[Security.InMemory](/packages/security-inmemory)、[Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[Testing](/packages/testing)
- 规范：RFC-0008《认证与授权》
