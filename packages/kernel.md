来源：https://framework.docs.xihanfun.com/packages/kernel

# XiHan.Framework.Kernel

微内核：应用构建、能力图谱求解、执行管道与内置中间件、操作契约与调用器、安全原语、健康与插件抽象。所有应用都经它装配；它不处理 HTTP，不含任何子系统抽象，也不含具体的插件加载器。读完这页，你能查到内核的全部配置键、公开类型、稳定性级别与错误码，并知道写能力包时该从哪里接入。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Kernel` |
| 环层 | Ring 1（内核） |
| 能力 | 清单 `xihan.kernel.core` 提供 `kernel.hosting@1`、`kernel.capabilities@1`、`kernel.pipeline@1`、`kernel.diagnostics@1`、`kernel.security@1`、`kernel.plugins@1` |
| 特性入口 | 内核清单永远参与求解，不需要 `UseFeature` |
| 配置节 | `XiHan:Kernel`、`XiHan:Kernel:Banner`、`XiHan:Kernel:Resilience`、`XiHan:Providers`、`XiHan:Bindings`、`XiHan:Hosting:Roles`、`XiHan:Security:Outbound` |
| 依赖 | `Primitives`；`Microsoft.Extensions.*` 抽象包（Configuration、DependencyInjection、Hosting、Logging、Options）与 `System.Threading.RateLimiting` |
| AOT | 兼容，零反射 |
| 稳定性 | 装配、管道、操作、安全等核心类型 `Stable`；内置的弹性与校验中间件、插件抽象、节点角色、后台循环等是 `Preview`，见[稳定性](#稳定性) |

## 概念

内核是[微内核](/concepts/microkernel)里那个「最小的内核」：它只提供机制，不提供业务能力。

- **装配**：`AddXiHan` 收集特性，按清单求解[能力图谱](/startup/capabilities)，按拓扑顺序调用各特性的 `Configure`，然后把 `App`、内置中间件、权限表、操作登记表、`IInvocationAccessor` 与一个宿主服务注册进容器。容器由宿主构建，内核只配置 `IServiceCollection`。
- **生命周期**：宿主服务随 .NET 通用宿主启动与停止应用，特性按九个状态迁移，见[生命周期与健康](/startup/lifecycle)。
- **管道**：十一个固定阶段，内核自带 Observe、截止时间、Resilience、Validate 四个中间件，见[执行管道](/startup/pipeline)。
- **操作**：与协议无关的业务契约与调用器，协议适配器经它把请求交给业务，见[操作契约](/web/operations)。

缓存、持久化、消息、认证这些能力都不在内核里，由各子系统的 `.Abstractions` 包与实现包提供，经能力图谱接进来。

> 图：内核是单个包，按子命名空间分职责：装配、求解、管道与操作是主干，其余提供内置中间件、安全原语、JSON 编码与插件抽象；它向下只依赖原语层

| 包 | 什么时候直接引用 |
| --- | --- |
| `Kernel` | 写能力包或扩展包；在通用宿主上跑没有 HTTP 的后台进程 |
| `Hosting.AspNetCore` | Web 应用：在 `WebApplicationBuilder` 上提供同名的 `AddXiHan`，另装载 `XIHAN_CONFIG_PATH` 配置目录，见 [Hosting.AspNetCore](/packages/hosting-aspnetcore) |
| `Hosting.CommandLine` | 命令行应用：同上，Banner 缺省关闭，见 [Hosting.CommandLine](/packages/hosting-commandline) |
| `Profiles.*` | 应用一般从组合包开始，按组合带上内核、宿主与默认实现，见[组合包](/getting-started/profiles) |

### 命名空间

| 命名空间 | 职责与公开类型 |
| --- | --- |
| `Kernel` | `KernelCapabilities`（能力 ID 常量与内核清单）、`KernelErrors`（错误码常量）、`KernelMessages`（消息键常量） |
| `Kernel.Hosting` | 装配与生命周期：`HostApplicationBuilderExtensions.AddXiHan`、`AppBuilder`、`App`、`IFeature`、`IHostedFeature`、`IShadowAwareFeature`、`FeatureContext`、`FeatureStatus`、`KernelOptions`、`FailurePolicy`、`InvocationContextOptions`、`StartupBannerOptions`、`NodeRoles`；健康：`IHealthContributor`、`PeriodicHealthContributor`、`ContributorStatus`、`HealthSnapshot`；绑定：`BindingResolver`、`BindingValue`、`BindingRules`；配置：`ConfigurationValues`、`ConfigurationDirectory`；后台：`BackgroundLoop` |
| `Kernel.Capabilities` | `ResolvedGraph`、`ResolvedNode`（求解结果）、`ManifestReader`（读写 `xihan.manifest.json`） |
| `Kernel.Pipeline` | `IPipelineMiddleware`、`PipelineStep`、`PipelineBuilder`、`Placement`、`MiddlewareDescriptor`、`DeadlineMiddleware`、`IInvocationAccessor`、`InvocationContextExtensions`、`ContextItemKey<T>`、`InvocationOrigin`、`InvocationProtocols` |
| `Kernel.Operations` | `[Operation]`（`OperationAttribute`）、`[OperationDefaults]`、`Expose`、`IOperation<TRequest, TResponse>`、`OperationContract`、`OperationDescriptor`、`OperationSchema`、`OperationRegistry`、`IOperationInvoker`、`OperationRequest`、`OperationResponse`、`IOperationResponseFilter`、`OperationInvocationExtensions`、`OperationPayloadSource` |
| `Kernel.Validation` | `ValidationMiddleware`、`JsonSchemaValidator`、`SchemaViolation`、`QueryRevision` |
| `Kernel.Resilience` | `ResilienceMiddleware`、`ResilienceOptions`、`ResiliencePolicy` |
| `Kernel.Diagnostics` | `ObserveMiddleware`、`FrameworkDiagnostics`（`ActivitySource` 与 `Meter`，名字都是 `XiHan.Framework`）、`IAuditSink`、`AuditEvent`、`UnreadableDeadlineLog` |
| `Kernel.Security` | `Principal`、`TenantContext`、`SecurityContext`、`SecurityContextExtensions`、`ResourceName`、`IPolicy`、`AuthorizationRequest`、`AuthorizationDecision`、`PermissionDefinition`、`PermissionRegistry`、`OutboundAddressPolicy`、`OutboundAddressOptions`、`OutboundAddressDeniedException` |
| `Kernel.Json` | `ResultJson`（Result 与 Error 的线上 JSON 编码）、`JsonText`、`JsonTextProblem`、`JsonTextProblemKind`（读取 JSON 文本的共同检查） |
| `Kernel.Plugins` | `IPlugin`、`IPluginHost`、`PluginContext`、`PluginPermissions`、`PluginSource`、`PluginStatus`、`PluginEventSubscription` |

内核自己的失败文案在包内的 `Localization/<区域>.json`（10 种区域），是嵌入资源，不是命名空间。

### 稳定性

级别以各类型与成员上的 `[ApiLevel]` 为准，规则见 [Primitives](/packages/primitives#稳定性分级)。

| 级别 | 类型 |
| --- | --- |
| `Stable` | 上表中除下一行以外的全部类型 |
| `Preview` | `BackgroundLoop`、`BindingRules`、`ConfigurationDirectory`、`ConfigurationValues`、`NodeRoles`、`StartupBannerOptions`、`UnreadableDeadlineLog`、`IOperationResponseFilter`、`OperationDefaultsAttribute`、`ResilienceMiddleware`、`ResilienceOptions`、`ResiliencePolicy`、`ValidationMiddleware`、`JsonSchemaValidator`、`OutboundAddressPolicy`、`OutboundAddressOptions`、`OutboundAddressDeniedException`、`IPlugin`、`IPluginHost`、`PluginContext`、`PluginSource`、`PluginStatus`、`PluginEventSubscription` |
| `Stable` 类型里单独标为 `Preview` 的成员 | `App.NodeRoles`、`AppBuilder.UseNodeRoles`、`FeatureContext.NodeRoles`、`FeatureStatus.IsDormant`、`KernelErrors.InvalidNodeRoles`、`ResolvedNode.IsRequestedFor`、`OperationAttribute.StepUpMaxAge`、`OperationContract.StepUpMaxAge`、`OperationAttribute.HttpRoute`、`OperationContract.HttpRoute` |

内核没有 `Experimental`、`Internal` 或 `Deprecated` 的公开类型。

## 快速开始

```bash
dotnet add package XiHan.Framework.Kernel
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。Web 与命令行应用通常经宿主包或组合包间接使用内核，不必单独安装。

在通用宿主上直接使用内核（没有 HTTP 的后台进程）：

```csharp
using Microsoft.Extensions.Hosting;
using XiHan.Framework.Kernel.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.AddXiHan(xihan => xihan.UseFeature<WorkerFeature>());
await builder.Build().RunAsync();
```

`WorkerFeature` 是应用自己的特性，写法见[特性与清单](/startup/features)。

在 Web 应用里读取能力图谱、管道与健康状态：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel.Hosting;

// app.UseXiHan() 之后；这类端点对外暴露时必须要求认证
app.MapGet("/diagnostics/graph", (App xihan) => xihan.DescribeGraph()).RequireXiHanAuthentication();
app.MapGet("/diagnostics/pipeline", (App xihan) => xihan.DescribePipeline()).RequireXiHanAuthentication();
app.MapGet("/diagnostics/state", (App xihan) => xihan.Health().State.ToString()).RequireXiHanAuthentication();
```

认证约束见 [ASP.NET Core 宿主](/web/hosting)。

## 详细用法

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Kernel:StartTimeoutSeconds` | 秒，正数 | `30` | 每个特性 `StartAsync` 的超时 |
| `XiHan:Kernel:StopTimeoutSeconds` | 秒，正数 | `30` | 每个特性 `StopAsync` 的超时；部署到 Kubernetes 时与 `terminationGracePeriodSeconds` 对齐 |
| `XiHan:Kernel:FailurePolicy` | 枚举 | `TerminateStartup` | 特性启动失败时终止启动，或 `IsolateFeature` 只隔离该特性，取舍见[生命周期与健康](/startup/lifecycle#失败策略) |
| `XiHan:Kernel:UseBuiltInMiddleware` | 布尔 | `true` | 是否登记 Observe、截止时间、Resilience、Validate 四个内置中间件 |
| `XiHan:Kernel:Banner:Enabled` | 布尔 | `true` | 宿主启动时是否打印[启动 Banner](/startup/bootstrap#启动-banner)；命令行宿主缺省 `false` |
| `XiHan:Kernel:Resilience:PermitLimit` | 正整数 | 不限流 | 每个限流窗口允许的调用数 |
| `XiHan:Kernel:Resilience:WindowSeconds` | 秒，正数 | `1` | 限流窗口 |
| `XiHan:Kernel:Resilience:QueueLimit` | 非负整数 | `0` | 窗口用尽时排队等待的调用数 |
| `XiHan:Kernel:Resilience:ConcurrencyLimit` | 正整数 | 不限并发 | 同时执行的调用数上限 |
| `XiHan:Kernel:Resilience:ConcurrencyQueueLimit` | 非负整数 | `0` | 并发用尽时排队等待的调用数 |
| `XiHan:Kernel:Resilience:FailureThreshold` | 正整数 | 不熔断 | 连续失败多少次后打开熔断器 |
| `XiHan:Kernel:Resilience:BreakSeconds` | 秒，正数 | `30` | 熔断打开的时长 |
| `XiHan:Kernel:Resilience:Operations:<操作 ID>:*` | 同上 | 沿用上面的默认策略 | 按操作覆盖同名的七个键；`Operations` 下的键不是合法操作 ID 时构建失败。语义见[弹性与限流](/common/resilience) |
| `XiHan:Providers:<能力 ID>` | 清单 ID | — | 指定某能力的提供者；代码里的 `UseProvider` 优先，见[能力图谱与 Provider](/startup/capabilities) |
| `XiHan:Bindings:<名字>` | 节或标量 | — | 资源绑定；另读环境变量 `SERVICE_BINDING_ROOT`（或 `UseServiceBindingRoot` 指定的目录）下的 Service Binding，见[资源绑定](/configuration/bindings) |
| `XiHan:Hosting:Roles` | 列表 | 全部角色 | 本节点承担的角色（`XiHan__Hosting__Roles__0`）；框架用到 `http` 与 `worker`，其余名字由应用定义；写成单个值、不合文法或重复时构建失败（`KERNEL_HOSTING_006`），见[按节点角色启动](/startup/lifecycle#按节点角色启动) |
| `XiHan:Security:Outbound:*` | 见右 | 只能连公网地址 | [出站地址策略](/security/outbound)的放行项：`AllowLoopback`、`AllowPrivateNetwork`、`AllowedNetworks`、`AllowedHosts` |

所有标量键都经 `ConfigurationValues` 读取：键不存在用缺省值；写了值（含空串）就必须合法，否则构建应用时抛 `ArgumentException`，消息是 `'<完整配置键>' must be …, but was '<原值>'.`。代码里用 `AppBuilder.UseOptions(KernelOptions)` 整体替换 `XiHan:Kernel` 的四个键，见[装配入口](/startup/bootstrap)。

`XIHAN_CONFIG_PATH`（`ConfigurationDirectory.Variable`）指向的目录里的 JSON 文件由两个宿主包的 `AddXiHan` 装载为可重载的配置源，插在最后一个 appsettings 文件源之后，规则见[配置目录与热更新](/configuration/config-directory)。

### 主要类型

装配与生命周期（`Kernel.Hosting`）：

| 类型 | 说明 |
| --- | --- |
| `HostApplicationBuilderExtensions.AddXiHan` | 在 `IHostApplicationBuilder` 上装配应用；宿主包另有面向 `WebApplicationBuilder` 与 `HostApplicationBuilder` 的同名重载 |
| `AppBuilder` | `UseFeature<T>()`、`UseFeature(instance)`、`UseProvider(capabilityId, manifestId)`、`UseOptions`、`UseNodeRoles`、`UseServiceBindingRoot`、`ConfigurePipeline`（归属缺省 `app`，按类型登记的中间件在构建时补登记为单例）、`Pipeline`、`Services`、`Configuration`；只能构建一次 |
| `App` | 运行中的应用：`State`、`Graph`、`Features`（休眠的特性 `IsDormant` 为真）、`Contributions`、`Bindings`、`Options`、`NodeRoles`、`Health()`、`InvokeAsync(context, handler)`、静态的 `CreateContext`、`DescribeGraph()`、`DescribePipeline()`、`StartAsync` / `StopAsync`（由宿主服务调用）、`DisposeAsync`（由容器调用，连同特性一起释放） |
| `IFeature` / `IHostedFeature` | 特性：`Manifest` + `Configure`；托管特性另有 `StartAsync` / `StopAsync`；实现了 `IAsyncDisposable` / `IDisposable` 的由内核[释放](/startup/lifecycle#释放特性) |
| `IShadowAwareFeature` | 能力全部被顶替时内核改调 `ConfigureShadowed`，只登记与能力选择无关的服务（如命名存储实例的 Provider）；不注册契约、不贡献中间件、不启动 |
| `FeatureContext` | `Configure` 的入口：`Manifest`、`Node`、`Services`、`Configuration`、`NodeRoles`、`Pipeline`、`Operations`、`Permissions`、`AddMiddleware`、`AddOperation`、`AddPermission`（归属为本特性的清单 ID）、`AddStartupCheck`（容器建好之后、任何特性启动之前执行，抛出即终止启动，不归失败策略管）、`GetBinding` / `FindBinding`、`Bindings`、`ServiceBindingRoot`，见[特性与清单](/startup/features#featurecontext) |
| `KernelOptions` / `FailurePolicy` | 内核选项（`FromConfiguration` 读 `XiHan:Kernel`）与失败策略 |
| `InvocationContextOptions` | `App.CreateContext` 的可选值：`TraceId`、`SpanId`、`TraceFlags`、`Deadline`、`Baggage`，见[调用上下文](/startup/invocation-context#自己发起调用) |
| `NodeRoles` | 本节点角色：`FromConfiguration`、`All`、`Of(roles)`、`IsAll`、`Roles`、`Has(role)`、`Admits(manifest)`；常量 `Http`、`Worker` |
| `StartupBannerOptions` | 启动 Banner：`Enabled`、`Output`（缺省标准输出）、`ApplicationVersion`；`FromConfiguration(configuration, defaults)` 让宿主给出自己的缺省 |
| `IHealthContributor` / `PeriodicHealthContributor` / `ContributorStatus` / `HealthSnapshot` / `FeatureStatus` | 健康条目与快照：`PeriodicHealthContributor` 在后台按间隔探测、缓存最近结果，`Check()` 立即返回；快照带 `State`、`Live`、`Started`、`Ready`、特性与条目，见[生命周期与健康](/startup/lifecycle#健康贡献者) |
| `BackgroundLoop` | 后台循环：`Periodic(name, interval, cycle, clock, loggerFactory)`、`Continuous(name, body, loggerFactory)`；`Start()`、`StopAsync`、`IsRunning`，见[生命周期与健康](/startup/lifecycle#特性里的后台循环) |
| `BindingResolver` / `BindingValue` / `BindingRules` | 资源绑定的解析、结果与清单声明的核对，见下文与[资源绑定](/configuration/bindings) |
| `ConfigurationValues` | 逐键读标量：`ReadSeconds`、`ReadInt32`、`ReadInt64`、`ReadBoolean`、`ReadEnum<TEnum>`；自己写选项类时也用它，不要各写一份解析 |
| `ConfigurationDirectory` | 配置目录：`Variable`（`XIHAN_CONFIG_PATH`）、`BaseFileName`，宿主包据此装载 |

求解、管道与操作：

| 类型 | 说明 |
| --- | --- |
| `ResolvedGraph` / `ResolvedNode` | 已解析的能力图谱：`Nodes`、`Providers`、`Contains`、索引器、`Describe()`；节点带 `Manifest`、`Dependencies`、`SelectedCapabilities`、`MissingOptional`、`IsDegraded`、`IsShadowed`，`IsSelectedFor` 与 `IsRequestedFor`（被依赖或经 `XiHan:Providers` / `UseProvider` 指定的选中，区别于兜底选出） |
| `ManifestReader` | `Read(json)`、`ReadFile(path)` 返回 `Result<Manifest>`，不合法时是 `KERNEL_CAPABILITY_006`；`Write(manifest)` |
| `PipelineBuilder` / `IPipelineMiddleware` / `PipelineStep` / `Placement` / `MiddlewareDescriptor` | 管道的登记、排序与打印，见[执行管道](/startup/pipeline) |
| `IInvocationAccessor` / `InvocationContextExtensions` / `ContextItemKey<T>` / `InvocationOrigin` / `InvocationProtocols` | 当前调用的上下文、结果槽、调用来源与类型化条目，见[调用上下文](/startup/invocation-context) |
| `IOperationInvoker` | 按操作 ID 调用：`InvokeAsync` 经完整管道，`ExecuteAsync` 在当前调用内执行；各有原始载荷与类型化两种 |
| `OperationRegistry` / `OperationDescriptor` / `OperationContract` / `OperationSchema` | 操作登记表（缺省容量 `DefaultCapacity` = 10000）：`Add`、`AddRange(owner, operations, permissions)`（一个归属的一组操作连同权限码全进或全不进）、`RemoveOwnedBy(owner)`、`Find`、`All`、`ExposedTo(protocol)`、`Enforce(check)`（核对已登记的并挂上核对）、`EnforceAdditions(check)`（整组核对）、`GetChangeToken()`（内容每变一次触发） |
| `IOperationResponseFilter` | 成功响应写进上下文前按登记顺序过滤，各调用入口与协议编码都拿过滤后的结果 |
| `OperationInvocationExtensions` | 上下文里的操作描述、原始载荷、解码后的请求与响应：`FindOperation`、`FindOperationPayload`、`FindOperationRequest`、`FindOperationResponse` 等 |

诊断、安全与编码：

| 类型 | 说明 |
| --- | --- |
| `ObserveMiddleware` / `FrameworkDiagnostics` | `xihan.invoke` Activity、`xihan.invocations` 计数与 `xihan.invocation.duration` 直方图，见[日志与可观测性](/common/observability) |
| `IAuditSink` / `AuditEvent` | 审计事件的写入契约；宿主没有注册时内核补一个空实现，见[审计](/common/auditing) |
| `UnreadableDeadlineLog` | 调用方给的截止时间读不出时的限频告警：`ReportHeader`、`ReportPluginMetadata`，每类在 `Window`（1 分钟）里最多一条 Warning，不带原值 |
| `SecurityContext` / `Principal` / `TenantContext` | 安全上下文，`context.GetSecurity()` 读取，未认证时为 `SecurityContext.Anonymous`。`SecurityContext` 的 `Principal` 与 `Tenant` 都是 `required`，`Tenant` 可以是 `null` 但必须写出；`TenantContext.Id` 是 `required`、不能为空白；校验在设值时做，`with` 走同一校验 |
| `ResourceName` | `xrn` 资源名文法，ID 段不含 `/`、空白、控制字符与孤立的代理项，不合即构造抛 `ArgumentException`、`TryParse` 为假 |
| `IPolicy` / `AuthorizationRequest` / `AuthorizationDecision` | 授权策略：`EvaluateAsync` 返回 `Result<AuthorizationDecision>`，成功是允许或拒绝，失败是无法判定，见[授权](/security/authorization) |
| `PermissionDefinition` / `PermissionRegistry` | 权限码登记（缺省容量 10000），每个码记下归属；`Add` / `AddRange` 一批全进或全不进，`RemoveOwnedBy` 按归属撤回 |
| `OutboundAddressPolicy` / `OutboundAddressOptions` / `OutboundAddressDeniedException` | [出站地址策略](/security/outbound)：`Apply(SocketsHttpHandler)` 让连接按实际 IP 过策略，`ConnectAsync(host, port, ct)` 给不是 HTTP 的连接，`IsAllowed(IPAddress)` 判断一个 IP |
| `ResultJson` | Result 与 Error 的线上 JSON 编码：`Write`、`WriteMaybe`、`WriteError` 写出，`Read`、`ReadMaybe`、`ReadError` 读取；值经调用方给的 `JsonTypeInfo<T>`（源生成） |
| `JsonText` / `JsonTextProblem` / `JsonTextProblemKind` | 读取 JSON 文本的共同检查：`FindProblem(utf8)` 核对语法、嵌套不超过 `MaxDepth`（64）层、合法的 Unicode 与任何一层都没有重复的成员 |
| `JsonSchemaValidator` / `SchemaViolation` / `QueryRevision` | 请求 Schema 校验；`QueryRevision.Check` 供 Provider 核对查询修订号（`KERNEL_VALIDATION_007`） |
| `IPlugin` / `IPluginHost` / `PluginContext` | 插件抽象，具体的加载器在 `Plugins.*` 包，见[插件](/plugins/overview) |

### 行为与限制

设计预算（基准项目 `XiHan.Framework.Benchmarks` 测量）：

| 预算 | 值 |
| --- | --- |
| 公开类型 | ≤ 120 |
| 第三方依赖 | 0（只允许 `Microsoft.Extensions.*` 抽象包与 `System.Threading.RateLimiting`） |
| 冷启动 | JIT 下 ≤ 100 ms，Native AOT 下目标 50 ms |
| 运行时反射 | 0 |

失败结果只携带消息键（`KernelMessages`）与参数，文案在包内 10 种区域的 `Localization/<区域>.json`，由本地化 Provider 装载；启动期抛出的 `FrameworkException` 是配置错误，消息是英文、不本地化。

- **管道**：中间件的登记方法、阶段内的排序规则与应用构建之后的成组改动见[执行管道](/startup/pipeline#排序规则)。
- **截止时间**：`DeadlineMiddleware` 只看令牌归因：截止令牌已触发一律报 `KERNEL_TIMEOUT_001`，调用方同时取消也一样，下游抛出的取消与写下的 `KERNEL_CANCELLED_001` 结果同一规则；截止令牌还没触发时调用方的取消报取消。
- **区域**：`App.InvokeAsync` 把 Baggage 的 `xihan.locale` 经 `IMessageResolver.Negotiate` 协商后安装 `MessageScope`，`key.L()` 在调用链里得到调用方语言，与 Problem Details 等按上下文解析的文案同一区域。
- **弹性**：判定顺序熔断 → 限流 → 并发。熔断连续 `FailureThreshold` 次失败打开 `BreakDuration`，到期半开只放一次试探；只有 KIND 为 UNAVAILABLE / TIMEOUT / UNEXPECTED 的结果、未处理异常与超时算失败，下游写下的限流结果 `KERNEL_UNAVAILABLE_002` 与调用方的取消既不算失败也不算成功。限流是固定窗口，并发有排队上限；拒绝时 `details` 带 `id`，限流与熔断带 `retryAfter` 秒。限制实例按操作 ID 各一份，没有操作描述的调用与没有任何限制的操作直接透传，排队受调用的取消令牌约束。
- **校验**：`JsonSchemaValidator` 支持 draft 2020-12 的生成器子集（类型、必填、未声明属性、数组、枚举与常量、`$ref`、组合、数值范围、长度与模式、元素数），违规最多 `MaxViolations`（32）条、深度上限 `MaxDepth`（64）；`SchemaViolation` 带 `kernel.validation.*` 消息键与参数，`Field` 是去掉根 `$` 的点分字段键，`required` 违规挂在缺失属性自己的路径上。实现 `IValidatableObject` 的请求在解码后自校验。DataAnnotations 由 `Kernel.Generators` 折进 Schema，不在运行期反射。
- **健康探针**：`PeriodicHealthContributor` 后台按间隔重探、缓存最近结果；探针抛出或超时记为 Degraded，错误 `KERNEL_UNAVAILABLE_005`；`ContributorStatus` 带名字、状态、错误、说明、检查时刻、耗时与标量数据。
- **绑定**：`BindingResolver.Resolve(configuration, serviceBindingRoot)` 先读 Service Binding 目录，再读 `XiHan:Bindings`。目录里一个文件最多 `MaxFileBytes`（524288）字节、一个绑定合计最多 `MaxBindingBytes`（1048576）字节、最多 `MaxBindingFiles`（128）个文件，根目录下最多 `MaxBindings`（128）个绑定，超过即 `KERNEL_HOSTING_005`。根目录下以 `.` 开头的子目录不是绑定，目录项可以是符号链接。`BindingValue.ToString()` 遮蔽主值，属性只列名字。清单声明的必需绑定没有内容、或来源的类型与清单不同时，装配即抛 `KERNEL_HOSTING_001`，消息 `Feature '<清单 ID>' is not configured: <reason>.`。
- **调用来源**：`FindOrigin()` / `SetOrigin()` 读写调用来源，由协议适配器建上下文时写入，内部调用没有。
- **出站地址策略**：宿主总是登记为单例。

::: details 响应的编码与写出规则
- 经 XGI 入口（`IOperationInvoker.InvokeAsync(context, request)`，gRPC、MCP、命令行 `invoke`、AI 工具与插件回调都经它）把响应写成载荷时，写不成合法 JSON 文本即写不出：浮点成员是 NaN，字符串（成员名、值、字典的键）里有孤立的代理项，整段文本嵌套超过 64 层，任何一层有重复的成员，或原样嵌进去的 `\ud800` 这类转义。
- 写不出时 `OperationDescriptor.EncodeResponse` 抛 `ArgumentException`，调用以 `KERNEL_UNEXPECTED_001`（`kernel.invocation.unhandled_exception`）结束，没有参数、不带 `inner`、没有载荷；不像 System.Text.Json 的缺省那样把孤立的代理项写成转义的 U+FFFD。HTTP 为 500。开了幂等的调用在记录响应时同样写不出，记下这个错误并在 `TimeToLive` 内回放，重试不再执行。
- 写不出时记一条 Error 日志，类别 `XiHan.Framework.Kernel.Operations.OperationInvoker`，模板 `The response of operation '{Operation}' could not be written; invocation '{TraceId}' ends with '{Code}'.`，异常作为日志的异常参数，不带响应的内容。
- 经完整管道时，编码发生在 Observe 阶段的内置中间件里、排在它后面的中间件都结束之后，再定结果、结束 Span：写不出时 `xihan.invoke` 的状态为 Error，`xihan.outcome` 与指标记 `failure`，与调用方拿到的一致。Observe 阶段排在内置中间件之后的中间件（审计、熔断）看到的是编码之前的结果；关掉内置中间件时在管道之后编码。
- 深度上限是序列化上下文的 `MaxDepth` 与 64 取小，64 层、最里层有值的响应照常写出。
- 类型化入口（`InvokeAsync<TRequest, TResponse>`）不经 JSON，交出处理器返回的对象。类型化调用只在描述带 Schema 时按请求的元数据编码一次再校验，编码同样严格：字符串有孤立的代理项、浮点是 NaN 或无穷、超过深度上限即 `KERNEL_VALIDATION_001`，不进 Handle。
- `ResultJson` 与各语言 SDK 逐字一致：无值成功只写 `{"ok":true}`，`Error` 按 `code`、`message`、`messageKey`、`details`、`inner` 的顺序写出。写出严格，写不出即抛 `ArgumentException`。读取先过 `JsonText` 的共同检查再核对成员，返回结果的结果：外层失败是编码不合法（`PRIMITIVES_VALIDATION_001`，消息键 `kernel.wire.invalid_json` 或 `kernel.wire.invalid`，`reason` 是出错的路径），外层成功时内层才是对方的成功或失败。要按值模型原样往返任意 JSON，值的类型用 `JsonElement`。
:::

### 错误码

| 错误码 | 情形 |
| --- | --- |
| `KERNEL_CAPABILITY_001`–`005` | 能力求解失败：缺失、循环、版本冲突、多候选未指定、清单 ID 重复，见[能力图谱](/startup/capabilities#错误码) |
| `KERNEL_CAPABILITY_006` | 清单文件不合法（`ManifestReader` 的结果） |
| `KERNEL_PIPELINE_001` | 中间件的次序约束成环 |
| `KERNEL_PIPELINE_002` | 未知阶段 |
| `KERNEL_PIPELINE_003` | 重复登记、约束引用无效或跨阶段；运行期成组改动不合规则、按归属撤回会留下悬空约束、应用构建之后单项改动管道 |
| `KERNEL_HOSTING_001` | 清单声明的绑定不合，或 `GetBinding` 取一个不存在的绑定 |
| `KERNEL_HOSTING_002` | 特性启动或停止失败 |
| `KERNEL_HOSTING_003` | 特性停止超时 |
| `KERNEL_HOSTING_004` | 应用状态不允许该操作：重复构建、不在服务状态时调用 `App.InvokeAsync` |
| `KERNEL_HOSTING_005` | 绑定目录超过大小或条目数的上限 |
| `KERNEL_HOSTING_006` | `XiHan:Hosting:Roles` 写法不合法 |
| `KERNEL_UNAVAILABLE_001` | 应用未就绪或正在停止（HTTP 503） |
| `KERNEL_UNAVAILABLE_002` / `003` / `004` | 限流 / 并发上限 / 熔断拒绝（HTTP 429 / 503 / 503，限流与熔断带 `Retry-After`）；缓存子系统的[分区限流](/caching/rate-limiting)不放行时也是 `002` |
| `KERNEL_UNAVAILABLE_005` | 周期健康探针失败或超时 |
| `KERNEL_TIMEOUT_001` / `KERNEL_CANCELLED_001` | 超过截止时间 / 截止时间到达之前调用方取消 |
| `KERNEL_UNEXPECTED_001` | 调用期间的未处理异常，或响应写不出 |
| `KERNEL_SECURITY_001` / `002` | 权限码重复 / 权限表已满 |
| `KERNEL_NOTFOUND_001` | 操作未登记 |
| `KERNEL_VALIDATION_001`–`004` | 载荷非法、类型化调用类型不符、不满足 Schema、自校验失败 |
| `KERNEL_VALIDATION_005` | 操作契约引用了未登记的权限码：装配完成时启动失败；装配之后的登记返回失败 |
| `KERNEL_VALIDATION_006` | 要求授权而没有判定者：契约声明了权限码或策略，Authorize 阶段却没有中间件；或端点挂了授权要求却没有装配授权能力 |
| `KERNEL_VALIDATION_007` | Provider 不认识查询用到的条件（查询所需的修订号高于 Provider 编译时的修订号），升级 Provider 包即可 |
| `KERNEL_OPERATION_001` / `002` | 操作 ID 重复 / 登记表已满 |

## 进阶与大型项目

- **能力包只依赖内核与抽象**：模块的特性项目引用 `Kernel` 与需要的 `.Abstractions`，不引用具体 Provider；Provider 由应用的 `Program.cs` 或组合包决定，换实现不改模块代码。
- **把图谱与管道纳入评审**：在 CI 里用命令行宿主的 `graph` 与 `pipeline` 命令（或 `App.DescribeGraph()` / `DescribePipeline()`）输出文本并存进仓库，能力选择与中间件顺序的变化在评审时可见。
- **启动核对放装配错误**：契约引用了不存在的策略、必需的配置组合不成立这类问题用 `FeatureContext.AddStartupCheck` 在任何特性启动之前报出，不要等第一次调用才失败。
- **登记表的容量**：操作与权限登记表缺省各 10000 项，满了分别报 `KERNEL_OPERATION_002` 与 `KERNEL_SECURITY_002`；运行期加载插件的宿主要把插件登记的操作与权限算进去。
- **诊断端点要认证**：图谱、管道与健康详情暴露了装配细节，对外时必须要求认证；探针端点只给编排器读状态。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `IFeature` / `IHostedFeature` / `IShadowAwareFeature` | 写能力包与 Provider，见[能力包与中间件](/extending/feature)与[编写 Provider](/extending/provider) |
| `IPipelineMiddleware` | 横切逻辑，按阶段登记 |
| `IHealthContributor` / `PeriodicHealthContributor` | 把外部连接的状态接进健康快照 |
| `IPolicy` | 自定义授权策略 |
| `IAuditSink` | 审计事件的去处，一般由审计 Provider 提供 |
| `IOperationResponseFilter` | 成功响应写进上下文前的过滤 |
| `IPlugin` / `IPluginHost` | 插件与插件宿主 |
| `TryAdd*` 先注册 | 在 `AddXiHan` 之前注册 `TimeProvider`、`ILoggerFactory`、`IAuditSink`、`StartupBannerOptions`，内核不覆盖 |
| `UseBuiltInMiddleware = false` | 换掉内置的 Observe、截止时间、Resilience、Validate 四个中间件 |

## 常见问题

### 只想跑一个后台进程，需要 ASP.NET Core 吗

不需要。引用内核，在通用宿主的 `HostApplicationBuilder` 上调用 `AddXiHan`，后台任务写成托管特性或作业。需要配置目录装载、命令行命令时再加 `Hosting.CommandLine`。

### `App.InvokeAsync` 抛 `KERNEL_HOSTING_004`

应用只在 `Ready` 或 `Degraded` 状态接受调用。在 `IHostedFeature.StartAsync` 里同步发起调用时应用还没就绪；把这类工作放进后台循环，或在宿主启动完成之后再做。

### 内核为什么不自带 Redis、数据库这些实现

内核只提供机制，具体实现由 Provider 包提供，经能力图谱选择。每个抽象都有一个零外部依赖的默认实现，内核本身因此能在任何环境启动，见[微内核](/concepts/microkernel)。

### 怎样确认某个类型能长期依赖

看它的 `[ApiLevel]`：`Stable` 在同一大版本内不破坏；`Preview` 的小版本可能有破坏，并在更新日志给出迁移方式。本页[稳定性](#稳定性)列出了全部 `Preview` 类型与成员。

## 延伸阅读

- 应用启动：[装配入口](/startup/bootstrap)、[特性与清单](/startup/features)、[能力图谱与 Provider](/startup/capabilities)、[生命周期与健康](/startup/lifecycle)、[依赖注入](/startup/dependency-injection)、[执行管道](/startup/pipeline)、[调用上下文](/startup/invocation-context)
- 相关包：[Primitives](/packages/primitives)、[Kernel.Generators](/packages/kernel-generators)、[Kernel.Analyzers](/packages/kernel-analyzers)
- [操作契约](/web/operations)、[弹性与限流](/common/resilience)、[审计](/common/auditing)
- 概念：[微内核](/concepts/microkernel)、[管道与中间件](/concepts/middleware)、[模块化](/concepts/modularity)
- 规范：RFC-0002《清单》、RFC-0003《调用上下文与传播》、RFC-0004《管道阶段与排序》、RFC-0011《操作契约与 XGI》
