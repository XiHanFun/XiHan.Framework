来源：https://framework.docs.xihanfun.com/packages/security-abstractions

# XiHan.Framework.Security.Abstractions

安全的契约包：凭据与认证处理器、授权要求与策略目录、二次验证、RBAC 授予存储与检查器、收窄过滤器与授予来源、Authenticate / Authorize 阶段中间件，以及条件引擎与 IP 归属地契约。写自己的认证方案、策略、授予存储或在处理器里判定权限时引用它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Security.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `security.authentication@1`、`security.authorization@1`、`security.ip-region@1`、`security.webauthn@1`（`SecurityCapabilities`），本包不提供 |
| 特性入口 | — |
| 配置节 | `XiHan:Security`（`SecurityOptions`，由认证与授权 Provider 读取） |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`、`Microsoft.Extensions.Configuration.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Stable；条件引擎（`Conditions`）、IP 归属地（`Network`）、二次验证 `StepUpAuthentication` 与授予管理（`IPermissionGrantAdministration` 及其查询、分页类型）为 Preview |

## 概念

主体、租户、授权请求、策略接口与权限登记这些原语在内核的 `XiHan.Framework.Kernel.Security` 命名空间（`Principal`、`SecurityContext`、`TenantContext`、`AuthorizationRequest`、`AuthorizationDecision`、`IPolicy`、`PermissionRegistry`、`PermissionDefinition`、`ResourceName`）。本包在其上定义认证与授权的组件，能力由 Provider 提供：

> 图：内核给出主体、安全上下文与策略接口，本包在其上定义认证、授权、授予与条件的组件，Provider 按能力 ID 提供实现

- **认证**：宿主把协议凭据放进调用上下文，`AuthenticationMiddleware` 交给方案匹配的 `ICredentialHandler`，成功写入主体，失败以结果返回。
- **授权**：调用带 `AuthorizationRequirement` 时，`AuthorizationMiddleware` 按名在 `PolicyCatalog` 取策略判定；`permission:<code>` 在权限码已登记时映射为 `PermissionPolicy`，由 `PermissionChecker` 按用户与角色授予判定，再经授予来源补充、经过滤器收窄；契约声明了 `StepUpMaxAge` 时再看认证时刻。
- **条件引擎与 IP 归属地**：不接入任何管道阶段，应用在自己的策略、过滤器或中间件里使用。

认证与授权失败都以 `Result` 返回，宿主翻译成 401 / 403 / 503；处理器内部的基础设施故障抛异常。完整的流程与示例见[认证](/security/authentication)、[授权与权限](/security/authorization)与 [RBAC 授予与条件](/security/grants)。

怎么选：只是启用认证与授权，直接装 Provider，它们会带上本包——开发与单实例用 [Security.InMemory](/packages/security-inmemory)（Standard 组合包已带），令牌认证用 [Security.Jwt](/packages/security-jwt) 或 [Security.OpenIdConnect](/packages/security-openidconnect)，授予进数据库用 [Security.Database](/packages/security-database)。写自己的处理器、策略、授予存储、过滤器、授予来源，或在处理器里判定权限、使用条件引擎时，才直接引用本包。

## 快速开始

```bash
dotnet add package XiHan.Framework.Security.Abstractions
```

最常见的直接用法是在处理器里按权限决定返回内容。下面的操作要求 `orders.read`，金额另看 `orders.amount.read`（两个权限码都要在特性里登记）：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

// 按权限决定返回哪些字段：契约只要求 orders.read，金额另看 orders.amount.read
[Operation(Id, Expose = Expose.Http, Permission = "orders.read")]
public sealed class GetOrderSummary(IPermissionChecker permissions) : IOperation<GetOrderSummaryRequest, GetOrderSummaryResponse>
{
    public const string Id = "orders.get-summary";

    public async ValueTask<Result<GetOrderSummaryResponse>> HandleAsync(GetOrderSummaryRequest request, InvocationContext context)
    {
        var canSeeAmount = await permissions.HasPermissionAsync(context.GetSecurity(), "orders.amount.read", context.CancellationToken);
        if (!canSeeAmount.TryGetValue(out var allowed))
        {
            // 授予存储读不到：原样返回失败（503），不要当作没有权限
            return canSeeAmount.Error!;
        }

        return new GetOrderSummaryResponse(request.OrderId, allowed ? 128.50m : null);
    }
}

public sealed record GetOrderSummaryRequest(string OrderId);

public sealed record GetOrderSummaryResponse(string OrderId, decimal? Amount);
```

持有 `orders.amount.read` 的主体拿到金额，其他人拿到 `null`；授予存储故障时调用以 503 结束，而不是悄悄隐藏金额。

## 配置

`SecurityOptions.FromConfiguration` 读取 `XiHan:Security` 下的两个键：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `RequireAuthentication` | `bool` | `false` | 为真时匿名调用在 Authenticate 阶段被拒绝（`SECURITY_DENIED_001`） |
| `RoleClaim` | `string` | `role` | 承载角色的声明类型，不能为空；RBAC 检查器与 ASP.NET Core 方案 `XiHan` 都读它 |

```json
{
  "XiHan": {
    "Security": { "RequireAuthentication": false, "RoleClaim": "role" }
  }
}
```

认证与授权 Provider（InMemory、Database、Jwt、OpenIdConnect）都以 `TryAddSingleton` 登记 `SecurityOptions`，多个同时装配时只登记一次。各 Provider 自己的配置见各自的包页。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `Authentication.AuthenticationCredential` | 凭据：`Scheme`（不区分大小写）与 `Value`；`TryParse("<scheme> <value>")`；`ToString()` 隐藏值 |
| `Authentication.ICredentialHandler` | 某一方案的处理器：`Scheme`、`AuthenticateAsync(credential, context)` → `Result<Principal>`；取消与截止时间在 `context.CancellationToken` 上 |
| `Authentication.AuthenticationMiddleware` | Authenticate 阶段的中间件：在容器里的全部 `ICredentialHandler` 中按方案名（不区分大小写）找处理器 |
| `Authorization.AuthorizationRequirement` | 授权要求，初始化器记录：`Policy`（`required`，不能为空白）、`Resource`（可选）；快捷写法 `Authenticated`、`Permission(code)`、`Permission(code, resource)` |
| `Authorization.PolicyCatalog` | 策略目录：`Find(name)`、`Names`、`EnforceOn(operations)`；策略名重复在构造时抛出 `ArgumentException` |
| `Authorization.AuthenticatedPolicy` | 策略 `authenticated` |
| `Authorization.PermissionPolicy` | 权限策略：`Prefix`（`permission:`）、`NameFor(code)`、`CodeOf(name)` |
| `Authorization.StepUpAuthentication` | 二次验证的判定：`Evaluate(principal, maxAge, now)`、`TryReadAuthTime(principal, out seconds)`，声明名 `AuthTimeClaim`（`auth_time`）与 `ActorClaim`（`act`） |
| `Authorization.AuthorizationMiddleware` | Authorize 阶段的中间件；策略判定失败以该失败结束调用 |
| `Permissions.GrantSubject` | 授予的主体：`ForUser(id)`、`ForRole(name)`，种类常量 `User`、`Role` |
| `Permissions.PermissionGrant` | 一条授予：`Subject`、`Permission`（`All` = `*`）、`TenantId`（`null` 为平台，`AnyTenant` = `*` 为每个租户，否则为该租户）；`VisibleScopes(tenantId)` 给出一次调用看得到的范围 |
| `Permissions.IPermissionGrantStore`、`PermissionGrantStoreExtensions` | 授予存储：`GetManyAsync(subjects, tenantId, ct)` → 与入参等长、按下标对齐的 `Result<IReadOnlyList<IReadOnlyCollection<string>>>`；单主体写法是扩展方法 `GetGrantsAsync(subject, tenantId, ct)` |
| `Permissions.IPermissionGrantAdministration`、`PermissionGrantAdministrationExtensions`、`PermissionGrantQuery`、`GrantTenantFilter`、`PermissionGrantPage` | 可选的授予管理：`GrantAsync` / `RevokeAsync` 逐项结果，`ListAsync(query)` 按主体与范围过滤、偏移分页并计数；单条写法是扩展方法 |
| `Permissions.IPermissionChecker` / `PermissionChecker` | RBAC 检查器：`HasPermissionAsync(security, permission, ct)` → `Result<bool>` |
| `Permissions.IPermissionFilter` | 授予命中后的收窄：`AllowsAsync(security, permission, ct)` → `Result<bool>` |
| `Permissions.IPermissionGrantSource` | 存储之外的额外授予：`GetGrantsAsync(security, ct)` → `Result<IReadOnlyCollection<string>>` |
| `SecurityInvocationExtensions` | `SetCredential` / `FindCredential`、`RequireAuthorization`（追加一条要求）/ `GetAuthorizationRequirements` |
| `SecurityOptions` | 选项，见[配置](#配置) |
| `Conditions.*` | 条件引擎：`ConditionSet` / `ConditionGroup` / `ConditionClause`、`ConditionOperator`、`ConditionValueKind`、`ConditionAttributeDescriptor`、`IConditionAttributeRegistry`、`IConditionCompiler`、`IConditionEvaluator`、`IConditionAttributeSource`、`DictionaryConditionAttributeSource`、`MemoizingConditionAttributeSource`、`ConditionOperatorRules`、`AddConditionAttributes` |
| `Network.IIpRegionResolver` / `IpRegion` | IP 归属地：`Resolve(IPAddress)` → `Maybe<IpRegion>` |
| `SecurityCapabilities` / `SecurityErrors` / `SecurityMessages` | 能力 ID、错误码与消息键常量，消息目录 `SecurityMessages.Catalog` |

### 在管道里补授权要求

`RequireAuthorization` 往调用上下文追加一条要求，Authorize 阶段把它与契约的要求叠加判定。例如让没有写授权要求的操作至少要求登录：

```csharp
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Authorization;

public sealed class AuthenticatedByDefaultMiddleware : IPipelineMiddleware
{
    public ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        // 端点没挂要求、契约也没写权限或策略时才补；写入的要求与契约的要求叠加判定
        if (context.GetAuthorizationRequirements().Count == 0
            && context.FindOperation().TryGetValue(out var operation)
            && operation.Contract is { Permission: null, Policy: null })
        {
            context.RequireAuthorization(AuthorizationRequirement.Authenticated);
        }

        return nextStep(context);
    }
}
```

在特性里加到 Authorize 之前的阶段：`context.AddMiddleware<AuthenticatedByDefaultMiddleware>(PipelineStage.Tenant)`。只想让全部调用都要求登录时，`XiHan:Security:RequireAuthentication` 设为 `true` 更简单。

### 行为与限制

- **认证**：没有凭据保持匿名；方案找不到返回 `SECURITY_VALIDATION_001`；认证成功保留已有租户；`RequireAuthentication` 在认证之后检查。凭据处理器不记录失败原因。
- **策略查找**：注册的策略按名区分大小写匹配；`permission:<code>` 只为 `PermissionRegistry` 里登记过的权限码创建；找不到返回 `SECURITY_NOTFOUND_001`，宁可拒绝不可放行。
- **启动核对**：操作契约的权限码在装配时由内核核对（`KERNEL_VALIDATION_005`）；契约的 `Policy` 由 `PolicyCatalog.EnforceOn` 在授权能力的启动核对里检查，端点元数据在 `UseXiHan()` 建请求管道时检查，引用不存在即抛出 `SECURITY_VALIDATION_004`（一次列出全部，启动失败）。`EnforceOn` 同时挂到操作登记表上，此后登记的操作（插件握手之后）引用了不存在的策略，登记时返回同一错误码，整组不登记。`Security.InMemory` 与 `Security.Database` 被选为授权能力时都登记这项核对。
- **权限判定**：匿名主体不持有任何权限，不访问存储；用户与全部角色一次交给存储，授予按序数精确匹配或 `*`；没命中时按登记顺序查授予来源，命中后经全部过滤器。存储、来源或过滤器返回的失败原样返回，不当作不持有；抛出的异常照常传播。
- **`PermissionChecker` 的构造**：接收全部登记的 `IPermissionFilter` 与 `IPermissionGrantSource`（可为空集合），集合里出现 `null` 抛出 `ArgumentException`。
- **失败到 HTTP**：`SECURITY_DENIED_001`、`SECURITY_DENIED_003`、`SECURITY_DENIED_007` 是 401 并带 `WWW-Authenticate` 质询，其余 `DENIED` 是 403，`SECURITY_UNAVAILABLE_001` 是 503，任何一环读不到都不能落到 403。质询的写法见[认证](/security/authentication)。
- **条件引擎**：组内且、组间或；运算符与值种类的整数值是持久化契约，搭配规则由 `ConditionOperatorRules` 给出，逐项见 [RBAC 授予与条件](/security/grants#运算符与值种类)；属性按精确名、别名、最长前缀的族解析，登记表在首次解析时建好，重名与别名冲突即抛出；`MemoizingConditionAttributeSource` 按单次求值使用，不是线程安全的。
- **IP 归属地**：`Resolve` 对回环、私有网段与查不到返回无值；不装 Provider 时容器里没有本服务，调用方把归属地当作取不到。

## 错误码

常量在 `SecurityErrors`：

| 错误码 | 含义 | HTTP |
| --- | --- | --- |
| `SECURITY_DENIED_001` | 未认证：`RequireAuthentication` 为真时的匿名调用，或权限策略、`authenticated` 策略遇到匿名主体 | 401 |
| `SECURITY_DENIED_002` | 策略拒绝：策略返回未初始化的结果，或自定义策略以它为原因 | 403 |
| `SECURITY_DENIED_003` | 凭据无效、过期或签名不符，或令牌缺少主体声明 | 401 |
| `SECURITY_DENIED_004` | 缺少权限，含被 `IPermissionFilter` 收窄 | 403 |
| `SECURITY_DENIED_005` | WebAuthn 响应核对不通过，参数 `reason` | 403 |
| `SECURITY_DENIED_006` | WebAuthn 签名计数没有增加，认证器可能被复制；参数 `stored`、`received` | 403 |
| `SECURITY_DENIED_007` | 需要二次验证：没有 `auth_time`、它不合文法或距今超过操作声明的有效期；参数 `maxAge`，带 RFC 9470 的质询 | 401 |
| `SECURITY_DENIED_008` | 代为操作的身份（带 `act` 声明）不能执行要求二次验证的操作 | 403 |
| `SECURITY_VALIDATION_001` | 不支持的认证方案 | 400 |
| `SECURITY_VALIDATION_002` | 条件无效（属性未登记、运算符与值种类不搭配、条件值解析不了） | — |
| `SECURITY_VALIDATION_003` | 条件属性的值不是登记的值种类 | — |
| `SECURITY_VALIDATION_004` | 按名引用的策略不存在：操作契约的 `Policy` 或端点元数据引用了未注册的策略或未登记的权限码；启动失败，之后登记的操作在登记时返回 | — |
| `SECURITY_VALIDATION_005` | 授予列表的分页越界：`PermissionGrantQuery.Skip` 为负或 `Take` 不在 1 到 1000 之间 | 400 |
| `SECURITY_VALIDATION_006` | WebAuthn 响应解析不了，参数 `reason` | 400 |
| `SECURITY_VALIDATION_007` | WebAuthn 公钥的算法不支持（只认 ES256、PS256、RS256），参数 `algorithm` | 400 |
| `SECURITY_VALIDATION_008` | 授权要求挂在不会判定它的端点上：绕过内核管道的端点带了 `RequireXiHan*`，`UseXiHan()` 建请求管道时发现即启动失败 | — |
| `SECURITY_NOTFOUND_001` | 调用时才看到的要求（显式写入的、启动之后加进来的端点）引用的策略不存在，或其中 `permission:<code>` 的权限码未登记 | 404 |
| `SECURITY_NOTFOUND_002` | 要撤销的授予不存在：`RevokeAsync` 的逐项结果 | 404 |
| `SECURITY_NOTFOUND_003` | 取不到条件属性的值 | — |
| `SECURITY_UNAVAILABLE_001` | 授予存储、授予来源或收窄过滤器读不到数据，不当作不持有 | 503 |
| `SECURITY_UNAVAILABLE_002` | 内存主体存储或内存授予存储的容量已满，以及健康项 `security.inmemory.capacity` | 503 |
| `SECURITY_UNAVAILABLE_003` | OpenID Connect 签发者的发现文档或 JWKS 不可达且没有缓存 | 503 |
| `SECURITY_UNAVAILABLE_004` | 条件属性暂不可得 | — |

HTTP 一列是该码成为调用结果时的状态，按错误码的种类段映射（`SECURITY_DENIED_001`、`003`、`007` 是认证失败，为 401），见[结果与错误处理](/web/errors)；逐项结果里的码只在处理器把它作为操作结果返回时才对应这个状态。「—」是启动时抛出的码，以及四个条件相关的码：它们只出现在条件的编译结果与求值说明里，不直接成为调用结果。WebAuthn 四个码的常见原因见[通行密钥](/security/webauthn#失败与原因)。

授权还会遇到内核的码：`KERNEL_SECURITY_001` / `KERNEL_SECURITY_002`（权限码重复 / 权限登记表已满，装配时抛出）、`KERNEL_VALIDATION_005`（操作契约引用了未登记的权限码）与 `KERNEL_VALIDATION_006`（有授权要求却没有判定者），见 [Kernel](/packages/kernel)；数据库授予并发写入的 `PERSISTENCE_CONFLICT_003` 见 [Persistence.Abstractions](/packages/persistence-abstractions#错误码)。

消息键（`security.*`）在本包的 `Localization/<区域>.json` 里有内置区域的文案，Provider 装配时注册 `SecurityMessages.Catalog`。

## 进阶与大型项目

- **依赖契约而不是 Provider**：业务代码只引用本包的接口（`IPermissionChecker`、`IIpRegionResolver`），换认证或授予存储时不改业务代码。
- **处理器里的权限判定**：用 `HasPermissionAsync` 判定字段级、行级的可见性时，失败要原样返回；不要把失败当作「没有权限」，那会在存储故障时悄悄隐藏数据。
- **权限码集中登记**：权限码与描述在特性里登记一次，启动核对会拦下拼错的引用；不要在处理器里拼字符串生成权限码。
- **多个认证方案并存**：处理器按方案名匹配，多个 Provider 与应用自己的处理器可以并存；方案名重复时只有一个会被选中，给自己的方案起不会撞名的名字。
- **审计**：被拒绝的调用同样产生审计事件（带主体、租户与错误码），见[审计](/common/auditing)。

## 扩展与二次开发

| 扩展点 | 用途 | 示例 |
| --- | --- | --- |
| `ICredentialHandler` | 新的认证方案（服务间令牌、签名请求） | [认证](/security/authentication#扩展与二次开发) |
| `IPolicy` | 按名引用的自定义策略 | [授权与权限](/security/authorization#自定义策略) |
| `IPermissionFilter` | 授予命中之后的收窄：套餐、显式拒绝 | [RBAC 授予与条件](/security/grants#用-ipermissionfilter-收窄) |
| `IPermissionGrantSource` | 存储之外的授予：角色继承、限时委托 | [RBAC 授予与条件](/security/grants#用-ipermissiongrantsource-扩展) |
| `IConditionAttributeSource` | 条件引擎的属性来源 | [RBAC 授予与条件](/security/grants#条件引擎) |
| `IPermissionGrantStore`（可选 `IPermissionGrantAdministration`） | 换授予存储 | 见下文 |
| `IIpRegionResolver` | 换归属地数据源 | [IP 归属地](/security/ip-region#扩展与二次开发) |

换授予存储时实现 `IPermissionGrantStore`：`GetManyAsync` 返回与入参等长、按下标对齐的集合，范围按 `PermissionGrant.VisibleScopes(tenantId)` 取，读不到返回 `SECURITY_UNAVAILABLE_001` 而不是空集合。下面是一个只读快照的存储，授予来自外部系统同步来的一份快照：

```csharp
using System.Collections.Frozen;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

// 只读快照的授予存储：授予来自外部系统同步来的一份快照
public sealed class SnapshotGrantStore(IReadOnlyList<PermissionGrant> grants) : IPermissionGrantStore
{
    private readonly FrozenDictionary<(string Kind, string Id, string? Scope), string[]> _index = grants
        .GroupBy(static g => (g.Subject.Kind, g.Subject.Id, g.TenantId))
        .ToFrozenDictionary(static g => g.Key, static g => g.Select(static x => x.Permission).ToArray());

    public ValueTask<Result<IReadOnlyList<IReadOnlyCollection<string>>>> GetManyAsync(IReadOnlyList<GrantSubject> subjects, string? tenantId, CancellationToken cancellationToken)
    {
        // 与入参等长、按下标对齐；平台调用只看平台授予，租户调用看每个租户的授予加该租户的授予
        var scopes = PermissionGrant.VisibleScopes(tenantId);
        var results = new IReadOnlyCollection<string>[subjects.Count];
        for (var i = 0; i < subjects.Count; i++)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var scope in scopes)
            {
                if (_index.TryGetValue((subjects[i].Kind, subjects[i].Id, scope), out var granted))
                {
                    set.UnionWith(granted);
                }
            }

            results[i] = set;
        }

        return ValueTask.FromResult(Result.Success<IReadOnlyList<IReadOnlyCollection<string>>>(results));
    }
}
```

用 [Conformance](/packages/conformance) 里的 `Security.Conformance` 跑一遍官方用例：继承 `PermissionGrantStoreConformance`，xUnit 会发现基类里的测试；同时实现了授予管理的存储再继承 `PermissionGrantAdministrationConformance`。

```csharp
using XiHan.Framework.Security.Abstractions.Permissions;
using XiHan.Framework.Security.Conformance;

// 让自己的存储跑一遍官方用例：xUnit 发现基类里的 [Fact]
public sealed class SnapshotGrantStoreConformanceTests : PermissionGrantStoreConformance
{
    protected override ValueTask<IPermissionGrantStore> CreateStoreAsync(IReadOnlyList<PermissionGrant> grants)
        => ValueTask.FromResult<IPermissionGrantStore>(new SnapshotGrantStore(grants));
}
```

把存储做成 Provider：写一个提供 `security.authorization@1` 的特性，登记存储、`PermissionChecker`、`PolicyCatalog` 与 Authorize 阶段中间件，并登记 `PolicyCatalog.EnforceOn` 的启动核对；照 `Security.Database` 的特性写，见[写一个 Provider](/extending/provider)。替换 `IPermissionChecker` 时必须同样并上全部授予来源、并在授予命中之后施加全部过滤器。

## 常见问题

### 只装了本包，为什么认证不生效

本包只有契约与中间件类型，没有特性入口。认证与授权要装一个提供 `security.authentication@1` / `security.authorization@1` 的 Provider（Standard 组合包已带 `Security.InMemory`）。

### `HasPermissionAsync` 返回失败时怎么处理

原样返回失败（`return result.Error!`），调用以 503 结束、客户端可以重试。把它当作 `false` 会让存储故障看起来像权限被收回。

### 自定义策略返回哪个错误码

拒绝用 `AuthorizationDecision.Deny(Error.Denied(SecurityErrors.PolicyDenied, ...))`；需要登录的场景用 `SecurityErrors.NotAuthenticated`，宿主会按它返回 401 与质询。策略自己读不到数据时返回失败而不是拒绝。

### 角色声明不叫 `role`

改 `XiHan:Security:RoleClaim`。检查器与 ASP.NET Core 方案 `XiHan` 都按它取角色，角色名区分大小写。

## 延伸阅读

- 指南：[认证](/security/authentication)、[授权与权限](/security/authorization)、[RBAC 授予与条件](/security/grants)、[通行密钥](/security/webauthn)、[IP 归属地](/security/ip-region)
- 包参考：[Kernel](/packages/kernel)、[Security.InMemory](/packages/security-inmemory)、[Security.Database](/packages/security-database)、[Security.Jwt](/packages/security-jwt)、[Security.OpenIdConnect](/packages/security-openidconnect)、[Conformance](/packages/conformance)
- 扩展：[写一个 Provider](/extending/provider)
- 规范：RFC-0008《认证与授权》
