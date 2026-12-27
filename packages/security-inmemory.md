来源：https://framework.docs.xihanfun.com/packages/security-inmemory

# XiHan.Framework.Security.InMemory

安全的默认实现：从配置装载 API Key 主体与权限授予，提供 `security.authentication@1`（`ApiKey` 方案）与 `security.authorization@1`（RBAC 授予存储）。用于开发、原型与测试，Standard 组合包已带。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Security.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `security.authentication@1`、`security.authorization@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemorySecurityFeature`（清单 `xihan.security.inmemory`，`role: default`） |
| 配置节 | `XiHan:Security`（含 `InMemory` 子节） |
| 依赖 | `XiHan.Framework.Security.Abstractions` |
| AOT | 兼容 |
| 稳定性 | 清单 Preview；公开 API 中特性、选项、主体存储与 ApiKey 处理器为 Stable，`InMemoryPermissionGrantStore` 与 `InMemorySecurityHealthContributor` 为 Preview |

## 概念

本包把主体（带 API Key）与授予都写在配置里，进程内存里查。它是安全的默认 Provider：什么都不装时认证与授权就由它提供，显式装配别的 Provider 后它让出被顶替的那项能力：

> 图：清单角色是 default：显式装配的 Provider 胜出时，Security.InMemory 只让出被顶替的那项能力，两项都被顶替时不装配

| 能力被本包提供时 | 登记 |
| --- | --- |
| `security.authentication@1` | `InMemoryPrincipalStore`、`ApiKeyCredentialHandler`、Authenticate 阶段的 `AuthenticationMiddleware` |
| `security.authorization@1` | `InMemoryPermissionGrantStore`（同时作为 `IPermissionGrantStore` 与 `IPermissionGrantAdministration`）、`PermissionChecker`、`authenticated` 策略、`PolicyCatalog`、Authorize 阶段的 `AuthorizationMiddleware`，以及策略引用的启动核对 |

与其他实现的取舍：

- **认证**：API Key 明文写在配置里，适合本地与自动化测试；生产换 [Security.Jwt](/packages/security-jwt)（自己签发令牌）或 [Security.OpenIdConnect](/packages/security-openidconnect)（接身份提供方）。三者的对比见[认证](/security/authentication#选哪种认证-provider)。
- **授权**：授予在配置里、运行时的增删只在本进程，适合授予随代码提交的小工具；授予要在管理后台维护、多实例共享、重启后保留时换 [Security.Database](/packages/security-database)，对比见 [RBAC 授予与条件](/security/grants#两种授予存储)。

## 快速开始

Standard 组合包已含本包，写配置即可：

```json
{
  "XiHan": {
    "MultiTenancy": { "Tenants": { "acme": { "DisplayName": "Acme Corp" } } },
    "Security": {
      "InMemory": {
        "Principals": {
          "alice": { "ApiKey": "dev-alice-key", "DisplayName": "Alice", "Roles": "editor", "Tenant": "acme" },
          "bob": { "ApiKey": "dev-bob-key", "DisplayName": "Bob", "Roles": "viewer", "Tenant": "acme" }
        },
        "AnyTenantGrants": {
          "role": { "editor": "orders.read,orders.write", "viewer": "orders.read" }
        }
      }
    }
  }
}
```

主体的 `Tenant` 要在 `XiHan:MultiTenancy:Tenants` 里登记：带没登记的租户的请求以 404 `MULTITENANCY_NOTFOUND_001` 结束，见[租户解析](/multi-tenancy/resolution)。

```bash
curl -H "Authorization: ApiKey dev-alice-key" http://localhost:5000/whoami   # alice (ApiKey) @ acme
```

`/whoami` 端点的写法见[认证](/security/authentication#快速开始)。不用组合包、单独装配时：

```bash
dotnet add package XiHan.Framework.Security.InMemory
```

```csharp
using XiHan.Framework.Security.InMemory;

builder.AddXiHan(xihan => xihan.UseFeature<InMemorySecurityFeature>());
```

## 配置

| 键（`XiHan:Security:InMemory`） | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Principals:<id>:ApiKey` | `string` | 必填 | API Key，至少 8 个字符，不能有孤立的代理项，不合要求的在装载配置时抛 `ArgumentException`；节名 `<id>` 是主体 ID |
| `Principals:<id>:DisplayName` | `string` | 无 | 显示名 |
| `Principals:<id>:Roles` | `string` | 无 | 逗号分隔的角色 |
| `Principals:<id>:Tenant` | `string` | 无 | 所属租户，写成租户声明 |
| `Principals:<id>:Claims:<type>` | `string` | 无 | 附加声明 |
| `Grants:role:<role>` | `string` | 无 | 授予角色的平台权限码（只对不带租户的调用生效），逗号分隔，`*` 为全部 |
| `Grants:user:<id>` | `string` | 无 | 授予用户的平台权限码，逗号分隔 |
| `AnyTenantGrants:role:<role>` | `string` | 无 | 授予角色的每个租户的权限码（对带任何租户的调用生效），逗号分隔，`*` 为全部 |
| `AnyTenantGrants:user:<id>` | `string` | 无 | 授予用户的每个租户的权限码，逗号分隔 |
| `MaxPrincipals` | `int` | 1000 | 主体上限，至少 1 |
| `MaxGrants` | `int` | 10000 | 授予上限，按（主体，权限码，范围）计数，至少 1 |

另外两处配置：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Security:RequireAuthentication`、`XiHan:Security:RoleClaim` | — | — | 见 [Security.Abstractions](/packages/security-abstractions#配置) |
| `XiHan:MultiTenancy:TenantClaim` | `string` | `tenant` | 主体的 `Tenant` 写成声明时用的声明类型，与多租户的声明解析器读同一个键 |

租户专属授予（只对某个租户生效）写不进配置，只能在运行时经授予管理添加，见下文。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemorySecurityFeature` | 特性入口；`HealthName` = `security.inmemory.capacity` |
| `InMemorySecurityOptions` | `MaxPrincipals`、`MaxGrants`、`TenantClaim`、`Principals`、`Grants`；`FromConfiguration` 读取上面的配置 |
| `PrincipalRecord` | 配置里的一个主体：`Id`、`ApiKey`、`DisplayName`、`Roles`、`Tenant`、`Claims` |
| `InMemoryPrincipalStore` | 主体存储：`FindByApiKey`（常量时间比较）、`Set`、`Remove`、`Capacity`、`Count` |
| `ApiKeyCredentialHandler` | `ApiKey` 方案的处理器；`SchemeName` = `ApiKey` |
| `InMemoryPermissionGrantStore` | 授予存储，同时是 `IPermissionGrantAdministration`：`GetManyAsync`、`GrantAsync`、`RevokeAsync`（各一次加锁处理整批）、`ListAsync`、`Capacity`、`Count` |
| `InMemorySecurityHealthContributor` | 健康项的贡献者 |

### 运行时增删授予

授予管理在两个授予 Provider 上用法相同。下面在租户 `acme` 里给 `bob` 一条租户专属授予：

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

public sealed class TrialGrants(IPermissionGrantAdministration grants)
{
    // 只在 acme 租户里给 bob 导出权限；配置文件里写不了租户专属授予
    public ValueTask<Result> GrantExportAsync(CancellationToken cancellationToken)
        => grants.GrantAsync(new PermissionGrant { Subject = GrantSubject.ForUser("bob"), Permission = "reports.export", TenantId = "acme" }, cancellationToken);

    // 不存在时是 SECURITY_NOTFOUND_002
    public ValueTask<Result> RevokeExportAsync(CancellationToken cancellationToken)
        => grants.RevokeAsync(new PermissionGrant { Subject = GrantSubject.ForUser("bob"), Permission = "reports.export", TenantId = "acme" }, cancellationToken);
}
```

批量写法、结果与 `ListAsync` 的筛选见 [RBAC 授予与条件](/security/grants#运行时增删授予)。运行时的增删只在本进程，重启后恢复为配置内容。

## 行为与限制

- **认证出的主体**：按顺序带上每个角色一条类型为 `XiHan:Security:RoleClaim` 的声明、一条租户声明（有 `Tenant` 时，类型取 `XiHan:MultiTenancy:TenantClaim`）、附加声明。改了租户声明类型，ApiKey 主体的租户照样被多租户认出。
- **API Key 比较**：逐条做常量时间比较，比的是严格编码成 UTF-8 的字节；两个只差在孤立代理项上的 key 不会被当成同一个，请求带来的 key 有孤立的代理项时与任何主体都不相等。找不到返回 `SECURITY_DENIED_003`，失败原因不进日志。
- **容量**：新增主体超过 `MaxPrincipals`、新增授予超过 `MaxGrants` 时返回 `SECURITY_UNAVAILABLE_002`；替换已有主体、重复授予不占容量。配置里的条目超过上限时，构造存储即抛出 `FrameworkException`，启动失败。
- **授予的存放**：按（主体，范围）分组保存。被容量拒绝的授予不留下任何条目，撤销某组的最后一条授予时连同这一组一起移除，授予与撤销反复进行也不会让存储增长。
- **健康项** `security.inmemory.capacity`：主体存储或授予存储任一达到上限即 Degraded（`SECURITY_UNAVAILABLE_002`，两者都满时报主体存储），否则 Ready；只看本包仍在提供的那部分存储。
- **启动核对**：被选为授权能力时登记 `PolicyCatalog.EnforceOn`，操作契约按名引用的策略不存在（含 `permission:<code>` 的权限码未登记）即抛出 `SECURITY_VALIDATION_004`，启动失败，不论失败策略。
- **可替换的部分**：`IPermissionGrantStore`、`IPermissionGrantAdministration`、`IPermissionChecker` 与 `PolicyCatalog` 以 `TryAddSingleton` 登记，应用先登记的同名服务优先。
- **一致性**：授予存储通过 `Security.Conformance` 的 `PermissionGrantStoreConformance` 与 `PermissionGrantAdministrationConformance`。

::: warning API Key 明文写在配置里
主体与 API Key 随配置文件分发，任何能读配置的人都能冒用这些主体。示例值用 `dev-…-key` 这类明显的开发值，生产环境换成令牌认证。
:::

## 进阶与大型项目

- **只用它的一半**：生产环境常见的组合是 JWT 认证 + 数据库授予，此时本包不装配；只换认证时它仍提供授权，授予随配置提交，适合权限很少变动的内部服务。
- **服务间调用**：ApiKey 主体适合少量固定的内部调用方（事件中继、定时任务）。数量多或要轮换时，改用自签的服务令牌（见[认证](/security/authentication#扩展与二次开发)），密钥放在密钥库而不是配置文件。
- **密钥不入库**：开发值以外的 API Key 不写进提交到仓库的配置文件，用用户机密或环境变量 `XiHan__Security__InMemory__Principals__<id>__ApiKey` 注入。
- **多实例**：各实例各持一份，运行时的授予变更不同步；多实例部署只依赖配置里的授予，或换 `Security.Database`。
- **监控容量**：健康项进入 Degraded 说明配置或运行时的授予接近上限，调大 `MaxGrants` 或换数据库授予。

## 扩展与二次开发

- 在 ApiKey 之外加认证方案：应用特性登记自己的 `ICredentialHandler`，只依赖 `security.authentication@1`、不声明提供它，见[认证](/security/authentication#扩展与二次开发)。
- 授予之外的补充与收窄：登记 `IPermissionGrantSource` 与 `IPermissionFilter`，本包的检查器会全部应用，见 [RBAC 授予与条件](/security/grants#扩展与二次开发)。
- 测试里直接构造存储：`new InMemoryPermissionGrantStore(new InMemorySecurityOptions { Grants = grants })`，自己的存储实现可以拿它对照一致性套件的结果。

## 常见问题

### 带了 API Key 还是 401

看方案名是不是 `ApiKey`（`Authorization: ApiKey <key>`，方案名不区分大小写），key 是否与配置完全一致。装了 `Security.Jwt` 或 `Security.OpenIdConnect` 时本包让出认证，ApiKey 方案就不存在了，要两者并存见[认证](/security/authentication#常见问题)。

### 运行时加的授予重启后没了

本包的数据只在进程内存里，重启后恢复为配置内容。授予要持久化就换 `Security.Database`。

### 授予写在 `Grants` 下，租户里的用户没有权限

`Grants` 是平台授予，只对不带租户的调用生效。租户里的角色写在 `AnyTenantGrants` 下。

### 启动报 `SECURITY_VALIDATION_004`

某个操作契约的 `Policy` 引用了未注册的策略，或 `permission:<code>` 的权限码没登记；异常消息一次列出全部，按它补登记或改正拼写。

## 延伸阅读

- 指南：[认证](/security/authentication)、[授权与权限](/security/authorization)、[RBAC 授予与条件](/security/grants)
- 包参考：[Security.Abstractions](/packages/security-abstractions)、[Security.Jwt](/packages/security-jwt)、[Security.OpenIdConnect](/packages/security-openidconnect)、[Security.Database](/packages/security-database)
- 规范：RFC-0008《认证与授权》
