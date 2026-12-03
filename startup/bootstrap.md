来源：https://framework.docs.xihanfun.com/startup/bootstrap

# 装配入口

这一页讲 XiHan 应用怎样被「装起来」：`AddXiHan` 在两种宿主构建器上的写法、回调里的 `AppBuilder` 能做什么、装配与启动分几步发生、运行期的 `App` 句柄提供哪些信息，以及启动 Banner 与启动日志怎么读。读完这页，你能从一个空的 ASP.NET Core 项目或通用宿主项目开始把框架接进去，并确认装配结果与自己的预期一致。前置知识是[第一个应用](/getting-started/first-app)与[核心概念](/getting-started/concepts)。

## 概念

一个应用由内核、宿主、若干子系统的实现与业务能力包组成。如果让每个包各自往 `IServiceCollection` 里注册服务、各自往 ASP.NET Core 管道里挂中间件，启动顺序、依赖冲突与「换一个实现」都要靠调用方自己维护，出了问题只能逐个翻注册代码。

框架把装配收口到一个入口。在 `AddXiHan` 的回调里，应用只声明三件事：用哪些特性、哪些 Provider、改哪些管道细节。回调返回时，内核校验每份清单、求解能力图谱、按拓扑顺序调用每个特性的 `Configure`，再把结果注册进宿主的容器。装配的全部结果都能打印出来核对，不必猜。这就是[微内核](/concepts/microkernel)的装配方式：内核只管求解与编排，能力都在特性里，见[模块化](/concepts/modularity)。

> 图：AddXiHan 的回调与 Build 在宿主构建容器之前完成；特性在宿主的 StartingAsync 里按拓扑顺序启动，在 StoppedAsync 里逆序停止

图里有两个时间点要分清：

- **装配期**（`AddXiHan` 回调与 `AppBuilder.Build()`）：在宿主构建容器之前，只登记服务、中间件与权限，不连外部资源。错误在这里以 `FrameworkException` 抛出，进程不会带着错误的图谱继续。
- **运行期**（宿主启动之后）：特性按拓扑顺序启动、接收调用，停止时逆序停止。这一段的状态与失败处理见[生命周期与健康](/startup/lifecycle)。

### 两种宿主，一个入口

| 宿主 | 构建器 | `AddXiHan` 所在包与命名空间 | 之后还要做什么 |
| --- | --- | --- | --- |
| ASP.NET Core | `WebApplicationBuilder` | `XiHan.Framework.Hosting.AspNetCore` | `app.UseXiHan()` 把 HTTP 请求接进内核管道；按需 `app.MapXiHanHealth()`、`app.MapXiHanOperations()` |
| .NET 通用宿主（控制台、Worker、命令行） | `HostApplicationBuilder` | `XiHan.Framework.Hosting.CommandLine` | 命令行宿主再调用 `builder.Services.AddXiHanCommandLine()`，以 `RunXiHanCommandLineAsync(args)` 运行；Worker 由消息、作业或自己的后台服务发起调用 |
| 任何 `IHostApplicationBuilder` | 泛型 `AddXiHan<TBuilder>` | 内核包，`XiHan.Framework.Kernel.Hosting` | 同上，但不读配置目录、Banner 不带应用版本（见下表） |

三个重载的回调参数都是 `Action<AppBuilder>`，回调体完全相同，所以同一组特性可以不改一行地在 Web 与命令行两种宿主之间复用。XiHan 应用与宿主共用同一个服务集合和配置，随宿主启动与停止，没有第二个容器。

两个宿主包的重载在转调内核之前多做两件事，选哪一个按这张表：

| | `Hosting.AspNetCore` / `Hosting.CommandLine` 的 `AddXiHan` | 内核的泛型 `AddXiHan<TBuilder>` |
| --- | --- | --- |
| 配置目录 `XIHAN_CONFIG_PATH` | <span class="xd-good">读</span>：目录里的 JSON 文件紧接最后一个 appsettings 文件源插入，变化触发重载，见[配置目录与热更新](/configuration/config-directory) | <span class="xd-bad">不读</span> |
| Banner 的应用版本 | <span class="xd-good">有</span>：取入口程序集的 `AssemblyInformationalVersion`，去掉 `+` 之后的提交哈希 | <span class="xd-mid">只有应用名</span> |
| 适用 | 绝大多数应用 | 自己实现的宿主构建器、测试与工具 |

## 快速开始

装包（Web 应用用标准组合包与 HTTP 协议适配器）：

```bash
dotnet add package XiHan.Framework.Profiles.Standard
dotnet add package XiHan.Framework.Hosting.AspNetCore
dotnet add package XiHan.Framework.Protocols.Http
```

同一组特性在两种宿主上的 `Program.cs`（`GreetingsFeature` 是[第一个应用](/getting-started/first-app)里写的特性）：

::: code-group

```csharp{8-11} [Web：Program.cs]
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<GreetingsFeature>());

var app = builder.Build();

app.UseXiHan();               // 之后映射的端点都在内核管道的 Handle 阶段内执行
app.MapXiHanHealth();         // 探针，不经内核管道
app.MapXiHanOperations();     // 按操作登记表映射路由

app.Run();
```

```csharp{7-10} [命令行：Program.cs]
using Microsoft.Extensions.Hosting;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Profiles.Minimal;

var builder = Host.CreateApplicationBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<GreetingsFeature>());

builder.Services.AddXiHanCommandLine();

// 先启动宿主再执行命令，命令结束后按顺序停止宿主；返回值就是进程退出码
return await builder.Build().RunXiHanCommandLineAsync(args);
```

:::

命令行版本的完整写法（含 MCP stdio 与消息目录）在 `samples/SimpleCli`，命令的用法见[命令行宿主](/protocols/command-line#最小示例)。

运行 Web 版本（`dotnet run --urls http://localhost:5000`），控制台先打印 [Banner](#启动-banner)，随后启动日志打印 `Capability graph:`（能力图谱）与 `Pipeline:`（管道），读法见[启动日志怎么读](#启动日志怎么读)。再访问就绪探针：

```bash
curl -s localhost:5000/health/ready
```

```json
{ "status": "pass", "state": "Ready" }
```

`status` 是 `pass`、`state` 是 `Ready` 说明装配与启动都完成了。每个特性的状态由健康详情端点 `/health/details`（`MapXiHanHealthDetails()`）给出，见[生命周期与健康](/startup/lifecycle#探针端点)。

## 详细用法

### AppBuilder 能做什么

回调里拿到的 `AppBuilder` 是装配期唯一的入口，它的成员分三类：加特性、做选择、改管道。

| 成员 | 作用 |
| --- | --- |
| `UseFeature<TFeature>()` | 加入一个特性，要求公开的无参构造函数。组合包的 `UseMinimalProfile()`、`UseStandardProfile()`、`UseFullProfile()` 就是预先写好的一串 `UseFeature`，见[组合包与选包](/getting-started/profiles) |
| `UseFeature(IFeature feature)` | 加入已创建的实例，特性需要构造参数时用 |
| `UseProvider(capabilityId, manifestId)` | 指定某个能力由哪份清单提供，优先于配置 `XiHan:Providers`；两个参数在调用时就按文法校验，见[能力图谱与 Provider](/startup/capabilities) |
| `UseOptions(KernelOptions options)` | 用代码给出内核选项，整个替换配置节 `XiHan:Kernel`，见[用代码覆盖内核选项](#用代码覆盖内核选项) |
| `UseNodeRoles(NodeRoles roles)` | 用代码给出本节点的角色，替换配置 `XiHan:Hosting:Roles`（预览级），见[按节点角色启动](/startup/lifecycle#按节点角色启动) |
| `ConfigurePipeline(Action<PipelineBuilder>)` 与 `Pipeline` | 不经特性直接登记中间件或次序约束，归属为 `app`，见[执行管道](/startup/pipeline#登记中间件) |
| `UseServiceBindingRoot(directory)` | 改用别的目录读取 Service Binding，传 `null` 回到读环境变量，见[资源绑定](/configuration/bindings) |
| `Services`、`Configuration` | 宿主的服务集合与配置，与 `builder.Services`、`builder.Configuration` 是同一个对象 |
| `Build()` | 求解能力图谱并完成装配，返回 `ResolvedGraph`。由 `AddXiHan` 在回调返回后调用，应用不自己调用 |

特性的书写顺序只决定同一拓扑层次内的次序；依赖关系由清单决定，与写法无关。`Build()` 之后再调用任何成员都抛出 `KERNEL_HOSTING_004`（`The AppBuilder has already been built and can no longer be modified or built again.`）。

### 装配发生在什么时候

把上图摊成步骤，`AddXiHan` 只占前两步，之后的事由宿主与内核的宿主服务接手：

1. `AddXiHan` 回调：收集 `UseFeature`、`UseProvider`、`UseOptions` 与管道改动。此时什么都还没有注册。
2. 回调返回，`AppBuilder.Build()` 依次：
   - 读内核选项与节点角色；
   - 校验每份清单（内核自己的清单 `xihan.kernel.core` 排在最前），清单 ID 重复报 `KERNEL_CAPABILITY_005`；
   - 合并 `XiHan:Providers` 与 `UseProvider` 的选择，求解能力图谱并拓扑排序；
   - 解析资源绑定；
   - 开启 `UseBuiltInMiddleware` 时登记内置中间件（Observe、Deadline、Resilience、Validate）；
   - 按拓扑顺序逐个核对绑定、调用特性的 `Configure`；被让位（shadowed）的节点不调用 `Configure`；
   - 核对操作引用的权限码都已登记（`KERNEL_VALIDATION_005`）、要求授权时 Authorize 阶段有中间件（`KERNEL_VALIDATION_006`）；
   - 把按类型登记的中间件、`App`、权限表、操作登记表、`IInvocationAccessor` 与两个宿主服务注册进容器。
3. 宿主的 `builder.Build()` 构建容器。
4. 宿主启动：在 `IHostedLifecycleService.StartingAsync` 里先打印 Banner，内核的宿主服务再把图谱与管道写进启动日志、执行启动核对，然后按拓扑顺序启动特性，应用进入 `Ready` 或 `Degraded`。之后才轮到应用的其他宿主服务与 Web 服务器的 `StartAsync`。
5. 请求、命令、消息或作业进入，经 `App.InvokeAsync` 走完管道，见[执行管道](/startup/pipeline)。
6. 停止：其他宿主服务都停下之后（`StoppedAsync`），按逆拓扑顺序停止特性。

所以：服务注册写在特性的 `Configure` 里或 `builder.Services` 上都可以，但 `UseFeature` 必须在回调里完成。需要按环境选特性时，在回调里按配置分支，`AppBuilder.Configuration` 就是宿主配置：

```csharp
builder.AddXiHan(xihan =>
{
    xihan.UseStandardProfile().UseFeature<HttpProtocolFeature>();

    // 回调里可以读配置：报表模块只在开了开关的部署里装配
    if (xihan.Configuration.GetValue<bool>("Modules:Reports"))
    {
        xihan.UseFeature<ReportsFeature>();
    }
});
```

### App 对象

装配完成后容器里有一个单例 `App`（命名空间 `XiHan.Framework.Kernel.Hosting`），它是应用在运行期的句柄：

| 成员 | 内容 |
| --- | --- |
| `State` | 应用的聚合状态（`LifecycleState`），只有 `Ready` 与 `Degraded` 接收调用 |
| `Graph` | 已解析的能力图谱（`ResolvedGraph`），可按清单 ID 取节点 |
| `DescribeGraph()` | 图谱的文本，与启动日志、命令行宿主的 `graph` 命令输出相同 |
| `DescribePipeline()` | 管道的文本，与启动日志、`pipeline` 命令输出相同 |
| `Features` | 每个特性的状态（`FeatureStatus`：清单、状态、失败时的错误、是否托管、是否在本节点休眠） |
| `Health()` | 健康快照（`HealthSnapshot`），探针端点读的就是它 |
| `Contributions` | 全部 `IHealthContributor` 最近一次上报的条目 |
| `Bindings` | 解析出的资源绑定 |
| `Options` | 生效的 `KernelOptions` |
| `NodeRoles` | 本节点的角色（预览级） |
| `Pipeline` | 当前版本的管道委托；管道在运行期按归属改动后，下一次读取时重建 |
| `InvokeAsync(context, handler)` | 让一次调用经完整管道执行，处理器作为 Handle 阶段，返回 `Result`；应用不在服务状态时抛出 `FrameworkException`（`KERNEL_HOSTING_004`） |
| `CreateContext(scopedServices, cancellationToken)` / `CreateContext(scopedServices, options, cancellationToken)` | 静态方法，为自己发起的调用建一个 `InvocationContext`，选项 `InvocationContextOptions` 带截止时间、Baggage 与上游追踪，见[调用上下文](/startup/invocation-context) |

协议适配器与派发器用的就是 `InvokeAsync`；应用一般只读信息。下面把图谱与管道暴露成诊断端点，便于在运行中的实例上核对装配结果：

```csharp
using XiHan.Framework.Kernel.Hosting;

// 接上面的 Program.cs，放在 app.UseXiHan() 之后
var kernel = app.Services.GetRequiredService<App>();

app.MapGet("/diagnostics/graph", () => Results.Text(kernel.DescribeGraph()));
app.MapGet("/diagnostics/pipeline", () => Results.Text(kernel.DescribePipeline()));
```

::: warning 诊断端点要挂授权
这两个端点在 Handle 阶段内执行，会暴露装配了哪些特性与 Provider。生产环境给它们挂授权要求，写法见[端点里使用框架](/web/endpoints)。
:::

### 启动 Banner

宿主启动时，内核在任何特性启动之前向标准输出打印一段 Banner：

```text

   _  __ ______  _____    _   __
  | |/ //  _/ / / /   |  / | / /
  |   / / // /_/ / /| | /  |/ /
 /   |_/ // __  / ___ |/ /|  /
/_/|_/___/_/ /_/_/  |_/_/ |_/
XiHan Framework v<版本>
A fast, lightweight, efficient and thoughtful .NET framework: microkernel, capability graph, pipeline execution.

碧落降恩承淑颜，共挚崎缘挽曦寒。
迁般故事终成忆，谨此葳蕤换思短。
              —— 致她

Application: SimpleApp v<版本>
Environment: Development
Runtime: .NET <运行时版本> (X64)
OS: <操作系统描述>
```

| 行 | 来源 |
| --- | --- |
| Logo | 固定的字符画。写到没有重定向的控制台时按列做彩虹渐变（24 位色）；重定向到文件、管道或容器日志时不带颜色，设置了非空的环境变量 `NO_COLOR` 也不带 |
| 框架名与版本 | `FrameworkInfo.Name` 与 `FrameworkInfo.Version`，版本是构建期生成的常量，与包版本一致 |
| 标语与各行的标签 | 内核的消息键 `kernel.banner.*`，按默认区域翻译（`en-US`、`zh-CN` 等内置区域）；没有任何本地化实现时显示键名与参数，如 `kernel.banner.environment (environment=Development)` |
| 寄语 | 固定文本，与 Logo 一样不翻译 |
| 应用 | `IHostEnvironment.ApplicationName`；版本见上文[两种宿主，一个入口](#两种宿主-一个入口)的对比表 |
| 环境 | `IHostEnvironment.EnvironmentName` |
| 运行时与操作系统 | `RuntimeInformation` 给出的 .NET 描述、进程架构与操作系统描述 |

Banner 在 `StartingAsync` 里打印，早于所有宿主服务的 `StartAsync`，所以排在特性的启动日志与 Kestrel 的监听日志前面；整段一次写出，不会被并发的日志行拆开。`XiHan.Framework.Testing` 的 `TestHost` 不经宿主服务启动应用，不打印。

选项是 `StartupBannerOptions`（预览级），配置节 `XiHan:Kernel:Banner`：

| 键 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `Enabled` | `bool` | `true` | 是否打印；只接受 `true` / `false` |
| `Output` | `TextWriter?` | 标准输出 | 只能在代码里给，配置里没有对应的键；写到应用指定的其他写入器时一律不上色 |
| `ApplicationVersion` | `string?` | 宿主包读出的入口程序集版本 | 只能在代码里给 |

关闭它只要一个配置键，环境变量写成 `XiHan__Kernel__Banner__Enabled=false`：

```json
{ "XiHan": { "Kernel": { "Banner": { "Enabled": false } } } }
```

以 JSON 行收集 stdout 的部署（例如控制台日志用 JSON 格式化器）应关掉它，或者改写到别处：在 `AddXiHan` 之前登记自己的 `StartupBannerOptions`，宿主包与内核都用 `TryAdd` 登记，不覆盖已有的登记。自己登记的实例要自己填 `ApplicationVersion`，不填时应用一行只有应用名：

```csharp
using XiHan.Framework.Kernel.Hosting;

// 写到 stderr，仍然遵从配置开关 XiHan:Kernel:Banner:Enabled
builder.Services.AddSingleton(StartupBannerOptions.FromConfiguration(
    builder.Configuration,
    new StartupBannerOptions { Output = Console.Error, ApplicationVersion = "1.0.0" }));
builder.AddXiHan(xihan => xihan.UseStandardProfile());
```

命令行宿主不同：一条命令启动一次宿主，stdout 只承载命令的 JSON 输出与 `mcp` 的 stdio 消息流，所以 `AddXiHanCommandLine()` 移除已有的登记，换成缺省关闭、写 stderr 的选项，先于或晚于 `AddXiHan` 调用都一样。配置 `XiHan:Kernel:Banner:Enabled=true` 后 Banner 写到 stderr，stdout 仍然只有命令输出，见[命令行宿主](/protocols/command-line)。`xihan mcp` 内嵌的知识库应用不读配置，Banner 始终不打印，见 [Cli 包](/packages/cli#mcp)。

### 启动日志怎么读

内核的宿主服务在启动特性之前，以 Information 级别写三条日志：`Capability graph:` 后接图谱文本，`Pipeline:` 后接管道文本，节点角色不是「全部」时再写 `Node roles: <角色>.`。

图谱一节一个节点，节点行是「清单 ID 版本」加标记，下面逐行列出提供与依赖：

```text
xihan.kernel.core <版本>
  provides kernel.hosting@1
  …
xihan.persistence.inmemory <版本> (default) (shadowed)
  provides persistence.relational@1 (not selected)
  requires kernel.hosting@1 -> xihan.kernel.core
xihan.persistence.entityframeworkcore <版本>
  provides persistence.relational@1
  …
xihan.orders.core 1.0.0
  requires persistence.relational@1 -> xihan.persistence.entityframeworkcore
  requires messaging.queue@1? -> (missing, optional)
```

| 文本 | 含义 |
| --- | --- |
| `(default)` | 清单的 `Role` 是 `Default`：没有显式 Provider 时才被选中 |
| `(shadowed)` | 声明了能力却一个都没被选中，不装配、不启动 |
| `provides … (not selected)` | 这项能力由别的节点提供，本节点只为其余被选中的能力注册服务 |
| `requires kernel.hosting@1 -> xihan.kernel.core` | 依赖的去向：箭头右边是被选中的提供者的清单 ID |
| `requires messaging.queue@1? -> (missing, optional)` | 版本后的 `?` 表示可选依赖；缺失时声明它的特性进入 `Degraded` |

管道一行一个中间件：阶段名左对齐占 13 列，后接类型全名，顺序就是执行顺序，样例见[执行管道](/startup/pipeline#十一个阶段)。标记的来由与排序规则分别见[能力图谱与 Provider](/startup/capabilities)和[执行管道](/startup/pipeline#排序规则)。

### 用代码覆盖内核选项

内核自己的选项在配置节 `XiHan:Kernel`，键表见 [Kernel 包参考](/packages/kernel#配置)，超时与失败策略的取舍见[生命周期与健康](/startup/lifecycle#失败策略)。代码里用 `UseOptions` 给出选项，属性是 `TimeSpan` 与枚举：

```csharp
using XiHan.Framework.Kernel.Hosting;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseOptions(KernelOptions.FromConfiguration(xihan.Configuration) with
    {
        StartTimeout = TimeSpan.FromSeconds(60),
        FailurePolicy = FailurePolicy.IsolateFeature,
    }));
```

::: tip 先读配置再改
`UseOptions` 给出的实例整个替换配置节 `XiHan:Kernel`，配置里写的其他键不再生效。像上面这样先 `KernelOptions.FromConfiguration` 读出配置、再用 `with` 改需要的几项，运维仍能用配置调其余的键。
:::

其余配置节的写法见[配置模型与选项](/configuration/options)。

### 装配期的错误码

装配期的错误都在 `Build()` 里以 `FrameworkException` 抛出，进程不启动：

| 错误码 | 含义 |
| --- | --- |
| `PRIMITIVES_VALIDATION_001` | 清单字段之间的约束不合：插件没有隔离边界、非插件声明了隔离边界或权限、同一能力重复提供或依赖、绑定名重复、插件声明了节点角色。ID、版本这类单字段的格式更早，在创建清单时就以 `ArgumentException` 抛出 |
| `KERNEL_CAPABILITY_001` | 必需的能力没有提供者，或配置选了不存在、版本不符的清单 |
| `KERNEL_CAPABILITY_002` | 能力依赖成环，消息列出环上的清单 ID |
| `KERNEL_CAPABILITY_003` | 有同 ID 的能力，但版本与要求不符 |
| `KERNEL_CAPABILITY_004` | 同一能力有多个候选且没有指定，消息给出要写的配置键 |
| `KERNEL_CAPABILITY_005` | 同一清单 ID 出现两次（通常是同一特性加了两次） |
| `KERNEL_HOSTING_001` | 清单声明的必需绑定没有内容，或类型与清单不符 |
| `KERNEL_HOSTING_004` | `Build()` 之后又改 `AppBuilder` |
| `KERNEL_HOSTING_005` | 绑定目录超过大小或条目数的上限 |
| `KERNEL_HOSTING_006` | `XiHan:Hosting:Roles` 写法不合法 |
| `KERNEL_PIPELINE_001` – `003` | 中间件次序约束成环、阶段名未知、重复登记或约束目标不对，见[执行管道](/startup/pipeline) |
| `KERNEL_VALIDATION_005` | 操作引用了未登记的权限码 |
| `KERNEL_VALIDATION_006` | 操作声明了权限或策略，Authorize 阶段却没有中间件 |
| 配置值错误（`ArgumentException`） | `XiHan:Kernel` 下的值不合法，消息形如 `'XiHan:Kernel:StartTimeoutSeconds' must be …, but was '…'.` |

能力求解类错误的细节见[能力图谱与 Provider](/startup/capabilities#错误码)，启动期与运行期的错误见[生命周期与健康](/startup/lifecycle)。

## 进阶与大型项目

### 按业务模块打包特性

模块多了以后，`Program.cs` 里一长串 `UseFeature` 不好维护，也容易漏。照组合包的做法，每个业务模块在自己的程序集里提供一个 `AppBuilder` 扩展方法，把本模块的特性一起加进去：

```csharp
using XiHan.Framework.Kernel.Hosting;

namespace Contoso.Orders;

public static class OrdersModule
{
    // 订单模块的全部特性：契约、实现与报表
    public static AppBuilder UseOrdersModule(this AppBuilder xihan)
        => xihan
            .UseFeature<OrdersFeature>()
            .UseFeature<OrderReportsFeature>();
}
```

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseOrdersModule()
    .UseInventoryModule());
```

模块之间的依赖仍然写在各自特性的清单里，不靠扩展方法的调用顺序。两个模块都加了同一个特性时会报 `KERNEL_CAPABILITY_005`，所以扩展方法只加本模块自己的特性，公共能力交给组合包或宿主的 `Program.cs`。

### 一份代码，按节点角色部署

Web 节点与后台作业节点通常是同一个程序集、不同的部署：装配相同的特性，用 `XiHan:Hosting:Roles` 决定哪些特性在本节点启动。这样图谱、权限表与操作登记表在所有节点上一致，只有声明了节点角色的特性在别的节点上休眠，见[按节点角色启动](/startup/lifecycle#按节点角色启动)。不要用配置开关在不同节点上装配不同的特性集合，那会让同一个操作在不同节点上可见性不同。

### 启动诊断与运维

- **先打印、再启动**：图谱与管道在任何特性启动之前写进日志。启动卡住或失败时，先看这两段与最后一条 `Feature '<清单 ID>' entered state '…'.` 日志，就知道停在哪个特性。
- **不启动也能看**：命令行宿主的 `graph` 与 `pipeline` 命令（经 `xihan` 工具转发即 `xihan graph`）只打印装配结果，适合在 CI 里把输出存成文件、与上一次比对，装配上的变化在评审时就能看到。
- **运行中核对**：用上文的诊断端点或健康详情端点，对照运行中的实例与预期是否一致。
- **容器日志**：以 JSON 收集 stdout 时关掉 Banner 或改写到 stderr；`NO_COLOR` 只去掉颜色，不关闭 Banner。
- **超时**：特性的启动受 `XiHan:Kernel:StartTimeoutSeconds` 约束；启动慢的特性（预热缓存、建连接池）要么调大它，要么把慢的部分放进后台循环，不要拖住整个应用的就绪，见[生命周期与健康](/startup/lifecycle#特性里的后台循环)。

## 扩展与二次开发

| 扩展点 | 怎么用 |
| --- | --- |
| 自己的特性 | 实现 `IFeature`，在清单里声明提供与依赖，在 `Configure` 里登记服务、中间件与操作，见[特性与清单](/startup/features) |
| 自己的「组合包」 | 写 `AppBuilder` 的扩展方法，返回同一个 `AppBuilder` 以便链式调用，见上文[按业务模块打包特性](#按业务模块打包特性) |
| 替换某项能力的实现 | 加入 Provider 特性，或用 `UseProvider` / `XiHan:Providers` 指定，见[能力图谱与 Provider](/startup/capabilities) |
| 应用自己的中间件 | `ConfigurePipeline(p => p.UseAt<T>(stage, placement))`，见[执行管道](/startup/pipeline#登记中间件) |
| Banner 的输出位置与版本 | 在 `AddXiHan` 之前登记自己的 `StartupBannerOptions` |
| 自己的宿主构建器 | 实现 `IHostApplicationBuilder` 后直接用内核的泛型 `AddXiHan`；要配置目录时自己按 `ConfigurationDirectory.Resolve()`（预览级）列出的文件加 JSON 配置源 |

## 常见问题

### 组合包已经包含的特性，我再 `UseFeature` 一次会怎样

同一特性加入两次意味着两份相同的清单 ID，`Build()` 报 `KERNEL_CAPABILITY_005`（`Manifest ID '<清单 ID>' is used by more than one feature.`）。要换实现时不是移除组合包里的默认实现，而是加入 Provider 特性，让能力图谱按角色规则顶替它，见[能力图谱与 Provider](/startup/capabilities)。

### 忘了调用 `app.UseXiHan()` 会怎样

应用照常启动，探针与操作端点也能映射，但 HTTP 请求不会进入内核管道：认证、租户、授权、事务都不执行，端点里 `HttpContext.FindXiHanContext()` 为无值。`UseXiHan()` 要放在路由之后、端点之前；`WebApplication` 已经在管道开头加了路由，按示例的位置调用即可。

### 没有 Web 也没有命令行，Worker 服务怎么发起调用

在 `HostApplicationBuilder` 上 `AddXiHan` 即可。进入管道的方式有三种：装配消息能力，让消息派发器为每条消息建调用；装配调度能力，让作业派发器为每次运行建调用；或者在自己的后台服务里创建服务作用域，用 `App.CreateContext` 建上下文并调用 `App.InvokeAsync`，写法见[调用上下文](/startup/invocation-context#自己发起调用)。

### 装配失败时怎么定位

`Build()` 抛出的 `FrameworkException` 带错误码与冲突双方的清单 ID，对照上文[装配期的错误码](#装配期的错误码)。把特性逐个加回去，用命令行宿主的 `graph` 命令对照输出，通常几分钟内能定位。

### Banner 里的中文寄语显示成问号

框架不改 `Console.OutputEncoding`。Windows 上控制台的输出代码页没有中文字符（例如英文系统的 437）时，寄语与中文标签会显示成 `?`；stdout 重定向到文件或管道时也按这个代码页编码（中文系统是 GBK），按 UTF-8 读就是乱码。在 `Program.cs` 开头写 `Console.OutputEncoding = System.Text.Encoding.UTF8;`，或者在终端里先执行 `chcp 65001`。Linux、macOS 与容器里是 UTF-8，不受影响。

### Banner 的 Logo 显示成一串转义字符

Logo 的颜色是 ANSI 24 位色序列。Windows Terminal、VS Code 终端与 Linux、macOS 的终端都能显示；没有开启虚拟终端处理的 Windows 控制台窗口（conhost）会原样显示序列。换用 Windows Terminal，或设置环境变量 `NO_COLOR=1` 去掉颜色。

## 延伸阅读

- 包参考：[Kernel](/packages/kernel)、[Primitives](/packages/primitives)、[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Hosting.CommandLine](/packages/hosting-commandline)、[Profiles.Minimal](/packages/profiles-minimal)、[Profiles.Standard](/packages/profiles-standard)、[Profiles.Full](/packages/profiles-full)
- 下一页：[特性与清单](/startup/features)，看 `UseFeature` 加入的东西长什么样
- 宿主细节：[ASP.NET Core 宿主](/web/hosting)、[命令行宿主](/protocols/command-line)
- 概念：[微内核](/concepts/microkernel)、[模块化](/concepts/modularity)、[依赖注入](/concepts/dependency-injection)
- 官方文档：[.NET 通用主机](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/generic-host)、[ASP.NET Core 中的 WebApplication 与 WebApplicationBuilder](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/minimal-apis/webapplication)
