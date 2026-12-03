来源：https://framework.docs.xihanfun.com/security/authorization

# 授权与权限

这一页讲一次调用怎样被判定能否执行：权限码的定义与登记、操作契约与端点上怎样声明授权要求、Authorize 阶段的判定顺序、二次验证（step-up）、启动时的策略核对，以及自定义策略与资源名。读完你能给操作加上权限码，让 `alice` 能下单而 `bob` 只能查看，给敏感操作加上「最近验证过身份」的要求，并在启动时就发现拼错的权限码。阅读前先读[认证](/security/authentication)与[操作契约](/web/operations)。授予怎样存、怎样收窄与扩展在下一页 [RBAC 授予与条件](/security/grants)。

## 概念

认证回答「是谁」，授权回答「能不能」。RBAC、ABAC 这类通用模型在[基础应用的概念总览](https://basicapp.docs.xihanfun.com/concepts/)里讲；本框架的做法是：操作契约上声明一个**权限码**或**策略名**，内核管道的 Authorize 阶段在调用进入处理器之前判定一次。

把判定散在每个处理器开头的 `if (!user.IsInRole(...))` 里，规则会随代码漂移，审计时找不到全貌，换协议还得重写一遍。框架的做法有三个好处：同一份契约经 HTTP、gRPC、MCP 与命令行调用，判定都在同一处；权限码在特性里登记，契约引用了不存在的权限码或策略名，启动就失败；被拒绝的调用同样进审计。

几个本框架特有的词：

| 词 | 含义 |
| --- | --- |
| 权限码 | `PermissionDefinition` 的 `Code`，小写、点分、至少两段，如 `orders.read`；特性在 `Configure` 里登记 |
| 授权要求 | `AuthorizationRequirement`：策略名加可选的资源名；一次调用可以带多条，全部满足才放行 |
| 策略 | `IPolicy`：按名登记的单例，判定结果是允许、带原因的拒绝或无法判定 |
| 权限策略 | 策略名 `permission:<code>` 映射为 `PermissionPolicy`，由 `IPermissionChecker` 按 RBAC 授予判定 |
| 二次验证 | 契约上的 `StepUpMaxAge`：要求主体在若干秒内重新验证过身份（RFC 9470） |
| 资源名 | `ResourceName`，`xrn:` 开头的统一资源标识，进策略判定与审计 |

授权是能力 `security.authorization@1`。它读 Authenticate 阶段写入的主体与 Tenant 阶段写入的租户，所以租户专属的授予在判权时已经生效。

| 包 | 清单角色 | 授予存在哪里 |
| --- | --- | --- |
| `Security.InMemory` | `default` | 配置 `XiHan:Security:InMemory:Grants` 与进程内存；`Profiles.Standard` 已包含 |
| `Security.Database` | `provider` | 数据库表 `PermissionGrantRecord`，经装配的持久化 Provider 读写 |

两个 Provider 登记的是同一套组件：`PermissionChecker`、`authenticated` 策略、`PolicyCatalog` 与 Authorize 阶段的 `AuthorizationMiddleware`，区别只在授予存储，怎么选见 [RBAC 授予与条件](/security/grants#两种授予存储)。

### 权限码还是策略

- 「谁能做这件事」能由「持有某项权限」回答的，一律用权限码：授予可在后台增删，审计看得懂，OpenAPI 里也能列出。
- 规则依赖授予之外的信息（主体的租户声明、时间、资源的所有者、调用来源）时写策略。
- 只要求登录、不区分权限时用内置的 `authenticated` 策略。

内置两种策略：

| 策略名 | 类型 | 判定 |
| --- | --- | --- |
| `authenticated` | `AuthenticatedPolicy` | 主体已认证；匿名返回 `SECURITY_DENIED_001` |
| `permission:<code>` | `PermissionPolicy` | 匿名先返回 `SECURITY_DENIED_001`，调用方据此区分未登录与越权；已认证但不持有权限返回 `SECURITY_DENIED_004`；检查器失败（授予读不到）原样作为判定失败，调用以 `SECURITY_UNAVAILABLE_001`（503）结束 |

`AuthorizationRequirement.Authenticated` 与 `AuthorizationRequirement.Permission(code, resource?)` 是这两种要求的快捷写法，`PermissionPolicy.NameFor(code)` 给出权限码对应的策略名。

## 快速开始

下面的特性改写自 `framework/samples/SimpleApp/Orders/OrdersFeature.cs`，只保留授权相关的部分：

```csharp
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Security.Abstractions;

public sealed class OrdersFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.samples.orders",
        Package = "SimpleApp",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(SecurityCapabilities.Authorization, SecurityCapabilities.Version),
        ],
        // 清单声明本包贡献的权限码，供清单的读者与工具使用
        Contributes = new Contributions { Permissions = ["orders.read", "orders.write"] },
        Entry = typeof(OrdersFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        // 运行时只认登记表里的权限码
        context.AddPermission(new PermissionDefinition("orders.read", "Read orders"));
        context.AddPermission(new PermissionDefinition("orders.write", "Place orders"));

        // 操作契约的登记代码由 Kernel.Generators 从 [Operation] 生成
        context.AddGeneratedOperations();
    }
}
```

操作契约上写权限码，处理器里不再判权，能走到 `HandleAsync` 就说明 Authorize 阶段已经判定调用方持有权限：

```csharp
[Operation(Id, Expose = Expose.Http | Expose.Grpc | Expose.Mcp, Permission = "orders.write")]
public sealed class CreateOrder : IOperation<CreateOrderRequest, OrderResponse>
{
    public const string Id = "orders.create";

    public ValueTask<Result<OrderResponse>> HandleAsync(CreateOrderRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new OrderResponse(Guid.NewGuid(), request.Name, request.Amount)));
}
```

普通端点上的写法，接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上：`AddXiHan` 装配 `OrdersFeature`，`app.UseXiHan()` 之后映射端点：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<OrdersFeature>());

app.MapGet("/profile", () => "ok").RequireXiHanAuthentication();
app.MapGet("/orders/summary", () => "ok").RequireXiHanPermission("orders.read");
app.MapGet("/orders/export", () => "ok").RequireXiHanPolicy(TenantMemberPolicy.PolicyName);
```

`TenantMemberPolicy` 见[自定义策略](#自定义策略)。授予来自 SimpleApp 的配置（角色 `editor` 持有 `orders.read,orders.write`，`viewer` 只有 `orders.read`，见 [RBAC 授予与条件](/security/grants)），运行后的结果：

| 调用 | 结果 |
| --- | --- |
| `alice`（角色 `editor`）调用 `orders.create` | 通过 |
| `bob`（角色 `viewer`）调用 `orders.create` | `SECURITY_DENIED_004`，HTTP 403 |
| 匿名调用 `orders.create` | `SECURITY_DENIED_001`，HTTP 401，`WWW-Authenticate: ApiKey` |
| 匿名调用 `/profile` | `SECURITY_DENIED_001`，HTTP 401 |

```bash
curl -i -X POST -H "Authorization: ApiKey dev-bob-key" -H "Content-Type: application/json" \
     -d '{"name":"Desk","amount":199}' http://localhost:5000/orders    # 403 SECURITY_DENIED_004
```

## 详细用法

### 定义与登记权限

权限是 `PermissionDefinition`：权限码、显示名、可选说明。权限码小写、点分、至少两段，每段以小写字母开头，可含数字与连字符。特性在 `Configure` 里用 `FeatureContext.AddPermission` 登记到内核的 `PermissionRegistry`；权限码重复（`KERNEL_SECURITY_001`）或登记表已满（容量 10000，`KERNEL_SECURITY_002`）在装配时抛出，内核的错误码见 [Kernel](/packages/kernel)。

特性清单的 `Contributes.Permissions` 是声明，`AddPermission` 是登记，内核不核对两者是否一致，应用自己保持同步。插件不同：进程外与 Wasm 宿主按插件清单的 `contributes.permissions` 替插件登记，只登记清单声明了的，与已登记的码重复即冲突，见[隔离级别与清单](/plugins/overview)。

### 声明授权要求

授权要求有三个来源，Authorize 阶段把它们合在一起逐条判定：

| 来源 | 写法 | 说明 |
| --- | --- | --- |
| 操作契约 | `[Operation(Id, Permission = "orders.write")]` 或 `Policy = "<name>"` | 两者只能写一个，同时写在契约构造时抛出；契约推导出的要求不带资源 |
| 普通端点 | `RequireXiHanAuthentication()`、`RequireXiHanPermission(code, resource?)`、`RequireXiHanPolicy(name, resource?)` | 挂在端点元数据上，`UseXiHan()` 构造调用上下文时放进去 |
| 中间件 | `context.RequireAuthorization(requirement)` | Authorize 阶段之前的中间件设置 |

::: warning 没有授权要求的操作对匿名调用开放
契约既没写 `Permission` 也没写 `Policy`、端点也没挂要求时，Authorize 阶段直接放行。除非 `XiHan:Security:RequireAuthentication` 为真，匿名调用也能执行它。
:::

### Authorize 阶段

> 图：Authorize 阶段逐条判定授权要求，任何一条找不到策略、无法判定或被拒绝都立即结束调用，全部满足后再看二次验证

`AuthorizationMiddleware` 的处理顺序：

1. 取授权要求：宿主写入的全部要求（端点与路由组上的每条约定，以及 `RequireAuthorization` 追加的），再加上操作契约推导出的那一条（权限码优先于策略名），相同的要求只判定一次，按顺序逐条判定，全部满足才放行；都没有则放行。端点或组上的约定叠加在契约的权限之上，不顶替它：在 `MapXiHanOperations()` 上加 `RequireXiHanAuthentication()`，每个操作仍要检查自己的权限。
2. 在 `PolicyCatalog` 里按名查找策略。先找登记的 `IPolicy`（策略名区分大小写）；没有时，名字形如 `permission:<code>` 且权限码已登记，就动态创建 `PermissionPolicy`。
3. 找不到策略返回 `SECURITY_NOTFOUND_001`。配置错误按拒绝处理，不会变成越权。按名引用的策略大多已在启动时核对（见[启动时核对策略引用](#启动时核对策略引用)），走到这里的只剩启动时看不到的要求：应用代码以 `RequireAuthorization` 显式写入的、启动之后才加进来的端点，以及插件卸载时撤回、还没重新登记的权限码。
4. 调用策略。`IPolicy.EvaluateAsync` 返回 `Result<AuthorizationDecision>`：成功是允许或拒绝；失败是无法判定（授予存储读不到等），调用以该失败结束，既不放行，也不改写成拒绝。拒绝时返回策略给出的原因；策略返回未初始化的结果（`default`）按拒绝处理，原因为 `SECURITY_DENIED_002`。
5. 契约声明了二次验证的有效期时，上面全部满足之后再判定二次验证。

### 二次验证

改密钥、调余额、批量删除、导出敏感数据、审批这类操作，除了权限，还要求调用者最近验证过身份。在操作上声明有效期（秒）：

```csharp
[Operation(Id, Expose = Expose.Http, Permission = "payouts.approve", StepUpMaxAge = 300)]
public sealed class ApprovePayout : IOperation<ApprovePayoutRequest, PayoutResponse>
{
    public const string Id = "payouts.approve";

    // 权限满足、且 5 分钟内重新验证过身份才会执行
    public ValueTask<Result<PayoutResponse>> HandleAsync(ApprovePayoutRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new PayoutResponse(request.PayoutId, "approved")));
}
```

> 图：二次验证：令牌里的 auth_time 太旧时返回 401 与 RFC 9470 质询，客户端让用户重新验证、换到新令牌后重试

Authorize 阶段在权限码或策略满足之后按顺序判定：

1. 主体未认证：`SECURITY_DENIED_001`。
2. 主体带 `act` 声明（RFC 8693，以别人的身份代为操作，模仿登录即此类）：`SECURITY_DENIED_008`，HTTP 403。模仿身份一律不满足，敏感操作只能由本人做。
3. 取 `auth_time` 声明（OpenID Connect，最近一次认证的 Unix 秒）。没有、不止一个值、不是 JSON 数字的写法，或距今超过有效期：`SECURITY_DENIED_007`，详情带 `maxAge`。等于有效期仍满足。

`SECURITY_DENIED_007` 的 HTTP 响应是 401，Bearer 方案带 RFC 9470 的质询（其他方案只写方案名），客户端据此让用户重新验证，换来 `auth_time` 更新的令牌后重试：

```http
HTTP/1.1 401 Unauthorized
WWW-Authenticate: Bearer error="insufficient_user_authentication", max_age="300"
```

- 权限先于二次验证判定：没有权限的调用者先得到 403，不会被引导去重新验证一个本来做不了的操作。
- 没有权限码与策略、只声明了有效期的操作同样要求已认证。服务主体（API Key、客户端凭据）通常没有 `auth_time`，调用这类操作一律是 `SECURITY_DENIED_007`。
- 声明名固定为 `auth_time` 与 `act`，常量在 `StepUpAuthentication.AuthTimeClaim` / `ActorClaim`；`StepUpAuthentication.Evaluate(principal, maxAge, now)` 与 `TryReadAuthTime` 可以在自己的代码里复用同一判定。框架只负责声明与拦截；怎么验证（TOTP、邮件、短信、通行密钥）、验证之后怎么换发带新 `auth_time` 的令牌由应用或身份提供方实现。
- 现在取容器里的 `TimeProvider`，测试可以换成假时钟。gRPC 映射为 `Unauthenticated`；OpenAPI 在操作上写 `x-xihan-step-up-max-age`。
- `[Operation]` 的 `StepUpMaxAge` 缺省为 0，表示没有要求；写负数是编译错误 `XHG007`。插件的代理操作不能声明二次验证。

### 启动时核对策略引用

引用了不存在的策略是编程错误，与未登记的权限码一样在启动时报出来，不等到调用时 404：

| 引用 | 什么时候核对 | 失败 |
| --- | --- | --- |
| 操作契约的 `Permission` | 装配完成时（`AppBuilder.Build`），之后登记的操作（插件握手之后）在登记时 | `KERNEL_VALIDATION_005`：一次列出全部未登记的权限码，应用启动失败；插件登记失败 |
| 操作契约的 `Policy` | 授权能力登记的启动核对：容器建好之后、任何特性启动之前，经 `PolicyCatalog.EnforceOn` 一次核对已登记的全部操作；之后登记的操作在登记时逐个核对 | `SECURITY_VALIDATION_004`：宿主启动失败，不论失败策略（`IsolateFeature` 也一样）；插件整体登记失败 |
| 端点上的 `RequireXiHanPermission` / `RequireXiHanPolicy` / `RequireXiHanAuthentication` | `UseXiHan()` 在宿主建请求管道时（路由已全部映射） | `SECURITY_VALIDATION_004`：宿主启动失败（`app.StartAsync` / `app.Run` 抛出） |
| 有要求却没有判定者：契约声明了权限码或策略而 Authorize 阶段没有中间件，或端点挂了要求而没有装配授权能力 | 装配完成时；宿主建请求管道时；之后登记的操作在登记时 | `KERNEL_VALIDATION_006`：启动失败，插件登记失败 |

- 异常一次列出全部违规项，如 `'orders.approve' of 'xihan.app.orders' requires policy 'approvers'`。
- 权限码在装配完成时核对，所以可以由别的特性登记；策略名在容器建好之后才知道（`IPolicy` 是容器里的服务），所以在启动核对里核对。
- 启动核对不归内核的失败策略管（见[生命周期与健康](/startup/lifecycle)）：坏的策略名是装配错误，隔离授权特性修不好它。没有装配授权能力时都不核对，此时 Authorize 阶段也不判定任何要求。

端点上的要求不会被静默跳过：

- 绕过内核管道的端点（健康探针、`MapXiHanOpenApi`、`MapXiHanProto`、自己用 `BypassXiHanPipeline` 标注的）不会判定要求，挂了 `RequireXiHan*` 宿主启动即失败（`SECURITY_VALIDATION_008`）。要保护这类端点，用 ASP.NET Core 自己的授权。`MapXiHanGrpc()` 例外：gRPC 处理器每次调用都带着端点上的要求走管道，组上的约定与契约的权限叠加判定。
- `UseXiHan()` 没调，或者排在 `UseRouting()` 之前读不到端点时，带 `RequireXiHan*` 的端点不执行、抛出异常，不会放行。

### 资源名

资源名 `ResourceName` 是 `xrn:<partition>:<service>:<tenant>:<type>/<id>`，用于策略判定与审计，例如 `xrn:cn:shop:acme:order/42`。

- 分区、服务、类型段只允许小写字母、数字与连字符。
- 租户段可以为空（全局资源），否则与租户 ID 同一文法：小写字母或数字开头，之后是小写字母、数字、`.`、`_`、`-`，不超过 64 个字符。
- ID 段不含 `/`、空白、控制字符（U+0000–U+001F 与 U+007F–U+009F）与孤立的代理项（成对的照常合法）：资源名原样写进日志、审计记录与 JSON，终端转义序列与退格能改写显示的一行，只差在孤立代理项上的两个资源名也分不开。

`ResourceName.Parse` 与构造不合法时抛出 `ArgumentException`，`ResourceName.TryParse` 返回 `false`；从用户输入（实体 ID、文件名）拼 ID 段之前先去掉或编码控制字符（例如百分号编码）、用 `UnicodeText.HasLoneSurrogate` 判断，或先以 `ResourceName.TryParse` 核对。文法的向量是规范的 `security/resource-names.json`。

资源经 `RequireXiHanPermission(code, resource)`、`RequireXiHanPolicy(name, resource)` 或 `AuthorizationRequirement` 的 `Resource` 成员进入请求，策略在 `request.Resource` 上读到它。`AuthorizationRequirement` 用对象初始化器构造（`Policy` 是 `required` 成员、不能为空白，`Resource` 不给即不针对具体资源），权限码的要求用快捷写法 `Permission(code, resource)`：

```csharp
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Security.Abstractions.Authorization;

public static class OrderRequirements
{
    public static AuthorizationRequirement ReadOrder(string tenantId, string orderId)
        => AuthorizationRequirement.Permission("orders.read", ResourceName.Parse($"xrn:cn:shop:{tenantId}:order/{orderId}"));

    public static AuthorizationRequirement ExportFor(string tenantId)
        => new() { Policy = TenantMemberPolicy.PolicyName, Resource = ResourceName.Parse($"xrn:cn:shop:{tenantId}:order-export/all") };
}
```

内置的 `PermissionPolicy` 只看权限码、不看资源；按资源判定（如只能改自己的订单）要写自定义策略读 `request.Resource` 与 `request.Security.Principal`，或者在处理器里按仓储查到的所有者判断后返回 `Error.Denied`。操作契约推导出的要求不带资源，所以资源级判定通常在处理器或显式要求里做。

### 错误码与 HTTP 状态

| 错误码 | 含义 | HTTP |
| --- | --- | --- |
| `SECURITY_DENIED_001` | 未认证 | 401 |
| `SECURITY_DENIED_002` | 策略拒绝 | 403 |
| `SECURITY_DENIED_004` | 不持有权限 | 403 |
| `SECURITY_DENIED_007` | 需要二次验证 | 401 |
| `SECURITY_DENIED_008` | 模仿身份不能做二次验证的操作 | 403 |
| `SECURITY_NOTFOUND_001` | 策略不存在 | 404 |
| `SECURITY_UNAVAILABLE_001` | 授予读不到 | 503 |

全部安全错误码见 [Security.Abstractions](/packages/security-abstractions#错误码)。

## 进阶与大型项目

- **权限码的组织**：按模块用前缀分组（`orders.*`、`billing.*`），动作用动词或名词（`orders.read`、`orders.export`），粒度跟着「谁需要单独被授予」走，而不是跟着接口走：几个接口总是一起授予就共用一个码。每个模块的特性登记自己的码，清单的 `Contributes.Permissions` 同步列出。
- **纵深防御**：对外服务在 `MapXiHanOperations()` 上加 `RequireXiHanAuthentication()`，它叠加在各操作自己的权限之上，漏写权限码的操作至少也要求登录。
- **最小权限**：服务主体只授予它要调用的权限码；`*`（全部权限）只授给平台管理员这类极少数主体，并配合[收窄过滤器](/security/grants#用-ipermissionfilter-收窄)。
- **审计**：装配审计后，被 Authorize 阶段拒绝的调用同样留下一条失败事件，错误码就是授权错误码，主体与租户都在记录里，见[审计](/common/auditing)。给敏感操作带上资源名，审计按资源能查到「谁动过订单 42」。
- **敏感操作**：资金、密钥、批量删除、权限变更这类操作同时写权限码与 `StepUpMaxAge`；授予管理本身也应该是带权限码的操作。
- **接口文档**：HTTP 协议适配器以 `x-xihan-permission`、`x-xihan-policy` 发布每个操作的要求，`components.x-xihan-permissions` 列出登记表里的权限码与显示名，前端与管理后台据此生成授权界面，见[规范化接口文档](/web/openapi)。

## 扩展与二次开发

### 自定义策略

权限之外的规则写成 `IPolicy`。下面的策略要求主体的租户声明与本次调用解析出的租户一致，用来挡住没有租户声明的主体借其他解析器进入某个租户（见[租户解析与隔离](/multi-tenancy/resolution)）：

```csharp
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Security.Abstractions;

public sealed class TenantMemberPolicy : IPolicy
{
    public const string PolicyName = "tenant-member";

    public string Name => PolicyName;

    public ValueTask<Result<AuthorizationDecision>> EvaluateAsync(AuthorizationRequest request, CancellationToken cancellationToken)
    {
        var security = request.Security;
        if (!security.Principal.IsAuthenticated)
        {
            return ValueTask.FromResult(Result.Success(AuthorizationDecision.Deny(Error.Denied(SecurityErrors.NotAuthenticated, SecurityMessages.AuthenticationRequired))));
        }

        // 声明类型与 XiHan:MultiTenancy:TenantClaim 保持一致（缺省 tenant）
        var member = security.Tenant is { } tenant && security.Principal.HasClaim("tenant", tenant.Id);
        return ValueTask.FromResult(Result.Success(member
            ? AuthorizationDecision.Allow()
            : AuthorizationDecision.Deny(Error.Denied(SecurityErrors.PolicyDenied, KernelMessages.DeniedByPolicy))));
    }
}
```

在特性里登记 `context.Services.AddSingleton<IPolicy, TenantMemberPolicy>()`，契约上写 `Policy = TenantMemberPolicy.PolicyName`，端点上写 `RequireXiHanPolicy(TenantMemberPolicy.PolicyName)`。

- 策略按名索引，名字重复在 `PolicyCatalog` 构造时抛出 `ArgumentException`。
- 策略是单例，判定时拿到的是 `AuthorizationRequest`：`Security`（主体与租户）、`Action`（策略名）、`Resource`（资源名），不是调用上下文。要用调用来源（IP 等）判定时，在 Authorize 阶段之前的中间件里取出并写进要求的资源名，或者用条件引擎组织属性，见[条件引擎](/security/grants#条件引擎)。
- 拒绝原因用错误码加消息键（规范 RFC-0010），HTTP 状态码按错误码种类映射：`DENIED` 为 403（`SECURITY_DENIED_001`、`SECURITY_DENIED_003` 与 `SECURITY_DENIED_007` 除外，为 401）。
- 判定依赖的数据读不到时返回失败（`Result` 的失败，不是 `Deny`），调用以该失败结束：`UNAVAILABLE` 种类为 503。

### 自己实现授权能力

自己实现 `security.authorization@1` 的 Provider，被选中时登记 `IPermissionChecker`、`PolicyCatalog`、Authorize 阶段的 `AuthorizationMiddleware`，并同样登记启动核对：

```csharp
context.AddStartupCheck(static services => services.GetRequiredService<PolicyCatalog>().EnforceOn(services.GetRequiredService<OperationRegistry>()));
```

替换 `IPermissionChecker` 时，必须并上全部授予来源、并在授予命中之后施加全部过滤器，见 [RBAC 授予与条件](/security/grants)。写 Provider 的通用要点见[写一个 Provider](/extending/provider)。

## 常见问题

### 启动时报 `KERNEL_VALIDATION_006`，说没有中间件判定授权

装配一个授权 Provider（`Security.InMemory` 或 `Security.Database`）；确实不需要授权的应用，去掉契约与端点上的这些要求。测试里只想要契约上的权限、不想验授权时，在 Authorize 阶段挂一个放行的测试替身中间件。

### 启动时报 `KERNEL_VALIDATION_005`

契约引用的权限码没有登记。核对拼写，并确认登记它的特性已经装配；权限码可以由别的特性登记。

### 用户明明有权限却得到 503

`SECURITY_UNAVAILABLE_001` 表示授予读不到（数据库不可达、过滤器或来源返回了失败），不是没有权限。看日志里授予存储的警告，见 [RBAC 授予与条件](/security/grants)。

### 怎样只让本人修改自己的订单

权限码只回答「能不能改订单」。所有者判定写在处理器里：按 ID 读出订单，所有者不是 `context.GetSecurity().Principal.Id` 时返回 `Error.Denied`；或者写一个读 `request.Resource` 的策略，在显式的授权要求里带上资源名。

## 延伸阅读

- 包参考：[Security.Abstractions](/packages/security-abstractions)、[Security.InMemory](/packages/security-inmemory)、[Security.Database](/packages/security-database)
- 错误码：[Security.Abstractions](/packages/security-abstractions#错误码)，`KERNEL_*` 见 [Kernel](/packages/kernel)
- 相关章节：[操作契约](/web/operations)、[端点里使用框架](/web/endpoints)、[规范化接口文档](/web/openapi)、[审计](/common/auditing)
- 规范：RFC-0008《认证与授权》、RFC-0010《消息与本地化》
- 外部：[RFC 9470 OAuth 2.0 Step Up Authentication Challenge](https://www.rfc-editor.org/rfc/rfc9470)、[RFC 8693 OAuth 2.0 Token Exchange](https://www.rfc-editor.org/rfc/rfc8693)、[基于角色的访问控制（维基百科）](https://zh.wikipedia.org/wiki/以角色為基礎的存取控制)
- 下一步：[RBAC 授予与条件](/security/grants)
