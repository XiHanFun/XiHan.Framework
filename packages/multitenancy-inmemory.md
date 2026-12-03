来源：https://framework.docs.xihanfun.com/packages/multitenancy-inmemory

# XiHan.Framework.MultiTenancy.InMemory

多租户的默认实现：启动时从配置装载租户，存在进程内存里，有容量上限，运行时可增删。它提供 `multitenancy.context@1` 与 `multitenancy.sharding@1`，适用于租户数量少、随配置发布的应用，以及开发与测试。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.MultiTenancy.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `multitenancy.context@1`、`multitenancy.sharding@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemoryMultiTenancyFeature`（清单 `xihan.multitenancy.inmemory`，`role: default`） |
| 配置节 | `XiHan:MultiTenancy`（含 `Tenants` 与 `InMemory` 子节） |
| 依赖 | `XiHan.Framework.MultiTenancy.Abstractions` |
| AOT | 兼容 |
| 稳定性 | 特性清单为 Preview；公开类型（特性、选项、`InMemoryTenantStore`）为 Stable |

## 概述

`InMemoryTenantStore` 是一张按租户 ID 索引的并发字典，读取无锁，新增与替换在同一把锁里先查容量再写入，并发新增不会越过上限。特性在 `Configure` 里只为被选中的能力注册：

- 总是注册 `MultiTenancyOptions`（从配置读取）与作用域服务 `TenantShardScope`（与是否选中分片无关）。
- 租户上下文能力被选中时：`InMemoryMultiTenancyOptions`、`InMemoryTenantStore`、`ITenantStore` 与租户管理 `ITenantAdministration`（单例，内部实现，写入后通知分片解析器）；解析器 `ClaimTenantResolver` → `BaggageTenantResolver`，注册顺序即解析顺序；Tenant 阶段的 `TenantResolutionMiddleware`；健康项 `multitenancy.inmemory.capacity`，由存储自己同步计算。`ITenantStore` 与 `ITenantAdministration` 用 `TryAdd` 登记，应用先注册的优先。
- 分片能力被选中时：`TenantStoreShardResolver`（不缓存，每次从存储里的租户属性推出分片），同样用 `TryAdd` 登记。

清单角色是 `default`：装配一个显式的多租户 Provider（如 `MultiTenancy.Database`）后本包被顶替，不装配、不启动。应用自带的 Provider 只提供 `multitenancy.context@1` 时，本包只提供分片：存储、解析器、健康项与 Tenant 阶段中间件都由应用的 Provider 注册（它可以复用抽象包的 `TenantResolutionMiddleware`），分片从它的 `ITenantStore` 推出。

## 何时使用

> 图：两个租户目录的解析、校验与分片语义完全相同，只差租户存在哪里、能不能多实例共享

- 租户随配置发布、数量在千级以内（上限可调），或开发、演示、自动化测试：用本包。
- 租户由管理后台在运行时增删、数量持续增长、多实例共享同一份目录：用 [MultiTenancy.Database](./multitenancy-database)。
- 两者的解析、校验与分片语义相同，换用时业务代码不用改；隔离模型的取舍见[多租户](/concepts/multi-tenancy)。

## 安装与启用

```bash
dotnet add package XiHan.Framework.MultiTenancy.InMemory
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。`Profiles.Standard` 与 `Profiles.Full` 已包含本包；单独装配时在 `AddXiHan` 里 `UseFeature`，`Program.cs` 的其余部分见[第一个应用](/getting-started/first-app)：

```csharp
using XiHan.Framework.MultiTenancy.InMemory;

builder.AddXiHan(xihan => xihan.UseFeature<InMemoryMultiTenancyFeature>());
```

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:MultiTenancy:Tenants:<id>:DisplayName` | `string` | 无 | 显示名；节名 `<id>` 就是租户 ID，按租户 ID 文法校验，不合法（如含大写）启动失败 |
| `XiHan:MultiTenancy:Tenants:<id>:IsEnabled` | `bool` | `true` | 是否启用；只接受 `true` / `false` |
| `XiHan:MultiTenancy:Tenants:<id>:Properties:<key>` | `string` | 无 | 租户属性，键区分大小写；分片键见下文 |
| `XiHan:MultiTenancy:InMemory:MaxTenants` | `int` | 1000 | 容量上限，正整数；租户与删除留下的墓碑都占容量 |

`DefaultTenant`、`RequireTenant`、`ValidateAgainstStore`、`TenantClaim` 四个解析选项也在 `XiHan:MultiTenancy` 下，见 [MultiTenancy.Abstractions](./multitenancy-abstractions#配置)。

```json
{
  "XiHan": {
    "MultiTenancy": {
      "RequireTenant": false,
      "InMemory": { "MaxTenants": 1000 },
      "Tenants": {
        "acme": {
          "DisplayName": "Acme Corp",
          "Properties": {
            "ConnectionString": "Host=localhost;Database=acme",
            "DatabaseProvider": "postgresql"
          }
        },
        "beta": { "DisplayName": "Beta" },
        "globex": { "DisplayName": "Globex", "IsEnabled": false }
      }
    }
  }
}
```

分片能力被选中时，`TenantStoreShardResolver` 从租户属性 `ConnectionString`、`DatabaseProvider` 与 `Shard.<key>` 推出分片，各键的含义见[租户分片与分库](/multi-tenancy/sharding#分片契约)。上例里 `acme` 分库，`beta` 与 `globex` 共库。连接串是凭据，生产环境放进用户机密或环境变量，不要写在提交的配置文件里。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemoryMultiTenancyFeature` | 特性入口；`HealthName` = `multitenancy.inmemory.capacity` |
| `InMemoryMultiTenancyOptions` | `MaxTenants`（缺省 1000）、`Tenants`（启动时装载的租户）；`FromConfiguration` 读取上面的配置 |
| `InMemoryTenantStore` | `ITenantStore` 与健康项贡献者：`Capacity`、`Count`（不含墓碑）。运行时写入不直接调它，经容器里的 `ITenantAdministration`（`UpsertAsync`、`RemoveAsync`，一次加锁处理整批） |

## 使用示例

运行时改租户经租户管理 `ITenantAdministration`。`UpsertAsync` 是整份覆盖，改一项属性要先读出当前记录；缺省分片解析器每次读存储，写入之后的下一次解析就落新库：

```csharp
using XiHan.Framework.MultiTenancy.Abstractions;
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.Primitives;

public sealed class TenantMoves(ITenantStore store, ITenantAdministration tenants)
{
    public async ValueTask<Result> MoveToOwnDatabaseAsync(string tenantId, string connectionString, CancellationToken cancellationToken)
    {
        var read = await store.FindAsync(tenantId, cancellationToken);
        if (!read.TryGetValue(out var found) || !found.TryGetValue(out var current))
        {
            return read.IsFailure ? read.Error! : Error.NotFound(MultiTenancyErrors.NotFound, MultiTenancyMessages.TenantNotFound);
        }

        // 整份覆盖：保留显示名、启用标记与其余属性，只换连接串；之后的解析读到新属性，共库变成分库
        var properties = new Dictionary<string, string>(current.Properties, StringComparer.Ordinal)
        {
            [TenantShardKeys.ConnectionString] = connectionString,
        };
        var results = await tenants.UpsertAsync([current with { Properties = properties }], cancellationToken);
        return results[0];
    }
}
```

内存目录的写入只在本进程生效，重启后回到配置内容；要持久的改动写进配置，或换用数据库目录。

## 行为与限制

- 容量：租户与墓碑合计达到 `MaxTenants` 后，`ITenantAdministration.UpsertAsync` 新增的那一项返回 `MULTITENANCY_UNAVAILABLE_001`；替换已有租户不占新容量。配置里的租户超过上限时，构造存储即抛出异常，启动失败。
- 删除：`RemoveAsync` 删除的 ID 留作墓碑，不能再新建（`MULTITENANCY_CONFLICT_001`），因为按租户 ID 归属的数据不随删除清理；墓碑同样占容量，删了再建不能绕过上限。不存在的 ID 逐项返回 `MULTITENANCY_NOTFOUND_001`。墓碑只在内存里，重启后清空。
- 健康项 `multitenancy.inmemory.capacity`：租户与墓碑合计达到上限即 Degraded（原因 `MULTITENANCY_UNAVAILABLE_001`），否则 Ready。
- 查找：ID 区分大小写，读取不会失败（没有 `MULTITENANCY_UNAVAILABLE_003`）。
- 列出：`ListAsync` 按 ID 序数分页，`PageSize` 1～1000（缺省 100），续页令牌是上一页最后一个租户的 ID，翻页期间增删租户不会让后面的页重复或遗漏已有的租户；令牌不是合法的租户 ID 或每页条数越界返回 `MULTITENANCY_VALIDATION_003`。
- 数据只在进程内存里：多实例部署时各实例各有一份，运行时的增删不会同步到其他实例，重启后恢复为配置内容。

## 扩展点

- 本包的 `ITenantStore`、`ITenantAdministration` 与 `ITenantShardResolver` 都用 `TryAdd` 登记：在 `AddXiHan` 之前注册自己的实现即可顶替，解析器与 Tenant 阶段中间件沿用本包的。契约与一致性套件见 [MultiTenancy.Abstractions](./multitenancy-abstractions#扩展点)。
- 要整体换成别的目录，写一个提供 `multitenancy.context@1` 的 Provider 并以 `role: provider` 装配，本包随之被顶替，见[写一个 Provider](/extending/provider)。

## 相关

- [多租户](/concepts/multi-tenancy)：隔离模型与取舍
- [租户解析与隔离](/multi-tenancy/resolution)、[租户分片与分库](/multi-tenancy/sharding)
- [MultiTenancy.Abstractions](./multitenancy-abstractions)
- [MultiTenancy.Database](./multitenancy-database)
- [Profiles.Standard](./profiles-standard)
- 规范：RFC-0007《多租户》；ADR-0018
