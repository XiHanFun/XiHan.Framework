来源：https://framework.docs.xihanfun.com/packages/hosting-aspnetcore

# XiHan.Framework.Hosting.AspNetCore

ASP.NET Core 宿主适配：把 HTTP 请求翻译成调用上下文并经内核管道执行，映射探针端点，用 RFC 9457 Problem Details 回写失败结果。所有 Web 形态的 XiHan 应用都用它承载，HTTP、gRPC、MCP、CloudEvents、Webhooks 协议适配器都建在它上面。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Hosting.AspNetCore` |
| 环层 | Ring 4（宿主） |
| 能力 | 宿主本身不提供能力；可选的 `HostedBlobUrlFeature`（清单 ID `xihan.hosting.blob-urls`）提供 `objectstorage.presign@1`，依赖 `kernel.hosting@1`、`objectstorage.blob@1` |
| 特性入口 | —（可选 `HostedBlobUrlFeature`） |
| 配置节 | 环境变量 `XIHAN_CONFIG_PATH`；`XiHan:Kernel:Banner`；`XiHan:ObjectStorage:SignedUrls`（预签名地址特性）；方案 `XiHan` 读 `XiHan:Security:RoleClaim` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Security.Abstractions`、`XiHan.Framework.Localization.Abstractions`、`XiHan.Framework.ObjectStorage.Abstractions`；共享框架 `Microsoft.AspNetCore.App` |
| AOT | 兼容（`IsAotCompatible`） |
| 稳定性 | `WebApplicationBuilder.AddXiHan`、`UseXiHan`、`MapXiHanHealth`、`HttpInvocation`、`ProblemResponse`、`PipelineBypassMetadata`、端点约定、`HealthResponse` 为 Stable；认证方案 `XiHan`、`OperationPayloadBinder`、`OperationResponseWriter`、`ProblemResponse.IsStepUpRequired`、预签名地址为 Preview |

## 概念

宿主不认证、不解析租户、不判定授权，只做协议到内核的翻译。`UseXiHan()` 是一个 ASP.NET Core 中间件：对每个请求，它从 `traceparent`、`baggage`、`xihan-deadline`（或 `grpc-timeout`）、`Accept-Language`、`Authorization` 建调用上下文，记下调用来源，把端点元数据上的授权要求与操作描述放进上下文，然后让其余的 ASP.NET Core 管道作为内核管道的 Handle 阶段执行；操作端点的成功响应在管道结束（Transaction 阶段提交）之后由它写出，调用失败且响应尚未开始时写 Problem Details。请求的完整流程与上下文的映射规则见 [ASP.NET Core 宿主](/web/hosting)。

> 图：Hosting.AspNetCore 的组成：协议适配器建在它的桥接与端点约定之上，它自己只依赖内核与三个抽象包

包里还有三块面向特定场景的能力：`AddAuthentication().AddXiHan(...)` 登记的 ASP.NET Core 认证方案 `XiHan`，让绕过管道的端点也用内核的认证处理器；`MapXiHanHealth()` 的三个探针与 `MapXiHanHealthDetails()` 的详情；`HostedBlobUrlFeature` 与 `MapXiHanBlobs()`，给没有原生签名的对象存储（文件系统）签预签名地址并代为收发。

怎么选宿主：

| 场景 | 宿主 |
| --- | --- |
| 对外提供 HTTP、gRPC、MCP、CloudEvents 入站的服务；只跑后台处理但要探针的节点 | 本包 |
| 一次性的命令行工具、运维脚本，操作以子命令暴露 | [Hosting.CommandLine](./hosting-commandline) |
| 测试里直接调用操作 | 不需要宿主，用 `IOperationInvoker`，见[操作契约](/web/operations#在进程内调用操作) |

`Profiles.Minimal`、`Profiles.Standard`、`Profiles.Full` 都已引用本包。要把操作契约发布成 REST 端点，再加 [Protocols.Http](./protocols-http)。

## 快速开始

```bash
dotnet add package XiHan.Framework.Hosting.AspNetCore
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。

```csharp
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Minimal;

var builder = WebApplication.CreateBuilder(args);
builder.AddXiHan(xihan => xihan.UseMinimalProfile());

var app = builder.Build();
app.UseXiHan();          // 放在路由之后、端点之前；WebApplication 自动加的路由在管道开头
app.MapXiHanHealth();    // /health/startup、/health/ready、/health/live

app.MapGet("/", () => "ok");
app.Run();
```

`curl localhost:5000/health/ready` 得到 `{"status":"pass","state":"Ready"}`。加上操作、错误与本地化的完整示例见 [ASP.NET Core 宿主](/web/hosting#快速开始)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| 环境变量 `XIHAN_CONFIG_PATH` | 目录 | 无 | 挂载的配置目录，紧接最后一个 appsettings 文件源装载、可重载；文件的装载顺序与配置源的优先级见[配置目录与热更新](/configuration/config-directory) |
| `XiHan:Kernel:Banner:Enabled` | bool | `true` | 启动时打印 [启动 Banner](/startup/bootstrap#启动-banner)；应用版本取自入口程序集的 `AssemblyInformationalVersion`（去掉 `+` 之后的提交哈希） |
| `XiHan:Security:RoleClaim` | string | `role` | 方案 `XiHan` 转出的 `ClaimsPrincipal` 的角色声明类型 |
| `XiHan:ObjectStorage:SignedUrls:Secret` | string | 无，必填 | 预签名地址的 HMAC-SHA256 密钥，按严格的 UTF-8 编码后至少 32 字节、不能有孤立的代理项，多实例须一致 |
| `XiHan:ObjectStorage:SignedUrls:BaseUrl` | string | `/blobs` | 预签名地址的基址 |

后两项只在装配 `HostedBlobUrlFeature` 时读取：

```json
{
  "XiHan": {
    "ObjectStorage": {
      "SignedUrls": {
        "Secret": "dev-signing-key-at-least-32-bytes-long",
        "BaseUrl": "/blobs"
      }
    }
  }
}
```

节点角色 `XiHan:Hosting:Roles` 由内核读取：没有 `http` 角色的节点上 `MapXiHanBlobs()` 与各协议的 `MapXiHan*` 返回不含端点的路由组，`MapXiHanHealth()` 总是映射，见[生命周期与健康](/startup/lifecycle#按节点角色启动)。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `WebApplicationBuilderExtensions` | `AddXiHan(configure)`：装载挂载的配置目录，登记启动 Banner 的选项，再交给内核装配应用 |
| `ApplicationBuilderExtensions` | `UseXiHan()`：请求桥接进内核管道；`MapXiHanHealth(prefix)`：`{prefix}/startup`、`/ready`、`/live`，只给状态，返回的约定构建器作用于这三个探针（如 `RequireHost`、限流豁免）；`MapXiHanHealthDetails(pattern)`：各特性与健康条目的详情，经管道、能加访问要求 |
| `Endpoints.HttpInvocation` | `FindXiHanContext()` 取当前调用上下文；`CreateContext(httpContext)` / `CreateContext(httpContext, services)` 按 HTTP 载体映射建上下文；`AcceptedLocales`、`ParseBaggage`、`FormatBaggage`；`ReadBodyAsync(httpContext, maxBytes, cancellationToken)` 限长读请求体（超过时无值，服务器报的 413 同样算超过），协议适配器共用；常量 `DeadlineHeader`、`GrpcTimeoutHeader` |
| `Endpoints.EndpointConventionBuilderExtensions` | `RequireXiHanAuthentication()`、`RequireXiHanPermission(code, resource)`、`RequireXiHanPolicy(name, resource)`；引用的权限码与策略在宿主建请求管道时核对，不存在即启动失败 |
| `Endpoints.PipelineBypassMetadata` | 端点元数据：带它的端点不经内核管道；`BypassXiHanPipeline(builder)` 标注；`SelfInvoking` 给自己走管道的端点（gRPC 方法）用 |
| `Endpoints.OperationPayloadBinder` | 协议适配器挂在端点上的载荷绑定委托；`UseXiHan()` 只把它作为载荷来源放进上下文，Validate 阶段才调用 |
| `Endpoints.OperationResponseWriter` | 协议适配器挂在端点上的成功响应写出委托（状态码、内容类型与正文）；`UseXiHan()` 在管道成功结束、响应未开始时用它写出：端点执行过时写端点编码好的响应，幂等回放（端点不执行）时写上下文里的响应对象 |
| `ProblemResponse` | Problem Details 响应体；`FromError`、`StatusCodeFor`、`IsAuthenticationFailure`、`IsStepUpRequired`、`FieldErrorsOf`、`ScalarDetailsOf`、`WriteTo` |
| `Health.HealthResponse`、`Health.FeatureHealth` | 探针与健康详情的响应体；探针不写 `features` 与 `contributions` |
| `Authentication.InvocationAuthenticationBuilderExtensions` | `AddXiHan(configure)`：登记 ASP.NET Core 认证方案 `XiHan` |
| `Authentication.InvocationAuthenticationOptions` | `QueryTokenPaths`：接受查询串 `access_token` 的路径前缀 |
| `Authentication.IInvocationAuthenticationFilter` | 方案 `XiHan` 认证成功后的挂点（会话门禁）：`AuthenticatedAsync(principal, context)`，取消看 `context.CancellationToken` |
| `Authentication.InvocationAuthenticationDefaults` | 常量：方案名 `XiHan`、参数名 `access_token`、令牌方案 `Bearer` |
| `Blobs.HostedBlobUrlFeature`、`Blobs.HostedBlobUrlSigner`、`Blobs.BlobEndpointRouteBuilderExtensions` | 托管的预签名地址：特性、签名器（`ForStore(name)` 给命名实例签）、`MapXiHanBlobs()`（响应带 `nosniff`，内容除 PDF 外进沙箱） |

端点里读安全上下文、挂授权要求，以及让端点绕过管道：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

// 已认证才进得来：Authenticate 与 Tenant 阶段已写好安全上下文
app.MapGet("/me", (HttpContext http) =>
{
    var security = http.FindXiHanContext().ValueOrThrow().GetSecurity();
    return $"{security.Principal.Id}@{security.Tenant?.Id ?? "-"}";
}).RequireXiHanAuthentication();

// 不需要内核管道、应用未就绪时也要能访问的端点
PipelineBypassMetadata.BypassXiHanPipeline(app.MapGet("/version", () => "1.0.0"));
```

普通端点的完整写法见[端点里使用框架](/web/endpoints)，SignalR Hub 的认证与在 Hub 里调用操作见[实时通信](/web/realtime)。

## 行为与限制

- `UseXiHan()` 要在路由之后、端点之前；`WebApplication` 自动加的路由在管道开头，直接调用即可。挂了授权要求的端点没有经过 `UseXiHan()` 时，执行时抛 `InvalidOperationException`，不会在没有判定的情况下放行。需要真实客户端地址时，在它之前调用 `UseForwardedHeaders()`。
- 成功的调用不改动响应；失败时只有响应尚未开始写出才写 Problem Details，端点已写正文时保留端点的内容。幂等回放的响应写不出时，与端点里写不出一样回 `KERNEL_UNEXPECTED_001` 的 Problem Details，并记一条 Error 日志（带操作 ID、trace-id 与错误码，不带响应内容）。
- 应用未就绪时直接回 503，`traceId` 为空串；带 `PipelineBypassMetadata` 的端点（探针、文档、gRPC 方法、SignalR Hub）不经内核管道，未就绪时也能访问。
- `baggage` 只保留已登记的键，其中 `xihan.tenant` 与 `xihan.principal` 不收；`HttpInvocation.FormatBaggage` 出站也只写已登记的键，值按 UTF-8 百分号编码，有孤立的代理项时抛 `ArgumentException`，不写成 `%EF%BF%BD`，两个只差在孤立代理项上的幂等键不会到了下游被当成同一个。
- `traceparent` 的采样标志进 `TraceFlags`，缺失或不合法时并入 ASP.NET Core 当前的请求 Activity（同一 trace-id），也没有时生成新的 trace-id。
- `xihan-deadline` 经原语 `DeadlineText.TryParse` 读：如 `2026-11-18T03:25:00Z`、`2026-11-18T11:25:00.5+08:00`，必须有 `T`、秒与偏移，小数一到九位、比 100 纳秒细的部分截断；单值头，按整串匹配、不裁剪。读不出（不合文法、越界、空值、出现多次）当作没有这个头、不报错，这时 `grpc-timeout` 照常生效；`grpc-timeout` 自己读不出或出现多次同样当作没有。gRPC 元数据、MCP 的 Streamable HTTP 与认证方案 `XiHan` 共用这一个读取点。出站写这个头用 `DeadlineText.Format`。
- 截止时间的头不为空而读不出时，经内核的 `UnreadableDeadlineLog` 记一条 Warning（类别 `XiHan.Framework.Kernel.Diagnostics.UnreadableDeadlineLog`）：只带头名、原值的字符数与端点上的操作 ID（没有匹配到操作时没有这一段），不带原值；`xihan-deadline` 读不出就报它，哪怕 `grpc-timeout` 接着生效，没有给 `xihan-deadline` 时才报读不出的 `grpc-timeout`。请求头这一类 1 分钟最多一条，下一条带上被压掉的条数；同一个请求建几次上下文只报一次；值为空不报；容器里没有这个服务（不是经 `AddXiHan` 装配的服务提供器）时不记。调用的结果不变。
- 查询串令牌只在 `QueryTokenPaths` 登记的前缀下接受，前缀不能为空或 `/`；方案 `XiHan` 只认带 `PipelineBypassMetadata` 的端点。
- 调用来源 `InvocationOrigin` 记 `http`、方法与路径（含 PathBase，不含查询串）、连接对端地址、`User-Agent` 与 `Referer`，以及匹配到的端点的路由模板（`Route`）与名字（`EndpointName`，即 `WithName`），普通端点据此在 Observe 阶段被识别。
- 健康探针的响应体只有 `status` 与 `state`；各特性状态与 `IHealthContributor` 条目（如每个进程外插件）的状态由健康详情端点 `/health/details` 给出，条目另带 `description`、`checkedAt`、`durationMs` 与 `data`，有才写。
- 预签名端点 `GET <BaseUrl>/{container}/{**key}` 下载（单个 `Range` 区间回 206，不可满足回 416，可带保存文件名），`PUT` 上传整个对象或分片的一片（响应 `ETag`）；上传解除请求体大小上限，单对象上限由存储把关；端点经内核管道、不要求凭据。命名实例用 `HostedBlobUrlSigner.ForStore(name)` 签，地址带 `x-store=<name>`，实例名在签名里，实例不存在回 404（`OBJECTSTORAGE_NOTFOUND_003`）。签名的规范串严格编码成 UTF-8：键、文件名与上传标识在构造时已拒收孤立的代理项，编不成只会出在绕过文法核对的值上，`HostedBlobUrlSigner` 按编程错误抛 `ArgumentException`（内层是 `EncoderFallbackException`），不换成 U+FFFD 再签；验签走同一个计算，查询串里编成 UTF-8 的代理项与截断的序列解码出来不是孤立的代理项，结果是签名不符（403）而不是 500。存储能自己签名（S3）时不要装本特性。
- 在绕过管道的端点（SignalR Hub、Server-Sent Events）里发起内核调用用 `HttpInvocation.CreateContext(httpContext, services)`：`Authorization` 头作为凭据带上，经管道时重新认证。
- `Accept-Language` 在调用方没有显式 `xihan.locale` Baggage 时按权重协商进该 Baggage（装配了本地化时协商到启用的区域，否则取第一个合法值）；Problem Details 的 `Content-Language` 是实际命中的区域（可能是回退链上的区域），`code` 不变。
- VALIDATION 种类的 Problem Details 带 `errors`（字段键 → 消息数组），所有错误按白名单带 `details`：`Error.Details` 里的字符串、布尔、数值、`Guid`、时间等标量，集合与对象不输出。
- Problem Details 由 `ProblemResponse.WriteTo` 手写、探针由源生成上下文序列化，不经反射。

宿主建请求管道时（第一个请求之前）的启动核对：

| 情形 | 错误码 |
| --- | --- |
| 端点挂了授权要求，但没有装配 `security.authorization@1` 的 Provider | `KERNEL_VALIDATION_006` |
| 绕过管道的端点挂了授权要求（自己走管道的 gRPC 方法除外） | `SECURITY_VALIDATION_008` |
| `RequireXiHanPermission` 的权限码未登记、`RequireXiHanPolicy` 的策略未注册 | `SECURITY_VALIDATION_004` |

三种都一次列出全部出问题的端点，`app.StartAsync()` / `app.Run()` 失败。

宿主自己写出的状态与错误码：

| 情形 | 状态码 | 错误码 |
| --- | --- | --- |
| 应用未就绪或正在停止 | 503 | `KERNEL_UNAVAILABLE_001` |
| 操作被限流 | 429，带 `Retry-After` | `KERNEL_UNAVAILABLE_002` |
| 并发上限 / 熔断打开 | 503；熔断带 `Retry-After` | `KERNEL_UNAVAILABLE_003` / `KERNEL_UNAVAILABLE_004` |
| 进入管道时截止时间已过 | 504 | `KERNEL_TIMEOUT_001` |
| 端点抛出未处理异常 | 500 | `KERNEL_UNEXPECTED_001` |
| 未认证 / 凭据无效 | 401，带 `WWW-Authenticate` | `SECURITY_DENIED_001` / `SECURITY_DENIED_003` |
| 需要二次验证 | 401，Bearer 质询带 `error="insufficient_user_authentication"` 与 `max_age` | `SECURITY_DENIED_007` |
| 策略拒绝 / 缺少权限 | 403 | `SECURITY_DENIED_002` / `SECURITY_DENIED_004` |
| 预签名地址无效或已过期 | 403 | `OBJECTSTORAGE_DENIED_001` |
| 直传请求的内容类型不合文法（签名没有限定内容类型时；端点先去掉 `Content-Type` 首尾的空格与制表符再核对，各宿主结果一致，不换行空格等别的空白留在值里） | 400 | `OBJECTSTORAGE_VALIDATION_006` |
| 直传请求的内容类型合文法，但背后的存储写不出原值（S3） | 400 | `OBJECTSTORAGE_VALIDATION_007` |

状态码按错误码 KIND 的完整映射见[结果与错误处理](/web/errors#kind-与协议状态)，401 的质询规则见 [HTTP 路由与载荷](/web/routing#状态码与错误映射)。

## 进阶与大型项目

- **按节点角色拆分**：同一个 `Program.cs` 部署成 Web 节点与后台节点，用 `XiHan:Hosting:Roles` 区分，协议端点只在 `http` 角色上映射，探针在每个节点上都有。
- **网关之后**：先 `UseForwardedHeaders()` 再 `UseXiHan()`；访问日志与审计从调用来源取客户端地址，不读 `X-Forwarded-For`。
- **健康详情**：`/health/details` 挂权限或只在内网端口映射，它会列出装配了哪些特性与 Provider。
- **配置随 ConfigMap 热更新**：`XIHAN_CONFIG_PATH` 指向挂载目录，绑定了 `IOptionsMonitor` 的选项随文件变化重载，见 [Kubernetes](/deployment/kubernetes)。
- **预签名地址多实例**：`Secret` 在所有实例上一致，否则一个实例签的地址到另一个实例上验签失败（403）。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `PipelineBypassMetadata.BypassXiHanPipeline` | 让端点绕过内核管道 |
| `HttpInvocation` 的 `CreateContext`、`ReadBodyAsync`、`ParseBaggage`、`FormatBaggage`、`AcceptedLocales` | 自己写协议适配器时复用宿主的映射规则 |
| `OperationPayloadBinder`、`OperationResponseWriter` | 协议适配器把载荷绑定与响应写出挂在端点元数据上，由 `UseXiHan()` 在正确的阶段调用 |
| `ProblemResponse` | 在绕过管道的端点或自己的适配器里用同一套规则写错误 |
| `IInvocationAuthenticationFilter` | 方案 `XiHan` 的会话门禁 |
| `StartupBannerOptions` | 在 `AddXiHan` 之前登记自己的实例，改 Banner 的输出目标或应用版本 |

协议适配器的写法可以对照 [Protocols.Http](./protocols-http) 的源码；特性与 Provider 的通用写法见[写一个特性](/extending/feature)与[写一个 Provider](/extending/provider)。

## 常见问题

### 只想要探针，不要内核管道接管所有请求

`UseXiHan()` 是可选的：只调用 `MapXiHanHealth()` 也能映射探针（它们本来就不经管道）。但这样其余端点拿不到调用上下文，失败也不会写成 Problem Details，`RequireXiHan*` 的端点会在执行时抛 `InvalidOperationException`。

### 启动失败，错误码是 `KERNEL_VALIDATION_006`

某个端点挂了 `RequireXiHan*`，但组合里没有授权能力（`Profiles.Minimal` 不含）。换 `Profiles.Standard`，或单独装配授权的 Provider。

### Problem Details 的 `instance` 为什么不带网关前缀

`instance` 取 `Request.Path`，不含 `UsePathBase` 剥掉的前缀；调用来源里的目标才含 PathBase。客户端按 `code` 与 `traceId` 定位问题，不依赖 `instance`。

### 用了 S3，还要装 `HostedBlobUrlFeature` 吗

不要。S3 自己能签预签名地址，`objectstorage.presign@1` 由 S3 的 Provider 提供；本特性只给文件系统这类没有原生签名的存储用。

## 延伸阅读

- 使用指南：[ASP.NET Core 宿主](/web/hosting)、[端点里使用框架](/web/endpoints)、[实时通信](/web/realtime)、[对象存储](/object-storage/basics)
- 相关包：[Protocols.Http](./protocols-http)、[Protocols.Grpc](./protocols-grpc)、[Protocols.Mcp](./protocols-mcp)、[Protocols.CloudEvents](./protocols-cloudevents)、[Hosting.CommandLine](./hosting-commandline)、[Kernel](./kernel)
- 规范：`spec/protocol/http.md`《HTTP 载体》、RFC-0003《调用上下文与传播》、RFC-0008《认证与授权》、RFC-0010《本地化》
- 官方文档：[ASP.NET Core 中间件](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/middleware/)、[RFC 9457 Problem Details](https://www.rfc-editor.org/rfc/rfc9457)
