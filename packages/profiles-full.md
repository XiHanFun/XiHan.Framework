来源：https://framework.docs.xihanfun.com/packages/profiles-full

# XiHan.Framework.Profiles.Full

Full 组合包：Standard 加对象存储、调度、审计、工作流的默认实现，AI 工具目录，OpenTelemetry 导出与运行信息，以及 HTTP、gRPC、MCP、CloudEvents 协议适配器，`UseFullProfile()` 装配它们。适用于一份操作契约同时经多种协议服务的中后台与 SaaS 服务，零外部基础设施即可运行。读完你能说清它在 Standard 之上多了什么、端点怎样映射、上线前要换掉哪些默认实现。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Profiles.Full` |
| 环层 | Ring 6（组合包） |
| 能力 | 自身不声明；装配的特性提供的能力见[组成](#组成) |
| 特性入口 | `UseFullProfile()`（组合包没有自己的特性与清单） |
| 配置节 | 无（各特性的配置节照常生效） |
| 依赖 | `XiHan.Framework.Profiles.Standard`；`ObjectStorage`、`Scheduling`、`Auditing`、`Workflow` 的 `.Abstractions` 与默认实现；`Configuration.Abstractions`、`AI.Abstractions`、`Observability.OpenTelemetry`、`Observability.Host`；`Protocols.Http`、`Protocols.Grpc`、`Protocols.Mcp`、`Protocols.CloudEvents` |
| AOT | 兼容 |
| 稳定性 | Preview：级别不高于组装的组件 |

## 概念

Full 是「全都先装上」的组合：Standard 的全部内容，加上中后台常用的子系统与全部协议适配器，每样都先用零外部依赖的默认实现。好处是一个引用就能体验框架的完整能力、一份操作契约同时出现在 HTTP、gRPC、MCP 与 CloudEvents 上；代价是引用的包最多，用不到的协议与子系统也会装配。只用其中几样时，从 [Profiles.Standard](/packages/profiles-standard) 起步逐个加更合适。取舍的思路见[渐进式框架](/concepts/progressive)。

<ConfigProfilesDiagram focus="full" />

### 组成

`UseFullProfile()` 先调用 `UseStandardProfile()`（Standard 装配的内容见 [Profiles.Standard](/packages/profiles-standard#组成)），再装配：

| 特性 | 包 | 提供的能力 | 常见的替换 |
| --- | --- | --- | --- |
| `FileSystemObjectStorageFeature` | `ObjectStorage.FileSystem` | `objectstorage.blob@1`、`objectstorage.multipart@1`（`role: default`） | `S3ObjectStorageFeature` |
| `InMemorySchedulingFeature` | `Scheduling.InMemory` | `scheduling.jobs@1`、`scheduling.leader@1`（`role: default`） | `DatabaseSchedulingFeature`、`KubernetesSchedulingFeature`（只顶替 `scheduling.leader`） |
| `InMemoryAuditingFeature` | `Auditing.InMemory` | `auditing.trail@1`（`role: default`） | `DatabaseAuditingFeature` |
| `InMemoryWorkflowFeature` | `Workflow.InMemory` | `workflow.execution@1`（`role: default`） | `DatabaseWorkflowFeature` |
| `AIToolsFeature` | `AI.Abstractions` | `ai.tools@1`（`role: default`） | 无 |
| `OpenTelemetryObservabilityFeature` | `Observability.OpenTelemetry` | `observability.export@1`（`role: default`） | 无 |
| `HostObservabilityFeature` | `Observability.Host` | `observability.host@1`（`role: default`） | 无 |
| `HttpProtocolFeature` | `Protocols.Http` | `protocols.http@1` | 无 |
| `GrpcProtocolFeature` | `Protocols.Grpc` | `protocols.grpc@1` | 无 |
| `McpProtocolFeature` | `Protocols.Mcp` | `protocols.mcp@1` | 无 |
| `CloudEventsProtocolFeature` | `Protocols.CloudEvents` | `protocols.cloudevents@1` | 无 |

`Configuration.Abstractions` 只随包带进来，没有默认 Provider：.NET 原生的文件与环境变量就是缺省，按需在 `IConfigurationBuilder` 上接远程配置与密钥，见[远程配置与密钥](/configuration/remote)。

管道在 Standard 之上多了 Observe 阶段末尾的审计中间件 `AuditMiddleware`，缺省只记需要授权的操作（契约声明了权限码或策略名），见[审计](/common/auditing)。协议适配器只登记能力与服务，端点仍要在宿主上映射。

### 怎么选

| 情况 | 选择 |
| --- | --- |
| 一份操作契约要同时经 HTTP、gRPC 与 MCP 服务、接收 CloudEvents 事件，并要对象存储、调度、审计或工作流 | Full |
| 只要其中几种协议或子系统 | [Profiles.Standard](/packages/profiles-standard) 加需要的特性，引用更少的包 |
| 想先体验框架的全部能力，之后再精简 | Full 起步，确定用不到的部分后改成 Standard 加单包 |

## 快速开始

```bash
dotnet new web -n Console
cd Console
dotnet add package XiHan.Framework.Profiles.Full
dotnet add package XiHan.Framework.Kernel.Generators
```

`Program.cs`：

```csharp
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Full;
using XiHan.Framework.Protocols.CloudEvents.Inbound;
using XiHan.Framework.Protocols.Grpc.Services;
using XiHan.Framework.Protocols.Http.OpenApi;
using XiHan.Framework.Protocols.Http.Routing;
using XiHan.Framework.Protocols.Mcp.Transports;

var builder = WebApplication.CreateBuilder(args);
builder.AddXiHan(xihan => xihan.UseFullProfile());

var app = builder.Build();
app.UseXiHan();
app.MapXiHanHealth();
app.MapXiHanOperations();   // HTTP
app.MapXiHanOpenApi();      // /openapi.json
app.MapXiHanGrpc();         // gRPC，需要 Kestrel 的 HTTP/2 端点
app.MapXiHanProto();        // /operations.proto
app.MapXiHanMcp();          // /mcp
app.MapXiHanCloudEvents();  // /events
app.Run();
```

gRPC 需要 HTTP/2。本地运行时在 `appsettings.json` 里给 Kestrel 加一个只走 HTTP/2 的端点（h2c）：

```json
{
  "Kestrel": {
    "Endpoints": {
      "Http": { "Url": "http://localhost:5000" },
      "Grpc": { "Url": "http://localhost:5001", "Protocols": "Http2" }
    }
  }
}
```

`dotnet run` 之后，`http://localhost:5000/openapi.json` 是 OpenAPI 文档，`/operations.proto` 是 gRPC 的 proto，`/mcp` 是 MCP 端点；加一个操作后它同时出现在这几处，写法见[第一个应用](/getting-started/first-app)。

## 详细用法

### 端点映射

| 方法 | 端点 | 说明 |
| --- | --- | --- |
| `MapXiHanHealth()` | `/health/startup`、`/health/ready`、`/health/live` | 探针，不经过内核管道 |
| `MapXiHanOperations()` | 按操作登记表 | HTTP 路由，见 [HTTP 路由与载荷](/web/routing) |
| `MapXiHanOpenApi()` | `/openapi.json` | OpenAPI 3.1 文档，见 [OpenAPI](/web/openapi) |
| `MapXiHanGrpc()`、`MapXiHanProto()` | gRPC 服务、`/operations.proto` | 见 [gRPC](/protocols/grpc) |
| `MapXiHanMcp()` | `/mcp` | 见 [MCP](/protocols/mcp) |
| `MapXiHanCloudEvents()` | `/events` | 见 [CloudEvents](/protocols/cloudevents) |

不映射某个协议的端点，它就不对外暴露。

### 换 Provider

默认实现都可被显式 Provider 顶替：再 `UseFeature` 一个声明同一能力的特性，能力全部被顶替的默认实现不装配、不启动；还有能力被选中的照常装配。例如在 Kubernetes 里用 Lease 做领导选举：

```csharp
builder.AddXiHan(xihan => xihan
    .UseFullProfile()
    // 只顶替 scheduling.leader；Scheduling.InMemory 仍提供 scheduling.jobs
    .UseFeature<KubernetesSchedulingFeature>());
```

S3 对象存储、数据库调度、数据库审计与工作流同理，配置与容量见各自的包页：[ObjectStorage.S3](/packages/objectstorage-s3)、[Scheduling.Database](/packages/scheduling-database)、[Scheduling.Kubernetes](/packages/scheduling-kubernetes)、[Auditing.Database](/packages/auditing-database)、[Workflow.Database](/packages/workflow-database)。Standard 里各子系统的替换见 [Profiles.Standard](/packages/profiles-standard#换-provider)。

### OpenTelemetry 导出

`OpenTelemetryObservabilityFeature` 接好追踪、指标与日志，配置了导出端点才向外导出：写 `XiHan:Observability:OpenTelemetry:Otlp:Endpoint`，或设置标准环境变量 `OTEL_EXPORTER_OTLP_ENDPOINT`。没有配置时不导出，不影响运行。见[可观测性](/common/observability)。

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `FullProfile` | 静态类，扩展方法 `UseFullProfile(this AppBuilder)` |

## 行为与限制

- gRPC 端点需要 HTTP/2：Kestrel 要有一个 `Protocols: Http2` 的端点（h2c），`xihan pack` 在清单写了 `ports.grpc` 时生成它。
- `FileSystemObjectStorageFeature` 写本地目录；容器里根文件系统只读时，把 `XiHan:ObjectStorage:FileSystem:RootPath` 配到可写卷（`samples/KubernetesApp` 配成 `/tmp` 下的目录）。
- 内存默认实现进程重启即丢数据，多副本之间不共享；上线前按需换 Provider。
- 同一个特性不能加两次：`UseFullProfile()` 之后再 `UseFeature<HttpProtocolFeature>()`，两个实例的清单 ID 相同，启动报 `KERNEL_CAPABILITY_005`。
- 组合包不读配置，也不改任何默认值；各特性的配置节照常生效。
- 组合包本身支持 Native AOT。S3、数据库与 Kubernetes 等 Provider 是否支持，看各包页的信息表。

## 进阶与大型项目

- **Kubernetes**：`samples/KubernetesApp` 用 Full 组合演示三个探针、停机宽限、ConfigMap 热更新与 Lease 领导选举，部署产物由 `xihan pack` 生成，见[部署与打包](/deployment/pack)与 [Kubernetes](/deployment/kubernetes)。它只在集群里（存在 `KUBERNETES_SERVICE_HOST`）加入 `KubernetesSchedulingFeature`，本地运行退回进程内选举。
- **ConfigMap 与热更新**：非敏感配置挂成目录、用 `XIHAN_CONFIG_PATH` 指过去，应用自己经 `IOptionsMonitor<T>` 读的值改了即生效；`XiHan:*` 下的框架选项改了要滚动重启，见[配置目录与热更新](/configuration/config-directory)。
- **多环境**：开发环境可以用 `XiHan:Providers:<能力 ID>` 把能力指回内存实现，生产环境用显式 Provider，代码不变，做法见 [Profiles.Standard](/packages/profiles-standard#进阶与大型项目)。
- **配置中心与密钥**：S3 的访问密钥、数据库连接串经[资源绑定](/configuration/bindings)或[密钥](/configuration/remote#密钥)注入；业务开关放配置中心，见[远程配置与密钥](/configuration/remote)。
- **暴露面**：生产环境只映射需要的协议端点；MCP 与 OpenAPI 文档面向工具与开发者，必要时用 ASP.NET Core 的授权或网关限制访问。

## 扩展与二次开发

Full 只是 `UseStandardProfile()` 加一串 `UseFeature`。想要「Full 去掉某几样」时，不要在 Full 之上删减（组合包装配的特性去不掉），而是写自己的组合方法：

```csharp
using XiHan.Framework.Auditing.InMemory;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.ObjectStorage.FileSystem;
using XiHan.Framework.Observability.OpenTelemetry;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Mcp;

namespace Contoso.Platform;

public static class AdminProfile
{
    // Full 去掉 gRPC、CloudEvents、调度与工作流
    public static AppBuilder UseAdminProfile(this AppBuilder builder)
        => builder
            .UseStandardProfile()
            .UseFeature<FileSystemObjectStorageFeature>()
            .UseFeature<InMemoryAuditingFeature>()
            .UseFeature<OpenTelemetryObservabilityFeature>()
            .UseFeature<HttpProtocolFeature>()
            .UseFeature<McpProtocolFeature>();
}
```

项目只引用 `Profiles.Standard` 与这里用到的单包，不引用 `Profiles.Full`。写自己的能力包与 Provider 见[写一个特性](/extending/feature)与[写一个 Provider](/extending/provider)。

## 常见问题

### 不想要 Full 里的某个协议适配器

组合包装配的特性去不掉。只是不想对外暴露时，不映射它的端点即可；连包也不想引用时，改用 Standard 加需要的协议，或照[扩展与二次开发](#扩展与二次开发)写自己的组合方法。

### 启动报 KERNEL_CAPABILITY_005

同一个特性加了两次，常见于 `UseFullProfile()` 之后又 `UseFeature<HttpProtocolFeature>()` 这类 Full 已经包含的特性。删掉重复的那一行。

### gRPC 客户端连不上

gRPC 需要 HTTP/2。确认 Kestrel 有 `Protocols: Http2` 的端点，客户端连的是这个端口，并且调用了 `app.MapXiHanGrpc()`。

### 容器里写对象存储报权限错误

缺省根目录是应用目录下的 `blobs`，镜像的根文件系统只读或运行用户对它没有写权限时就会失败。把 `XiHan:ObjectStorage:FileSystem:RootPath` 配到挂载的可写卷，或换成 S3 对象存储。

## 延伸阅读

- [组合包与选包](/getting-started/profiles)：从组合包到 Provider 的完整选包顺序
- [Profiles.Standard](/packages/profiles-standard)、[Profiles.Minimal](/packages/profiles-minimal)
- [ASP.NET Core 宿主](/web/hosting)、[HTTP 路由与载荷](/web/routing)、[gRPC](/protocols/grpc)、[MCP](/protocols/mcp)、[CloudEvents](/protocols/cloudevents)
- [部署与打包](/deployment/pack)、[Kubernetes](/deployment/kubernetes)
- [渐进式框架](/concepts/progressive)、[模块化](/concepts/modularity)
