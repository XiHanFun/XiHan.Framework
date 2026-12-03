来源：https://framework.docs.xihanfun.com/multi-tenancy/database

# 数据库租户目录

这一页讲 `MultiTenancy.Database`：把租户目录从配置搬进数据库，租户作为实体经仓储读写，管理操作在运行时增删租户，多个实例共享同一份目录。读完你能装配数据库目录、写一个创建与停用租户的管理操作，并知道缓存怎样失效、启动时为什么会核对持久化 Provider。阅读前先读[租户解析与隔离](/multi-tenancy/resolution)与[仓储读写](/persistence/repositories)。

## 概念

内存目录从配置装载租户，适合租户随配置发布、数量少的应用；但 SaaS 的租户是运营动作的产物：后台开通一个、停用一个、改一条连接串，不能每次都改配置重新部署，多实例部署时各实例还得看到同一份目录。`MultiTenancy.Database` 只换存储：解析顺序、`DefaultTenant` / `RequireTenant` / `ValidateAgainstStore` 与分片语义都在抽象包里，与内存实现相同。租户是一行 `TenantRecord`，经 `persistence.relational@1` 的仓储读写，所以要和一个持久化 Provider 一起装配。

框架只给目录与管理接口；开通流程、套餐、租户管理界面这些 SaaS 业务能力由基础应用提供，见[基础应用文档](https://basicapp.docs.xihanfun.com/concepts/)。

怎样选：

- 只有一个实例、租户随配置发布，或在开发与测试：内存目录 `MultiTenancy.InMemory`（Standard / Full 组合包自带），零依赖。
- 要在后台开通、停用租户，租户数量会持续增长，或多实例部署：数据库目录，多实例再装两级缓存。

## 两个类型

读写分成两个类型，各自解决一个问题：

| 类型 | 生命周期 | 作用 |
| --- | --- | --- |
| `DatabaseTenantStore` | 单例 `ITenantStore` | Tenant 阶段查它。它在根提供者的新作用域里直接开只读工作单元读仓储（配了从库也读主库），不经 `App.InvokeAsync`：目录是 Tenant 阶段自己要查的东西，嵌套调用会再过一遍 Tenant 与 Authorize 阶段，`RequireTenant` 为真时会自我拒绝，启动期也读不了。查找结果经 `ICache` 按租户缓存（区 `multitenancy:tenants`），「不存在」也缓存；装了两级缓存时命中在本机一级缓存，租户解析不出进程 |
| `TenantRecordStore` | 作用域服务 | 管理操作在 Transaction 阶段内用调用方的工作单元批量新增、覆盖、删除租户，逐项返回结果；写入后立即失效目录缓存（所有共用缓存的实例），并通知分片解析器 |

> 图：多实例共享一张 TenantRecord 表与一个缓存：写入方在写入时与提交之后各失效一次，别的实例经两级缓存的变更通知随即丢掉本机副本

存储行 `TenantRecord` 的列：

| 列 | 说明 |
| --- | --- |
| `Id` | 主键，就是租户 ID，长度 128 |
| `DisplayName` | 显示名，长度 256 |
| `IsEnabled` | 启用标记，缺省 `true` |
| `PropertiesJson` | 整份租户属性的 JSON 对象，长文本类型 |
| `CreatedAt`、`ModifiedAt` | 创建与修改时间 |
| `ConcurrencyStamp` | 并发戳，长度 32 |
| `IsDeleted`、`DeletedAt` | 软删除标记与时刻：删除的行是墓碑 |

`TenantRecord` 是平台级数据：不实现 `IMultiTenant`，不受当前租户过滤。删除是软删除，行留作墓碑：读不到这个租户，也不能再用这个 ID 新建（`MULTITENANCY_CONFLICT_001`）——租户的数据按 ID 归属、不随删除清理，复用 ID 的新租户会接手它们。确实要释放一个 ID，先清理它的数据，再由运维直接删掉那一行。

## 最小示例

```bash
dotnet add package XiHan.Framework.MultiTenancy.Database
```

本包必须和一个持久化 Provider 一起装配，它自己登记 `TenantRecord` 的仓储。下面用 `Persistence.SqlSugar`，它按约定映射 `TenantRecord`，不需要别的登记。接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上，`AddXiHan` 多两个特性：

::: code-group

```csharp [Program.cs]
using SqlSugar;
using XiHan.Framework.MultiTenancy.Database;
using XiHan.Framework.Persistence.SqlSugar;

// 显式 Provider 顶替 Standard 组合包里的内存持久化与内存多租户
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    }))
    .UseFeature<DatabaseMultiTenancyFeature>());
```

```json [appsettings.json]
{
  "XiHan": {
    "Bindings": { "db": "Host=localhost;Database=app" },
    "MultiTenancy": {
      "RequireTenant": false,
      "Database": { "CacheTimeToLiveSeconds": 30 }
    }
  }
}
```

:::

启动后 Tenant 阶段改为查数据库：主体带租户声明 `acme` 时，`TenantRecord` 表里要有 `Id = acme` 且 `IsEnabled` 为真的行，否则调用以 `MULTITENANCY_NOTFOUND_001` 或 `MULTITENANCY_DENIED_001` 结束。本包装配后顶替内存目录，配置里的 `XiHan:MultiTenancy:Tenants` 不被读取；要沿用的租户先用 `UpsertAsync` 导入表里。表要先建好：开发时用 SqlSugar 的 `InitTables`，生产库走迁移脚本，见 [SqlSugar Provider](/persistence/sqlsugar#建表-inittables)。

`Persistence.EntityFrameworkCore` 只认 `DbContext` 模型里的实体，应用要在自己的 `DbContext` 里登记 `TenantRecord`；列长度来自实体上的声明，不用另配列类型：

```csharp
using Microsoft.EntityFrameworkCore;
using XiHan.Framework.MultiTenancy.Database.Tenants;
using XiHan.Framework.Persistence.EntityFrameworkCore;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // 租户目录是平台表：列长度来自实体上的声明，PropertiesJson 没有长度即长文本
        modelBuilder.Entity<TenantRecord>();
        modelBuilder.ApplyPersistenceConventions(Database);
    }
}
```

## 配置

目录缓存只有一个键 `XiHan:MultiTenancy:Database:CacheTimeToLiveSeconds`（缺省 30，必须为正）：写入经失效立即生效，存活时间只是兜底。缓存的容量由提供 `caching.local` 的 Provider 管，见 [MultiTenancy.Database](/packages/multitenancy-database#配置)。

解析选项 `DefaultTenant`、`RequireTenant`、`ValidateAgainstStore`、`TenantClaim` 仍在 `XiHan:MultiTenancy`，见[租户解析与隔离](/multi-tenancy/resolution#配置)。持久化 Provider 的连接来自绑定 `db`，见[资源绑定](/configuration/bindings)。

## 管理租户

管理操作在处理器里经租户管理 `ITenantAdministration`（作用域服务，就是 `TenantRecordStore`）写入；Transaction 阶段已经开了工作单元，写入随调用一起提交。列出租户用 `ITenantStore.ListAsync(TenantQuery)`：

```csharp
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.Primitives;

// 作用域服务，在操作的处理器里使用
public sealed class TenantOnboarding(ITenantAdministration tenants, ITenantStore store)
{
    public async ValueTask<Result> CreateAsync(string tenantId, string displayName, string? connectionString, CancellationToken cancellationToken)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        if (connectionString is not null)
        {
            // 有连接串即分库；写入后目录缓存随即失效，分片解析器下一次解析就用上新连接
            properties[TenantShardKeys.ConnectionString] = connectionString;
        }

        var results = await tenants.UpsertAsync([new TenantInfo { Id = tenantId, DisplayName = displayName, Properties = properties }], cancellationToken);
        return results[0];
    }

    // 整份覆盖：先读出当前记录再改启用标记写回，否则显示名与属性会被清空
    public async ValueTask<Result> DisableAsync(string tenantId, CancellationToken cancellationToken)
    {
        var read = await store.FindAsync(tenantId, cancellationToken);
        if (!read.TryGetValue(out var found))
        {
            return read.Error!;
        }

        if (!found.TryGetValue(out var current))
        {
            return Result.Success();
        }

        var results = await tenants.UpsertAsync([current with { IsEnabled = false }], cancellationToken);
        return results[0];
    }

    // 不存在的 ID 逐项返回 MULTITENANCY_NOTFOUND_001
    public ValueTask<IReadOnlyList<Result>> RemoveAsync(IReadOnlyList<string> tenantIds, CancellationToken cancellationToken)
        => tenants.RemoveAsync(tenantIds, cancellationToken);
}
```

- `UpsertAsync` 是整份覆盖：已有的行更新，没有的新增；同一批里同一租户出现多次，后者覆盖前者、各项结果相同；ID 属于已删除的租户时那一项返回 `MULTITENANCY_CONFLICT_001`。
- `RemoveAsync` 是软删除：不存在的 ID 与同一批里第二次出现的 ID 逐项返回 `MULTITENANCY_NOTFOUND_001`；不合法的 ID 是编程错误，整批在触库前抛出。空集合什么也不做。
- 这些方法由管理操作调用，操作契约要写上权限码（如 `tenants.manage`），由[授权与权限](/security/authorization)挡住无权的调用方。
- 用 EF Core Provider 又装配了分片时，管理操作要由无租户的平台账号调用：带分片的调用里整个 `DbContext` 连在分片库上，`TenantRecord` 会写到那里。SqlSugar Provider 下 `TenantRecord` 不是多租户实体，始终落默认库。

`ListAsync` 按 ID 一页一页读，不走缓存：`PageSize` 1～1000（缺省 100），`EnabledOnly` 只列启用的，续页令牌不透明，越界或令牌无效返回 `MULTITENANCY_VALIDATION_003`。翻页期间有租户增删时，相邻两页可能错开一条。

## 缓存与失效

- `DatabaseTenantStore.FindAsync` 的结果经 `ICache` 按租户缓存（区 `multitenancy:tenants`），「不存在」也缓存，条目按 `CacheTimeToLive` 过期。不合文法的 ID 直接当作不存在，不查库、不占缓存。
- 失效按租户换代数（[按范围失效的缓存区](/caching/basics#按范围失效的缓存区)），作用于所有共用这个缓存的实例。`TenantRecordStore` 在写入时与调用结束（提交之后）各失效一次，换代会丢弃失效之前开始的读取，所以提交之前读回的旧租户不会留在缓存里：新增、停用、改连接串、删除在提交之后立即生效。
- 多实例部署要装 `Caching.Redis` 与 `Caching.Hybrid`，这时命中在本机一级缓存，一个实例写入后别的实例经 Redis 的变更通知立即失效。只装 Redis 时 `ICache` 仍是进程内的，别的实例只能等存活时间。共用一个 Redis 的几个应用要用不同的键前缀（Redis 的 `KeyPrefix`）。
- 绕过 `TenantRecordStore` 直接改表时，自行 `await DatabaseTenantStore.InvalidateAsync([tenantId], ct)`（清全部用 `InvalidateAllAsync(ct)`），或等存活时间到期。

故障时的行为：

| 故障 | 行为 |
| --- | --- |
| 查找时数据库不可达（连接、超时、提交失败） | 返回 `MULTITENANCY_UNAVAILABLE_003`，不当作「不存在」，也不进缓存；Tenant 阶段以 503 结束调用 |
| 查找时缓存后端故障 | 直接查库、不写缓存 |
| 写入时失效失败 | 抛出携带 `CACHING_UNAVAILABLE_001` 的异常，调用失败、事务回滚：停用、换库传不到别的实例时不报成功 |
| 调用结束时失效失败 | 只记错误日志：写入已经提交，最迟在存活时间后对所有实例生效 |

更多细则见 [MultiTenancy.Database](/packages/multitenancy-database#行为与限制)。

## 启动期核对持久化 Provider

本包靠持久化 Provider 读写 `TenantRecord`，清单里却不声明 `persistence.relational@1`：声明了会与持久化 Provider 对分片能力的可选依赖成环。实际依赖改在启动时核对，能力图谱里没有持久化 Provider 时以 `KERNEL_CAPABILITY_001`（见 [Kernel](/packages/kernel)）中断启动，不会带着一个查不了库的目录运行。清单声明的 `caching.local@1` 由 Standard / Full 组合包自带的内存缓存满足，自己挑特性的宿主要加 `InMemoryCachingFeature`。

本包没有自己的健康项：数据库与缓存的可用性看持久化 Provider 与缓存 Provider 的健康项。

## 进阶与大型项目

- **租户很多**：每次调用的目录查找命中缓存，数据库只在未命中与失效后读一次。存活时间调长能减少回源，但只影响绕过 `TenantRecordStore` 改表与失效丢失时的兜底，写入的生效速度不受它影响。
- **多实例**：装 `Caching.Redis` 与 `Caching.Hybrid`，所有实例共用一份目录缓存的代数。没装两级缓存时，停用、改连接串在别的实例上要等存活时间，安全敏感的停用（欠费、违规）因此最多延迟这么久。
- **读写分离**：目录读主库，不受从库复制延迟影响；租户的停用不会因为从库落后而晚生效。
- **租户开通流程**：建库建表（分片租户）→ 写租户记录 → 发欢迎消息这类步骤，按[租户分片与分库](/multi-tenancy/sharding#怎样给新租户建表)的顺序先建库、后写连接串；跨库步骤用发件箱或补偿串起来，不要指望一个事务包住。
- **审计**：租户的增删改经管理操作进入管道；操作声明了权限码，装配了审计时缺省就会被记录，见[审计](/common/auditing#哪些调用会被记录)。

## 扩展与二次开发

- **换一种存储**：租户目录放在别处（配置中心、身份服务、外部 CRM）时，实现 `ITenantStore`，需要运行时增删时再实现 `ITenantAdministration`，在装配多租户 Provider 之前注册；两个 Provider 都用 `TryAdd` 登记自己的存储，先注册的优先。用 MultiTenancy.Conformance 的 `TenantStoreConformance` 与 `TenantAdministrationConformance` 验证，见[一致性套件](/packages/conformance#multitenancy)。
- **自己的分片规则**：实现 `ITenantShardResolver`，见[租户分片与分库](/multi-tenancy/sharding#扩展与二次开发)。
- **在目录上加字段**：配额、等级这类租户级设置写进 `TenantInfo.Properties`，随 `PropertiesJson` 存取；不要改 `TenantRecord` 的表结构。

## 常见问题

### 刚创建的租户马上调用为什么还是 404

写入要等创建的调用提交后才可见，调用返回之前到达的请求读到的是提交之前的表。调用返回之后仍然 404 时，检查多实例部署是否装了 `Caching.Redis` 与 `Caching.Hybrid`，再看日志里有没有提交之后失效失败的错误：这两种情况下其他实例的「不存在」缓存都要等 `CacheTimeToLiveSeconds` 到期。

### 能用 `TenantRecordStore` 在后台任务里批量导入租户吗

能，但后台任务没有 Transaction 阶段代劳，要自己建作用域、开工作单元、提交，写法见[工作单元与事务](/persistence/unit-of-work#在管道外开工作单元)。`TenantRecordStore` 是作用域服务，与工作单元在同一作用域内解析；作用域释放时它再失效一次，所以导入完要释放作用域。

### 删除的租户能恢复吗

删除留下墓碑，用同一个 ID 新建返回 `MULTITENANCY_CONFLICT_001`，框架不提供恢复接口。要恢复，由运维在库里把那一行的 `IsDeleted` 改回假，再调 `DatabaseTenantStore.InvalidateAsync([tenantId], ct)`。临时停止服务用停用（`IsEnabled = false`），不要用删除。

### 从内存目录换到数据库目录要做什么

把 `XiHan:MultiTenancy:Tenants` 里的租户经 `UpsertAsync` 写进 `TenantRecord` 表（一次批量即可），再装配 `DatabaseMultiTenancyFeature`；`TenantId` 列里的数据不用动。解析选项与分片属性的键都不变。

## 延伸阅读

- 多租户的隔离模型与取舍：[多租户](/concepts/multi-tenancy)
- 包参考：[MultiTenancy.Database](/packages/multitenancy-database)、[MultiTenancy.Abstractions](/packages/multitenancy-abstractions)、[MultiTenancy.InMemory](/packages/multitenancy-inmemory)、[Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)
- 错误码：[MultiTenancy.Abstractions](/packages/multitenancy-abstractions#错误码)
- 规范：RFC-0007《多租户》
- 相关章节：[租户分片与分库](/multi-tenancy/sharding)、[仓储读写](/persistence/repositories)、[生命周期与健康](/startup/lifecycle)
- 下一步：[认证](/security/authentication)
