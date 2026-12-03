来源：https://framework.docs.xihanfun.com/getting-started/concepts

# 核心概念

这一页是 XiHan Framework 特有概念的词汇表：特性与清单、能力图谱、执行管道、调用上下文、操作契约、默认实现与 Provider、结果与错误、环层、命名与稳定性分级。后面每一章都用这些词，读完[第一个应用](/getting-started/first-app)再读这一页效果最好，因为每个概念你都已经在代码里碰过。

::: tip 与「基础概念」一章的分工
依赖注入、微内核、管道与中间件、模块化、渐进式框架这些通用概念，在[基础概念](/concepts/)一章里从零讲起：

- [依赖注入与控制反转](/concepts/dependency-injection)
- [模块化](/concepts/modularity)
- [微内核](/concepts/microkernel)
- [管道与中间件](/concepts/middleware)
- [渐进式框架](/concepts/progressive)

本页只讲这些思想在曦寒里落成了什么具体的类型、规则与约束。
:::

## 概念地图

> 图：启动期由特性与清单装配出能力图谱和管道；运行期每次调用穿过同一条管道，在 Handle 阶段执行操作，操作只经子系统抽象访问实现

一句话串起来：应用由若干**特性**组成，每个特性带一份**清单**；内核在启动前按清单里的**能力 ID** 求解出一张**能力图谱**，决定装配谁、按什么顺序装配；运行时每次调用都由**协议适配器**翻译成同一种调用，带着**调用上下文**穿过固定阶段的**执行管道**；业务以**操作**的形式在 Handle 阶段执行，经子系统的**抽象**访问**默认实现**或 **Provider**；结果用 `Result` 与 `Error` 表达，再由协议适配器翻译回去。

## 特性与清单

**特性**是实现 `IFeature` 的类，是内核装配的最小单元。它只有两个成员：

| 成员 | 作用 |
| --- | --- |
| `Manifest Manifest` | 清单：这个特性是谁（清单 ID、包、版本、稳定性）、提供哪些能力、依赖哪些能力、贡献了哪些权限码与操作 |
| `void Configure(FeatureContext context)` | 构建期调用一次，显式登记服务、中间件、权限码与操作 |

特性没有基类、没有生命周期钩子，内核也不扫描程序集：应用用 `UseFeature<T>()` 显式加入每一个特性。需要在启动与停止时做事（建连接、起后台循环）的特性实现 `IHostedFeature`，多出 `StartAsync` 与 `StopAsync` 两个方法，内核按图谱顺序启动、按逆序停止。

**能力包**是包含一个或多个特性的项目或 NuGet 包。框架里每个子系统的默认实现与 Provider 都是能力包；应用自己的业务模块也写成能力包。它是组织代码的方式之一，不是强制的模块系统。详见[特性与清单](/startup/features)。

## 能力 ID 与能力图谱

依赖按**能力**声明，不按包名或类型。能力 ID 的形式是 `<领域>.<能力>`，引用时带接口版本：`persistence.relational@1`、`caching.distributed@1`。同一能力可以由多个特性提供，`persistence.relational` 可以来自 `Persistence.InMemory`、`Persistence.EntityFrameworkCore` 或 `Persistence.SqlSugar`。

内核在构建期收集全部清单，求解出**能力图谱**：

1. 为每条 `Requires` 找提供者。接口版本必须相等，不做范围匹配。
2. 同一能力有多个候选时按规则选一个：配置 `XiHan:Providers:<能力 ID>` 或代码里 `UseProvider` 指定的优先；否则只有一个显式 Provider 就选它，清单角色是 `default` 的默认实现自动让位；还剩多个就报错，要求应用指定。
3. 拓扑排序，被依赖者在前，结果确定、可打印。

求解失败都在启动期报错，错误信息带着双方：

| 错误码 | 含义 |
| --- | --- |
| `KERNEL_CAPABILITY_001` | 必需的能力没有提供者 |
| `KERNEL_CAPABILITY_002` | 循环依赖 |
| `KERNEL_CAPABILITY_003` | 有提供者，但接口版本不符 |
| `KERNEL_CAPABILITY_004` | 同一能力有多个候选且没有指定 |
| `KERNEL_CAPABILITY_005` | 清单 ID 重复 |

启动日志、`App.DescribeGraph()` 与命令行的 `graph` 命令打印同一份图。详见[能力图谱与 Provider](/startup/capabilities)。

## 执行管道

每次调用都经过一条固定十一个阶段的管道，阶段的名字与顺序由规范规定，不能增删：

> 图：每次调用都按固定顺序穿过十一个阶段，入口不论来自哪种协议，业务都只在 Handle 阶段执行

特性按阶段插入中间件，不需要知道其他中间件的存在。同一阶段内的次序先按 `Placement`（`Beginning` 或 `End`），再按归属清单 ID 排出可复现的基准次序；中间件之间有真正的依赖时用 `Before` / `After` 显式声明，基准次序不表达依赖。管道不绑定 HTTP：Web 请求、命令行命令、消息消费、作业触发与插件回调走同一条管道，认证、租户、授权、校验、幂等、事务只写一次。

管道与中间件的一般原理见[管道与中间件](/concepts/middleware)；各阶段的职责与提供中间件的包见[执行管道](/startup/pipeline)。

## 调用上下文

`InvocationContext` 是一次调用的全部上下文，沿管道传给每个中间件与操作：

| 内容 | 说明 |
| --- | --- |
| `CancellationToken`、`Deadline` | 取消令牌与绝对截止时间，下游调用照此取消 |
| `TraceId` 等 | W3C Trace 上下文，日志、追踪与错误响应共用 |
| Baggage | 已登记的键：`xihan.tenant`、`xihan.principal`、`xihan.correlation`、`xihan.idempotency-key`、`xihan.locale` |
| 作用域对象与服务 | 中间件之间传递的数据，以及本次调用的 `IServiceProvider` |

主体与租户组成的安全上下文由 Authenticate 与 Tenant 阶段写入，之后的阶段只读不改。网络入站不接受客户端自报的租户与主体，它们只能由凭据与租户解析规则推出。详见[调用上下文](/startup/invocation-context)。

## 操作契约

业务以**操作**为单位声明：一个类实现 `IOperation<TRequest, TResponse>` 并标注 `[Operation]`。操作 ID 的形式是 `<资源复数>.<动词>`，如 `orders.create`。源生成器从契约产出登记代码与请求、响应的 JSON Schema；**协议适配器**把 HTTP 请求、gRPC 调用、MCP 的 `tools/call` 与命令行参数翻译成同一种调用，名字按操作 ID 推导，也可以逐个覆盖：

| 操作 ID | HTTP | gRPC | MCP tool | 命令行 |
| --- | --- | --- | --- | --- |
| `orders.create` | `POST /orders` | `Orders/Create` | `orders_create` | `orders create` |
| `orders.get` | `GET /orders/{id}` | `Orders/Get` | `orders_get` | `orders get` |
| `orders.list` | `GET /orders` | `Orders/List` | `orders_list` | `orders list` |

`[Operation]` 上的 `Expose` 决定暴露给哪些协议（`Http`、`Grpc`、`Mcp`、`CommandLine`、`Ai`），`Permission` 或 `Policy` 声明授权要求，`Stability` 声明稳定性。授权要求、Schema 与错误码在各协议上一致。详见[操作契约](/web/operations)。

## 默认实现与 Provider

每个子系统有一个抽象包，配一个零外部依赖、容量有界的**默认实现**，再由 **Provider** 包接入外部设施：

| 角色 | 包名形式 | 示例 |
| --- | --- | --- |
| 抽象 | `<领域>.Abstractions` | `Caching.Abstractions` |
| 默认实现 | 按机制命名 | `Caching.InMemory`、`ObjectStorage.FileSystem` |
| 经持久化子系统的 Provider | `<领域>.Database` | `Security.Database`、`Scheduling.Database` |
| 接外部设施的 Provider | 按技术命名 | `Caching.Redis`、`Persistence.EntityFrameworkCore` |
| 一致性套件 | `<领域>.Conformance` | `Caching.Conformance` |

「默认」是清单里的角色（`role: default`），不进包名。换 Provider 只加包、加一行 `UseFeature`，业务代码不变；默认实现与 Provider 跑同一套一致性套件，行为差异在套件里可见。

## 结果与错误

可恢复的失败用 `Result` 与 `Error` 表达，不抛异常；配置与编程错误才抛 `FrameworkException`。错误码的形式是 `<领域>_<KIND>_<三位序号>`，如 `PERSISTENCE_CONFLICT_001`、`SECURITY_DENIED_004`。KIND 决定各协议上的状态：

| KIND | HTTP | gRPC | 命令行退出码 |
| --- | --- | --- | --- |
| `VALIDATION` | 400 | `InvalidArgument` | 2 |
| `NOTFOUND` | 404 | `NotFound` | 3 |
| `DENIED` | 403；未认证、凭据无效、需要二次验证为 401 | `PermissionDenied`；同上为 `Unauthenticated` | 4 |
| `CONFLICT` | 409 | `Aborted` | 5 |
| `UNAVAILABLE` | 503；限流为 429 | `Unavailable` | 6 |
| `TIMEOUT` | 504 | `DeadlineExceeded` | 7 |
| `CANCELLED` | 408 | `Cancelled` | 8 |
| 其他 | 500 | `Internal` | 1 |

`Error` 只携带消息键与参数，不携带文案；宿主在 Egress 按调用方的区域翻译，HTTP 上写成 RFC 9457 Problem Details。详见[结果与错误处理](/web/errors)。

## 本地化

面向人的文案不写在代码里。代码只引用消息键常量（`<领域>Messages`），每种语言一个文件 `Localization/<区域>.json`，内置十种区域，默认 `en-US`。取文案用 `key.L()`，按当前调用的区域渲染。详见[全球化和本地化](/common/localization)。

## 环层与依赖规则

包按环层组织，依赖只能指向更低的环，同环之间只经抽象包往来：

> 图：包按环层组织，依赖只能指向更低的环；工具链在环层之外，可以引用任何一环

| 规则 | 内容 |
| --- | --- |
| 依赖方向 | 只能向下依赖；同环之间只经 `.Abstractions` 与纯契约的 `Domain` |
| 第三方依赖 | 原语层不引用任何包；内核、`Domain` 与全部 `.Abstractions` 包只允许引用 `Microsoft.Extensions.*.Abstractions` 包，以及白名单里的 `Microsoft.Extensions.Options`、`Microsoft.Extensions.Primitives`、`System.Threading.RateLimiting` 三个包。只在编译期使用的引用（`PrivateAssets="all"` 的分析器与构建工具）不受此限 |
| 反射 | 原语层与内核零反射；反射只允许出现在 `Plugins.InProcess` |
| 工具链 | 分析器、生成器、一致性套件、测试与命令行工具在环层之外，可以引用任何一环 |

这些规则由架构测试与分析器执行，违反即 CI 失败。微内核的一般思想见[微内核](/concepts/microkernel)。

## 命名约定

名字由术语表推出，架构测试校验：

| 名字 | 形式 | 示例 |
| --- | --- | --- |
| 包 ID 与命名空间 | `XiHan.Framework.<领域>[.<角色>]` | `XiHan.Framework.Caching.Redis` |
| 清单 ID | `xihan.<领域>.<名称>` | `xihan.caching.redis` |
| 能力 ID | `<领域>.<能力>@<版本>` | `caching.distributed@1` |
| 操作 ID | `<资源复数>.<动词>` | `orders.create` |
| 配置节 | `XiHan:<领域>` | `XiHan:Caching:Redis` |
| 错误码 | `<领域>_<KIND>_<序号>` | `CACHING_UNAVAILABLE_001` |
| 消息键 | `<领域>.<资源>.<键>` | `security.token.subject_missing` |

类型名不带 `XiHan` 前缀；`Default`、`Core`、`Common`、`Manager`、`Helper` 等词不进包名与领域名。完整文法见[能力包与中间件](/extending/feature#命名规则)。

## 稳定性分级

公开类型都带 `[ApiLevel(Stability, <引入版本>)]`，公开面以各包的 `PublicAPI.Shipped.txt` 与 `PublicAPI.Unshipped.txt` 为准：

| 级别 | 含义 |
| --- | --- |
| `Stable` | 大版本内不破坏 |
| `Preview` | 小版本可能变更，补丁版本不变；每次变更都在更新日志写明怎么改 |
| `Experimental` | 小版本可能变更或移除，用于收集反馈 |
| `Internal` | 不对外承诺，分析器阻止外部引用 |
| `Deprecated` | 将在下一个大版本移除 |

级别在同一大版本内只升不降。`Stable` 的成员不引用 `Preview` 或 `Experimental` 的类型，也不声明可选参数（用重载或选项记录代替），分别由分析器 `XH0006` 与 `XH0008` 在编译期检查。要求升级时不改代码，就只用 `Stable` 的 API。

特性清单里也有一个 `stability`，用同样的五个级别，说的是另一件事：这个包作为一项能力实现有多成熟、适合用在哪里。它与包里公开类型的 `[ApiLevel]` 各自标注，不必相同。比如一个内存实现的特性类型与选项是 `Stable`，调用它们的代码在大版本内不用改；清单却可以标 `Preview`，表示这项能力实现的成熟度还在预览。包参考各页信息表的「稳定性」一行把两者分开写。

## 一页速查

| 词 | 一句话 | 详见 |
| --- | --- | --- |
| 特性 | 实现 `IFeature` 的类，内核装配的最小单元 | [特性与清单](/startup/features) |
| 清单 | 特性的身份证：提供与依赖的能力、贡献的权限码与操作 | [特性与清单](/startup/features) |
| 能力 ID | 依赖的单位，`<领域>.<能力>@<版本>` | [能力图谱与 Provider](/startup/capabilities) |
| 能力图谱 | 内核从全部清单求解出的装配顺序与 Provider 选择 | [能力图谱与 Provider](/startup/capabilities) |
| 执行管道 | 每次调用必经的十一个固定阶段 | [执行管道](/startup/pipeline) |
| 调用上下文 | `InvocationContext`：取消、截止、Trace、Baggage、作用域服务 | [调用上下文](/startup/invocation-context) |
| 操作 | `IOperation<TRequest, TResponse>` + `[Operation]`，业务的最小单位 | [操作契约](/web/operations) |
| 协议适配器 | 把 HTTP、gRPC、MCP、命令行翻译成同一种调用 | [多协议暴露](/protocols/grpc) |
| 默认实现 | 零外部依赖、容量有界、`role: default` 的实现 | [持久化与 Provider](/persistence/overview) |
| Provider | 接外部设施的实现，有它时默认实现让位 | [写一个 Provider](/extending/provider) |
| 一致性套件 | 默认实现与 Provider 共同要通过的行为测试 | [一致性套件与门禁](/testing/conformance) |
| 组合包 | 预先写好的一串 `UseFeature`：Minimal、Standard、Full | [组合包与选包](/getting-started/profiles) |

## 下一步

- [组合包与选包](/getting-started/profiles)：Minimal、Standard、Full 各含什么，生产环境加哪些 Provider
- [装配入口](/startup/bootstrap)：从 `AddXiHan` 开始系统学习应用启动
