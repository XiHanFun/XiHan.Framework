来源：https://framework.docs.xihanfun.com/web/hosting

# ASP.NET Core 宿主

这页讲 `Hosting.AspNetCore` 怎样把一个 ASP.NET Core 应用变成 XiHan 应用：在 `WebApplicationBuilder` 上装配特性，把每个 HTTP 请求翻译成调用上下文并送进内核管道，映射探针，把失败写成 Problem Details，按 `Accept-Language` 协商区域。读完这页，我们能用 `WebApplication` 承载一个 XiHan 应用，并且说得出一个请求从进入 Kestrel 到写出响应中间经过了什么。

前置知识：[第一个应用](/getting-started/first-app)、[装配入口](/startup/bootstrap)与[执行管道](/startup/pipeline)。中间件管道与 HTTP 本身的基础见概念页[中间件](/concepts/middleware)与 [HTTP](/concepts/http)。

## 概念

ASP.NET Core 自己就能承载 Web 应用，但它不知道什么是调用上下文、特性与管道阶段：请求头里的 `traceparent`、`baggage`、截止时间与凭据需要有人翻译成内核能理解的上下文，失败结果需要有人统一写成客户端能解析的错误信封，Kubernetes 的探针需要有人把应用状态机暴露出去。没有宿主适配，每个应用都得自己写这一层，写法互不相同，客户端也无法用同一套规则解析错误。

`Hosting.AspNetCore` 把这层翻译收敛成几个调用：

| 调用 | 职责 |
| --- | --- |
| `builder.AddXiHan(...)` | 在 `WebApplicationBuilder` 上装配 XiHan 应用：装载挂载的配置目录，登记启动 Banner，再把特性交给内核的 `AddXiHan`；应用与宿主共用服务集合与配置，随宿主一起启动与停止 |
| `app.UseXiHan()` | 把每个 HTTP 请求翻译成调用上下文，让它之后的 ASP.NET Core 中间件与端点在内核管道的 Handle 阶段内执行；调用失败时写 RFC 9457 Problem Details |
| `app.MapXiHanHealth()` | 映射 startup / ready / live 三个探针，直接读应用状态机，不经管道 |
| `app.MapXiHanHealthDetails()` | 映射健康详情，经管道，可以挂访问要求 |

> 图：UseXiHan 把路由匹配之后的请求接进内核管道：绕过管道的端点直接执行，其余请求建调用上下文、走完十一个阶段，失败时由宿主写 Problem Details

宿主只做翻译，不做判定：认证、租户解析与授权都在管道的 Authenticate、Tenant、Authorize 阶段由对应子系统完成，宿主只把凭据和授权要求放进上下文。它是宿主适配，不是特性，所以没有清单，也不提供能力 ID（包里另有一个可选的预签名地址特性，见[分片、预签名与命名实例](/object-storage/advanced)）。

怎么选宿主：

- 对外提供 HTTP、gRPC、MCP 或 CloudEvents 入站的服务，用这个宿主。只跑后台消费与定时作业的节点也用它：探针总要有，协议端点可以按节点角色不映射，见下文「进阶与大型项目」。
- 一次性的命令行工具、运维脚本用[命令行宿主](/protocols/command-line)，同一批操作以子命令暴露，不起 Web 服务器。
- 只想在测试里调用操作，不需要任何宿主，见[操作契约](/web/operations#在进程内调用操作)。

## 快速开始

沿用[操作契约](/web/operations#快速开始)里的 TodoApi：它已经有一个 `TodosFeature` 与按 ID 取待办的操作 `todos.get`。宿主部分只是 `Program.cs`。

安装组合包与 HTTP 适配器：

```bash
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Protocols.Http
```

`Program.cs`：

```csharp{10-13,17-19}
using TodoApi;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<TodosFeature>());

var app = builder.Build();

app.UseXiHan();            // 之后映射的端点都在内核管道的 Handle 阶段内执行
app.MapXiHanHealth();      // /health/startup、/health/ready、/health/live，不经内核管道
app.MapXiHanOperations();  // 操作契约发布成 HTTP 端点

// 普通的最小 API 端点也在管道里，能读到调用上下文
app.MapGet("/hello", (HttpContext http) =>
{
    var context = http.FindXiHanContext().ValueOrThrow();
    context.TryGetBaggage("xihan.locale", out var locale);
    return $"trace={context.TraceId} locale={locale}";
});

app.Run();
```

`UseXiHan()` 必须在路由之后、端点之前：`WebApplication` 会在管道开头自动加上路由，按上例的位置调用即可。启动时控制台先打印 Banner、能力图与管道，随后有一行 `Application state is 'Ready'.`。

用 `dotnet run -- --urls http://localhost:5000` 启动，然后依次请求：

```bash
curl -s localhost:5000/health/ready
curl -s localhost:5000/hello -H "Accept-Language: zh-CN,zh;q=0.9" \
  -H "traceparent: 00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01"
curl -i localhost:5000/todos/00000000-0000-0000-0000-000000000001 -H "Accept-Language: zh-CN"
```

```text
{"status":"pass","state":"Ready"}
trace=4bf92f3577b34da6a3ce929d0e0e4736 locale=zh-CN
```

第一行来自探针，它不经管道，应用还没启动完也能访问。第二行说明端点拿到了调用方给的 trace-id，`Accept-Language` 协商出的区域写进了 Baggage。第三个请求取一个不存在的待办，得到 404 与 `Content-Language: zh-CN`：

```json
{
  "type": "urn:xihan:error:TODOS_NOTFOUND_001",
  "title": "NOTFOUND",
  "status": 404,
  "detail": "待办 '00000000-0000-0000-0000-000000000001' 不存在。",
  "instance": "/todos/00000000-0000-0000-0000-000000000001",
  "code": "TODOS_NOTFOUND_001",
  "traceId": "22492817405cc034f1c33476d1b1112e",
  "details": { "id": "00000000-0000-0000-0000-000000000001" }
}
```

响应体里非 ASCII 字符按 `\uXXXX` 转义输出，上面是解码后的样子。

## 详细用法

### 装配时发生了什么

`WebApplicationBuilder` 上的 `AddXiHan` 依次做三件事：

1. 环境变量 `XIHAN_CONFIG_PATH` 指向的目录（Kubernetes 里是 ConfigMap 的挂载点）存在时，把里面的 JSON 文件装载为可重载的配置源，紧接在最后一个 appsettings 文件源（`appsettings.json` 或 `appsettings.{环境}.json`）之后：覆盖 appsettings，又被其后的用户机密、环境变量与命令行参数覆盖。文件变化触发 `IOptionsMonitor` 重载。文件的装载顺序见[配置目录与热更新](/configuration/config-directory)。
2. 登记启动 Banner 的选项 `StartupBannerOptions`，应用版本取自入口程序集（`AssemblyInformationalVersion` 去掉 `+` 之后的源码修订号，没有时取程序集版本）。Banner 在宿主启动时打印到控制台，配置 `XiHan:Kernel:Banner:Enabled` 为 `false` 关闭；应用在 `AddXiHan` 之前自己登记了 `StartupBannerOptions` 时不覆盖。
3. 交给内核的 `AddXiHan`，装配特性、解析能力图。装配失败（缺能力、配置非法）在这里抛出，进程退出。

### UseXiHan 的位置与启动核对

和其他 ASP.NET Core 中间件一起用时有三条顺序约定：

- `UseXiHan()` 在路由之后。`WebApplication` 自动在开头加路由；自己调用了 `UseRouting()` 的，`UseXiHan()` 放在它后面，否则宿主看不到匹配到的端点。
- 经反向代理部署时，在 `UseXiHan()` 之前调用 `UseForwardedHeaders()`，调用来源里的远端地址才是客户端地址。框架不自己解析 `X-Forwarded-For`，信任哪些代理由 `ForwardedHeadersOptions` 决定。
- 给 SignalR Hub 这类绕过内核管道的端点做认证时，`UseAuthentication()`、`UseAuthorization()` 放在 `UseXiHan()` 之前，写法见[端点里使用框架](/web/endpoints)与[实时通信](/web/realtime)。

宿主建请求管道时（第一个请求之前，`Map*` 已全部调用完）核对每个端点上的授权要求（`RequireXiHanAuthentication`、`RequireXiHanPermission`、`RequireXiHanPolicy`），有问题就启动失败，而不是等到调用时才发现：

| 错误码 | 什么时候 |
| --- | --- |
| `KERNEL_VALIDATION_006` | 端点挂了授权要求，但没有装配 `security.authorization@1` 的 Provider，要求永远不会被判定 |
| `SECURITY_VALIDATION_008` | 绕过管道的端点挂了授权要求（gRPC 这类自己走管道的端点除外），要求永远不会被判定 |
| `SECURITY_VALIDATION_004` | 端点引用的权限码或策略没有登记 |

挂了授权要求的端点还带一层守卫：请求没有经过 `UseXiHan()`（比如它放在了路由之前），端点执行时抛 `InvalidOperationException`，提示把 `UseXiHan()` 移到路由之后，不会在没有判定的情况下放行。

### 一个请求经过什么

一个请求经过 `UseXiHan()` 时按下面的顺序处理：

- 匹配到的端点带 `PipelineBypassMetadata`（探针、OpenAPI 文档、`.proto`、gRPC 方法，以及应用自己标注的端点）时直接放行，不建调用上下文。
- 应用不在服务状态（`Ready` 或 `Degraded`）时直接回 503，错误码 `KERNEL_UNAVAILABLE_001`。
- 从请求头建调用上下文，规则见下一节。端点元数据上的授权要求与操作描述（`MapXiHanOperations` 映射的端点）进入上下文；操作端点的载荷不在这里读，只把绑定委托作为来源放进上下文，Validate 阶段（Authorize 之后）才读请求体并绑定，匿名、无权限或被限流的调用不会让宿主缓冲请求体。
- 经内核管道 `Ingress → Observe → Resilience → Authenticate → Tenant → Authorize → Validate → Idempotency → Transaction → Handle → Egress` 执行，ASP.NET Core 剩下的中间件与端点委托就是 Handle 阶段。端点抛出的异常由内核翻译成 `KERNEL_UNEXPECTED_001`。
- 操作端点（`MapXiHanOperations` 映射的端点）在 Handle 阶段执行操作并编码响应，但不写出；管道结束、调用仍是成功时，宿主按操作端点的约定写出状态码与正文。这时 Transaction 阶段的派发与提交都已完成，提交失败的调用拿到的是失败，不会先收到成功。
- 幂等回放（Idempotency 阶段命中了首次调用的记录，Handle 没有执行）时，宿主按操作端点的约定把记录的响应重新写出。
- 调用结果是失败、且响应还没有开始写出时，宿主写 Problem Details；端点已经写出正文时保留端点的内容。

自己映射的 ASP.NET Core 端点（`MapGet`、`MapPost` 等）在 Handle 阶段内自己写响应，宿主不改动它；它写出之后 Transaction 阶段再失败，响应改不回来，所以要随事务提交的写入放进操作里。管道阶段的含义见[执行管道](/startup/pipeline)。

### 请求如何变成调用上下文

`UseXiHan()` 用 `HttpInvocation.CreateContext(httpContext)` 建上下文，并存进 `HttpContext.Items`，端点里用 `httpContext.FindXiHanContext()` 取回（请求没有经过 `UseXiHan()` 时无值）。映射规则：

| 请求 | 调用上下文 | 规则 |
| --- | --- | --- |
| `traceparent` | `TraceId`、`SpanId`、`TraceFlags` | W3C 版本 `00`，采样标志原样保留（上游 `-00` 时内核 Span 不采样）；缺失或格式不对时并入 ASP.NET Core 当前的请求 Activity，也没有时生成新的 trace-id |
| `baggage` | `Baggage` | W3C 格式；只保留已登记的键（`xihan.correlation`、`xihan.idempotency-key`、`xihan.locale`；`xihan.tenant` 与 `xihan.principal` 不收，调用方的租户与主体只来自认证），值按 URL 解码，未登记的 `xihan.` 键与其他键丢弃 |
| `xihan-deadline` | `Deadline` | 绝对截止时间，只认一种写法：`2026-11-18T03:25:00Z` 或带偏移的 `2026-11-18T11:25:00.5+08:00`，必须有 `T`、秒与偏移（`Z` 或 `±HH:MM`），小数一到九位；单值头，按整串匹配，不裁剪空白 |
| `grpc-timeout` | `Deadline` | 没有 `xihan-deadline` 或它读不出时生效；数值 1 到 8 位，单位 `H`、`M`、`S`、`m`、`u`、`n`，按宿主时钟换算成绝对时间 |
| `Accept-Language` | Baggage `xihan.locale` | 只在 Baggage 里没有 `xihan.locale` 时写入，见下文「区域协商与本地化」 |
| `Authorization` | 凭据 | 只拆成方案与值原样放入，由 Authenticate 阶段解释；宿主不验证凭据 |
| 方法、路径、连接 | 调用来源 `InvocationOrigin` | 协议 `http`；目标是方法加路径（含 PathBase，不含查询串）；远端地址、`User-Agent`、`Referer`；匹配到的端点的路由模板与 `WithName` 名字 |

截止时间在进入管道时已过的请求得到 504 `KERNEL_TIMEOUT_001`：

```bash
curl -s localhost:5000/hello -H "xihan-deadline: 2020-01-01T00:00:00Z"
```

```json
{"type":"urn:xihan:error:KERNEL_TIMEOUT_001","title":"TIMEOUT","status":504,"detail":"The invocation exceeded its deadline before it started.","instance":"/hello","code":"KERNEL_TIMEOUT_001","traceId":"661436b1d60b959b43e7ecec5efe5011"}
```

::: details 截止时间读不出时怎么处理
`xihan-deadline` 读不出（不合文法、越界、空值、出现多次）时当作没有这个头，请求照常处理，只是没有截止时间，宿主不为此报错：空格代替 `T`、没有偏移、没有秒、只有日期、`+0800` 这类偏移、首尾带空白、HTTP 日期都读不出。`grpc-timeout` 自己读不出或出现多次同样当作没有。

值不为空而读不出时，宿主记一条 Warning（类别 `XiHan.Framework.Kernel.Diagnostics.UnreadableDeadlineLog`），带头名、原值的字符数与请求匹配到的操作 ID，不带原值；请求头这一类 1 分钟最多一条，下一条带上这期间被压掉的条数，一个请求只算一次。没有给 `xihan-deadline` 而 `grpc-timeout` 读不出时同样记，头名是 `grpc-timeout`；值为空不记。

调用方写这个头，.NET 用 `DeadlineText.Format(deadline)`；JavaScript 的 `Date.prototype.toISOString()`、Go 的 `time.RFC3339Nano`、Java 的 `Instant.toString()` 写出的也合文法。不带时区的时间（`Kind` 为 `Unspecified` 的 `DateTime`、Python 的朴素 `datetime.isoformat()`）与秒为零时省略秒的写法（Java 的 `OffsetDateTime.toString()`）读不出。
:::

调用来源只在本进程内可读，不随下游调用传播；访问日志与审计据此取客户端信息，与协议无关。上下文的字段含义与传播规则见[调用上下文](/startup/invocation-context)。

`Authorization` 头缺失时，只有登记在认证方案 `XiHan` 里的路径前缀下，查询串 `access_token` 才作为 `Bearer` 凭据，其他路径的查询串令牌一律忽略。这条规则只为浏览器的 WebSocket 与 EventSource 准备，见[实时通信](/web/realtime)。

### 探针

`MapXiHanHealth(prefix)` 映射三个探针端点，`prefix` 缺省为 `/health`，返回的约定构建器只作用于这三个端点。探针直接读应用状态机，带 `PipelineBypassMetadata`，应用未就绪时也能访问；通过时返回 200、`status` 为 `pass`，否则 503、`status` 为 `fail`。`/health/startup`、`/health/ready`、`/health/live` 各自的通过条件与对应的 Kubernetes 探针见[生命周期与健康](/startup/lifecycle#探针端点)。

探针谁都能访问，只给状态：

```json
{ "status": "pass", "state": "Ready" }
```

各特性与健康条目的详情由 `MapXiHanHealthDetails(pattern)`（缺省 `/health/details`）给出，通过条件与 `/health/ready` 相同。它经内核管道，返回的约定构建器能加访问要求。详情会告诉访问者装配了哪些特性与 Provider，不要匿名开放：

```csharp
// health.read 是应用自己的权限码，要先在某个特性的 Configure 里登记：
// context.AddPermission(new PermissionDefinition("health.read", "Read health details"));
app.MapXiHanHealthDetails().RequireXiHanPermission("health.read");
```

下面的详情只截取了 `features` 里的一条：

```json
{
  "status": "pass",
  "state": "Ready",
  "features": [
    { "id": "xihan.todo.todos", "state": "Ready" }
  ],
  "contributions": []
}
```

响应体是 `HealthResponse`：`state` 是应用的聚合状态；详情端点里 `features` 每个特性一条（`id`、`state`，失败时有 `error` 错误码）；`contributions` 是 `IHealthContributor` 上报的条目（如每个进程外插件），另带 `description`、`checkedAt`、`durationMs` 与 `data`，有才写。某个条目 `Degraded` 或 `Failed` 时应用聚合为 `Degraded`，仍在服务，`/health/ready` 仍通过。状态机与健康贡献见[生命周期与健康](/startup/lifecycle)，Kubernetes 探针的配置见 [Kubernetes](/deployment/kubernetes)。

### Problem Details

失败结果按 RFC 9457 写成 `application/problem+json`，成员按下表的顺序输出，标准成员之外有四个扩展成员（`code`、`traceId`、`errors`、`details`）：

| 成员 | 内容 |
| --- | --- |
| `type` | `urn:xihan:error:<错误码>` |
| `title` | 错误码的 KIND 段，如 `NOTFOUND` |
| `status` | HTTP 状态码，按 KIND 映射，对照表见[结果与错误处理](/web/errors#kind-与协议状态) |
| `detail` | 按调用方区域翻译的文案；没有装配本地化时是 `Error.Message` |
| `instance` | 请求路径（`Request.Path`，不含 PathBase 与查询串） |
| `code` | 错误码，客户端只依赖它 |
| `traceId` | 本次调用的 trace-id；应用未就绪的 503 还没有上下文，为空串 |
| `errors` | 只在 VALIDATION 种类的错误上出现：字段键 → 消息数组 |
| `details` | `Error.Details` 里的标量（字符串、布尔、数值、`Guid`、时间等，如 `id`、`retryAfter`）；集合与对象不输出 |

::: v-pre
`errors` 的键是字段键：请求属性的序列化名，嵌套用点分路径与下标（`lines[0].sku`），根级为空串。值有两种来源：内核校验器按 Schema 产生的违规带 `kernel.validation.*` 消息键，与 `detail` 走同一条翻译通道；应用自校验（`IValidatableObject`）的 `ErrorMessage` 是应用用 `key.L()` 取好的文案，原样输出，为空时用内核的兜底文案。校验的写法与完整的失败响应见[数据校验](/web/validation)。
:::

宿主按状态码另写三个响应头：

| 头 | 什么时候 |
| --- | --- |
| `Content-Language` | `detail` 翻译成功时，值是文案实际命中的区域（可能是回退链上的区域） |
| `Retry-After` | 状态码是 429 或 503、且 `Error.Details` 的 `retryAfter` 是非负数值时，单位秒，带小数的向上取整 |
| `WWW-Authenticate` | 401 时：凭据无效只质询出示的方案（Bearer 带 `error="invalid_token"`），需要二次验证时 Bearer 带 `error="insufficient_user_authentication"` 与 `max_age`，没有凭据时质询全部已装配的方案；规则见 [HTTP 路由与载荷](/web/routing#状态码与错误映射) |

`ProblemResponse` 公开了这套规则：`FromError` 构造响应体，`StatusCodeFor` 给出状态码，`IsAuthenticationFailure` 与 `IsStepUpRequired` 判断是不是 401，`FieldErrorsOf` 与 `ScalarDetailsOf` 取出 `errors` 与 `details`，`WriteTo` 写出 JSON。绕过管道的端点要自己写错误、或访问日志要记状态码时用它们，结果与宿主写出的一致。`Result` 与 `Error` 本身的用法见[结果与错误处理](/web/errors)；宿主自己写出的状态与错误码一览见 [Hosting.AspNetCore](/packages/hosting-aspnetcore#行为与限制)。

### 区域协商与本地化

调用方在 Baggage 里显式给了 `xihan.locale` 时以它为准；否则宿主把 `Accept-Language` 的候选与启用的区域协商，结果写进 Baggage，下游服务也能拿到调用方语言。请求没有 `Accept-Language` 时不写。候选的排序、两轮协商与没有装配本地化时的取法见[全球化和本地化](/common/localization#区域协商)。

Problem Details 的 `detail` 用消息目录翻译成协商出的区域，`Content-Language` 标出文案实际命中的区域：目录里没有这种语言时沿回退链取到默认区域，`Content-Language` 就是 `en-US`。应用未就绪的 503 还没有上下文，直接按 `Accept-Language` 协商。`code` 不随区域变化。端点里直接调用 `key.L()` 也得到当前请求语言的文案。

应用自己的文案按消息键放进每种语言一个文件的消息目录，用 `AddMessageCatalog` 登记，方式与框架包相同；消息键、语言文件、区域配置与回退链见[全球化和本地化](/common/localization)。

### Native AOT

`Hosting.AspNetCore` 的响应体都不经反射序列化：探针用源生成的序列化上下文，Problem Details 由 `ProblemResponse.WriteTo` 手写。应用要 Native AOT 发布时，自己的端点也照这两点做：在项目里打开最小 API 的请求委托生成器（`EnableRequestDelegateGenerator`），端点委托在编译期生成；端点用到的请求与响应类型登记进源生成的 `JsonSerializerContext`，插到 HTTP JSON 选项解析链的最前面。操作契约的请求与响应类型也登记在同一个上下文里。项目文件、上下文的写法与发布步骤见 [JSON 序列化与 Native AOT](/common/serialization)。

## 进阶与大型项目

- **按节点角色拆分**：配置 `XiHan:Hosting:Roles`（如 `["http"]`、`["worker"]`）后，没有 `http` 角色的节点上 `MapXiHanOperations`、`MapXiHanOpenApi`、gRPC、MCP、CloudEvents 入站与 `MapXiHanBlobs` 都返回不含端点的路由组，`Program.cs` 不用按节点分叉；探针在每个节点上都映射。角色的写法与后台处理的取舍见[生命周期与健康](/startup/lifecycle#按节点角色启动)。
- **网关与反向代理之后**：先 `UseForwardedHeaders()` 再 `UseXiHan()`；网关剥掉前缀时用 `UsePathBase`，调用来源的目标含 PathBase，Problem Details 的 `instance` 不含。HTTP 路由前缀与网关的配合见 [HTTP 路由与载荷](/web/routing#网关后部署)。
- **截止时间一路传下去**：在入口网关或 BFF 上给 `xihan-deadline`，下游服务按同一个绝对时间判断，不必每层各设超时。监控里出现 `UnreadableDeadlineLog` 时，说明有调用方写错了格式。
- **追踪与排障**：调用方带 `traceparent` 时整条链共享 trace-id，Problem Details 的 `traceId` 就是这个值，用户报错时让他提供它，就能在追踪后端找到整次调用。可观测性的配置见[可观测性](/common/observability)。
- **健康详情不对外**：探针给编排器用，可以开放；`/health/details` 一律挂权限，或只在内网监听的端口上映射。
- **配置随 ConfigMap 更新**：把 `XIHAN_CONFIG_PATH` 指向 ConfigMap 的挂载目录，改配置不用重建镜像，绑定了 `IOptionsMonitor` 的选项随文件变化重载，见 [Kubernetes](/deployment/kubernetes)。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `PipelineBypassMetadata.BypassXiHanPipeline(builder)` | 让端点绕过内核管道（如 SignalR Hub、静态内容），应用未就绪时也能访问；绕过的端点不能挂 `RequireXiHan*` 要求 |
| `HttpInvocation.CreateContext(httpContext, services)` | 在绕过管道的端点里，以同一请求的头部另建调用上下文，再用 `App.InvokeAsync` 或 `IOperationInvoker` 走完整管道；凭据随之带上，照常重新认证 |
| `HttpInvocation.ReadBodyAsync`、`ParseBaggage`、`FormatBaggage`、`AcceptedLocales` | 自己写协议适配器时复用宿主的请求体上限、Baggage 与区域解析规则 |
| `ProblemResponse` | 绕过管道的端点用同一套规则写错误 |
| `RequireXiHanAuthentication` / `RequireXiHanPermission` / `RequireXiHanPolicy` | 给普通端点或整个路由组挂授权要求，见[端点里使用框架](/web/endpoints) |
| 认证方案 `XiHan`、`IInvocationAuthenticationFilter` | 让 ASP.NET Core 的认证中间件复用框架的凭据处理，见[实时通信](/web/realtime) |
| `StartupBannerOptions` | 在 `AddXiHan` 之前登记自己的实例，改 Banner 的输出目标或应用版本 |

宿主之外的扩展（管道中间件、特性、Provider）见[写一个特性](/extending/feature)与[写一个 Provider](/extending/provider)。

## 常见问题

### 端点里 `FindXiHanContext()` 没有值

请求没有经过 `UseXiHan()`：要么端点带了 `PipelineBypassMetadata`，要么 `UseXiHan()` 写在了 `UseRouting()` 之前或根本没调用。按快速开始的位置调用即可。

### 启动时报 `SECURITY_VALIDATION_004`

某个端点的 `RequireXiHanPermission("x.y")` 引用了没有登记的权限码。在某个特性的 `Configure` 里用 `context.AddPermission(...)` 登记它，策略则登记为 `IPolicy` 服务。异常消息里列出了每个出问题的端点与权限码。

### 为什么错误的 `detail` 是英文

请求没有 `Accept-Language`，或者目录里没有这种语言、沿回退链取到了默认区域；看响应的 `Content-Language` 就知道实际命中的区域。没有装配本地化时 `detail` 就是 `Error.Message`。客户端判断错误只看 `code`，`detail` 只用于展示。

### 应用启动中的请求为什么是 503

应用还没进入 `Ready`（或已经开始停止），宿主直接回 503 `KERNEL_UNAVAILABLE_001`，`traceId` 为空串。Kubernetes 里用 `/health/ready` 做就绪探针，就不会把流量导到这样的实例上。

### 怎样关掉启动 Banner

配置 `XiHan:Kernel:Banner:Enabled` 为 `false`，比如环境变量 `XiHan__Kernel__Banner__Enabled=false`。能力图与管道的启动日志是内核的 Information 日志，按日志级别过滤。

## 延伸阅读

- 相关包：[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Protocols.Http](/packages/protocols-http)、[Kernel](/packages/kernel)、[Profiles.Minimal](/packages/profiles-minimal)
- 下一步：[操作契约](/web/operations)，把业务写成与协议无关的操作，再由宿主与适配器发布到 HTTP；[HTTP 路由与载荷](/web/routing)
- 相关章节：[执行管道](/startup/pipeline)、[调用上下文](/startup/invocation-context)、[生命周期与健康](/startup/lifecycle)、[认证](/security/authentication)、[授权与权限](/security/authorization)
- 概念：[中间件](/concepts/middleware)、[HTTP](/concepts/http)
- 官方文档：[ASP.NET Core 中间件](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/middleware/)、[配置 ASP.NET Core 以使用代理服务器和负载均衡器](https://learn.microsoft.com/zh-cn/aspnet/core/host-and-deploy/proxy-load-balancer)、[RFC 9457 Problem Details](https://www.rfc-editor.org/rfc/rfc9457)、[OpenTelemetry 上下文传播](https://opentelemetry.io/zh/docs/concepts/context-propagation/)
