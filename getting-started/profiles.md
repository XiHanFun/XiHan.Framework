来源：https://framework.docs.xihanfun.com/getting-started/profiles

# 组合包与选包

框架的能力按领域拆成许多小包，抽象与实现各自成包。这一页给出选包的顺序：先选一个组合包，再按对外暴露的方式加协议适配器，按生产环境的外部设施加 Provider，最后加开发期依赖。读完它，你能为一个项目列出要引用的包和要装配的特性。

## 为什么需要组合包

抽象与实现分包、每个领域一个包，换 Provider 时只动一个包引用；代价是刚上手时不知道该装哪几个。组合包把常用的一组包合成一个引用，再提供一个装配扩展方法，等于预先写好的一串 `UseFeature`。

粒度没有因此牺牲。组合包里除了这个扩展方法没有别的代码，任何时候都可以不用它，改成逐个引用单包、逐个 `UseFeature`。

## 组合包一览

> 图：组合包逐层嵌套：Full 含 Standard，Standard 含 Minimal；在选中的组合包之上，再按暴露方式加协议适配器、按外部设施加 Provider、按开发需要加开发期依赖

| 组合包 | 包含 | 装配方法 | 适合 |
| --- | --- | --- | --- |
| `Profiles.Minimal` | 原语层、内核、ASP.NET Core 宿主、本地化的抽象与内存实现 | `UseMinimalProfile()` | 边缘服务、命令行工具、插件宿主、只有几个操作的服务 |
| `Profiles.Standard` | Minimal 加领域模型，以及持久化、缓存、多租户、安全、消息这些子系统的抽象与内存默认实现 | `UseStandardProfile()` | 大多数业务服务 |
| `Profiles.Full` | Standard 加对象存储、调度、审计、工作流的默认实现，AI 工具目录，OpenTelemetry 导出与运行信息，HTTP、gRPC、MCP、CloudEvents 协议适配器 | `UseFullProfile()` | 中后台、SaaS |

三个都能在零外部设施下启动。它们在代码里就是嵌套的 `UseFeature`，`UseMinimalProfile()` 只装配内存本地化（内核与宿主由 `AddXiHan` 本身提供）：

```csharp
// UseStandardProfile() 展开后
builder
    .UseMinimalProfile()
    .UseFeature<InMemoryPersistenceFeature>()
    .UseFeature<InMemoryCachingFeature>()
    .UseFeature<InMemoryMultiTenancyFeature>()
    .UseFeature<InMemorySecurityFeature>()
    .UseFeature<InMemoryMessagingFeature>();
```

```csharp
// UseFullProfile() 展开后
builder
    .UseStandardProfile()
    .UseFeature<FileSystemObjectStorageFeature>()
    .UseFeature<InMemorySchedulingFeature>()
    .UseFeature<InMemoryAuditingFeature>()
    .UseFeature<InMemoryWorkflowFeature>()
    .UseFeature<AIToolsFeature>()
    .UseFeature<OpenTelemetryObservabilityFeature>()
    .UseFeature<HostObservabilityFeature>()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<GrpcProtocolFeature>()
    .UseFeature<McpProtocolFeature>()
    .UseFeature<CloudEventsProtocolFeature>();
```

Full 装配了协议特性，端点仍要在宿主上映射：`MapXiHanOperations()`、`MapXiHanGrpc()`、`MapXiHanMcp()`、`MapXiHanCloudEvents()`。

## 选包的顺序

### 选组合包

按上表选。拿不准时选 Standard：零外部设施就能运行，又覆盖了多数业务需要的横切能力。只要其中一两个子系统时，也可以从 Minimal 起步，单独加那几个子系统的抽象包与默认实现包。

### 加协议适配器

Minimal 与 Standard 不含协议适配器，按对外暴露的方式加。每个适配器都要引用包、`UseFeature` 它的特性，并在宿主上映射端点：

| 要暴露为 | 加的包 | 特性 | 宿主上 |
| --- | --- | --- | --- |
| REST 与 OpenAPI | `Protocols.Http` | `HttpProtocolFeature` | `MapXiHanOperations()`、`MapXiHanOpenApi()` |
| gRPC | `Protocols.Grpc` | `GrpcProtocolFeature` | `MapXiHanGrpc()` |
| 经 HTTP 提供的 MCP tool | `Protocols.Mcp` | `McpProtocolFeature` | `MapXiHanMcp()` |
| 接收或发送 CloudEvents | `Protocols.CloudEvents` | `CloudEventsProtocolFeature` | `MapXiHanCloudEvents()` |
| 第三方回调（支付通知、短信回执等 Webhook） | `Protocols.Webhooks` | `WebhooksProtocolFeature` | `MapXiHanWebhooks()` |
| 命令行命令 | `Hosting.CommandLine` | — | 宿主改用 `Host.CreateApplicationBuilder`，`AddXiHanCommandLine()` 后 `RunXiHanCommandLineAsync(args)` |
| 经 stdio 提供的 MCP | `Hosting.CommandLine` 加 `Protocols.Mcp` | `McpProtocolFeature` | 命令行宿主的 `mcp` 命令 |

命令行宿主同样以组合包起步，示例见[示例说明](/appendix/samples#simplecli)。各协议的详细用法在[多协议暴露](/protocols/grpc)一章。

### 加 Provider

默认实现是内存或文件系统，容量有界，进程重启数据就没了。上线前按外部设施加 Provider。只引用包不会生效，每个 Provider 都要在 `AddXiHan` 里 `UseFeature`：

| 子系统 | 默认实现 | Provider |
| --- | --- | --- |
| 持久化 | `Persistence.InMemory` | `Persistence.EntityFrameworkCore`、`Persistence.SqlSugar` |
| 缓存与分布式锁 | `Caching.InMemory` | `Caching.Redis`、`Caching.Remote`（实验性，存储由进程外插件承担）；`Caching.Hybrid` 在共享缓存前加一级进程内缓存 |
| 消息 | `Messaging.InMemory` | `Messaging.RabbitMQ`、`Messaging.Kafka`、`Messaging.Redis` |
| 认证 | `Security.InMemory`（ApiKey） | `Security.Jwt`、`Security.OpenIdConnect` |
| 授权 | `Security.InMemory`（来自配置的 RBAC 授予） | `Security.Database` |
| 多租户 | `MultiTenancy.InMemory` | `MultiTenancy.Database` |
| 本地化 | `Localization.InMemory` | `Localization.Database` |
| 对象存储 | `ObjectStorage.FileSystem` | `ObjectStorage.S3` |
| 调度 | `Scheduling.InMemory` | `Scheduling.Database`；`Scheduling.Kubernetes` 只替换多实例间的领导选举 |
| 工作流 | `Workflow.InMemory` | `Workflow.Database` |
| 审计 | `Auditing.InMemory` | `Auditing.Database` |
| 远程配置 | .NET 原生配置（无包） | `Configuration.Nacos` |
| AI | `AI.Abstractions` 的工具目录 | `AI.OpenAI`（OpenAI 兼容的对话与嵌入模型）、`AI.VectorData`（知识库的向量存储）、`AI.Mcp`（外部 MCP 服务的工具） |

`.Database` 后缀的 Provider 经持久化子系统的仓储读写，用哪种数据库由你选中的持久化 Provider 决定。EF Core 还要按数据库引用它的驱动包（如 `Npgsql.EntityFrameworkCore.PostgreSQL`）。

默认实现按能力让位，不是整包让位。下面是 Standard 加上 EF Core、Redis、RabbitMQ 与 JWT 后启动日志里的能力图谱（节选）：

```text
xihan.persistence.inmemory <版本> (default) (shadowed)
  provides persistence.relational@1 (not selected)
xihan.caching.inmemory <版本> (default)
  provides caching.local@1
  provides caching.distributed@1 (not selected)
xihan.security.inmemory <版本> (default)
  provides security.authentication@1 (not selected)
  provides security.authorization@1
```

Redis 只提供 `caching.distributed`，进程内缓存 `caching.local` 仍由内存实现提供；JWT 只提供认证，授权仍是 `Security.InMemory`。同一能力有两个以上显式 Provider 时内核不替你选，启动失败，见下文「常见问题」。完整的求解规则见[能力图谱与 Provider](/startup/capabilities#选择-provider)。

### 加开发期依赖

| 包 | 作用 | 何时加 |
| --- | --- | --- |
| `Kernel.Generators` | 从 `[Operation]` 生成登记代码与 JSON Schema | 写操作就需要 |
| `Persistence.Generators` | 从实体类生成仓储登记、EF Core 实体登记与软删除、租户过滤规约 | 用持久化时建议加 |
| `Kernel.Analyzers` | 公开 API 的稳定性标注、命名禁用词、`Internal` 引用与零反射规则 | 写 Provider 或可复用的能力包时 |
| `<领域>.Conformance` | 一致性套件 | 写 Provider 时在测试项目里引用 |
| `Testing` | 内存测试宿主、特性桩与调用上下文构造 | 写测试时引用 |

源生成器与分析器只在编译期运行，引用时加 `PrivateAssets="all"`，见[环境与安装](/getting-started/installation#从-nuget-安装)。

## 按需加的能力包

下面这些包不替换默认实现，也不在任何组合包里，用到时单独引用并 `UseFeature`：

| 需要 | 包 |
| --- | --- |
| 通行密钥（WebAuthn）免密码登录 | `Security.WebAuthn`，见[通行密钥](/security/webauthn) |
| IP 归属地（离线库） | `Security.Ip2Region`，见[IP 归属地](/security/ip-region) |
| 不用 Full 时单独加观测 | `Observability.OpenTelemetry`、`Observability.Host`，见[可观测性](/common/observability) |
| 插件宿主 | `Plugins.InProcess`、`Plugins.OutOfProcess`、`Plugins.Wasm`，见[插件概览](/plugins/overview) |

## 三个典型组合

一个内部工具服务：

```bash
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Protocols.Http
dotnet add package XiHan.Framework.Kernel.Generators
```

一个用 PostgreSQL、Redis 与 RabbitMQ 的业务服务：

```bash
dotnet add package XiHan.Framework.Profiles.Standard
dotnet add package XiHan.Framework.Protocols.Http
dotnet add package XiHan.Framework.Persistence.EntityFrameworkCore
dotnet add package Npgsql.EntityFrameworkCore.PostgreSQL
dotnet add package XiHan.Framework.Caching.Redis
dotnet add package XiHan.Framework.Messaging.RabbitMQ
dotnet add package XiHan.Framework.Security.Jwt
dotnet add package XiHan.Framework.Kernel.Generators
dotnet add package XiHan.Framework.Persistence.Generators
```

它的装配与连接配置：

```csharp
// Program.cs
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature(new EntityFrameworkCorePersistenceFeature<OrdersDbContext>(
        static (binding, options) => options.UseNpgsql(binding.ValueOrThrow().Value)))
    .UseFeature<RedisCachingFeature>()
    .UseFeature<RabbitMQMessagingFeature>()
    .UseFeature<JwtSecurityFeature>());
```

```json
{
  "XiHan": {
    "Bindings": {
      "db": "Host=localhost;Database=orders;Username=app;Password=<密码>",
      "cache": "localhost:6379",
      "queue": "amqp://localhost:5672"
    },
    "Security": {
      "Jwt": { "Secret": "<至少 32 字节的密钥>" }
    }
  }
}
```

连接信息走绑定 `XiHan:Bindings:<名称>`，部署到 Kubernetes 时改由 Secret 挂载，代码不动，见[资源绑定](/configuration/bindings)。EF Core 的 `DbContext` 怎么写见 [EF Core Provider](/persistence/entity-framework-core#最小示例)。

一个多租户 SaaS 中后台：

```bash
dotnet add package XiHan.Framework.Profiles.Full
dotnet add package XiHan.Framework.Persistence.SqlSugar
dotnet add package XiHan.Framework.Caching.Redis
dotnet add package XiHan.Framework.MultiTenancy.Database
dotnet add package XiHan.Framework.Security.Jwt
dotnet add package XiHan.Framework.Security.Database
dotnet add package XiHan.Framework.ObjectStorage.S3
dotnet add package XiHan.Framework.Scheduling.Database
dotnet add package XiHan.Framework.Workflow.Database
dotnet add package XiHan.Framework.Auditing.Database
dotnet add package XiHan.Framework.Kernel.Generators
dotnet add package XiHan.Framework.Persistence.Generators
```

## 常见问题

### 两个 Provider 提供同一能力，启动报 KERNEL_CAPABILITY_004

同一能力有两个以上显式 Provider，内核不替应用选择。在配置 `XiHan:Providers:<能力 ID>` 里写清单 ID，或在代码里 `UseProvider`，见[能力图谱与 Provider](/startup/capabilities#错误码)。

### 引用了 Provider 包，启动日志里却还是内存实现

Provider 只引用包不会生效，要在 `AddXiHan` 里 `UseFeature` 它的特性。框架不扫描程序集，没有 `UseFeature` 的特性不进能力图谱。

### 哪些包不能 Native AOT

接外部设施的 Provider 多数依赖不支持 AOT 的第三方库：EF Core、SqlSugar、Redis（缓存与消息）、RabbitMQ、Kafka、S3、JWT、OpenID Connect、OpenAI、向量存储，以及远程缓存与全部插件宿主包。`.Database` 包本身兼容，能否 AOT 取决于你选的持久化 Provider。逐包清单见[包的 AOT 兼容性](/common/serialization#包的-aot-兼容性)，各包参考页的信息表也标了这一项。

### 不想要 Full 里的某个协议适配器

组合包没有「减去」某一项的写法。换成引用 Standard，再引用你要的那几个包、逐个 `UseFeature`：Full 的展开就是上文那一串，照抄并去掉不要的行即可。

## 下一步

- [项目结构建议](/getting-started/project-structure)：解决方案怎么分项目，小项目与大项目各怎么组织
- [包参考](/packages/)：每个包的能力 ID、配置键与主要类型
