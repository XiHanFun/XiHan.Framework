来源：https://framework.docs.xihanfun.com/packages/profiles-minimal

# XiHan.Framework.Profiles.Minimal

Minimal 组合包：一个包引用带上原语层、内核、ASP.NET Core 宿主与内存本地化，`UseMinimalProfile()` 只装配本地化的默认实现，不装配任何业务子系统。读完你能判断项目该不该从它起步、它到底带了什么，以及怎样在它之上逐个加能力。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Profiles.Minimal` |
| 环层 | Ring 6（组合包） |
| 能力 | 自身不声明；装配的 `InMemoryLocalizationFeature` 提供 `localization.resources@1`（`role: default`），内核提供 `kernel.*@1` |
| 特性入口 | `UseMinimalProfile()`（组合包没有自己的特性与清单） |
| 配置节 | 无（各特性的配置节照常生效） |
| 依赖 | `XiHan.Framework.Primitives`、`XiHan.Framework.Kernel`、`XiHan.Framework.Hosting.AspNetCore`、`XiHan.Framework.Localization.Abstractions`、`XiHan.Framework.Localization.InMemory` |
| AOT | 兼容 |
| 稳定性 | Preview：级别不高于组装的组件 |

## 概念

组合包本身没有特性与清单，只做两件事：用包引用把一组包一次带进来，用一个 `AppBuilder` 扩展方法装配其中的默认实现，等于预先写好的一串 `UseFeature`。它是[渐进式采用](/concepts/progressive)的起点：先用最少的包跑起来，需要什么再加什么；每个能力仍是独立的包与特性，见[模块化](/concepts/modularity)。

组合包逐层包含，Minimal 在最里层：

<ConfigProfilesDiagram focus="minimal" />

### 组成

| 包 | 作用 | 是否装配 |
| --- | --- | --- |
| `Primitives` | `Result`、`Error`、强类型 ID 等原语 | 随内核使用 |
| `Kernel` | 能力求解、管道、操作登记表、生命周期 | `AddXiHan()` 时装配 |
| `Hosting.AspNetCore` | `WebApplicationBuilder.AddXiHan`、`UseXiHan`、探针端点、Problem Details | `AddXiHan()` / `UseXiHan()` |
| `Localization.Abstractions` | 消息目录与 `IMessageLocalizer` 契约 | 只引用 |
| `Localization.InMemory` | 内存本地化：`InMemoryLocalizationFeature` | `UseMinimalProfile()` 装配 |

`UseMinimalProfile()` 只调用 `UseFeature<InMemoryLocalizationFeature>()`。它注册原语层与内核的语言文件目录并设置进程默认消息作用域，于是 `key.L()`、`Error.Message` 与 Problem Details 的 `detail` 在最小组合下就有文案（缺省 `en-US`，内置的区域见[国际化](/common/localization)）。内核与宿主由 `AddXiHan()` / `UseXiHan()` 提供，管道、探针与 Problem Details 随宿主可用。

### 怎么选

| 情况 | 选择 |
| --- | --- |
| 边缘服务、只有几个操作的服务、插件宿主 | Minimal，按需 `UseFeature` |
| 命令行工具与 MCP stdio 服务 | Minimal 加 `Hosting.CommandLine` |
| 业务服务，要仓储、缓存、租户、鉴权与消息 | [Profiles.Standard](/packages/profiles-standard) |
| 一份操作契约要同时经多种协议服务，并要对象存储、调度、审计或工作流 | [Profiles.Full](/packages/profiles-full) |
| 想完全掌控引用哪些包 | 不用组合包，逐个引用单包、逐个 `UseFeature` |

Minimal 不含任何协议适配器：要把操作暴露成 HTTP 路由，再加 `Protocols.Http`。完整的选包顺序见[组合包与选包](/getting-started/profiles)。

## 快速开始

```bash
dotnet new web -n EdgeService
cd EdgeService
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Protocols.Http
```

`Program.cs`：

```csharp
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);
builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<HttpProtocolFeature>());

var app = builder.Build();
app.UseXiHan();            // HTTP 请求进入内核管道
app.MapXiHanHealth();      // /health/startup、/health/ready、/health/live
app.MapXiHanOperations();  // 按操作登记表映射路由
app.Run();
```

运行并访问探针：

```bash
dotnet run --urls http://localhost:5000
curl -i http://localhost:5000/health/ready
# HTTP/1.1 200 OK
```

探针通过时返回 200，否则 503。加一个自己的操作并经 HTTP 调用，见[第一个应用](/getting-started/first-app)。

## 详细用法

### 命令行与 MCP stdio

命令行宿主用 `Host.CreateApplicationBuilder`，`Profiles.Minimal` 照样适用：

```csharp
using Microsoft.Extensions.Hosting;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Protocols.Mcp;

var builder = Host.CreateApplicationBuilder(args);
builder.AddXiHan(xihan => xihan.UseMinimalProfile().UseFeature<McpProtocolFeature>());
builder.Services.AddXiHanCommandLine();
return await builder.Build().RunXiHanCommandLineAsync(args);
```

框架示例 `samples/SimpleCli` 就是这个组合，见[命令行](/protocols/command-line)。

### 换本地化的实现

`InMemoryLocalizationFeature` 是 `role: default`：再 `UseFeature` 一个声明同一能力的显式 Provider 即顶替它，被顶替的默认实现不装配、不启动。例如改用数据库里的文案：

```csharp
builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<DatabaseLocalizationFeature>());
```

`DatabaseLocalizationFeature` 还依赖 `persistence.relational` 与 `caching.local`，Minimal 里没有它们，需要一并加入对应的特性，或直接从 [Profiles.Standard](/packages/profiles-standard) 起步。依赖缺失时启动失败并报 `KERNEL_CAPABILITY_001`，错误消息里写着缺哪个能力。详见 [Localization.Database](/packages/localization-database)。

### 不用组合包

`UseMinimalProfile()` 与下面的写法等价，项目引用 `Localization.InMemory` 与 `Hosting.AspNetCore` 后可以这样写：

```csharp
builder.AddXiHan(xihan => xihan.UseFeature<InMemoryLocalizationFeature>());
```

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `MinimalProfile` | 静态类，扩展方法 `UseMinimalProfile(this AppBuilder)` |

## 行为与限制

- 组合包不读配置，也不改任何默认值；各特性的配置节照常生效。
- 装配的 `InMemoryLocalizationFeature` 是 `role: default`，可被显式 Provider 顶替。
- 有了默认本地化，`KernelMessages.ManifestEmpty.L()`、`Error.Message` 与 Problem Details 的 `detail` 都有文案，缺省区域 `en-US`；宿主在 Ingress 把 `Accept-Language` 协商进 Baggage `xihan.locale`。
- 稳定性按组成部分里最低的一级算：组合包本身是 Preview。
- 组合包本身支持 Native AOT；之后加入的 Provider 是否支持，看各自包页的信息表。

## 进阶与大型项目

- **多环境**：尽量让各环境装配同样的特性，差异放进配置：`appsettings.{环境}.json`、环境变量与[配置目录](/configuration/config-directory)，这样开发环境测到的能力图谱就是生产的。确需按运行环境换实现时（如只在集群里可用的 Lease 选举），按运行环境判断后再 `UseFeature`，写法见 [Profiles.Full](/packages/profiles-full#进阶与大型项目)。
- **配置中心与密钥**：需要 Nacos 或自己的配置中心时，在 `AddXiHan` 之前把配置源加到 `builder.Configuration` 上，见[远程配置与密钥](/configuration/remote)；连接串与口令交给密钥库或[资源绑定](/configuration/bindings)。
- **Kubernetes 与 ConfigMap**：ConfigMap 挂成目录、用 `XIHAN_CONFIG_PATH` 指过去，宿主自动装载并热更新，见[配置目录与热更新](/configuration/config-directory)；探针用 `MapXiHanHealth()` 映射，部署产物由 `xihan pack` 生成，见[部署与打包](/deployment/pack)。
- **长大以后**：服务需要持久化、缓存这些子系统时，把包引用换成 `Profiles.Standard`、`UseMinimalProfile()` 换成 `UseStandardProfile()` 即可，已有的 `UseFeature` 不用动。

## 扩展与二次开发

组合包只是 `AppBuilder` 的扩展方法。团队里多个服务用同一组特性时，写一个自己的组合方法，放进公司内部的共享包：

```csharp
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Protocols.Http;

namespace Contoso.Platform;

public static class EdgeProfile
{
    public static AppBuilder UseEdgeProfile(this AppBuilder builder)
        => builder
            .UseMinimalProfile()
            .UseFeature<HttpProtocolFeature>();
}
```

同一个特性不要加两次：两个特性实例的清单 ID 相同，启动时报 `KERNEL_CAPABILITY_005`。写自己的能力包与 Provider 见[写一个特性](/extending/feature)与[写一个 Provider](/extending/provider)。

## 常见问题

### Minimal 能不能不带 ASP.NET Core

不能。`Profiles.Minimal` 引用了 `Hosting.AspNetCore`，命令行程序也会带上它。对体积敏感的命令行程序可以不用组合包，直接引用 `Kernel`、`Hosting.CommandLine` 与需要的单包。

### 用了 Minimal，HTTP 请求为什么 404

Minimal 不含 HTTP 协议适配器。加 `Protocols.Http`，`UseFeature<HttpProtocolFeature>()`，并在 `UseXiHan()` 之后调用 `app.MapXiHanOperations()`。

### 错误响应里的 detail 是英文

缺省区域是 `en-US`。请求带 `Accept-Language`（如 `zh-CN`）时按调用方语言翻译；要改缺省区域，见[国际化](/common/localization)。

## 延伸阅读

- [组合包与选包](/getting-started/profiles)：从组合包到 Provider 的完整选包顺序
- [Profiles.Standard](/packages/profiles-standard)、[Profiles.Full](/packages/profiles-full)
- [能力包与清单](/startup/features)：`role: default` 与顶替规则
- [ASP.NET Core 宿主](/web/hosting)、[Localization.InMemory](/packages/localization-inmemory)
- [渐进式框架](/concepts/progressive)、[模块化](/concepts/modularity)
