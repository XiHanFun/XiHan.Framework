来源：https://framework.docs.xihanfun.com/concepts/observability

# 可观测性

这一页讲可观测性的基本概念：追踪、指标、日志三类信号各自回答什么问题，W3C Trace Context 怎样把一次请求在多个服务里串起来，OpenTelemetry 在其中的位置，以及健康探针该怎么设计；再对应到本框架内核自带的追踪与指标和 `Observability.*` 包。读完你能决定一个服务要打哪些点、采样率怎么定、探针该检查什么。

## 概念

可观测性指的是只看系统对外发出的信号，就能推断它内部发生了什么，包括事先没有预料到的问题。监控回答「已知的指标正常吗」，可观测性还要回答「这个请求为什么慢」这类临时提出的问题。它靠三类信号支撑。

### 三类信号

| 信号 | 是什么 | 回答什么 | 代价 |
| --- | --- | --- | --- |
| 追踪（traces） | 一次请求经过的各段工作（Span）组成的树，每段有起止时间、属性与父子关系 | 慢在哪一段、错在哪个服务、调用了哪些下游 | 量大，通常要采样 |
| 指标（metrics） | 按时间窗口聚合的数字：计数器、直方图、仪表 | 每秒多少请求、失败率多少、p99 延迟多少 | 便宜，可长期保存；标签取值多时序列数爆炸 |
| 日志（logs） | 一条条带时间戳的离散事件 | 当时具体发生了什么、参数与错误详情是什么 | 量大、难聚合，要控制级别 |

三者不是互相替代，而是互相跳转：告警从指标发现失败率升高，从指标的样本跳到一条失败的链路，再从链路里的 Span 跳到同一个 trace-id 的日志。

> 图：三类信号各管一件事，靠同一个 trace-id 互相跳转；上下文经 traceparent 跨进程传递，信号经 OTLP 交给 Collector 再分发到后端

### 上下文传播与 W3C Trace Context

一次请求跨越多个服务时，每个服务都要知道「我属于哪条链路、父 Span 是谁」。W3C Trace Context 把它标准化成两个头：

- `traceparent`：版本、32 位十六进制的 trace-id、16 位十六进制的父 Span ID 与采样标志，形如 `00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01`。
- `tracestate`：各厂商自己的附加状态。

W3C Baggage 是配套的另一个头 `baggage`，携带随链路传播的业务键值，例如关联 ID 与区域。消息、gRPC 元数据等非 HTTP 载体也用同样的格式传递，链路才能跨越消息代理。

> 图：一条链路的瀑布图：每个 Span 都带同一个 trace-id 与父 Span，跨服务、跨消息代理也能拼成一棵树

### OpenTelemetry

OpenTelemetry 是厂商中立的可观测性标准与工具集：统一的 API 与 SDK 让代码只打一次点；OTLP 协议把信号发出去；Collector 负责接收、批处理、采样与转发；语义约定规定了 Span 与指标的命名。后端（链路存储、时序数据库、日志平台）可以随时更换，应用不用改代码。.NET 的 `ActivitySource`、`Meter` 与 `ILogger` 本身就是 OpenTelemetry 在 .NET 里的 API。

### 采样

链路全量保存代价太高，要采样：

- **头部采样**：链路开始时按比例决定留或不留，下游沿用上游的决定，整条链路要么全留要么全丢。简单、开销小，但慢请求与失败请求也按比例丢。
- **尾部采样**：链路结束后再决定，可以「失败全留、慢的全留、成功的抽样」，需要在 Collector 里缓存整条链路，部署更重。

指标不采样：每次调用都计数，所以失败率等统计始终准确。

### 健康探针

编排器（如 Kubernetes）靠探针判断实例状态，三种探针的含义不同：

| 探针 | 问的是 | 失败的后果 | 该检查什么 |
| --- | --- | --- | --- |
| 启动（startup） | 启动流程完成了吗 | 继续等，超时才重启 | 初始化是否走完 |
| 就绪（readiness） | 现在能接流量吗 | 从负载均衡里摘除，不重启 | 自身是否可服务 |
| 存活（liveness） | 进程还活着吗 | 重启容器 | 只查进程本身是否卡死 |

常见错误是让存活探针去检查数据库或下游：下游一抖，所有实例被同时重启，故障被放大。外部依赖的状况应该体现在就绪或「降级」状态里，而不是触发重启。

### 解决什么问题

- 线上问题定位：从「用户说慢」到具体的服务、阶段与那一次请求的日志。
- 容量规划：吞吐、延迟与资源使用的趋势。
- 告警：失败率、延迟、积压超过阈值时通知值班。
- 发布验证：新版本上线后对比关键指标。

可观测性不等于审计：审计记录的是「谁在什么时候对什么做了什么」，要完整、不可采样、长期保存，是业务与合规需求，框架里由[审计](/common/auditing)单独负责。

## 优缺点与适用场景

| 优点 | 缺点 |
| --- | --- |
| 跨服务定位问题，不必登录机器翻日志 | 信号量大，存储与传输有成本 |
| 标准化后后端可换，打点只做一次 | 指标标签设计不当会让序列数爆炸 |
| 指标便宜，适合长期趋势与告警 | 采样会丢掉部分链路 |
| 日志与链路可以互相跳转 | 信号离开进程，有泄露敏感数据的风险 |

几乎所有上线运行的服务都需要基本的可观测性。差别在投入多少：单体内部工具可能只要日志与几个指标；多服务的线上系统需要完整的链路、Collector 与告警。

## 怎么取舍

| 问题 | 建议 |
| --- | --- |
| 先打哪些点 | 先用框架与运行时自带的信号（每次调用的 Span、计数、耗时，HTTP 与运行时指标），够用就不加；业务关键路径再补自己的 Span 与指标 |
| 采样率 | 开发测试用 1；生产按流量从 0.1 到 0.01 取，只在入口服务设，下游沿用；需要失败全留时保持 1，在 Collector 里做尾部采样 |
| 指标标签 | 只放取值有限的维度（结果、操作、状态码）；用户 ID、订单号、请求路径放进 Span 属性或日志 |
| 日志级别 | 生产默认 Warning，关心的类别单独放开；高频路径改成指标 |
| 导出路径 | 应用只发 OTLP 给就近的 Collector，后端的选择留在 Collector 配置里 |
| 探针 | 存活只查进程，就绪看自身可服务，外部依赖的问题报成降级 |

建议：

- 指标用来告警，链路用来定位，日志用来看细节，不要让一种信号去做另一种的事。
- 日志用结构化模板，参数作为字段而不是拼进字符串。
- 令牌、口令、证件号不进任何信号。

## 本框架怎么落地

### 内核自带的信号

框架不包装自己的追踪、指标或日志接口，直接用 .NET 的 `ActivitySource`、`Meter` 与 `ILogger`。内核的 `FrameworkDiagnostics` 持有一个名为 `XiHan.Framework` 的 `ActivitySource` 与 `Meter`，执行管道的 Observe 阶段为每次调用发出：

| 信号 | 名字 | 标签 |
| --- | --- | --- |
| Span | `xihan.invoke` | `xihan.outcome`，操作调用另带 `xihan.operation` |
| 计数器 | `xihan.invocations` | 同上 |
| 直方图 | `xihan.invocation.duration`（毫秒） | 同上 |

`xihan.outcome` 取 `success`、`failure` 或 `unset`；`xihan.operation` 只取登记过的操作 ID，取值数有上限。HTTP 请求、消息处理、作业都经同一条管道，所以都有这一个 Span 和两个指标；消息、持久化等子系统不另起 `ActivitySource` 或 `Meter`。没有任何监听者时 `StartActivity` 返回 `null`，几乎没有开销。框架内部的日志全部用 `[LoggerMessage]` 源生成，类别名是类型全名，按命名空间前缀调级别。

### 上下文传播

| 载体 | 读入 | 写出 |
| --- | --- | --- |
| HTTP | `traceparent` 头决定调用的 trace-id 与父 Span；`baggage` 头只收 `xihan.correlation`、`xihan.idempotency-key`、`xihan.locale` | 调下游 HTTP 时 `HttpClient` 按当前 Activity 自动写 `traceparent`；`HttpInvocation.FormatBaggage` 生成 `baggage` 头 |
| 消息 | 信封扩展 `traceparent`，以及 `xihantenant`、`xihancorrelation`、`xihanlocale` 等 | 在调用内发布时，发布者从当前调用补齐这些扩展 |
| 插件 | 宿主写给插件的 `traceparent` 以 `xihan.plugin.invoke` 为父级 | 插件带回的回调挂在同一条链路下 |

所以 HTTP 请求、它调用的下游服务、它发出的消息与消息的处理器，都在同一个 trace-id 下；Problem Details、审计记录与日志用的也是这个 trace-id。调用上下文的成员见[调用上下文](/startup/invocation-context)。

### 导出：Observability.OpenTelemetry

`OpenTelemetryObservabilityFeature`（能力 `observability.export@1`，`Profiles.Full` 已带）把内核、ASP.NET Core、`HttpClient` 与运行时的信号接到 OpenTelemetry，连同日志一起导出。配置节 `XiHan:Observability:OpenTelemetry`：

- `ServiceName`、`ServiceVersion`：资源属性，缺省取入口程序集。
- `SamplingRatio`：根 Span 的采样比例，0 到 1，缺省 1；采样器是父级优先加按比例，有上游的沿用上游决定。
- `Otlp:Endpoint`、`Otlp:Protocol`：OTLP 端点与协议；不写端点时也认标准环境变量 `OTEL_EXPORTER_OTLP_ENDPOINT`，都没有就不导出。
- `Sources`、`Meters`：追加订阅应用自己的 `ActivitySource` 与 `Meter`，逗号分隔。
- `Console`：开发时把三类信号写到控制台。

框架做的是头部采样，尾部采样放在 Collector 里。去掉 `xihan.operation` 维度、调整直方图的桶、业务打点的写法见[日志与可观测性](/common/observability)。

### 运行信息：Observability.Host

`HostObservabilityFeature`（能力 `observability.host@1`，`Profiles.Full` 已带）提供单例 `IHostMonitor`，读进程与主机的 CPU、内存、磁盘、网卡、GPU、主板与运行时信息，供管理界面的服务监控页使用。它不启动任何外部命令，读不到的项为 `null` 而不是 0；使用率与速率由后台每 `SampleIntervalSeconds`（缺省 5 秒）采样一次。运行信息是给人看的当前快照，不是时间序列，趋势与告警仍用导出的指标。

### 健康与探针

- 特性、插件与应用共用生命周期状态（`Ready`、`Degraded`、`Failed` 等），应用状态由特性状态聚合而来。
- 外部连接、存储容量这类信息由 `IHealthContributor` 提供健康条目，如 `caching.redis.connection`、`messaging.outbox.backlog`。条目只能把应用从 `Ready` 压成 `Degraded`，不会让它失败。
- `app.MapXiHanHealth()` 映射 `/health/startup`、`/health/ready`、`/health/live` 三个端点，分别对应启动、就绪、存活探针；`Degraded` 时就绪探针仍然通过，存活探针只在应用 `Failed` 时失败。每个条目的详情由需要访问控制的 `MapXiHanHealthDetails()` 给出。

这正好符合上面的建议：外部依赖出问题时应用报降级、照常接流量，不会触发重启。端点细节见[生命周期与健康](/startup/lifecycle#探针端点)。

### 框架不提供的

| 框架不提供 | 应用可以这样做 |
| --- | --- |
| 尾部采样 | 在 OpenTelemetry Collector 里配置 |
| 自己的日志库或日志接口 | 用 `ILogger`；需要第三方日志库时按它的文档接到 `Microsoft.Extensions.Logging` |
| 子系统细分的 Span（消息、持久化各自一段） | 需要时用自己的 `ActivitySource` 在处理器里打点，自动成为 `xihan.invoke` 的子 Span |
| 按错误码、租户的指标 | 用自己的 `Meter` 建标签取值有限的指标 |
| 仪表盘与告警规则 | 在后端配置，依据 `xihan.invocations` 与 `xihan.invocation.duration` |

## 常见问题

### 收集器里看不到 Span

先确认导出器启用了：配了 `Otlp:Endpoint` 或环境变量 `OTEL_EXPORTER_OTLP_ENDPOINT`。再看采样：`SamplingRatio` 小于 1 时大部分根 Span 不采样，上游标为「不采样」的链路下游也不采样。本机排查时把 `Console` 打开。

### 存活探针要不要检查数据库

不要。数据库不可用时重启应用解决不了问题，反而会让所有实例同时重启。框架的存活探针只在应用 `Failed` 时失败，数据库等依赖的问题体现为健康条目与 `Degraded`。

### 指标后端的序列数太多

多半是标签取值太多。内核的两个指标只有结果与操作两个维度，仍嫌多时用 OpenTelemetry 的视图去掉操作维度；业务指标不要带用户 ID、订单号这类无界取值。

### 日志里怎么找到对应的链路

在调用里写的日志自动带当前 Span 的 trace-id 与 span-id，导出后在后端按 trace-id 关联。返回给客户端的 Problem Details 也带这个 trace-id，用户报错时让他提供即可。

## 延伸阅读

- 站内：[日志与可观测性](/common/observability)、[生命周期与健康](/startup/lifecycle)、[调用上下文](/startup/invocation-context)、[执行管道](/startup/pipeline)、[审计](/common/auditing)、[Observability.OpenTelemetry 包](/packages/observability-opentelemetry)、[Observability.Host 包](/packages/observability-host)
- 相关概念：[管道与中间件](/concepts/middleware)、[事件驱动](/concepts/event-driven)、[消息队列](/concepts/message-queue)
- [OpenTelemetry 概念](https://opentelemetry.io/zh/docs/concepts/)、[OpenTelemetry 采样](https://opentelemetry.io/zh/docs/concepts/sampling/)、[OpenTelemetry Collector](https://opentelemetry.io/zh/docs/collector/)
- [上下文传播（OpenTelemetry）](https://opentelemetry.io/zh/docs/concepts/context-propagation/)、[.NET 分布式跟踪概念](https://learn.microsoft.com/zh-cn/dotnet/core/diagnostics/distributed-tracing-concepts)
- [使用 OpenTelemetry 实现 .NET 可观测性](https://learn.microsoft.com/zh-cn/dotnet/core/diagnostics/observability-with-otel)、[配置存活、就绪和启动探针](https://kubernetes.io/zh-cn/docs/tasks/configure-pod-container/configure-liveness-readiness-startup-probes/)
- 维基百科：[可观测性（软件，英文）](https://en.wikipedia.org/wiki/Observability_(software))
