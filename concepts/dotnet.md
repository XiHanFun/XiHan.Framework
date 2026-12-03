来源：https://framework.docs.xihanfun.com/concepts/dotnet

# .NET 与 ASP.NET Core

这一页讲框架的 .NET 参考实现跑在什么之上：.NET 运行时与 SDK、NuGet、通用主机、Kestrel、ASP.NET Core 的中间件与最小 API、源生成器与 Native AOT。读完你能说清一个 XiHan 应用从 `dotnet run` 到处理第一个请求经过了哪几层，也知道什么时候值得发布成 Native AOT。

## 概念

### 运行时与 SDK

.NET 是微软主导的开源、跨平台开发平台，一份代码可以运行在 Windows、Linux 与 macOS 上。它分成两部分：

- **运行时**：负责把编译好的中间语言（IL）变成本机指令并执行。核心是公共语言运行时（CLR），提供类型系统、垃圾回收（GC）、异常与线程；默认用 JIT（即时编译）在方法第一次调用时编译成本机代码。运行时之上是基础类库（BCL），JSON、网络、加密、集合、异步这些常用能力都在里面。
- **SDK**：开发时用的工具集，包括 `dotnet` 命令行、MSBuild 构建引擎与 Roslyn 编译器。项目文件里的 `TargetFramework`（目标框架，如 `net10.0`）决定代码面向哪个版本的运行时；仓库根的 `global.json` 可以锁定用哪个 SDK 构建。

.NET 每年发布一个大版本，偶数版本是长期支持（LTS）版本，奇数版本是标准期支持（STS）版本。企业项目一般跟 LTS 走。

### NuGet

NuGet 是 .NET 的包管理器。库以 `.nupkg` 包的形式发布到 nuget.org 或私有源，项目用 `dotnet add package <包 ID>` 引用，还原时自动拉取传递依赖。一个包可以同时带多个目标框架的程序集，还可以附带分析器与源生成器，后者只在编译时运行、不进入应用的运行期依赖。

### 通用主机

通用主机（Generic Host）是 .NET 应用的「骨架」，把每个应用都要的四件事收在一起：依赖注入容器、配置（appsettings、环境变量、命令行参数）、日志，以及启动与优雅停止。Web 应用、后台服务和命令行工具都可以建在它上面，写法一致：先建一个构建器（`IHostApplicationBuilder`），往服务集合里注册东西，再构建出主机运行。依赖注入本身的概念见[依赖注入与控制反转](/concepts/dependency-injection)。

### ASP.NET Core、Kestrel 与中间件

ASP.NET Core 是 .NET 上的 Web 框架，建在通用主机之上。一个 HTTP 请求的处理路径是：

1. **Kestrel** 接收连接。它是 ASP.NET Core 自带的跨平台 Web 服务器，支持 HTTP/1.1、HTTP/2 与 HTTP/3，可以直接面向公网，也常放在 Nginx、云负载均衡这类反向代理后面。
2. **中间件管道**：请求依次经过一串中间件，每个中间件可以处理请求、调用下一个、或者直接短路返回。认证、静态文件、CORS、异常处理都是中间件。顺序由注册顺序决定，概念见[管道与中间件](/concepts/middleware)。
3. **路由**把请求匹配到一个**端点**，端点执行业务并写出响应。

端点有两种主流写法。**最小 API** 用 `app.MapGet("/path", handler)` 这样的一行把路由和处理函数绑在一起，代码少、启动快；**控制器**（MVC）把一组相关的动作写成一个类，靠特性标注路由与绑定，适合习惯分层组织的大型项目。

### 源生成器

源生成器（Source Generator）是 Roslyn 编译器的扩展：在编译过程中读取你的代码，生成新的 C# 源文件一起编译。过去要在运行期用反射扫描类型、读特性、拼装对象的工作，可以提前到编译期做完。常见的例子：

| 生成器 | 替代了什么 |
| --- | --- |
| System.Text.Json 源生成（`JsonSerializerContext`） | 运行期反射读取类型的属性来序列化 |
| 请求委托生成器（RDG，`EnableRequestDelegateGenerator`） | 运行期为最小 API 的处理函数动态生成参数绑定代码 |
| `[LoggerMessage]` | 每次记日志时解析消息模板、装箱参数 |
| `[GeneratedRegex]` | 运行期编译正则表达式 |

好处是启动更快、没有反射带来的不确定性，错误在编译时就暴露；代价是只能处理编译时已知的类型，生成的代码也需要学会去读。

### Native AOT

Native AOT（预先编译）在发布时就把整个应用连同用到的运行时编译成一个本机可执行文件，运行时用不到 JIT。它启动快、内存占用低、不依赖目标机器装 .NET，适合容器、Serverless 与边缘设备。代价是运行期不能再生成代码：依赖反射发现类型、`Reflection.Emit`、动态加载程序集的库都用不了，发布前还会裁剪掉没有用到的代码。所以能不能发布 Native AOT，取决于应用自己和全部依赖是否「AOT 兼容」。

## 优缺点与适用场景

| 方面 | 优势 | 要付出的 |
| --- | --- | --- |
| 性能 | Kestrel 与运行时持续优化，吞吐与延迟在主流后端技术里处于前列 | 想榨干性能需要理解异步、内存分配与 GC |
| 工程化 | 强类型、编译期检查、分析器与源生成器，大型团队也能保持一致 | 比脚本语言多一层编译与项目文件 |
| 生态 | 官方提供 Web、数据访问、日志、配置、gRPC、OpenTelemetry 等一整套基础设施 | 部分领域的第三方库不如 Java、Python 丰富 |
| 部署 | 跨平台，可发布成框架依赖、自包含或 Native AOT | Native AOT 对依赖有限制 |

**适合**：企业中后台与 SaaS 后端、高并发 API、微服务与云原生部署、需要长期维护的项目。**不太适合**：团队完全没有 .NET 背景且没有学习预算、只写几十行的一次性脚本、强依赖某个只有其他语言才有的库。

## 怎么取舍

**最小 API 还是控制器**：新项目优先最小 API，它与 Native AOT 和源生成配合得更好；已有大量控制器代码的项目不必为此重写。还有第三条路，就是不手写端点、由契约生成，见[动态 API](/concepts/dynamic-api)。

**JIT 还是 Native AOT**：

> 图：三种发布方式的取舍：默认的框架依赖发布最省事，Native AOT 换来启动与内存优势，代价是不能用运行期生成代码的库

默认用框架依赖或自包含发布即可，开发与排障都最省事。冷启动敏感（Serverless、按需扩缩的容器、命令行工具）、内存紧张，并且全部依赖都声明了 AOT 兼容时，再上 Native AOT。不要为了 AOT 放弃必需的库，先核对依赖清单。

## 本框架怎么落地

> 图：运行期从下往上逐层建立：框架的内核与宿主建在通用主机和 ASP.NET Core 之上；源生成器与分析器只在构建期参与，不进入运行期

### 目标框架

框架的全部包以 .NET 10 为目标（`framework/Directory.Build.props` 里的 `TargetFramework` 是 `net10.0`），只提供这一个目标框架的程序集，所以应用也要以 `net10.0` 为目标、用 .NET 10 SDK 构建。框架仓库的 `global.json` 锁定一个 SDK 功能带，只允许在同一功能带内向更新的补丁滚动，CI 按它精确安装 SDK。环境要求与安装步骤见[环境与安装](/getting-started/installation)。

### 包与 NuGet

每个能力是一个 NuGet 包，包 ID 形如 `XiHan.Framework.<领域>[.<角色>]`（`XiHan.Framework.Caching.Redis`），所有包共享一条版本线。不想逐个挑包时，从组合包开始：

```bash
dotnet add package XiHan.Framework.Profiles.Standard
```

`Profiles.Minimal`、`Profiles.Standard`、`Profiles.Full` 各含哪些包见[组合包与选包](/getting-started/profiles)，全部包见[包参考](/packages/)。

### 建在通用主机与 ASP.NET Core 之上

内核的入口 `AddXiHan` 是 `IHostApplicationBuilder` 上的扩展方法：XiHan 应用与宿主共用同一个服务集合和配置，随宿主一起启动、一起停止，不另起容器。宿主有两种：

::: code-group

```csharp [Web 应用]
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);

// 装配特性：内核、宿主与各子系统的内存默认实现，再加 HTTP 协议适配器
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>());

var app = builder.Build();

app.UseXiHan();             // 之后的中间件与端点都在内核管道的 Handle 阶段内执行
app.MapXiHanHealth();       // /health/startup、/health/ready、/health/live
app.MapXiHanOperations();   // 操作契约映射成 HTTP 端点

app.Run();
```

```csharp [命令行工具]
using Microsoft.Extensions.Hosting;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Profiles.Minimal;

// 通用主机，不经 Kestrel：同一份操作契约成为命令
var builder = Host.CreateApplicationBuilder(args);

builder.AddXiHan(xihan => xihan.UseMinimalProfile());
builder.Services.AddXiHanCommandLine();

return await builder.Build().RunXiHanCommandLineAsync(args);
```

:::

Web 应用由 `Hosting.AspNetCore` 承载，它以共享框架的方式引用 ASP.NET Core（`Microsoft.AspNetCore.App`）：

- `WebApplicationBuilder.AddXiHan(...)` 先把环境变量 `XIHAN_CONFIG_PATH` 指向的目录装载成可重载的配置源，再交给内核的 `AddXiHan`，见[配置目录与热更新](/configuration/config-directory)。
- `UseXiHan()` 本身是一个 ASP.NET Core 中间件。它把请求头翻译成调用上下文，然后让它之后的 ASP.NET Core 中间件与端点作为内核管道的 Handle 阶段执行；失败结果写成 RFC 9457 Problem Details，见 [HTTP](/concepts/http)。

这里有两条管道：ASP.NET Core 的中间件管道只服务 HTTP，顺序由你注册的顺序决定；内核的执行管道有固定的十一个阶段，HTTP、gRPC、MCP、命令行、消息投递走的是同一条（[执行管道](/startup/pipeline)）。认证、租户、授权、校验、事务放在内核管道里，换一种协议不用重写。

命令行工具由 `Hosting.CommandLine` 承载，它只依赖通用主机（`Microsoft.Extensions.Hosting`），不依赖 ASP.NET Core，见[命令行宿主](/protocols/command-line)。

Kestrel 由 ASP.NET Core 按它自己的方式配置（`appsettings.json` 的 `Kestrel:Endpoints`），框架不另包一层。要用 gRPC 时需要一个 HTTP/2 端点，见 [gRPC](/concepts/grpc)。

### 最小 API 与操作端点并存

`MapXiHanOperations()` 不是在启动时为每个操作调一次 `MapPost`，而是向路由系统登记一个端点数据源：操作登记表变化时（插件在运行期加载或卸载），路由随之出现或消失。手写的最小 API 端点照常用 `app.MapGet` 等方法映射，写在 `UseXiHan()` 之后就同样处于内核管道内，能读调用上下文、挂权限要求，见[端点里使用框架](/web/endpoints)。什么时候写操作、什么时候手写端点，见[动态 API](/concepts/dynamic-api)。

### 源生成器与分析器

框架把能在编译期做的事都放在编译期，内核运行期不用反射扫描程序集：

| 组件 | 在编译期做什么 | 使用方 |
| --- | --- | --- |
| `Kernel.Generators` | 从 `[Operation]` 生成操作登记代码 `GeneratedOperations` 与请求、响应的 JSON Schema | 每个声明操作契约的项目，见 [Kernel.Generators](/packages/kernel-generators) |
| `Persistence.Generators` | 从实体类生成仓储登记、EF Core 实体登记与过滤规约 | 用持久化的项目，见 [Persistence.Generators](/packages/persistence-generators) |
| `Kernel.Analyzers` | 检查稳定性标注、类型命名、原语层与内核零反射等框架规则 | 全部框架包；应用引用后也能挡住对内部 API 的使用，见 [Kernel.Analyzers](/packages/kernel-analyzers) |
| System.Text.Json 源生成 | 操作的请求与响应类型登记进项目的 `JsonSerializerContext`，生成器与宿主都从它取序列化元数据 | 应用自己，见 [JSON 序列化与 Native AOT](/common/serialization) |
| 请求委托生成器 | 项目开启 `EnableRequestDelegateGenerator` 后，最小 API 端点的绑定代码在编译期生成 | 应用自己的端点 |

两个框架生成器以 `netstandard2.0` 发布、只在构建期运行，不进入应用的运行期依赖。

### Native AOT

框架的正式包默认声明 AOT 兼容（`IsAotCompatible`），构建时开着 AOT 分析器、警告即错误；原语层与内核零反射，框架代码里只有 `Plugins.InProcess` 为加载插件程序集而使用反射。依赖了未声明 AOT 兼容的第三方库的包关掉了这个声明，例如 `Caching.Redis`、`Messaging.Kafka`、`Messaging.RabbitMQ`、`Persistence.EntityFrameworkCore`、`Persistence.SqlSugar`、`Security.Jwt`、`ObjectStorage.S3` 与几个插件宿主包，完整清单见 [JSON 序列化与 Native AOT](/common/serialization#包的-aot-兼容性)。

示例应用 SimpleApp 在项目文件里声明了 Native AOT 发布，CI 每次都以 Native AOT 发布它做冒烟检查：

```xml
<PropertyGroup>
  <!-- 最小 API 的端点委托在编译期生成，去掉反射绑定 -->
  <EnableRequestDelegateGenerator>true</EnableRequestDelegateGenerator>
  <PublishAot>true</PublishAot>
</PropertyGroup>
```

`PublishAot` 要写在项目文件里，不要写在命令行上：命令行的全局属性会传给以 `netstandard2.0` 发布的分析器与生成器，导致发布失败。应用的发布步骤见 [JSON 序列化与 Native AOT](/common/serialization#发布-aot-应用)。

## 常见问题

### 能用 .NET 8 或 .NET 9 吗

不能。框架的包只带 `net10.0` 的程序集，引用它们的项目必须以 `net10.0` 或更高为目标。

### 一定要用 Visual Studio 吗

不用。`dotnet` 命令行加任意编辑器（VS Code、Rider 等）就能开发、构建与调试，文档里的命令都按命令行写。

### 一定要发布成 Native AOT 吗

不用。框架在 JIT 下照常运行，AOT 只是一个可选的发布方式。需要用 Redis、EF Core 这类不兼容 AOT 的 Provider 时，按普通方式发布即可。

### 只写命令行工具，也要带上 ASP.NET Core 吗

命令行宿主 `Hosting.CommandLine` 本身不依赖 ASP.NET Core。各组合包都包含 `Hosting.AspNetCore`，协议适配器（包括 MCP）也以共享框架引用 ASP.NET Core，所以用了组合包或协议适配器时会带上它。

## 延伸阅读

- 站内：[环境与安装](/getting-started/installation)、[ASP.NET Core 宿主](/web/hosting)、[命令行宿主](/protocols/command-line)、[执行管道](/startup/pipeline)、[JSON 序列化与 Native AOT](/common/serialization)
- 相关概念：[HTTP](/concepts/http)、[依赖注入与控制反转](/concepts/dependency-injection)、[管道与中间件](/concepts/middleware)、[动态 API](/concepts/dynamic-api)
- [.NET 简介](https://learn.microsoft.com/zh-cn/dotnet/core/introduction)
- [.NET SDK 概述](https://learn.microsoft.com/zh-cn/dotnet/core/sdk) 与 [global.json 概述](https://learn.microsoft.com/zh-cn/dotnet/core/tools/global-json)
- [.NET 发布与支持策略](https://learn.microsoft.com/zh-cn/dotnet/core/releases-and-support)
- [NuGet 简介](https://learn.microsoft.com/zh-cn/nuget/what-is-nuget)
- [.NET 通用主机](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/generic-host)
- [ASP.NET Core 概述](https://learn.microsoft.com/zh-cn/aspnet/core/overview)、[Kestrel Web 服务器](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/servers/kestrel)、[ASP.NET Core 中间件](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/middleware/)、[最小 API 概述](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/minimal-apis/overview)
- [源生成器概述](https://learn.microsoft.com/zh-cn/dotnet/csharp/roslyn-sdk/source-generators-overview)、[System.Text.Json 源生成](https://learn.microsoft.com/zh-cn/dotnet/standard/serialization/system-text-json/source-generation)、[请求委托生成器](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/aot/request-delegate-generator/rdg)
- [Native AOT 部署](https://learn.microsoft.com/zh-cn/dotnet/core/deploying/native-aot/)、[ASP.NET Core 对 Native AOT 的支持](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/native-aot)
