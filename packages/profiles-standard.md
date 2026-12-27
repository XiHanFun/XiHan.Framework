来源：https://framework.docs.xihanfun.com/packages/profiles-standard

# XiHan.Framework.Profiles.Standard

Standard 组合包：Minimal 加 `Domain`，以及持久化、缓存、多租户、安全、消息各自的抽象与内存默认实现，`UseStandardProfile()` 装配它们。大多数业务服务从这里开始，零外部基础设施即可运行。读完你能说清它装配了哪些特性、提供哪些能力，以及上线前怎样把内存实现逐个换成 Redis、数据库这些 Provider。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Profiles.Standard` |
| 环层 | Ring 6（组合包） |
| 能力 | 自身不声明；装配的默认实现提供的能力见[组成](#组成) |
| 特性入口 | `UseStandardProfile()`（组合包没有自己的特性与清单） |
| 配置节 | 无（各特性的配置节照常生效） |
| 依赖 | `XiHan.Framework.Profiles.Minimal`、`XiHan.Framework.Domain`，以及 `Persistence`、`Caching`、`MultiTenancy`、`Security`、`Messaging` 各自的 `.Abstractions` 与 `.InMemory` |
| AOT | 兼容 |
| 稳定性 | Preview：级别不高于组装的组件 |

## 概念

组合包用包引用把一组包一次带进来，用一个 `AppBuilder` 扩展方法装配其中的默认实现。Standard 的取舍是「先跑起来，再换实现」：每个子系统都先用进程内的默认实现，开发与测试不需要数据库、Redis 或消息队列；上线前按需把某个子系统换成 Provider，业务代码不变。这条路线的来龙去脉见[渐进式框架](/concepts/progressive)。

<ConfigProfilesDiagram focus="standard" />

### 组成

`UseStandardProfile()` 先调用 `UseMinimalProfile()`，再装配下面这些内存默认实现。它们都是清单里的 `role: default`：

| 特性 | 包 | 提供的能力 | 常见的替换 |
| --- | --- | --- | --- |
| `InMemoryLocalizationFeature`（来自 Minimal） | `Localization.InMemory` | `localization.resources@1` | `DatabaseLocalizationFeature` |
| `InMemoryPersistenceFeature` | `Persistence.InMemory` | `persistence.relational@1` | `EntityFrameworkCorePersistenceFeature<TContext>`、`SqlSugarPersistenceFeature` |
| `InMemoryCachingFeature` | `Caching.InMemory` | `caching.local@1`、`caching.distributed@1` | `RedisCachingFeature`（只顶替 `caching.distributed`） |
| `InMemoryMultiTenancyFeature` | `MultiTenancy.InMemory` | `multitenancy.context@1`、`multitenancy.sharding@1` | `DatabaseMultiTenancyFeature` |
| `InMemorySecurityFeature` | `Security.InMemory` | `security.authentication@1`、`security.authorization@1` | `JwtSecurityFeature` 或 `OpenIdConnectSecurityFeature`（只顶替认证）、`DatabaseSecurityFeature`（只顶替授权） |
| `InMemoryMessagingFeature` | `Messaging.InMemory` | `messaging.queue@1`、`messaging.delayed@1` | `RabbitMQMessagingFeature`、`KafkaMessagingFeature`、`RedisMessagingFeature` |

除了这些特性，Standard 还引用了 `Domain`（实体、聚合与领域事件的契约）与各子系统的 `.Abstractions`，业务代码只依赖抽象。

这些特性填满管道的中段：Authenticate（ApiKey）→ Tenant（声明或 Baggage）→ Authorize（策略与权限）→ Idempotency（幂等键）→ Transaction（工作单元）。缓存的默认实现还登记了限流，按配置的规则生效，见[限流](/caching/rate-limiting)。本地化不占阶段：宿主在 Ingress 把 `Accept-Language` 协商进 Baggage `xihan.locale`，在 Egress 把失败结果翻译成 Problem Details 的 `detail`。各阶段的次序见[执行管道](/startup/pipeline)。

### 怎么选

| 情况 | 选择 |
| --- | --- |
| 业务服务，要仓储、缓存、租户、鉴权与消息，开发阶段不想起外部服务 | Standard |
| 还要对象存储、调度、审计、工作流、OpenTelemetry，或同时经 HTTP、gRPC、MCP、CloudEvents 服务 | [Profiles.Full](/packages/profiles-full) |
| 只要内核与宿主，子系统自己挑 | [Profiles.Minimal](/packages/profiles-minimal) |
| 不需要多租户或消息，又在意引用的包少 | 从 Minimal 起步，只 `UseFeature` 需要的子系统 |

## 快速开始

```bash
dotnet new web -n Orders
cd Orders
dotnet add package XiHan.Framework.Profiles.Standard
dotnet add package XiHan.Framework.Protocols.Http
dotnet add package XiHan.Framework.Kernel.Generators
```

`Program.cs`：

```csharp
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Messaging.Abstractions.Outbox;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    // 可选：事务性发件箱
    .UseFeature<OutboxFeature>());

var app = builder.Build();
app.UseXiHan();
app.MapXiHanHealth();
app.MapXiHanOperations();
app.Run();
```

`dotnet run` 之后，启动日志里的能力图谱列出每个能力选中的提供者，此时全部是 `InMemory` 的实现。写操作、仓储与领域事件的完整走读见[第一个应用](/getting-started/first-app)；框架示例 `samples/SimpleApp` 是 Standard 组合加 HTTP、MCP、gRPC、CloudEvents 协议适配器与两个业务能力包，也是 Native AOT 冒烟示例。

## 详细用法

### 换 Provider

再 `UseFeature` 一个声明同一能力的显式 Provider，能力求解就选中 Provider，业务代码不变。默认实现提供的能力全部被顶替时不装配、不启动；还有能力被选中时照常装配，只为被选中的能力注册服务。例如加入 Redis 缓存：

```bash
dotnet add package XiHan.Framework.Caching.Redis
```

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    // Redis 顶替 caching.distributed；Caching.InMemory 仍提供 caching.local
    .UseFeature<RedisCachingFeature>());
```

再在配置里给出 Redis 的连接（见 [Caching.Redis](/packages/caching-redis)）。同理，加入 `JwtSecurityFeature` 后 `Security.InMemory` 仍提供授权；加入 `EntityFrameworkCorePersistenceFeature<TContext>` 后内存持久化整个让出。

| 想换的子系统 | 看这些包页 |
| --- | --- |
| 持久化 | [EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[SqlSugar](/packages/persistence-sqlsugar) |
| 缓存 | [Caching.Redis](/packages/caching-redis)、[Caching.Hybrid](/packages/caching-hybrid) |
| 多租户 | [MultiTenancy.Database](/packages/multitenancy-database) |
| 安全 | [Security.Jwt](/packages/security-jwt)、[Security.OpenIdConnect](/packages/security-openidconnect)、[Security.Database](/packages/security-database) |
| 消息 | [Messaging.RabbitMQ](/packages/messaging-rabbitmq)、[Messaging.Kafka](/packages/messaging-kafka)、[Messaging.Redis](/packages/messaging-redis) |
| 本地化 | [Localization.Database](/packages/localization-database) |

### 同一能力有两个 Provider

两个显式 Provider 声明同一能力时，内核不替你挑，启动报 `KERNEL_CAPABILITY_004`。用配置 `XiHan:Providers:<能力 ID>` 指定清单 ID，或在代码里 `UseProvider(能力 ID, 清单 ID)`，代码优先于配置：

```json
{
  "XiHan": {
    "Providers": {
      "caching.distributed": "xihan.caching.redis"
    }
  }
}
```

### 不用组合包

`UseStandardProfile()` 与下面的写法等价。不需要某个子系统时，改成逐个 `UseFeature` 并删掉对应的包引用：

```csharp
builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<InMemoryPersistenceFeature>()
    .UseFeature<InMemoryCachingFeature>()
    .UseFeature<InMemoryMultiTenancyFeature>()
    .UseFeature<InMemorySecurityFeature>()
    .UseFeature<InMemoryMessagingFeature>());
```

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `StandardProfile` | 静态类，扩展方法 `UseStandardProfile(this AppBuilder)` |

## 行为与限制

- 内存默认实现都有容量上限，进程重启即丢数据，多副本之间不共享，适合开发、测试与单进程场景；上线前按需换 Provider，各默认实现的容量与语义见其包页。
- `Security.InMemory` 从配置装载 ApiKey 主体与授予，配置里的密钥只用开发值。
- 组合包不读配置，也不改任何默认值；各特性的配置节照常生效。
- 组合包本身支持 Native AOT。Redis、RabbitMQ、EF Core、SqlSugar、JWT 等 Provider 不支持，加入后要发布 AOT 的应用先看各包页的信息表。

## 进阶与大型项目

- **开发用内存、生产用 Provider**：两套都装，用配置选。生产 Provider 是显式的，缺省胜出；开发环境在 `appsettings.Development.json` 里把能力指回内存实现，被顶替的 Redis 特性不装配，也就不需要 Redis 的连接配置：

  ```json
  {
    "XiHan": {
      "Providers": {
        "caching.distributed": "xihan.caching.inmemory"
      }
    }
  }
  ```

  这样各环境的代码与能力图谱的形状相同，差异只在配置里。
- **配置中心与密钥**：数据库、Redis、消息队列的连接串经[资源绑定](/configuration/bindings)或[密钥](/configuration/remote#密钥)注入，不写进 `appsettings.json` 与镜像；运行中要调的业务开关放配置中心，见[远程配置与密钥](/configuration/remote)。
- **Kubernetes 与 ConfigMap**：非敏感的配置放 ConfigMap，挂成目录并用 `XIHAN_CONFIG_PATH` 指过去，见[配置目录与热更新](/configuration/config-directory)；`XiHan:*` 下的框架选项改了要滚动重启。
- **多副本**：内存实现不跨进程共享，第二个副本起来之前，至少把持久化、分布式缓存与消息换成 Provider，否则各副本看到的数据不一致。

## 扩展与二次开发

团队可以在 Standard 之上写自己的组合方法，统一生产环境的 Provider 选择：

```csharp
using XiHan.Framework.Caching.Redis;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;

namespace Contoso.Platform;

public static class ContosoServiceProfile
{
    public static AppBuilder UseContosoServiceProfile(this AppBuilder builder)
        => builder
            .UseStandardProfile()
            .UseFeature<HttpProtocolFeature>()
            .UseFeature<RedisCachingFeature>();
}
```

自己写的 Provider 只要在清单里声明同一能力，就能像框架自带的一样顶替默认实现，并用对应子系统的一致性套件验证，见[写一个 Provider](/extending/provider)与[一致性套件](/packages/conformance)。

## 常见问题

### 引用了 Provider 包，启动日志里却还是内存实现

只引用包不会装配特性，还要 `UseFeature<…>()`。确认之后看启动日志里的能力图谱：被顶替的默认实现标为 `shadowed`。

### 加了 Redis 缓存，为什么 Caching.InMemory 还在装配

`RedisCachingFeature` 只提供 `caching.distributed`，`caching.local`（进程内缓存）仍由 `Caching.InMemory` 提供。这是预期行为：本地缓存本来就该在进程内。

### 两个 Provider 提供同一能力，启动报 KERNEL_CAPABILITY_004

见[同一能力有两个 Provider](#同一能力有两个-provider)：用 `XiHan:Providers` 或 `UseProvider` 指定一个。

### 重启以后数据没了

内存默认实现不持久化。把持久化换成 EF Core 或 SqlSugar，见[换 Provider](#换-provider)。

## 延伸阅读

- [组合包与选包](/getting-started/profiles)：从组合包到 Provider 的完整选包顺序
- [Profiles.Minimal](/packages/profiles-minimal)、[Profiles.Full](/packages/profiles-full)
- [能力包与清单](/startup/features)、[能力求解](/startup/capabilities)、[执行管道](/startup/pipeline)
- [Persistence.InMemory](/packages/persistence-inmemory)、[Caching.InMemory](/packages/caching-inmemory)、[MultiTenancy.InMemory](/packages/multitenancy-inmemory)、[Security.InMemory](/packages/security-inmemory)、[Messaging.InMemory](/packages/messaging-inmemory)
- [渐进式框架](/concepts/progressive)、[模块化](/concepts/modularity)
