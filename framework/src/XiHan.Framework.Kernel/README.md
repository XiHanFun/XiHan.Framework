# XiHan.Framework.Kernel

## 关于

`XiHan.Framework.Kernel` 是框架的微内核：应用构建、能力图谱求解、执行管道与内置中间件、操作契约与调用器、安全原语、健康与插件抽象。所有应用都经它装配；它不处理 HTTP，不含具体的子系统实现。

## 主要特性

* `AddXiHan` 收集特性、求解能力图谱，并按拓扑顺序装配
* 带阶段与次序约束的执行管道，内置观测、截止时间、弹性（熔断、限流、并发）与契约校验中间件
* 操作契约 `[Operation]` 与 `IOperationInvoker`，协议适配器按登记表发布
* `Principal`、`TenantContext`、权限登记与出站地址策略等安全原语
* 健康快照与 `IHealthContributor`；失败结果只带消息键，按调用方区域翻译
* 按节点角色装配：节点在 `XiHan:Hosting:Roles` 声明角色，清单声明了 `NodeRoles` 的特性只在角色相交的节点上启动

## 如何使用

### 安装

```bash
dotnet add package XiHan.Framework.Kernel
```

### 使用

通常经 `Hosting.AspNetCore` 或 `Hosting.CommandLine` 间接使用。在通用宿主上直接使用内核：

```csharp
var builder = Host.CreateApplicationBuilder(args);
builder.AddXiHan(xihan => xihan.UseFeature<WorkerFeature>());   // WorkerFeature 是应用自己的特性
await builder.Build().RunAsync();
```

常用配置节：`XiHan:Kernel`（启动与停止超时、失败策略）、`XiHan:Kernel:Resilience`（按操作的限制）、`XiHan:Kernel:Banner`（启动 Banner）、`XiHan:Providers`（指定能力提供者）、`XiHan:Hosting:Roles`（本节点角色，如 `["worker"]`；不写就是全部角色）。

宿主启动时先打印启动 Banner：字符画 Logo、框架版本、应用、环境、运行时与操作系统，写到标准输出，没有重定向的控制台上 Logo 带颜色（设置 `NO_COLOR` 可去掉）。`XiHan:Kernel:Banner:Enabled=false` 关闭；要改写入目标，在 `AddXiHan` 之前登记自己的 `StartupBannerOptions`。命令行宿主缺省不打印。

## 主要类型

此库提供的主要类型：

* `AppBuilder`、`App`：装配入口与运行中的应用
* `KernelOptions`、`StartupBannerOptions`：内核选项与启动 Banner 的选项
* `NodeRoles`：本节点角色（Preview）。框架认识 `http`（映射协议适配器的端点）与 `worker`（消费消息、运行调度引擎），其余由应用定义；`Has(role)`、`Admits(manifest)`，没有配置时对任何角色都为真。容器里登记为单例，另有 `App.NodeRoles`、`FeatureContext.NodeRoles` 与 `AppBuilder.UseNodeRoles`；角色不相交的 `IHostedFeature` 照常装配、不启动不停止（`FeatureStatus.IsDormant`）。配置写错即构建失败（`KERNEL_HOSTING_006`）
* `IFeature`、`IHostedFeature`、`FeatureContext`：特性与它的装配入口。实现了 `IAsyncDisposable` 或 `IDisposable` 的特性由内核释放：装配失败时当场释放，否则随 `App` 释放，启动失败的也一样
* `IHealthContributor`、`PeriodicHealthContributor`：健康条目；后者在后台按间隔探测，读取时只返回最近一次结果
* `BackgroundLoop`：特性里的后台循环，按间隔执行或常驻，随停止信号收尾
* `BindingResolver`、`BindingValue`：资源绑定的解析与结果（主值与其余属性；打印时主值遮蔽、属性只列名字）；`FeatureContext.Bindings` 是装配时解析好的一份，`FeatureContext.ServiceBindingRoot` 是应用指定的绑定根目录，装配之后还要按同样的来源解析时用它；进程内插件经 `PluginContext.ServiceBindingRoot` 拿到它的宿主所用的同一个根目录。绑定目录里一个文件最多 `MaxFileBytes`（524288）字节、一个绑定的文件合计最多 `MaxBindingBytes`（1048576）字节，读的时候到上限就停；一个绑定目录最多 `MaxBindingFiles`（128）个文件、根目录下最多 `MaxBindings`（128）个绑定（以 `.` 开头的文件不计，只解析点了名的绑定时不数绑定），先数、后读；超过即启动失败（`KERNEL_HOSTING_005`，消息只带绑定名、文件名与上限）。根目录下以 `.` 开头的子目录不是绑定，不读、不计；目录项可以是符号链接，名字取目录项自己的、内容取链接最终指向的，Kubernetes 把 projected volume 直接挂到根目录（`..data` 与带时间戳的目录）或把 Secret 卷挂到一个绑定目录都读得出卷里当前的内容
* `BindingRules`：清单声明的绑定的核对（必需的绑定没有能用的内容、来源声明的类型与清单不同，可选的也核对类型），内核装配特性时（不合即启动失败，`KERNEL_HOSTING_001`）与进程外、Wasm、进程内三种插件宿主共用
* `PipelineBuilder`、`IPipelineMiddleware`、`PipelineStage`：执行管道
* `OperationAttribute`、`IOperation<TRequest, TResponse>`、`IOperationInvoker`：操作契约与调用。XGI 入口把响应写成载荷时写不成合法的 JSON 文本（浮点成员是 NaN，字符串里有孤立的代理项，写出的整段文本嵌套超过 64 层或有重复成员）即以 `KERNEL_UNEXPECTED_001` 结束、没有载荷，不像 System.Text.Json 的缺省那样把孤立的代理项写成转义的 U+FFFD；64 层、最里层有值的响应照常写出（ADR-0318、ADR-0319），选项与生成时一致、走源生成快速路径的序列化上下文也一样（ADR-0329）；写出先快后慢：先照序列化上下文自己的元数据写、能走快速路径就走，快速路径写不出 64 层、最里层是可空值的或更深的时再按元数据写一遍，只生成快速路径（`GenerationMode = Serialization`）的上下文照常写出普通的响应（ADR-0342）；写不出时记一条 Error 日志（类别是 `OperationInvoker`，带操作 ID、调用的 Trace ID 与错误码，不带响应的内容，ADR-0329），Span 与指标照调用方拿到的结果记失败（ADR-0341）；直接调 `OperationDescriptor.EncodeResponse` 时写不出只抛 `ArgumentException`，超过写出深度时 System.Text.Json 的 `JsonException` 放在 `InnerException` 里（ADR-0320）；类型化入口不经 JSON，交出处理器返回的对象。Validate 阶段只在描述带 Schema 时把类型化的请求编成 JSON，请求里的字符串有孤立的代理项、浮点成员是 NaN 或无穷、超过序列化上下文的深度上限即以 `KERNEL_VALIDATION_001`（`reason` 为 `$`）结束，64 层、最里层有值的照常编出，与原始调用里同样的请求相同（ADR-0320、ADR-0329）
* `FrameworkDiagnostics`：内核的 ActivitySource 与 Meter（名字都是 `XiHan.Framework`）。Span `xihan.invoke` 与指标 `xihan.invocations`、`xihan.invocation.duration` 带 `xihan.outcome`；操作调用另带 `xihan.operation`（操作 ID），不是操作调用时没有这个标签。XGI 入口经完整管道的调用在 Observe 阶段定结果之前编码响应，写不出时 Span 状态为 Error、说明 `KERNEL_UNEXPECTED_001`，`xihan.outcome` 与两个指标记 `failure`，与调用方拿到的一致（ADR-0341）
* `UnreadableDeadlineLog`：调用方给的截止时间读不出时的限频告警，内核登记为单例。请求头（`xihan-deadline`、`grpc-timeout`）与插件回调各算一类，每类 1 分钟最多一条 Warning，不带原值，下一条带上被压掉的条数
* `SecurityContext`、`Principal`、`PermissionRegistry`：安全上下文与权限登记；`ResourceName` 是统一资源名 `xrn:<partition>:<service>:<tenant>:<type>/<id>`，ID 段不含 `/`、空白、控制字符（U+0000–U+001F 与 U+007F–U+009F，ADR-0330）与孤立的代理项（ADR-0321），不合即构造抛出 `ArgumentException`、`TryParse` 为假
* `IPolicy`、`OutboundAddressPolicy`：自定义授权策略；向用户给的地址发请求时能连哪些 IP，缺省只有公网地址
* `ResultJson`：Result 与 Error 的线上 JSON 编码，与各语言 SDK 逐字一致。写出严格（RFC-0001「写出与转交」，ADR-0320）：文案、细节或值里的字符串有孤立的代理项，或整段文本没过 JSON 文本的共同检查（层数从结果的根算起、重复成员），`Write`、`WriteMaybe` 与 `WriteError` 抛出 `ArgumentException`，不写成 U+FFFD
* `JsonText`、`JsonTextProblem`、`JsonTextProblemKind`：读取 JSON 文本的共同检查，操作载荷、清单与消息信封都先过它，XGI 入口写出的响应也过它（ADR-0319）。`JsonText.FindProblem(utf8)` 核对语法、嵌套不超过 `MaxDepth`（64）层、合法的 Unicode 与任何一层都没有重复的成员，通过时返回无值的 `Maybe`，否则是第一个问题：`Kind` 是 `Syntax`、`NestingTooDeep`、`InvalidUtf8`、`LoneSurrogate` 或 `DuplicateMember`，`Path` 在重复成员时是第二次出现的路径（如 `$.data.lines[0].sku`），其余都是语法错误、一律是 `$`。语法错误不论出现在哪里都优先于重复成员，几种语法错误之间报文本里第一处

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/kernel)

## 相关包

* 原语层：[XiHan.Framework.Primitives](https://www.nuget.org/packages/XiHan.Framework.Primitives)
* 操作登记与 Schema 的源生成器：[XiHan.Framework.Kernel.Generators](https://www.nuget.org/packages/XiHan.Framework.Kernel.Generators)
* 命名与稳定性规则分析器：[XiHan.Framework.Kernel.Analyzers](https://www.nuget.org/packages/XiHan.Framework.Kernel.Analyzers)

## 反馈与贡献

`XiHan.Framework.Kernel` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
