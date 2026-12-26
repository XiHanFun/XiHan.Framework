来源：https://framework.docs.xihanfun.com/packages/

# 包总览

XiHan Framework 由一组可以独立引用的 NuGet 包组成。这一页按领域列出全部包，每个一句话说明，并给出选包的顺序；每个包的能力 ID、配置键、主要类型、限制与错误码在各自的页面里。要完成某件事时先读[开发指南](/startup/features)。

::: tip 先看指南还是先看这里
| 问题 | 去处 |
| --- | --- |
| 要做某件事：装配特性、写操作、接数据库、做授权、发消息 | [开发指南](/startup/features) |
| 某个包有什么：能力 ID、配置键、主要类型、AOT 与限制 | 本册 |
:::

## 概念

包按环层组织，依赖只能指向更低的环：原语与内核在最里层，往外是领域契约与各子系统的抽象，再往外是默认实现与 Provider、宿主、协议与插件宿主，最外层是组合包。工具链（源生成器、分析器、测试与一致性套件、命令行工具）在环层之外，可以引用任何一环，只在开发期或测试里使用。

> 图：包按环层组织，依赖只能指向更低的环；工具链在环层之外，可以引用任何一环

包 ID 由术语表与文法推出：`XiHan.Framework.<领域>[.<角色>]`。

| 后缀 | 角色 | 示例 |
| --- | --- | --- |
| `.Abstractions` | 抽象包：接口、契约、阶段中间件，零第三方依赖 | `Caching.Abstractions` |
| 机制名 | 默认实现：零外部设施、容量有界，清单角色为 `default` | `Caching.InMemory`、`ObjectStorage.FileSystem` |
| `.Database` | 经持久化子系统的仓储读写的 Provider，数据库由应用选中的持久化 Provider 决定 | `Security.Database` |
| 技术名 | 接外部设施的 Provider | `Caching.Redis`、`Persistence.EntityFrameworkCore` |
| `.Conformance` | 一致性套件：实现必须通过的 xUnit 测试 | `Caching.Conformance` |
| `.Generators` / `.Analyzers` | 源生成器与分析器，开发期依赖 | `Kernel.Generators` |

默认是清单里的 `role`，不是包名：没有显式 Provider 时默认实现被选中，加入 Provider 后自动让位（[能力图谱与 Provider](/startup/capabilities)）。全部包共享一条版本线，取得方式见[环境与安装](/getting-started/installation)；稳定性按类型与成员标注（[稳定性分级](/getting-started/concepts#稳定性分级)），整包标为 Experimental 的是 `Caching.Remote` 与 `Plugins.Wasm`。

## 怎样选包

> 图：选包的顺序：先用组合包得到一套能跑的默认实现，再按暴露方式加协议，按生产设施换 Provider，最后加编译期与测试用的工具链

1. **先选组合包**：`Profiles.Minimal` 只有内核、ASP.NET Core 宿主与内存本地化；`Profiles.Standard` 再加领域契约与持久化、缓存、多租户、安全、消息的内存默认实现；`Profiles.Full` 再加对象存储、调度、审计、工作流的默认实现，AI 工具目录、OpenTelemetry、运行信息，以及 `Protocols.Http`、`Protocols.Grpc`、`Protocols.Mcp`、`Protocols.CloudEvents` 协议适配器。拿不准时用 Standard，需要什么再单独加。
2. **按对外暴露的方式加宿主与协议**：HTTP 与 OpenAPI 用 `Protocols.Http`，服务间调用用 `Protocols.Grpc`，给 AI 助手调用用 `Protocols.Mcp`，事件互通用 `Protocols.CloudEvents`，接第三方回调用 `Protocols.Webhooks`；不跑 Web 的工具与任务换成 `Hosting.CommandLine`。
3. **按生产环境的外部设施换 Provider**：`Persistence.EntityFrameworkCore` / `Persistence.SqlSugar`、`Caching.Redis`、`Messaging.RabbitMQ` / `Messaging.Kafka` / `Messaging.Redis`、`Security.Jwt` / `Security.OpenIdConnect`、`ObjectStorage.S3` 等，每个都要 `UseFeature` 加入，内存默认实现随之让位。
4. **加开发期工具**：`Kernel.Generators`（操作契约）与 `Persistence.Generators`（仓储登记），`Kernel.Analyzers`（写框架扩展时），测试项目用 `Testing` 与对应的 `<领域>.Conformance`。

## 原语与内核

| 包 | 说明 |
| --- | --- |
| [Primitives](/packages/primitives) | 零行为、零依赖的原语与契约：`Result`、`Error`、`Maybe`、强类型标识、调用上下文、清单模型、管道阶段与消息键 |
| [Kernel](/packages/kernel) | 微内核：应用构建、能力图谱求解、执行管道与内置中间件、操作契约与调用器、安全原语与健康 |
| [Kernel.Generators](/packages/kernel-generators) | 源生成器：为 `[Operation]` 类在编译期生成操作登记代码与请求 / 响应 JSON Schema，诊断 XHG001～XHG009 |
| [Kernel.Analyzers](/packages/kernel-analyzers) | Roslyn 分析器：把稳定性标注、类型命名、Internal 引用与零反射规则（XH0001～XH0008）交给编译器执行 |

## 领域与持久化

| 包 | 说明 |
| --- | --- |
| [Domain](/packages/domain) | 领域模型的纯契约：实体与聚合根、领域事件、值对象、持久化自动维护字段的协议接口与规约 |
| [Persistence.Abstractions](/packages/persistence-abstractions) | 仓储 `IRepository<TEntity, TKey>`、查询 `EntityQuery<T>`、工作单元与 Transaction 阶段、标识生成、领域事件派发 |
| [Persistence.InMemory](/packages/persistence-inmemory) | 持久化的内存默认实现，数据只在进程内，用于开发与测试 |
| [Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore) | EF Core Provider：应用持有自己的 `DbContext`，框架提供仓储与工作单元 |
| [Persistence.SqlSugar](/packages/persistence-sqlsugar) | SqlSugar Provider，面向已有 SqlSugar 代码的应用，实体不必继承 SqlSugar 基类 |
| [Persistence.Generators](/packages/persistence-generators) | 源生成器：从实体类生成仓储登记、EF Core 实体登记与软删除、租户过滤规约 |

## 多租户 · 安全

| 包 | 说明 |
| --- | --- |
| [MultiTenancy.Abstractions](/packages/multitenancy-abstractions) | 租户信息与存储、租户解析与 Tenant 阶段、按租户选择数据源的分片契约 |
| [MultiTenancy.InMemory](/packages/multitenancy-inmemory) | 默认实现：租户从配置装载到内存，适合开发、测试与租户少且固定的应用 |
| [MultiTenancy.Database](/packages/multitenancy-database) | 租户目录经仓储存进数据库、经 `ICache` 按租户缓存，分片按目录解析 |
| [Security.Abstractions](/packages/security-abstractions) | 凭据与认证处理器、授权要求与策略目录、RBAC 授予与权限检查、Authenticate / Authorize 阶段、条件引擎、IP 归属地契约 |
| [Security.InMemory](/packages/security-inmemory) | 默认实现：从配置装载 API Key 主体与权限授予，提供 `ApiKey` 认证与 RBAC 授权 |
| [Security.Database](/packages/security-database) | 授权的数据库 Provider：授予存在数据库、经 `ICache` 缓存，只提供授权 |
| [Security.Jwt](/packages/security-jwt) | 认证 Provider：校验 HS256 签名的 `Bearer` 令牌并映射为主体 |
| [Security.OpenIdConnect](/packages/security-openidconnect) | 认证 Provider：从签发者的发现文档与 JWKS 取签名密钥校验 `Bearer` 令牌 |
| [Security.Ip2Region](/packages/security-ip2region) | IP 归属地 Provider：按宿主提供的 ip2region 离线库把 IP 解析为国家、省份与城市 |
| [Security.WebAuthn](/packages/security-webauthn) | 通行密钥的依赖方实现：生成注册与认证仪式的选项，核对浏览器交回的响应 |

## 缓存 · 消息

| 包 | 说明 |
| --- | --- |
| [Caching.Abstractions](/packages/caching-abstractions) | 字节存储 `ICacheStore`、类型化缓存 `ICache` / `ISharedCache`、序列化器、分布式锁、Idempotency 阶段与限流契约 |
| [Caching.InMemory](/packages/caching-inmemory) | 默认实现：没有显式 Provider 时承担进程内缓存与共享缓存，只在单实例内有效 |
| [Caching.Redis](/packages/caching-redis) | 基于 StackExchange.Redis 的共享缓存 Provider，多实例共用同一份缓存 |
| [Caching.Hybrid](/packages/caching-hybrid) | 两级缓存：`ICache` 变成进程内 L1 加共享缓存 L2，读路径少一次网络往返 |
| [Caching.Remote](/packages/caching-remote) | 缓存存储由任意语言写的进程外插件承担的远程 Provider（Experimental） |
| [Messaging.Abstractions](/packages/messaging-abstractions) | CloudEvents 信封、发布者与代理接口、处理器订阅、经内核管道的派发、发件箱与领域事件映射 |
| [Messaging.InMemory](/packages/messaging-inmemory) | 默认实现：每个主题一条有界通道的内存代理，只在单进程内有效 |
| [Messaging.RabbitMQ](/packages/messaging-rabbitmq) | RabbitMQ Provider：多实例部署下的工作队列与延迟投递 |
| [Messaging.Kafka](/packages/messaging-kafka) | Kafka Provider：同时提供队列、按分区键有序可重放的流与延迟投递 |
| [Messaging.Redis](/packages/messaging-redis) | Redis Streams Provider：只有 Redis 的部署也能有可靠的队列与延迟投递 |

## 调度 · 工作流

| 包 | 说明 |
| --- | --- |
| [Scheduling.Abstractions](/packages/scheduling-abstractions) | 调度契约与调度引擎：作业、触发器、计划、排除日历、失败重试、作业存储与领导选举 |
| [Scheduling.InMemory](/packages/scheduling-inmemory) | 默认实现：作业、触发器、运行历史与领导租约都在进程内存里 |
| [Scheduling.Database](/packages/scheduling-database) | 作业、触发器、运行历史与节点存进数据库，供多节点部署共同调度 |
| [Scheduling.Kubernetes](/packages/scheduling-kubernetes) | 用 Kubernetes Lease 在多个 Pod 之间选出领导 |
| [Workflow.Abstractions](/packages/workflow-abstractions) | 工作流契约与引擎：定义与校验、定义目录、内置活动、实例与书签、用户任务与存储契约 |
| [Workflow.InMemory](/packages/workflow-inmemory) | 默认实现：有界内存的定义、实例与书签存储，进程内实例锁，单进程轮询到期书签 |
| [Workflow.Database](/packages/workflow-database) | 定义、实例、节点实例与书签存进数据库，供多节点部署 |

## 本地化 · 存储 · 配置

| 包 | 说明 |
| --- | --- |
| [Localization.Abstractions](/packages/localization-abstractions) | 区域名与内置区域、按键与区域取模板的消息目录、显式区域的本地化接口 |
| [Localization.InMemory](/packages/localization-inmemory) | 默认实现：汇集容器里的全部消息目录，按回退链取模板并格式化 |
| [Localization.Database](/packages/localization-database) | 翻译以实体经仓储读写，宿主就绪后装进内存快照，可在运行期维护 |
| [ObjectStorage.Abstractions](/packages/objectstorage-abstractions) | 对象存储契约：容器与键、批量读写删除与分页列举、范围读取、分片上传、预签名 |
| [ObjectStorage.FileSystem](/packages/objectstorage-filesystem) | 默认实现：本地目录按容器与键存放内容与元数据，带总量与单对象配额 |
| [ObjectStorage.S3](/packages/objectstorage-s3) | S3 Provider：容器即桶、键即对象键，访问 Amazon S3 与兼容服务 |
| [Configuration.Abstractions](/packages/configuration-abstractions) | 远程配置与密钥的契约，以及接进 `IConfigurationBuilder` 的配置源 |
| [Configuration.Nacos](/packages/configuration-nacos) | 远程配置的 Nacos Provider，直接使用 Nacos 的 HTTP 接口、不依赖 SDK |

## 审计 · 可观测性 · AI

| 包 | 说明 |
| --- | --- |
| [Auditing.Abstractions](/packages/auditing-abstractions) | 审计契约：Observe 阶段的审计中间件、在处理器里补充动作与细节的扩展、审计查询 |
| [Auditing.InMemory](/packages/auditing-inmemory) | 默认实现：有界环形缓冲保存最近的审计事件 |
| [Auditing.Database](/packages/auditing-database) | 审计记录存进数据库：写入先进有界队列、不阻塞调用，后台批量落库 |
| [Observability.Abstractions](/packages/observability-abstractions) | 运行信息契约：`IHostMonitor` 读取进程与所在主机的 CPU、内存、磁盘、网卡等运行信息 |
| [Observability.Host](/packages/observability-host) | 运行信息的默认实现：单例 `IHostMonitor` |
| [Observability.OpenTelemetry](/packages/observability-opentelemetry) | 把框架与 .NET、ASP.NET Core 的追踪、指标和日志接到 OpenTelemetry，按配置启用 OTLP 导出 |
| [AI.Abstractions](/packages/ai-abstractions) | 基于 `Microsoft.Extensions.AI` 的 Provider 目录、`IAIChat`、护栏、工具目录与知识库契约 |
| [AI.OpenAI](/packages/ai-openai) | OpenAI 兼容的聊天与嵌入 Provider，覆盖 OpenAI 官方与兼容服务 |
| [AI.Mcp](/packages/ai-mcp) | 连接外部 MCP 服务，把选定的工具交给模型 |
| [AI.VectorData](/packages/ai-vectordata) | 把知识库存储接到 `Microsoft.Extensions.VectorData` 的向量库上 |

## 宿主与协议

| 包 | 说明 |
| --- | --- |
| [Hosting.AspNetCore](/packages/hosting-aspnetcore) | ASP.NET Core 宿主：HTTP 请求翻译成调用上下文经内核管道执行，映射健康探针与详情端点 |
| [Hosting.CommandLine](/packages/hosting-commandline) | 命令行宿主：`help` / `graph` / `pipeline` / `operations` / `invoke`，按错误种类给退出码 |
| [Protocols.Http](/packages/protocols-http) | HTTP 适配器：操作 ID 推导路由、载荷绑定、OpenAPI 3.1 |
| [Protocols.Grpc](/packages/protocols-grpc) | gRPC 适配器：操作成为一元方法，protobuf 由操作的 JSON Schema 推出 |
| [Protocols.Mcp](/packages/protocols-mcp) | MCP 适配器：操作成为 MCP tool，Streamable HTTP 与 stdio 传输 |
| [Protocols.CloudEvents](/packages/protocols-cloudevents) | CloudEvents 1.0 HTTP 绑定：入站事件交给消息子系统，出站投递到订阅方 |
| [Protocols.Webhooks](/packages/protocols-webhooks) | 入站 Webhook：第三方回调验签后以服务身份调用内部操作，按对方格式应答 |

## 插件

| 包 | 说明 |
| --- | --- |
| [Plugins.Protocol](/packages/plugins-protocol) | 插件协议 `xihan.plugin.v1` 的 .NET 类型：本机端点与握手行、版本协商、环境变量名与 `PLUGINS_*` 错误码 |
| [Plugins.InProcess](/packages/plugins-inprocess) | 进程内插件宿主：用可收集的 `AssemblyLoadContext` 加载受信任的 .NET 插件 |
| [Plugins.OutOfProcess](/packages/plugins-outofprocess) | 进程外插件宿主：插件是任意语言写的子进程，经 `xihan.plugin.v1` 通信 |
| [Plugins.Wasm](/packages/plugins-wasm) | Wasm 插件宿主：用 wasmtime 在进程内沙箱里运行 reactor 模块（Experimental） |

## 组合包与工具链

| 包 | 说明 |
| --- | --- |
| [Profiles.Minimal](/packages/profiles-minimal) | Primitives、Kernel、Hosting.AspNetCore 与内存本地化，`UseMinimalProfile()` |
| [Profiles.Standard](/packages/profiles-standard) | Minimal 加 Domain 与持久化、缓存、多租户、安全、消息的抽象和内存默认实现，`UseStandardProfile()` |
| [Profiles.Full](/packages/profiles-full) | Standard 加对象存储、调度、审计、工作流、AI 工具目录、OpenTelemetry、运行信息与 HTTP、gRPC、MCP、CloudEvents 协议适配器，`UseFullProfile()` |
| [Cli](/packages/cli) | 命令行工具 `xihan`：`pack` 生成部署产物、`migrate` 改写应用代码、`mcp` / `setup` 给编码助手提供知识库，并转发 `graph` / `pipeline` / `operations` / `invoke` |
| [Testing](/packages/testing) | 测试基座：没有 HTTP 的内存测试宿主、特性桩、清单与调用上下文构造、遥测与日志捕获 |
| [Conformance](/packages/conformance) | 各领域的一致性套件与插件协议的黑盒套件 |

工具链包可以引用任何环；源生成器与分析器只在编译期运行，不进入应用的运行时依赖。

## 常见问题

### 引用了 Provider 包，为什么还是用的内存实现

Provider 要 `UseFeature<…>()` 加入应用，只加包引用不会生效；加入后它按能力 ID 顶替默认实现。排查见[写一个 Provider](/extending/provider#常见问题)。

### 组合包里有我不需要的子系统

组合包只装配默认实现，没有用到的子系统不会访问外部设施。想要更小的依赖面，从 `Profiles.Minimal` 起步，逐个加需要的抽象与实现包。

### 哪些包能用于 Native AOT

各包页的信息表写了 AOT 一栏。原语、内核、抽象包与默认实现按 AOT 兼容写；依赖不兼容第三方库的 Provider（如 `Caching.Redis`、`Persistence.EntityFrameworkCore`）与插件宿主不兼容。

## 延伸阅读

- [项目结构建议](/getting-started/project-structure)、[组合包与选包](/getting-started/profiles)、[环境与安装](/getting-started/installation)
- [能力图谱与 Provider](/startup/capabilities)、[写一个 Provider](/extending/provider)、[能力包与中间件](/extending/feature)
- 外部：[NuGet 包的使用](https://learn.microsoft.com/zh-cn/nuget/consume-packages/overview-and-workflow)
