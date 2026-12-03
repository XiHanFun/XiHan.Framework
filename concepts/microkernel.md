来源：https://framework.docs.xihanfun.com/concepts/microkernel

# 微内核

这一页讲微内核架构是什么、「内核 + 插件」的分工解决什么问题、它的代价在哪里，以及本框架的内核做什么、刻意不做什么：能力按 ID 解析、Provider 可以替换、插件按三种隔离级别运行。读完你能判断一段代码该写进能力包、写成 Provider 还是写成插件。

## 是什么

微内核的说法来自操作系统。宏内核把文件系统、驱动、网络协议栈都放进内核；微内核只在内核里保留最少的机制（地址空间、线程、进程间通信），其余作为一个个独立的服务运行，某个驱动出了问题可以单独重启，而不必拖垮整个系统。

应用软件借用了这个思路，叫**微内核架构**，也叫插件式架构。系统分成两部分：

- **内核**（核心系统）：只放所有功能都离不开、又必须长期稳定的东西：怎样发现与登记插件、插件之间按什么契约协作、插件的生命周期、调用经过的路径。
- **插件**：真正的功能。它们实现内核定义的扩展点，彼此不直接引用，可以独立开发、独立替换、按需装配。

编辑器靠扩展获得语言支持、浏览器靠扩展增加功能、构建工具靠插件支持新语言，都是这种结构。它的关键不在「插件」本身，而在**内核足够小、契约足够稳**：内核一旦塞进具体功能，每次功能变化都要动内核，插件的契约也跟着摇摆。

> 图：内核只管装配与调用的规则，宿主、能力包、插件与协议都围着它接入，彼此不直接引用

## 解决什么问题

- **核心长期稳定**：内核只有机制没有功能，变动的理由少，基于它写的插件就能长期可用。
- **功能可替换**：同一个扩展点可以有多个实现，换实现不动使用方。
- **按需装配**：不同部署装配不同的插件组合，用不到的功能不进进程。
- **故障可隔离**：插件放进沙箱或独立进程时，一个插件出错不会拖垮宿主。
- **对外开放**：第三方可以在不改内核、不重新编译宿主的前提下扩展系统。

## 优点与代价

| 优点 | 代价 |
| --- | --- |
| 内核小而稳，适合长期维护 | 扩展点与契约很难设计，定错了要背很久 |
| 实现可替换、可按需组合 | 多一层间接，调用要经过注册表与契约 |
| 插件可以独立开发与发布 | 插件与内核、插件与插件之间的版本兼容要管理 |
| 隔离运行的插件故障不扩散 | 隔离越强，调用开销越大，跨边界调试越难 |
| 第三方可以扩展 | 插件多了，组合与集成测试的情况成倍增加 |

## 适用与不适用

适合：

- 要长期演进的框架、平台与产品，核心十年不想大动。
- 同一套产品按客户、环境、部署形态装配不同功能。
- 基础设施要可替换：今天用内存，明天换数据库或云服务。
- 需要接纳第三方扩展，或需要运行不可信的代码。

不适合：

- 需求固定、规模很小的应用，插件化的成本收不回来。
- 扩展点还说不清的早期项目：先把功能写出来，等变化的方向清楚了再抽扩展点。
- 对每一次调用的开销都极其敏感、又不需要替换的热点路径。

## 怎么取舍

- **内核里只放机制**。判断标准：如果两个插件会需要不同的行为，它就不该在内核里，而应当是一个扩展点。
- **契约只增不改**。扩展点要变时，另开一个接口版本与原有版本并存，原有版本的语义保持不动。
- **按信任与语言选隔离级别**：

| 需求 | 同进程加载 | 进程内沙箱 | 独立进程 |
| --- | --- | --- | --- |
| 调用开销 | 最低 | 低到中 | 跨进程通信 |
| 故障隔离 | 弱：异常与依赖冲突会波及宿主 | 强：内存与执行时间有上限 | 强：崩溃只影响插件进程 |
| 能运行不可信代码 | 否 | 是 | 视运行它的系统账户而定 |
| 实现语言 | 与宿主相同 | 能编译到 WebAssembly 的语言 | 任意 |

## 本框架怎么落地

框架的内核是 `XiHan.Framework.Kernel` 一个包，所有应用都经它装配。

### 内核做什么

- **装配**：`AddXiHan` 收集经 `UseFeature` 加入的特性，校验每份清单，求解能力图谱，按拓扑顺序调用各特性的 `Configure`。内核自己也有一份清单 `xihan.kernel.core`，提供全部 `kernel.*` 能力。
- **调用管道**：规范规定的十一个阶段（`PipelineStage`），以及同阶段内的排序规则；内置观测、截止时间、弹性与契约校验四个中间件（`XiHan:Kernel:UseBuiltInMiddleware=false` 可以全部关掉），见[管道与中间件](/concepts/middleware)。
- **生命周期与健康**：特性的状态机（`Declared` 到 `Stopped`）、`IHostedFeature` 的启动与停止、`IHealthContributor` 的健康聚合，见[生命周期与健康](/startup/lifecycle)。
- **操作契约与调用器**：操作登记表与 `IOperationInvoker`，协议适配器按登记表发布操作。
- **安全原语与插件抽象**：主体、权限登记表等安全原语，以及插件宿主的抽象 `IPluginHost`。

### 内核不做什么

- **不处理 HTTP、gRPC 这些线协议**：请求怎样进来由宿主 `Hosting.AspNetCore`、`Hosting.CommandLine` 与协议适配器 `Protocols.*` 负责。
- **不含任何子系统的实现**：持久化、缓存、消息、多租户、认证与授权的判定，都由能力包提供，内核只定义它们挂在管道的哪个阶段。
- **不扫描、不反射**：原语层与内核里调用反射 API 会被分析器 XH0005 报成编译错误；要按名字加载程序集的进程内插件宿主放在内核之外的 `Plugins.InProcess` 里。
- **不引第三方依赖**：内核只引用原语层、`Microsoft.Extensions.*` 的抽象包与一份很短的白名单，规则由架构测试执行。

### 能力按 ID 解析

特性之间不按包名或类型依赖，而按能力 ID 与接口版本依赖，形如 `persistence.relational@1`、`caching.distributed@1`。内核在构建期为每条依赖选出唯一的提供者，接口版本必须相等；缺失、成环、版本冲突、多个候选都在启动前带着双方信息报错。启动日志与命令行宿主的 `graph` 命令打印同一张图，见[能力图谱与 Provider](/startup/capabilities)。

### Provider 可替换

每个子系统有一个零外部依赖、容量有界的默认实现（清单 `role: default`），Provider 接入 Redis、数据库、消息队列等外部设施。同一能力有多个候选时，按「代码里的 `UseProvider` 或配置 `XiHan:Providers` 指定 → 唯一的显式 Provider → 唯一的默认实现」的顺序选出一个，否则报 `KERNEL_CAPABILITY_004`。所以加入一个 Provider 就会顶替默认实现，组合包照常保留：

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()                 // 含内存缓存：caching.distributed 的默认实现
    .UseFeature<RedisCachingFeature>()    // 显式 Provider：加入即顶替默认实现
    .UseFeature<HttpProtocolFeature>());
```

两个显式 Provider 竞争同一能力时，用 `UseProvider("caching.distributed", "xihan.caching.redis")` 或配置 `XiHan:Providers:caching.distributed` 指定清单 ID。自己写 Provider 的步骤见[写一个 Provider](/extending/provider)。

### 插件按三种隔离级别运行

能力包随应用编译、在启动时进入能力图谱；插件则在运行期按目录发现、由宿主授予权限、隔离运行。清单的 `isolation` 决定由哪个宿主包加载，三个宿主都实现 `IPluginHost`：

| `isolation` | 宿主包 | 载体 | 插件可贡献 | 稳定性 |
| --- | --- | --- | --- | --- |
| `in-process` | `Plugins.InProcess` | 可收集的 `AssemblyLoadContext`，插件有自己的服务容器 | 插件自己的服务与启停逻辑 | Preview |
| `wasm` | `Plugins.Wasm` | wasmtime 沙箱里的 WebAssembly 模块 | 操作、事件处理器、管道中间件 | Experimental |
| `out-of-process` | `Plugins.OutOfProcess` | 子进程 + 本机 gRPC，协议 `xihan.plugin.v1` | 操作、事件处理器 | Preview |

插件不进入能力图谱，靠握手时声明的操作、订阅与（Wasm 的）中间件接进宿主。加载失败以 `Result` 返回而不抛到宿主：清单、权限、入口错误与握手失败都只让插件以 `Failed` 登记、应用进入 `Degraded`，不会退出。权限的声明与授予、目录发现与运行期卸载见[隔离级别与清单](/plugins/overview)。

## 何时该用，何时不该用

- **自己写、随应用编译的代码**（业务能力、Provider）：写能力包，进入能力图谱，见[能力包与中间件](/extending/feature)。
- **要换基础设施**：加 Provider，不改业务代码，也不覆盖容器注册。
- **第三方交付、运行期才知道有没有的扩展**：写插件；不可信的代码用 `wasm`，要用别的语言实现或要求崩溃互不影响的用 `out-of-process`，见[语言中立规范与多语言 SDK](/concepts/language-neutral)。
- **不要用进程内插件运行不可信代码**：它与宿主同进程，能访问进程里的一切，宿主只在加载前核对权限；它的加载要用反射，Native AOT 应用不能使用。
- **不要为了「以后可能换」给每个业务服务都抽扩展点**：扩展点是契约，要长期维护。业务内部的可替换性用依赖注入就够了，见[依赖注入与控制反转](/concepts/dependency-injection)。

## 延伸阅读

- 站内：[核心概念](/getting-started/concepts)、[能力图谱与 Provider](/startup/capabilities)、[生命周期与健康](/startup/lifecycle)、[隔离级别与清单](/plugins/overview)、[进程外插件](/plugins/out-of-process)、[Wasm 插件](/plugins/wasm)、[Kernel 包参考](/packages/kernel)、[模块化](/concepts/modularity)
- [了解 AssemblyLoadContext](https://learn.microsoft.com/zh-cn/dotnet/core/dependency-loading/understanding-assemblyloadcontext)（Microsoft Learn）
- [WebAssembly](https://webassembly.org/)、[Wasmtime 文档](https://docs.wasmtime.dev/)、[gRPC 简介](https://grpc.io/docs/what-is-grpc/introduction/)（官方文档）
- [微内核](https://zh.wikipedia.org/wiki/微内核)、[插件](https://zh.wikipedia.org/wiki/插件)（维基百科）
