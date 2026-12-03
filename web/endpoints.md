来源：https://framework.docs.xihanfun.com/web/endpoints

# 端点里使用框架

这页讲不是操作契约的普通最小 API 端点怎样使用框架：它们在 `UseXiHan()` 之后处于管道的 Handle 阶段内，可以读调用上下文里的主体与租户、把失败结果交给宿主写成 Problem Details、挂上由 Authorize 阶段判定的授权要求，也可以选择绕过管道并改用 ASP.NET Core 认证方案 `XiHan`。读完这页，我们能判断一个入口该写成操作还是普通端点，并在普通端点里正确地拿到框架的东西。

前置知识：[ASP.NET Core 宿主](/web/hosting)、[执行管道](/startup/pipeline)与[调用上下文](/startup/invocation-context)。中间件与端点路由的基础见概念页[中间件](/concepts/middleware)。

## 概念

不是所有 HTTP 入口都适合写成操作：文件下载、重定向、健康面板、临时的诊断端点、SignalR Hub 都有自己的 HTTP 形态，硬套 `IOperation<TRequest, TResponse>` 反而别扭。但这些端点同样需要知道调用方是谁、属于哪个租户，失败时也应该和操作一样写出 Problem Details，而不是另起一套错误格式。

宿主把普通端点放进管道的 Handle 阶段：请求到达端点时 Authenticate、Tenant、Authorize 阶段已经执行完，端点只要从 `HttpContext` 取出调用上下文就能读到结果；把失败写回上下文，宿主在管道结束后统一翻译。真正不能进管道的长连接端点，再用 `PipelineBypassMetadata` 标出来，认证交给 ASP.NET Core 认证方案 `XiHan`。

> 图：同一个 HTTP 入口的三种写法：操作契约拿到全部阶段，管道内的普通端点少了按契约的校验，绕过管道的端点只剩 ASP.NET Core 自己的能力

选择建议：

- 输入输出是 JSON 对象、要暴露给多种协议或进 OpenAPI 文档、需要按 Schema 校验的，写成[操作](/web/operations)。
- 返回文件、文本、重定向，或者形态只在 HTTP 上有意义的，写管道内的普通端点。
- 长连接（SignalR Hub、SSE）才绕过管道。绕过意味着放弃截止时间、Schema 校验与统一的错误写出，能不绕就不绕。

## 快速开始

沿用[操作契约](/web/operations#快速开始)里的 TodoApi，换成带安全与多租户内存默认实现的 Standard 组合，再加三个普通端点：读当前主体、按权限导出 CSV、找不到时返回框架错误。

```bash
dotnet add package XiHan.Framework.Profiles.Standard
dotnet add package XiHan.Framework.Protocols.Http
```

导出端点要用的权限码由一个特性登记，没有登记的权限码会让宿主启动失败：

```csharp
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace TodoApi;

public sealed class TodoExportFeature : IFeature
{
    public const string ExportPermission = "todos.export";

    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.todo.export",
        Package = "TodoApi",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(TodoExportFeature).FullName,
    };

    public void Configure(FeatureContext context)
        => context.AddPermission(new PermissionDefinition(ExportPermission, "Export todos"));
}
```

`Program.cs`：

```csharp{24-29,32-42,45-54}
using System.Text;
using TodoApi;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<TodosFeature>()
    .UseFeature<TodoExportFeature>());

var app = builder.Build();

app.UseXiHan();
app.MapXiHanOperations();

// 读调用上下文：Authenticate 与 Tenant 阶段已经写好主体与租户
app.MapGet("/whoami", (HttpContext http) =>
{
    var security = http.FindXiHanContext().ValueOrThrow().GetSecurity();
    return $"principal={security.Principal.Id} authenticated={security.Principal.IsAuthenticated} tenant={security.Tenant?.Id}";
});

// 授权要求：Authorize 阶段判定，没有权限时端点委托不执行
app.MapGet("/todos/export.csv", (TodoStore store) =>
{
    var csv = new StringBuilder("id,title,done\n");
    foreach (var todo in store.List(done: null))
    {
        csv.Append(todo.Id).Append(',').Append(todo.Title).Append(',').Append(todo.Done).Append('\n');
    }

    return Results.Text(csv.ToString(), "text/csv");
}).RequireXiHanPermission(TodoExportFeature.ExportPermission);

// 返回框架错误：失败结果留在上下文里，管道结束后宿主写成 Problem Details
app.MapGet("/todos/{id:guid}/attachment", (Guid id, TodoStore store, HttpContext http) =>
{
    if (store.Find(id) is null)
    {
        http.FindXiHanContext().ValueOrThrow().SetOutcome(TodoErrors.NotFound(id));
        return Results.Empty;
    }

    return Results.Text("attachment", "text/plain");
});

app.Run();
```

`appsettings.json` 里放两个内存主体与一个租户，`editor` 角色在每个租户里持有 `todos.export`：

```json
{
  "XiHan": {
    "MultiTenancy": {
      "Tenants": {
        "acme": { "DisplayName": "Acme Corp" }
      }
    },
    "Security": {
      "InMemory": {
        "Principals": {
          "alice": { "ApiKey": "dev-alice-key", "Roles": "editor", "Tenant": "acme" },
          "bob": { "ApiKey": "dev-bob-key", "Roles": "viewer", "Tenant": "acme" }
        },
        "AnyTenantGrants": {
          "role": { "editor": "todos.export" }
        }
      }
    }
  }
}
```

内存主体只用于开发与测试，生产换 JWT、OpenID Connect 或数据库实现，见[认证](/security/authentication)。用 `dotnet run -- --urls http://localhost:5000` 启动后：

```bash
curl -s localhost:5000/whoami
curl -s localhost:5000/whoami -H "Authorization: ApiKey dev-alice-key"
```

```text
principal= authenticated=False tenant=
principal=alice authenticated=True tenant=acme
```

匿名主体没有 ID；带上 API Key 后是 `alice` 与她的租户 `acme`。再请求导出端点：

```bash
curl -i localhost:5000/todos/export.csv                                        # 401
curl -i localhost:5000/todos/export.csv -H "Authorization: ApiKey dev-bob-key"   # 403
curl -i localhost:5000/todos/export.csv -H "Authorization: ApiKey dev-alice-key" # 200
```

没有凭据得到 401 `SECURITY_DENIED_001`，响应头带 `WWW-Authenticate: ApiKey`；`bob` 没有权限得到 403：

```json
{
  "type": "urn:xihan:error:SECURITY_DENIED_004",
  "title": "DENIED",
  "status": 403,
  "detail": "Permission 'todos.export' is missing.",
  "instance": "/todos/export.csv",
  "code": "SECURITY_DENIED_004",
  "traceId": "a6842d03db17d57c8d771861ce3730d2",
  "details": { "permission": "todos.export" }
}
```

`alice` 拿到 `text/csv` 正文。最后请求一个不存在的待办的附件，得到与操作完全相同的 404：`code` 是 `TODOS_NOTFOUND_001`，带 `Accept-Language: zh-CN` 时 `detail` 是中文。

## 详细用法

### 端点在管道里的位置

`UseXiHan()` 之后映射的端点，每个请求都先经过内核管道 Handle 之前的阶段，端点委托本身就是 Handle 阶段，端点返回后再走 Egress。于是在端点里：

| 要做的事 | 入口 | 说明 |
| --- | --- | --- |
| 取当前调用上下文 | `http.FindXiHanContext()` | 返回 `Maybe<InvocationContext>`，没经过 `UseXiHan()` 时为无值 |
| 读主体与租户 | `context.GetSecurity()` | `SecurityContext`：`Principal`（`Id`、`IsAuthenticated`、声明）与 `Tenant`（可空） |
| 返回框架错误 | `context.SetOutcome(Error)` | 失败结果留在上下文，宿主写 Problem Details |
| 取调用方语言的文案 | `key.L()` | 按上下文里协商出的区域翻译 |
| 要求已认证 / 权限 / 策略 | `RequireXiHanAuthentication()` 等 | 写在端点元数据上，Authorize 阶段判定 |
| 读截止时间与取消 | `context.Deadline`、`context.CancellationToken` | 与操作里相同 |

端点委托里抛出的异常由内核翻译成 `KERNEL_UNEXPECTED_001`、HTTP 500；可恢复的失败不要抛，用 `SetOutcome`。

### 读调用上下文

`HttpContext.FindXiHanContext()` 返回 `Maybe<InvocationContext>`：请求经过了 `UseXiHan()` 时有值；绕过管道的端点、或者根本没调用 `UseXiHan()` 时为无值。端点确定自己在管道内时用 `ValueOrThrow()`，不确定时用 `TryGetValue(out var context)` 分支处理。

上下文里的内容按阶段写入，端点执行时都已就位：`GetSecurity()`（命名空间 `XiHan.Framework.Kernel.Security`）取 Authenticate 与 Tenant 阶段写好的 `SecurityContext`，没有认证时是匿名主体；`TraceId`、`Baggage`、`Deadline` 来自请求头；`FindOperation()` 在普通端点上为无值，因为它不是操作。读主体声明的写法见[认证](/security/authentication)。

出示了凭据但凭据无效时，即使端点没有挂任何要求，Authenticate 阶段也会拒绝：上例里 `curl -H "Authorization: ApiKey nope" localhost:5000/whoami` 得到 401 `SECURITY_DENIED_003`。不带凭据才是匿名。

调用链深处拿不到 `HttpContext` 的服务（领域服务、仓储装饰器、消息处理器里的辅助类）不要依赖 HTTP，改用作用域服务 `IInvocationAccessor.Current` 取当前调用的上下文，它同样返回 `Maybe<InvocationContext>`，对 HTTP、gRPC、命令行与消息投递都成立，见[调用上下文](/startup/invocation-context)。

### 返回错误

端点把失败写进调用上下文，由宿主统一翻译：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

app.MapGet("/reports/{id}", (string id, HttpContext http) =>
{
    // 结果写进上下文，宿主在管道结束后写成 Problem Details；消息参数随错误一起带走，文案按调用方区域翻译
    http.FindXiHanContext().ValueOrThrow().SetOutcome(
        Error.NotFound("SHOP_NOTFOUND_002", "shop.report.not_found", MessageArguments.Of(("id", id))));
    return Results.Empty;
});
```

几条规则：

- `SetOutcome` 接受 `Result`，`Error` 隐式转换成失败结果；调用后端点返回 `Results.Empty` 即可，宿主在响应还没开始写出时写 Problem Details。端点已经写出正文后再 `SetOutcome`，宿主保留端点的内容，只有结果记入日志与审计。
- 状态码由错误码的 KIND 段映射（`NOTFOUND` 是 404），对照表见[结果与错误处理](/web/errors#kind-与协议状态)；`detail` 按调用方区域翻译，`details` 带标量参数。
- 消息键要用常量，各语言文案放进应用的消息目录；键与语言文件的约定见[结果与错误处理](/web/errors#错误只携带消息键)与[全球化和本地化](/common/localization)。上例为了短直接写了字面键。
- 操作契约不需要这样做：`HandleAsync` 返回的 `Result` 就是调用结果。

绕过管道的端点没有上下文，要自己写错误时用 `ProblemResponse`：`FromError(error, instance, traceId)` 构造响应体，`StatusCodeFor(error)` 给出状态码，`WriteTo(writer)` 写出 JSON，结果与宿主写出的一致。

### 端点上的授权要求

普通端点用三个约定扩展挂授权要求，`UseXiHan()` 把它们放进上下文，Authorize 阶段判定：

| 扩展 | 要求 |
| --- | --- |
| `RequireXiHanAuthentication()` | 已认证 |
| `RequireXiHanPermission(permissionCode, resource)` | 持有权限码；`resource` 可选，限定到某个资源 |
| `RequireXiHanPolicy(policyName, resource)` | 命名策略允许；`resource` 可选 |

三个扩展都能挂在路由组上，组与端点各自加的要求叠加判定。端点与路由组上的要求和操作契约上的权限或策略同样叠加，全部满足才放行，不是谁覆盖谁。认证失败是 401（带 `WWW-Authenticate` 质询），已认证但权限或策略不满足是 403，规则见 [HTTP 路由与载荷](/web/routing#状态码与错误映射)。

宿主建请求管道时核对全部端点的要求，下面三种情况让宿主启动失败，异常消息一次列出全部出问题的端点：

| 错误码 | 原因 |
| --- | --- |
| `KERNEL_VALIDATION_006` | 没有装配 `security.authorization@1` 的 Provider，要求永远不会被判定 |
| `SECURITY_VALIDATION_008` | 挂了要求的端点同时绕过了管道 |
| `SECURITY_VALIDATION_004` | 权限码没有用 `FeatureContext.AddPermission` 登记，或策略没有登记为 `IPolicy` 服务 |

`Profiles.Minimal` 不含授权能力，挂要求的端点在它上面会以 `KERNEL_VALIDATION_006` 启动失败；`Profiles.Standard` 与 `Profiles.Full` 带内存默认实现。认证与授权的配置见[认证](/security/authentication)与[授权与权限](/security/authorization)。

这三个扩展与 ASP.NET Core 自己的 `RequireAuthorization()` 不是一回事：前者由内核管道的 Authorize 阶段判定，对管道内的端点用；后者由 ASP.NET Core 授权中间件判定，只给下文绕过管道的端点用。

### 端点与 OpenAPI 文档

`MapXiHanOpenApi()` 生成的文档也会收录普通端点，条件是端点有路由模板与 HTTP 方法元数据、带 `Accepts` 或 `Produces` 描述元数据之一，并且没有 `ExcludeFromDescription()`。最小 API 为返回类型自动加上 `Produces` 元数据，所以返回 JSON 对象的端点缺省会进文档，而文档对 JSON 类型只引用已登记操作的 Schema，不另做推导：引用不到时请求文档得到 500，日志里是 `PROTOCOLS_VALIDATION_010`。

所以返回自定义 JSON 的诊断端点加 `ExcludeFromDescription()`；返回 `IResult`（`Results.Text`、`Results.Empty`）的端点没有响应类型，不进文档；返回字符串的端点以 `text/plain` 进文档。响应正文确实与某个操作的请求或响应同形时，用 `WithXiHanOperationSchema(request:, response:)` 声明引用，端点就能进文档并共用组件。规则与写法见[规范化接口文档](/web/openapi)。

### 绕过管道的端点

SignalR Hub、Server-Sent Events 这类长连接端点不经内核管道：不受截止时间约束，内核停止时也不会被 503 打断，因此 Authenticate 阶段管不到它们。给端点加 `PipelineBypassMetadata`（`PipelineBypassMetadata.BypassXiHanPipeline(builder)`），`UseXiHan()` 看到它就直接放行，不建调用上下文；探针、OpenAPI 文档、`.proto` 与 gRPC 方法的端点都带着它。

这类端点需要认证时，`Hosting.AspNetCore` 提供 ASP.NET Core 认证方案 `XiHan`，把凭据交给内核已装配的同一个 `ICredentialHandler`，JWT、OpenID Connect、ApiKey 不用各接一遍：

1. `AddAuthentication().AddXiHan(...)` 登记方案；浏览器的 WebSocket 与 EventSource 带不了请求头，把允许查询串令牌的路径前缀加进 `QueryTokenPaths`。
2. `UseAuthentication()`、`UseAuthorization()` 放在 `UseXiHan()` 之前。
3. 映射端点时用 `PipelineBypassMetadata.BypassXiHanPipeline(...)` 标注绕过，`RequireAuthorization` 的策略指定方案 `XiHan`。

三步连起来的 SignalR Hub 示例见[实时通信](/web/realtime#快速开始)。方案 `XiHan` 的规则：

| 项 | 行为 |
| --- | --- |
| 生效范围 | 只认带 `PipelineBypassMetadata` 的端点；普通请求由内核管道认证，方案对它们不给结果，不重复认证 |
| 凭据 | 先取 `Authorization` 头；没有时，请求路径（相对 PathBase）按路径段、不区分大小写落在 `QueryTokenPaths` 的某个前缀下（`/hubs` 匹配 `/hubs/notifications`，不匹配 `/hubsx`），且 `access_token` 只有一个非空值，才作为 `Bearer` 凭据；其他路径的查询串令牌一律忽略 |
| 路径前缀 | 不能为空也不能是 `/`，方案初始化时校验，违反时抛出 `ArgumentException` |
| 认证 | 交给方案名匹配的内核认证处理器；没有凭据是未认证，方案不支持、凭据无效都是 401，质询与管道一致（Bearer 带 `error="invalid_token"`） |
| 会话门禁 | 认证成功后按登记顺序调用应用的 `IInvocationAuthenticationFilter`，任一返回失败即 401 |
| 主体 | 转成认证类型为 `XiHan` 的 `ClaimsPrincipal`：声明保留原始类型名，另加 `ClaimTypes.NameIdentifier` 承载主体 ID 并作名称声明（SignalR 的 `UserIdentifier` 随之可用），角色声明类型取 `XiHan:Security:RoleClaim`（缺省 `role`） |
| 登记 | `AddXiHan` 可以多次调用，方案只登记一次、各次的配置依次生效；不设为缺省方案 |

绕过管道的端点里 `FindXiHanContext()` 为无值。要在里面发起内核调用（如 Hub 方法调用操作），用 `HttpInvocation.CreateContext(httpContext, services)` 以请求建调用上下文，凭据按同一规则带上，调用经 `IOperationInvoker` 走完整管道时照常重新认证与授权。Hub 的完整写法、会话门禁与跨实例推送见[实时通信](/web/realtime)。

## 进阶与大型项目

- **能写成操作就写成操作**：普通端点只在一种协议上存在，也拿不到 Schema 校验。大型项目里普通端点集中在少数几类（下载、回调、Hub），其余一律是操作，接口文档、客户端生成与权限审计才完整。
- **权限挂在路由组上**：同一类端点（如 `/admin/*`）用 `app.MapGroup("/admin").RequireXiHanPermission(...)` 一次挂上，单个端点再叠加更细的要求，避免漏挂。
- **权限码集中登记**：每个业务模块的特性在 `Configure` 里登记自己的权限码，端点与操作引用常量，启动核对保证没有拼错的权限码进到生产。
- **诊断端点不对外**：返回内部状态的端点挂权限并 `ExcludeFromDescription()`，或只在内网端口上映射。
- **按节点角色拆分**：没有 `http` 角色的节点上 `MapXiHanOperations` 等不映射端点，但应用自己的 `MapGet` 照常映射；只给 Web 节点的端点要自己判断 `NodeRoles`，见[生命周期与健康](/startup/lifecycle#按节点角色启动)。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `IInvocationAuthenticationFilter` | 方案 `XiHan` 认证成功后的会话门禁，如核对会话是否已吊销；返回失败即 401 |
| `IPolicy` | 自己的授权策略，端点用 `RequireXiHanPolicy` 引用，见[授权与权限](/security/authorization) |
| `IInvocationAccessor` | 在不依赖 HTTP 的服务里取当前调用上下文 |
| `ProblemResponse` | 绕过管道的端点用同一套规则写错误 |
| `HttpInvocation.CreateContext(httpContext, services)` | 在绕过管道的端点里发起内核调用 |

## 常见问题

### `FindXiHanContext()` 为什么是无值

端点带了 `PipelineBypassMetadata`，或者 `UseXiHan()` 没有在路由之后调用。管道内的端点用 `ValueOrThrow()`，绕过管道的端点改用 `HttpContext.User` 读方案 `XiHan` 的认证结果。

### 挂了 `RequireXiHanPermission` 之后启动失败

看错误码：`KERNEL_VALIDATION_006` 是没有装配授权能力（`Profiles.Minimal` 不含它）；`SECURITY_VALIDATION_004` 是权限码没登记；`SECURITY_VALIDATION_008` 是端点同时绕过了管道。异常消息列出了每个出问题的端点。

### 端点里 `SetOutcome` 了，响应却是 200

端点在 `SetOutcome` 之前已经写出了正文，宿主没法再改状态码，只能保留端点的内容。先 `SetOutcome` 再返回 `Results.Empty`，不要在同一个分支里既写正文又设失败。

### `UseAuthentication()` 为什么要放在 `UseXiHan()` 之前

方案 `XiHan` 只服务绕过管道的端点，这类端点在 `UseXiHan()` 里被直接放行，认证与授权中间件放在前面，它们的握手在进入 `UseXiHan()` 之前就已经完成判定。放在后面时，管道内的普通请求也会在 Handle 阶段再经过一次 ASP.NET Core 认证中间件，而它们已经由内核管道认证过了。

### 普通端点能用 `[Required]` 这类注解校验吗

不能由框架校验：Schema 校验只对操作的请求生效。普通端点要么自己检查参数并 `SetOutcome(Error.Validation(...))`，要么把它改写成操作，见[数据校验](/web/validation)。

## 延伸阅读

- 相关包：[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Protocols.Http](/packages/protocols-http)、[Kernel](/packages/kernel)
- 下一步：[实时通信](/web/realtime)，用 SignalR 做推送，Hub 的认证交给方案 `XiHan`
- 相关章节：[调用上下文](/startup/invocation-context)、[结果与错误处理](/web/errors)、[认证](/security/authentication)、[授权与权限](/security/authorization)、[规范化接口文档](/web/openapi)
- 官方文档：[最小 API 概述](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/minimal-apis/overview)、[ASP.NET Core 中的路由](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/routing)
