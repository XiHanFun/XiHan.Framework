来源：https://framework.docs.xihanfun.com/packages/plugins-inprocess

# XiHan.Framework.Plugins.InProcess

进程内插件宿主（`isolation: in-process`）：用可收集的 `AssemblyLoadContext` 加载插件程序集，为每个插件建立独立的服务容器，负责启动、停止、卸载与状态上报。适用于受信任的 .NET 扩展，不适用于 Native AOT 应用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Plugins.InProcess` |
| 环层 | Ring 5（协议与插件） |
| 能力 | —（插件清单依赖内核提供的 `kernel.plugins@1`） |
| 特性入口 | —（应用直接创建 `InProcessPluginHost`） |
| 配置节 | — |
| 依赖 | `XiHan.Framework.Kernel`；`Microsoft.Extensions.DependencyInjection` |
| AOT | 不兼容（框架里唯一允许运行期反射的包，构造函数标注 `RequiresDynamicCode` / `RequiresUnreferencedCode`） |
| 稳定性 | Preview |

## 概念

`InProcessPluginHost` 实现内核的 `IPluginHost`。插件与宿主在同一个进程里，调用就是普通的方法调用，没有序列化与进程间通信的开销；代价是插件崩溃、死循环或内存泄漏都直接影响宿主，所以只放受信任的代码。

每个插件在自己的可收集加载上下文里运行。上下文把名字以 `XiHan.Framework.`、`Microsoft.Extensions.`、`System.`、`netstandard`、`mscorlib` 开头的程序集交给默认上下文，保证 `IPlugin` 等契约类型与宿主是同一个类型；插件的私有托管与原生依赖按它自己的 `.deps.json` 在插件目录里解析，两个插件可以带同一个第三方库的不同版本：

> 图：进程内插件在自己的可收集加载上下文里运行：框架与基础库跟宿主共享同一份类型，私有依赖按插件的 .deps.json 单独解析，服务进插件自己的容器

插件拿到的 `PluginContext` 含清单、插件自己的 `IServiceCollection`、宿主配置的只读视图、授予的权限与绑定根目录 `ServiceBindingRoot`。插件容器不能解析宿主服务；`PluginContext.Pipeline` 恒为 `null`，插件不能贡献中间件，也不能向宿主登记操作。

| 场景 | 选择 |
| --- | --- |
| 受信任的 .NET 程序集，要与主程序分开部署、按需装卸 | 本包 |
| 代码不受信任，或要在管道阶段插入逻辑 | [Plugins.Wasm](./plugins-wasm) |
| 用其他语言写，或要独立进程与独立依赖、对外提供操作 | [Plugins.OutOfProcess](./plugins-outofprocess) |

三种隔离级别的完整对比见[隔离级别与清单](/plugins/overview)。

## 快速开始

```bash
dotnet add package XiHan.Framework.Plugins.InProcess
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。

### 写插件

插件是一个类库：项目设 `<EnableDynamicLoading>true</EnableDynamicLoading>`，引用 `XiHan.Framework.Kernel`，把 `xihan.manifest.json` 复制到输出目录。清单的 `package` 是程序集名（宿主找 `<package>.dll`），`entry` 是入口类型的全名：

```json
{
  "$schema": "https://spec.xihanfun.com/manifest/v1.json",
  "id": "xihan.reports.plugin",
  "package": "ReportPlugin",
  "version": "1.0.0",
  "primitives": "1",
  "stability": "experimental",
  "kind": "plugin",
  "isolation": "in-process",
  "requires": [ { "id": "kernel.plugins", "version": "1" } ],
  "permissions": [ "capability:kernel.diagnostics" ],
  "entry": "ReportPlugin.ReportPlugin"
}
```

入口类型实现 `IPlugin`，自带的清单与文件一致：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace ReportPlugin;

public sealed class ReportPlugin : IPlugin
{
    // 与插件目录里的 xihan.manifest.json 一致：宿主核对两者的 ID
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.reports.plugin",
        Package = "ReportPlugin",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Plugin,
        Isolation = PluginIsolation.InProcess,
        Requires = [new CapabilityRequirement(KernelCapabilities.Plugins, KernelCapabilities.Version)],
        Permissions = ["capability:kernel.diagnostics"],
        Entry = "ReportPlugin.ReportPlugin",
    };

    public void Configure(PluginContext context)
    {
        // 宿主加载前已核对过权限，这里演示插件在运行期自查
        if (!context.Permissions.IsGranted("capability:kernel.diagnostics"))
        {
            throw new FrameworkException("REPORTS_DENIED_001", "The host has not granted access to the diagnostics capability.");
        }

        // 读插件自己的配置：宿主配置的只读视图
        var title = context.Configuration["Reports:Title"] ?? "Report";
        context.Services.AddSingleton(new ReportOptions(title));
        context.Services.AddSingleton<ReportCounter>();
    }

    public Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        // 插件容器与宿主隔离，只能解析自己注册的服务
        services.GetRequiredService<ReportCounter>().Increment();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed record ReportOptions(string Title);

public sealed class ReportCounter
{
    private int _count;

    public int Count => _count;

    public void Increment() => Interlocked.Increment(ref _count);
}
```

### 在宿主里加载

本包没有特性入口：应用创建 `InProcessPluginHost`，自己注册失败结果的消息目录（RFC-0010），加载失败以结果返回、应用照常运行：

```csharp
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Plugins.InProcess;
using XiHan.Framework.Profiles.Minimal;

// 本包没有特性入口，失败结果的文案由宿主应用注册消息目录
builder.Services.AddMessageCatalog(MessageCatalog.FromEmbeddedResources("plugins", typeof(PluginMessages)));
builder.AddXiHan(xihan => xihan.UseMinimalProfile());
var app = builder.Build();
app.UseXiHan();

// 插件目录：ReportPlugin.dll + xihan.manifest.json + 私有依赖
await using var plugins = new InProcessPluginHost(app.Configuration, app.Services.GetRequiredService<ILoggerFactory>());
var source = new PluginSource(Path.Combine(AppContext.BaseDirectory, "plugins", "report"), new PluginPermissions(["capability:kernel.diagnostics"]));
var loaded = await plugins.LoadAsync(source, CancellationToken.None);
if (loaded.IsFailure)
{
    app.Logger.LogWarning("Plugin was not loaded: {Code}", loaded.Error!.Code);
}

await app.RunAsync();
```

成功后 `loaded` 的值是状态快照，`State` 为 `Ready`；`plugins.Plugins` 列出全部已加载插件的状态。完整示例是 `samples/SamplePlugin`，测试 `XiHan.Framework.Plugins.InProcess.Tests` 以它的构建输出目录作为插件源。

## 详细用法

### 加载的步骤

`LoadAsync(PluginSource)` 依次：

1. 读插件目录里的 `xihan.manifest.json`，要求 `kind: plugin` 与 `isolation: in-process`；清单写了 `contributes.pipeline` 的被拒（`PLUGINS_VALIDATION_001`），不会照常加载、把中间件静默忽略。
2. 核对清单 `permissions` 都在 `PluginSource.Permissions` 里，缺一项即 `PLUGINS_DENIED_001`。
3. 要求 `package` 与 `entry` 都有值且 `<package>.dll` 存在。
4. 核对清单声明的绑定（与内核装配特性、进程外与 Wasm 宿主同一条规则，规则在内核 `Kernel.Hosting` 的 `BindingRules`）：按宿主配置与构造时给的绑定根目录解析，必需（`required` 缺省 `true`）的绑定两种来源都没给或只给了类型、来源声明的类型与清单不同（必需与可选都核对），即加载失败。
5. 在一个新的可收集加载上下文里加载程序集，按 `entry` 类型名实例化，要求它实现 `IPlugin` 且自带清单的 ID 与文件一致。
6. 调用 `IPlugin.Configure(PluginContext)`，构建插件专属的 `ServiceProvider`，再调用 `StartAsync`。成功后状态为 `Ready`。

前四步在加载任何插件代码之前完成。失败以 `Result` 返回，不抛出到宿主；加载失败或被取消时，已建的容器被释放、加载上下文被卸载。`LoadAsync` 的调用方取消时抛出取消异常；插件在 `StartAsync` 里自己抛出的 `OperationCanceledException`（例如它的请求超时）按加载失败返回。

### 绑定根目录

宿主不向插件下发绑定，插件自己经 `BindingResolver.Resolve(context.Configuration, context.ServiceBindingRoot)` 读。`ServiceBindingRoot` 是构造宿主时给的第三个参数，没给时宿主核对取环境变量 `SERVICE_BINDING_ROOT`、插件读到的是 `null`。应用经 `UseServiceBindingRoot` 指定了根目录时，把同一个值传给 `InProcessPluginHost`，宿主核对的、插件读到的与内核读的才是同一个目录（[资源绑定](/configuration/bindings)）。

### 卸载与并发

- 加载、卸载与释放由一个互斥量串行化，同一清单 ID 不会被并发加载两次。
- `UnloadAsync(清单 ID)` 先把它从已加载的表里摘下再停止；停止成功为 `Stopped`，停止或释放容器时抛出异常为 `Failed` 并记一条带异常的 Error 日志，两种情况都释放容器并卸载加载上下文。加载上下文能否真正被回收取决于宿主是否还持有插件类型的引用。
- `DisposeAsync` 停止并卸载全部插件；一个插件停止或释放出错只记日志，其余的照常停止与释放。
- 权限只在加载时核对，运行期不做强制；插件可用 `PluginContext.Permissions.IsGranted(...)` 自查。
- 本宿主不做健康上报（没有实现 `IHealthContributor`），插件故障要由应用自己观察 `Plugins` 的状态。

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `InProcessPluginHost` | 宿主：构造收宿主配置、日志工厂与可选的 `serviceBindingRoot`；`LoadAsync`、`UnloadAsync`、`Plugins`（状态快照）、`DisposeAsync`（停止并卸载全部插件） |
| `PluginErrors` | 本宿主的错误码常量 |
| `PluginMessages` | 对应的消息键，文案在本包 `Localization/<区域>.json` |
| `IPlugin`（`XiHan.Framework.Kernel.Plugins`） | 插件契约：`Manifest`、`Configure(PluginContext)`、`StartAsync`、`StopAsync` |
| `PluginContext`（同上） | 配置上下文：`Manifest`、`Services`、`Configuration`、`Permissions`、`Pipeline`（本宿主为 `null`）、`ServiceBindingRoot` |
| `PluginSource`（同上） | 插件目录与授予的权限 |
| `PluginPermissions`（同上） | 授予集合：`IsGranted`、`Missing(manifest)`、`Empty` |

### 错误码

| 错误码 | 常量 | 时机 |
| --- | --- | --- |
| `PLUGINS_VALIDATION_001` | `InvalidSource` | 清单不合法、不是进程内插件、缺 `package` 或 `entry`、清单写了 `contributes.pipeline`（只有 Wasm 插件能贡献中间件） |
| `PLUGINS_VALIDATION_002` | `InvalidEntry` | 入口类型未实现 `IPlugin`，或实例清单 ID 与文件不一致 |
| `PLUGINS_NOTFOUND_001` | `NotFound` | 程序集或入口类型不存在；卸载未加载的插件 |
| `PLUGINS_DENIED_001` | `PermissionDenied` | 清单声明的权限未被授予（在加载任何代码之前判定） |
| `PLUGINS_CONFLICT_001` | `AlreadyLoaded` | 同一清单 ID 已加载 |
| `PLUGINS_UNEXPECTED_001` | `LoadFailed` | 清单声明的绑定不合、读不出或超过内核的上限；`Configure` / `StartAsync` 抛出异常；`StopAsync` 抛出异常时状态记为 `Failed`，错误同码 |

::: details 绑定不合时的 reason
绑定在加载任何代码之前核对，消息键 `plugins.plugin.load_failed`，`reason` 与进程外宿主相同：`binding '<绑定名>' is required but not provided` 或 `binding '<绑定名>' is of type '<来源的类型>' but the manifest declares '<清单的类型>'`，宿主记一条 Error `Plugin <清单 ID> is not loaded: <reason>.`。绑定读不出时 `reason` 是异常类型的全名；绑定目录超过内核的大小或条目数上限时 `reason` 是内核的消息，如 `Binding '<绑定名>' has more than 128 files.`、`The service binding root contains more than 128 bindings.`。
:::

## 进阶与大型项目

- **版本治理**：清单的 `version` 写插件自己的版本，换版本走 `UnloadAsync` 再 `LoadAsync`；插件依赖的 `XiHan.Framework.*` 与 `Microsoft.Extensions.*` 由默认上下文提供，插件编译时引用的版本不能高于宿主实际加载的版本，否则运行时找不到成员。把插件与宿主放在同一条框架版本线上发布。
- **卸载要能回收**：宿主代码不要缓存插件类型的实例、委托或静态引用，否则可收集上下文回收不掉，反复装卸会让内存只增不减。
- **最小权限**：权限只在加载时核对，运行期不强制，进程内插件能做宿主进程能做的任何事；授予清单声明的最少权限，把不受信任的代码放进 [Wasm 插件](/plugins/wasm)。
- **观测**：本宿主不上报健康，应用定期读 `Plugins` 的状态写进自己的健康项或日志。

## 扩展与二次开发

- 插件要对外提供操作或订阅消息，改用[进程外插件](/plugins/out-of-process)：进程内插件不能向宿主登记操作，也拿不到宿主的服务。
- 要在宿主里共享某个服务给插件，在插件的 `Configure` 里自己注册一份，或经配置把需要的值传进去；插件容器与宿主容器不相通是有意的边界。
- 用其他语言写插件见[语言中立规范与多语言 SDK](/concepts/language-neutral)。

## 常见问题

### 加载时报入口类型找不到或 `PLUGINS_VALIDATION_002`

`entry` 要写入口类型的全名（含命名空间），`package` 要等于程序集名；入口类型自带的 `Manifest.Id` 要与 `xihan.manifest.json` 的 `id` 相同。

### 插件里解析宿主的服务失败

插件容器只包含插件在 `Configure` 里注册的服务，解析不到宿主的服务是设计如此。需要的值经配置（`context.Configuration` 是宿主配置的只读视图）或绑定传进来。

### 卸载之后内存没有下降

可收集上下文只在没有任何引用时才被回收：检查宿主是否还持有插件类型的对象、事件订阅或静态缓存，并等一次 GC。

### Native AOT 应用能用吗

不能。本包按清单里的类型名在运行期实例化入口类型，需要动态代码；AOT 应用用[进程外插件](/plugins/out-of-process)。

## 延伸阅读

- 相关章节：[隔离级别与清单](/plugins/overview)、[资源绑定](/configuration/bindings)
- 包参考：[Plugins.OutOfProcess](./plugins-outofprocess)、[Plugins.Wasm](./plugins-wasm)、[Kernel](./kernel)
- 规范：RFC-0002《清单》
- 官方文档：[AssemblyLoadContext](https://learn.microsoft.com/zh-cn/dotnet/core/dependency-loading/understanding-assemblyloadcontext)、[创建支持插件的 .NET 应用程序](https://learn.microsoft.com/zh-cn/dotnet/core/tutorials/creating-app-with-plugin-support)
