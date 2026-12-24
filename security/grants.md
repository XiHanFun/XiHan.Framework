来源：https://framework.docs.xihanfun.com/security/grants

# RBAC 授予与条件

这一页讲权限怎样落到主体身上：授予 `PermissionGrant` 的三种范围、检查器的判定顺序、内存与数据库两种授予存储怎么选、用 `IPermissionFilter` 收窄与用 `IPermissionGrantSource` 扩展授予，以及与存储无关的条件引擎。读完你能把角色授予搬进数据库、给套餐做权限白名单、让角色继承权限，并写出按时间与角色判定的条件。阅读前先读[授权与权限](/security/authorization)。

## 概念

RBAC（基于角色的访问控制）与 ABAC（基于属性的访问控制）的一般概念见[基础应用的概念总览](https://basicapp.docs.xihanfun.com/concepts/)。框架的做法是：权限码定义「有哪些事可做」，**授予**说「谁能做」，授予挂在用户或角色上，角色来自主体的声明。

真实系统的授予不止一张表：套餐限制要拿走角色里本来有的权限，角色继承与限时委托要加上授予表里没有的权限，风控规则要按时间、属性再判一次。框架把这些做成可替换的部件：

| 部件 | 作用 | 只能 |
| --- | --- | --- |
| 授予存储 `IPermissionGrantStore` | 用户与角色的授予行，由 Provider 提供 | 给出 |
| 授予来源 `IPermissionGrantSource` | 存储之外的授予：角色继承、委托 | 加 |
| 收窄过滤器 `IPermissionFilter` | 授予命中之后再判一次：套餐、显式拒绝 | 减 |
| 条件引擎 | 按属性判定的规则，应用自己接进策略或过滤器 | 判定 |

检查器 `PermissionChecker` 按固定顺序把前三者串起来，任何一环读不到数据都是失败而不是「不持有」。

### 授予与范围

授予是 `PermissionGrant`：主体、权限码、范围。它用对象初始化器构造，`Subject` 与 `Permission` 是 `required` 成员，`TenantId` 不给即平台授予：

```csharp
new PermissionGrant { Subject = GrantSubject.ForRole("editor"), Permission = "orders.write", TenantId = "acme" }
```

| 成员 | 说明 |
| --- | --- |
| `Subject` | `GrantSubject`，种类只有用户（`GrantSubject.ForUser(id)`，即 `user:<id>`）与角色（`GrantSubject.ForRole(name)`，即 `role:<name>`） |
| `Permission` | 权限码；写 `*`（`PermissionGrant.All`）匹配任何权限 |
| `TenantId` | 范围：`null` 是平台授予，`*`（`PermissionGrant.AnyTenant`）是每个租户的授予，租户 ID 是该租户专属的授予 |

> 图：授予的三种范围：平台授予只在不带租户的调用里生效，每个租户的授予与租户专属授予只在带租户的调用里生效

主体是缺省值、权限码为空白、范围写成空白时，设值即抛出 `ArgumentException`，`with` 走同一校验。主体 ID、角色名与权限码都区分大小写。

平台与租户两边的授予互不渗透：主体不带租户，平台的 `role:admin` 与租户里的 `role:admin` 是同一个主体，所以平台授予只在平台调用里生效，平台授给运营人员的权限不会落到租户里带同名角色、同一用户 ID 的人身上。平台的人要在租户里持有权限，要另有一条每个租户或该租户的授予。`PermissionGrant.VisibleScopes(tenantId)` 给出一次调用看得到的范围：不带租户是平台范围，带租户是每个租户的范围加该租户。

### 检查器的判定顺序

> 图：PermissionChecker 的判定顺序：存储与来源只能加，过滤器只能减，任何一环读不到都是失败而不是不持有

1. 匿名主体直接不持有，不访问存储。
2. 把用户本身（`user:<id>`）与主体的全部角色（类型为 `XiHan:Security:RoleClaim`，缺省 `role` 的声明值）一次交给存储的 `GetManyAsync`，按调用的租户取看得到的范围。
3. 存储的授予命中权限码或 `*` 即算授予命中；没命中时按登记顺序查询各 `IPermissionGrantSource`，任一命中即止。
4. 授予命中之后按登记顺序调用全部 `IPermissionFilter`，全部放行才算持有。

存储、来源、过滤器、检查器都返回 `Result`：存储的 `GetManyAsync` 是与入参等长、按下标对齐的 `Result<IReadOnlyList<IReadOnlyCollection<string>>>`，来源的 `GetGrantsAsync` 是 `Result<IReadOnlyCollection<string>>`，`AllowsAsync` 与 `HasPermissionAsync` 是 `Result<bool>`。没有授予是成功的空集合，读不到是失败；检查器遇到第一个失败即原样返回。

::: warning 读不到不是没有
授予存储、来源或过滤器读不到数据时返回 `SECURITY_UNAVAILABLE_001`，调用以 503 结束。不要用空集合或 `false` 代替：那会被判定为不持有，客户端会以为权限被收回，网关也不会重试。自己调用 `HasPermissionAsync` 的地方同样要处理失败，不能把失败当作不持有。
:::

### 两种授予存储

> 图：两种授予存储提供同一个能力 security.authorization@1，检查器、策略与 Authorize 阶段完全相同，区别只在授予放在哪里

选择建议：开发、测试、单实例的小工具用 `Security.InMemory`（Standard 组合包已带，什么都不用装）；授予要在管理后台增删、要多实例共享、要在重启后保留时用 `Security.Database`。两者的检查器、策略与 Authorize 阶段是同一套，切换不改业务代码，`IPermissionFilter` 与 `IPermissionGrantSource` 照常生效。

## 快速开始

内存实现从配置装载授予，值是逗号分隔的权限码：`Grants` 下是平台授予，`AnyTenantGrants` 下是每个租户的授予。下面是 SimpleApp 的授予，主体见[认证](/security/authentication)，`alice` 与 `bob` 属于租户 `acme`，事件中继不属于任何租户：

```json
{
  "XiHan": {
    "Security": {
      "InMemory": {
        "Grants": {
          "role": {
            "event-relay": "events.deliver"
          }
        },
        "AnyTenantGrants": {
          "role": {
            "editor": "orders.read,orders.write",
            "viewer": "orders.read"
          }
        }
      }
    }
  }
}
```

`alice`（角色 `editor`）调用 `orders.create` 通过；`bob`（角色 `viewer`）调用 `orders.create` 得到 `SECURITY_DENIED_004`（HTTP 403）；匿名调用得到 `SECURITY_DENIED_001`（HTTP 401）。

配置里只能写平台与每个租户的授予；租户专属的授予在运行时经授予管理添加，见下文。

## 详细用法

### 运行时增删授予

授予管理 `IPermissionGrantAdministration` 两个 Provider 都提供：`GrantAsync` / `RevokeAsync` 批量逐项返回结果，`ListAsync` 分页列出；单条用同名扩展方法。

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

// 作用域服务，在操作的处理器里使用
public sealed class RoleAdministration(IPermissionGrantAdministration grants)
{
    // 一次授予多项：已存在的返回成功且不重复写
    public ValueTask<IReadOnlyList<Result>> SetUpEditorAsync(string tenantId, CancellationToken cancellationToken)
        => grants.GrantAsync(
        [
            // 不给 TenantId 是平台授予；AnyTenant 是每个租户；租户 ID 是租户专属
            new PermissionGrant { Subject = GrantSubject.ForRole("editor"), Permission = "orders.read", TenantId = PermissionGrant.AnyTenant },
            new PermissionGrant { Subject = GrantSubject.ForRole("editor"), Permission = "orders.write", TenantId = tenantId },
        ], cancellationToken);

    // 不存在的授予逐项返回 SECURITY_NOTFOUND_002
    public ValueTask<IReadOnlyList<Result>> RevokeWriteAsync(string tenantId, CancellationToken cancellationToken)
        => grants.RevokeAsync([new PermissionGrant { Subject = GrantSubject.ForRole("editor"), Permission = "orders.write", TenantId = tenantId }], cancellationToken);
}
```

| 结果 | 含义 |
| --- | --- |
| 成功 | 已授予（含本来就有的）或已撤销 |
| `SECURITY_UNAVAILABLE_002` | 内存实现的授予数已到 `MaxGrants` |
| `SECURITY_NOTFOUND_002` | 撤销的授予不存在 |
| `SECURITY_VALIDATION_005` | `ListAsync` 的分页参数越界（`Skip` 为负、`Take` 不在 1 到 1000） |

`ListAsync(new PermissionGrantQuery { ... })` 的筛选：`Subject` 为 `null` 不按主体过滤；`Tenant` 缺省 `GrantTenantFilter.Any` 不按范围过滤，`GrantTenantFilter.Platform` 只列平台授予，`GrantTenantFilter.Of(tenantId)` 只列该范围的行；`Take` 缺省 100、最多 1000（`PermissionGrantQuery.MaxTake`）。返回 `PermissionGrantPage`（`Items` 与 `Total`）。

### 数据库授予

`Security.Database` 只换授予存储。它只提供 `security.authorization@1`，不提供认证：与 `Security.InMemory` 同时装配时顶替它的授权部分，内存实现只剩 ApiKey 认证；认证也可以换成 `Security.Jwt` 或 `Security.OpenIdConnect`。它依赖 `persistence.relational@1` 与 `caching.local@1`：Standard / Full 组合包已带内存缓存，自己挑特性的宿主要加 `InMemoryCachingFeature`。

```bash
dotnet add package XiHan.Framework.Security.Database
```

本包必须和一个持久化 Provider 一起装配。接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上，`AddXiHan` 多三个特性：

```csharp
using SqlSugar;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Security.Database;
using XiHan.Framework.Security.Jwt;

// JWT 认证 + 数据库授予；Standard 组合包里的内存持久化与内存安全都被顶替
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    }))
    .UseFeature<JwtSecurityFeature>()
    .UseFeature<DatabaseSecurityFeature>());
```

`Persistence.EntityFrameworkCore` 的应用还要在自己的 `DbContext` 里登记 `PermissionGrantRecord`，写法、表结构与缓存细则见 [Security.Database](/packages/security-database)。要点：

- 读写分开：单例 `DatabasePermissionGrantStore` 供检查器读，结果经 `ICache` 缓存（区 `security:grants`）；作用域的 `PermissionGrantRecordStore` 就是 `IPermissionGrantAdministration`，在调用的工作单元里写。
- 授予是平台级数据：`PermissionGrantRecord` 不受当前调用租户过滤，范围在它自己的 `TenantId` 列里。
- 写入后按主体失效缓存，提交之后立即对所有共用缓存的实例生效；`XiHan:Security:Database:CacheTimeToLiveSeconds`（缺省 30 秒）只是兜底。
- 数据库故障返回 `SECURITY_UNAVAILABLE_001`，调用以 503 结束，不会落到 403。
- 绕过授予管理直接改表后，调用 `DatabasePermissionGrantStore.InvalidateAsync(subjects, ct)`（全部失效用 `InvalidateAllAsync(ct)`），或等存活时间到期。

### 条件引擎

条件是访问策略、权限条件与约束规则共用的属性判定，引擎在 `XiHan.Framework.Security.Abstractions.Conditions`，与存储无关：应用提供属性来源与条件的存储，引擎负责登记、编译、求值。框架没有把条件接进 Authorize 阶段，因为属性（当前时间、调用来源、资源属性）由应用定义；应用在自己的策略、过滤器或中间件里调用编译器与求值器。

> 图：条件集由组构成，组内的子句为且、组间为或；子句取不到属性按无法判定计，任一组命中整个条件集即命中

条件集 `ConditionSet` 由组 `ConditionGroup` 构成，组由子句 `ConditionClause`（属性名、运算符、条件值原文、是否取反、标识）构成；组内是「且」，组间是「或」。没有非空组的条件集求值恒为命中，需要拒绝空条件的场景在保存时拦下。

属性用 `services.AddConditionAttributes(...)` 登记，它同时确保 `IConditionAttributeRegistry`、`IConditionCompiler`、`IConditionEvaluator` 三项单例已登记。下面的条件表示「auditor 随时可用；staff 只在 09:00–18:00 之间可用」：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Security.Abstractions.Conditions;

public static class OfficeHoursCondition
{
    public static void Register(IServiceCollection services)
        => services.AddConditionAttributes(
            new ConditionAttributeDescriptor("environment.time", ConditionValueKind.TimeOfDay),
            new ConditionAttributeDescriptor("subject.roleCodes", ConditionValueKind.String, IsMultiValued: true));

    // auditor 随时可用；staff 只在 09:00–18:00 之间：组内为且，组间为或
    public static readonly ConditionSet Conditions = new(
    [
        new ConditionGroup([new ConditionClause("subject.roleCodes", ConditionOperator.Contains, "auditor")]),
        new ConditionGroup(
        [
            new ConditionClause("subject.roleCodes", ConditionOperator.Contains, "staff"),
            new ConditionClause("environment.time", ConditionOperator.Between, "09:00,18:00"),
        ]),
    ]);
}
```

把它接成一个策略：构造时编译一次，判定时组出属性来源再求值。

```csharp
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Conditions;

// 把条件接进授权：一个读主体角色与当前时刻的策略
public sealed class OfficeHoursPolicy : IPolicy
{
    public const string PolicyName = "office-hours";

    private readonly CompiledConditionSet _compiled;
    private readonly IConditionEvaluator _evaluator;
    private readonly SecurityOptions _options;
    private readonly TimeProvider _clock;

    public OfficeHoursPolicy(IConditionCompiler compiler, IConditionEvaluator evaluator, SecurityOptions options, TimeProvider clock)
    {
        // 条件在构造时编译一次；有错误就是配置错误，装配时抛出
        _compiled = compiler.Compile(OfficeHoursCondition.Conditions, new ConditionCompileOptions { TimeZone = TimeZoneInfo.Local });
        if (_compiled.Errors.Count > 0)
        {
            throw new InvalidOperationException($"Condition set of policy '{PolicyName}' has {_compiled.Errors.Count} error(s).");
        }

        _evaluator = evaluator;
        _options = options;
        _clock = clock;
    }

    public string Name => PolicyName;

    public async ValueTask<Result<AuthorizationDecision>> EvaluateAsync(AuthorizationRequest request, CancellationToken cancellationToken)
    {
        var principal = request.Security.Principal;
        if (!principal.IsAuthenticated)
        {
            return AuthorizationDecision.Deny(Error.Denied(SecurityErrors.NotAuthenticated, SecurityMessages.AuthenticationRequired));
        }

        var source = new DictionaryConditionAttributeSource(new Dictionary<string, object?>
        {
            ["environment.time"] = _clock.GetUtcNow(),
            ["subject.roleCodes"] = principal.ClaimValues(_options.RoleClaim).ToArray(),
        });
        var result = await _evaluator.EvaluateAsync(_compiled, source, explain: false, cancellationToken);
        return result.IsMatched
            ? AuthorizationDecision.Allow()
            : AuthorizationDecision.Deny(Error.Denied(SecurityErrors.PolicyDenied, KernelMessages.DeniedByPolicy));
    }
}
```

在特性的 `Configure` 里 `OfficeHoursCondition.Register(context.Services)` 并 `context.Services.AddSingleton<IPolicy, OfficeHoursPolicy>()`，契约上写 `Policy = OfficeHoursPolicy.PolicyName`。`TimeOfDay` 属性可以直接给 `DateTimeOffset`，按编译时的时区换成墙钟时刻。

#### 运算符与值种类

运算符与值种类的整数值是持久化契约，不会调整：

| 运算符（值） | 可用于 |
| --- | --- |
| `Equals`（0）、`NotEquals`（1）、`In`（8）、`NotIn`（9）、`IsNull`（13）、`IsNotNull`（14） | 任何属性 |
| `GreaterThan`（2）、`GreaterThanOrEquals`（3）、`LessThan`（4）、`LessThanOrEquals`（5）、`Between`（10） | 数字、日期时间、日期、时刻 |
| `Contains`（6）、`NotContains`（7） | 多值属性与字符串（单值字符串按子串） |
| `StartsWith`（11）、`EndsWith`（12） | 字符串 |

| 值种类（值） | 比较与写法 |
| --- | --- |
| `String`（0） | 不区分大小写的序数比较 |
| `Number`（1）、`Boolean`（2） | 十进制，属性值是 `double` / `float` 的先取 15 / 7 位有效数字，金额与比例直接给 `decimal`；`true` / `false` / `1` / `0` |
| `DateTime`（3）、`Date`（4）、`TimeOfDay`（5） | ISO 8601，不带偏移的按编译时区的墙钟解释；`HH:mm[:ss]`，区间下限大于上限表示跨零点 |
| `IpAddress`（6） | IPv4 只收四段点分，IPv4 映射的 IPv6 还原为 IPv4；集合可写 CIDR，主机位必须为零 |

集合写 JSON 数组，或用逗号、全角逗号、换行分隔；区间写 `下限,上限`、`[下限,上限]` 或 `{"min":下限,"max":上限}`。`ConditionOperatorRules.AllowedFor(descriptor)` 给出某个属性能用的运算符，编辑界面据此列出选项。

#### 登记、编译与求值

- 登记名不区分大小写，可带别名；以 `.*` 结尾的是一族属性（如 `resource.route.*`），按最长前缀匹配，精确登记优先；重名与别名冲突在登记表首次解析时抛出。属性来源按规范名（登记名）取值。
- `compiler.Compile(conditions, options)` 返回 `CompiledConditionSet`；`Errors` 非空就在保存前拒绝，每条错误带 `SECURITY_VALIDATION_002` 与说明原因的消息键，翻译后展示给用户（见[全球化和本地化](/common/localization)）。`ConditionCompileOptions.AdditionalAttributes` 给这一次编译临时追加属性。
- `await evaluator.EvaluateAsync(compiled, source, explain, ct)` 返回 `ConditionEvaluationResult`，看 `IsMatched` 或 `Outcome`。求值只向来源取被引用的属性（`CompiledConditionSet.ReferencedAttributes`）。
- `DictionaryConditionAttributeSource` 用于试算与测试；运行时应用实现 `IConditionAttributeSource`，按规范名返回 `ConditionAttributeValue.Of(value)`、`ConditionAttributeValue.Missing`（取不到）或 `ConditionAttributeValue.Deferred`（暂不可得）。`MemoizingConditionAttributeSource` 让同一次求值里每个属性只取一次。

| 结果 | 子句 | 组 | 条件集 |
| --- | --- | --- | --- |
| `Matched` 命中 | 判定成立 | 全部子句命中 | 任一组命中 |
| `NotMatched` 不命中 | 判定不成立 | 任一子句不命中或无法判定 | 没有组命中也没有组待定 |
| `Indeterminate` 无法判定 | 属性取不到（`SECURITY_NOTFOUND_003`）或值不是登记的种类（`SECURITY_VALIDATION_003`）；按不命中计，取反不翻转 | — | — |
| `Pending` 待定 | 属性暂不可得（`SECURITY_UNAVAILABLE_004`） | 没有不命中、有待定 | 没有组命中、有组待定 |

`IsNull` / `IsNotNull` 把取不到、空列表、全是空白的字符串当空，可以取反。多值属性按任一元素判定。编译出错的子句保留在编译结果里、求值恒为无法判定，库里的脏数据不会让整个条件集失效。`explain: true` 时逐组逐子句给出结果与原因，用于编辑界面的试算。上面四个条件相关的错误码只出现在编译结果与求值说明里，不直接成为调用结果。

## 进阶与大型项目

- **授予挂在角色上**：日常授予给角色，用户授予只用于例外；权限变动改角色即可，不用逐个改用户。
- **多实例同步**：数据库授予在写入后按主体失效缓存。多实例部署装 `Caching.Redis` 与 `Caching.Hybrid`，一个实例写入后其他实例经 Redis 的变更通知立即失效；只装 Redis 时 `ICache` 仍是进程内的，其他实例只能靠 `CacheTimeToLiveSeconds` 收敛。
- **平台与租户分开授予**：平台运营的权限用平台授予，租户内的角色用每个租户的授予，个别租户的例外用租户专属授予；不要用 `*` 范围给平台人员开租户权限。
- **最小权限与收窄**：`*`（全部权限）只授给极少数主体，并用 `IPermissionFilter` 做套餐或显式拒绝的收窄，它对 `*` 同样生效。
- **审计**：授予与撤销做成带权限码的操作，经授予管理批量写入，审计记录谁改了谁的权限；被拒绝的调用同样有审计事件，见[审计](/common/auditing)。
- **条件的存储**：条件集按子句的原文存（属性名、运算符的整数值、值原文），保存前编译一次拒绝错误；编译结果可以缓存，条件改了再编译。

## 扩展与二次开发

### 用 IPermissionFilter 收窄

`IPermissionFilter` 在授予命中之后再判定一次，返回成功的 `false` 即视为不持有。它只能拿走权限、不能给出权限，用于套餐白名单、显式拒绝、委托到期这类授予之外的约束。被收窄的权限在权限策略上同样返回 `SECURITY_DENIED_004`，调用方不需要区分「没授予」与「被收窄」。

```csharp
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions.Permissions;

public sealed class EditionPermissionFilter : IPermissionFilter
{
    // 基础版套餐只开放查询；真实应用按租户从套餐表读取并缓存
    private static readonly HashSet<string> _basicEdition = new(StringComparer.Ordinal) { "orders.read" };

    public ValueTask<Result<bool>> AllowsAsync(SecurityContext security, string permission, CancellationToken cancellationToken)
        => ValueTask.FromResult(Result.Success(security.Tenant is null || _basicEdition.Contains(permission)));
}
```

在特性的 `Configure` 里按单例登记：`context.Services.AddSingleton<IPermissionFilter, EditionPermissionFilter>()`。

- 检查器按登记顺序逐个调用，任一返回 `false` 即不持有，后面的不再调用；匿名主体与授予未命中时不调用过滤器。
- 过滤器收到的是具体权限码；主体持有 `*` 时同样会被收窄。
- 套餐表读不到时返回失败（`Error.Unavailable(SecurityErrors.StoreUnavailable, SecurityMessages.GrantStoreUnavailable)`），调用以 503 结束；跳过它等于放行，返回 `false` 又会变成 403。

### 用 IPermissionGrantSource 扩展

`IPermissionGrantSource` 与过滤器对称：给出主体在授予存储之外的额外授予（权限码或 `*`），用于角色继承、限时委托这类不落在主体自己授予行上的授予。来源只能加，给出的授予（包括 `*`）同样经过全部过滤器收窄。

```csharp
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;
using XiHan.Framework.Security.Abstractions.Permissions;

public sealed class ManagerInheritsEditorGrantSource(SecurityOptions options) : IPermissionGrantSource
{
    // manager 角色继承 editor 的权限；继承关系通常来自应用的角色表
    private static readonly IReadOnlyCollection<string> _editorPermissions = ["orders.read", "orders.write"];

    public ValueTask<Result<IReadOnlyCollection<string>>> GetGrantsAsync(SecurityContext security, CancellationToken cancellationToken)
        => ValueTask.FromResult(Result.Success(security.Principal.HasClaim(options.RoleClaim, "manager") ? _editorPermissions : []));
}
```

同样按单例登记：`context.Services.AddSingleton<IPermissionGrantSource, ManagerInheritsEditorGrantSource>()`。检查器只在存储授予没命中时才查询来源，任一来源命中即止；匿名主体不查询。继承关系读不到时返回失败，不要返回空集合。来源拿到整个安全上下文，继承关系一改就生效，不依赖令牌刷新。

### 换授予存储或检查器

- 换存储：写一个提供 `security.authorization@1` 的 Provider，实现 `IPermissionGrantStore`（要管理就同时实现 `IPermissionGrantAdministration`），登记方式照 `Security.Database`，并跑一致性套件，见 [Security.Abstractions](/packages/security-abstractions#扩展与二次开发) 与[写一个 Provider](/extending/provider)。
- 换检查器：应用替换 `IPermissionChecker` 时，必须同样并上全部授予来源、并在授予命中之后施加全部过滤器（规范 RFC-0008）。

## 常见问题

### 条件引擎怎样接进授权

写一个自定义 `IPolicy` 或 `IPermissionFilter`：从主体取角色、从时钟取时间，组成 `IConditionAttributeSource`，用 `IConditionEvaluator` 求值，`Matched` 放行、其他拒绝；`Pending` 要么当拒绝，要么补齐属性后再求值一次。策略拿不到调用上下文，依赖调用来源（IP、归属地）的条件放在 Authorize 阶段之前的管道中间件里求值，属性取法见 [IP 归属地](/security/ip-region)。

### 平台管理员进了租户为什么没有权限

平台授予只在不带租户的调用里生效。给他加一条每个租户（`TenantId = "*"`）或该租户的授予。

### 撤销了授予，别的实例还能用一会儿

数据库授予在多实例上要靠共享缓存传播失效：装 `Caching.Redis` 与 `Caching.Hybrid`。只装了内存缓存或只装 Redis 时，其他实例要等 `CacheTimeToLiveSeconds` 到期。内存授予各实例各一份，本来就不共享。

### 令牌里有角色，为什么授予查不到

检查器按 `XiHan:Security:RoleClaim`（缺省 `role`）取角色。身份提供方把角色放在 `roles` 或别的声明里时，改这个配置，或在签发侧加声明映射；角色名区分大小写。

## 延伸阅读

- 包参考：[Security.Abstractions](/packages/security-abstractions)、[Security.InMemory](/packages/security-inmemory)、[Security.Database](/packages/security-database)、[Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)
- 错误码：[Security.Abstractions](/packages/security-abstractions#错误码)
- 相关章节：[授权与权限](/security/authorization)、[两级缓存与键管理](/caching/hybrid)、[仓储读写](/persistence/repositories)
- 规范：RFC-0008《认证与授权》
- 外部：[基于角色的访问控制（维基百科）](https://zh.wikipedia.org/wiki/以角色為基礎的存取控制)、[Attribute-based access control（维基百科英文版）](https://en.wikipedia.org/wiki/Attribute-based_access_control)
- 下一步：[IP 归属地](/security/ip-region)
