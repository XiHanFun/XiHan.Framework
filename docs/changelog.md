# 更新日志 · XiHan Framework

本页记录 XiHan Framework 各版本中使用者可感知的变更，每条标注 **新增 / 修复 / 优化 / 调整 / 移除** 类别；仓库自身的 CI、测试工程与构建脚本不列入。

## v5.0.0（2026-12-01）

XiHan Framework 5 是完全重写后的第一个正式版：面向 .NET 10 的微内核应用框架，83 个 NuGet 包共享一条版本线，钉在规范 XiHan Spec `v1.0.0` 上，按 LTS 支持（三年活跃支持加一年安全修复）。

- 能力按环层拆成独立的包，特性在清单里按能力 ID 声明提供与依赖，内核启动前求解能力图谱，缺失、循环与冲突在启动期报错
- 业务接口是与协议无关的操作契约，声明一次，同时经 HTTP、gRPC、MCP、CloudEvents 与命令行暴露，共用一份 Schema、授权要求与错误码
- 每次调用依次经过十一个固定阶段，认证、租户、授权、校验、幂等、事务都是阶段里的中间件
- 每个抽象配一个零外部设施、容量有界的默认实现，数据库、缓存、消息等由 Provider 包提供，默认实现与 Provider 通过同一套一致性套件
- 原语层与内核零第三方依赖、零反射，注册与 Schema 在编译期生成，支持 Native AOT

本节合并了 `5.0.0-preview.1` 到 `5.0.0-rc.9` 的全部内容，按领域列出 5.0.0 的能力；各预发布版的逐版记录与迁移须知见 [GitHub Releases](https://github.com/XiHanFun/XiHan.Framework/releases)。

::: tip 升级须知
- 安装不再带 `--prerelease`
- 从 4.x 升级：5.0 是新的一条线，包、命名空间与 API 都重新设计，没有迁移工具与兼容层，按[第一个应用](/getting-started/first-app)重新接入；4.x 单独维护
- 从 `5.0.0-rc.9` 升级没有破坏性变更；更早的预发布版按 GitHub Releases 里各版的须知逐版迁移
- 公开面转入 `PublicAPI.Shipped.txt`：`Stable` 在 5.x 内不破坏，`Preview` 与 `Experimental` 在小版本里调整时在这里给出迁移方式
:::

### 原语与内核

- **新增** 原语层 `Primitives`：`Result` / `Result<T>`、`Error` 与错误码文法、`Maybe<T>`、`TypedId`、`InvocationContext`、`TraceParent`、清单模型、管道阶段、生命周期状态与稳定性标记 `[ApiLevel]`，只增不改
- **新增** 内核 `Kernel`：`AddXiHan` + `UseFeature<T>()` 装配特性，按能力 ID 求解能力图谱，`XiHan:Providers:<能力 ID>` 或 `UseProvider` 选择 Provider，启动时打印图谱与管道
- **新增** 十一个阶段的执行管道与内置中间件：截止时间、按操作的熔断 / 限流 / 并发上限、按 JSON Schema 与 `IValidatableObject` 的契约校验
- **新增** 操作契约：`[Operation]` 与 `IOperation<TRequest, TResponse>`，`Kernel.Generators` 在编译期生成登记代码与请求 / 响应 JSON Schema
- **新增** 九态生命周期、`/health/startup|ready|live` 探针与健康项；资源绑定（`XiHan:Bindings`、Service Binding）与配置目录热更新
- **新增** 按节点角色装配（`XiHan:Hosting:Roles`）：`http` 节点映射协议端点，`worker` 节点消费消息、跑调度与工作流轮询
- **新增** 常驻循环 `BackgroundLoop`、出站地址策略 `OutboundAddressPolicy`、调用来源 `InvocationOrigin`
- **新增** 分析器 `Kernel.Analyzers`（XH0001～XH0008）守护边界与稳定性标记

### 本地化

- **新增** 消息键与 `key.L()`，每种语言一个 `Localization/<区域>.json`，内置 10 种区域（默认 `en-US`），宿主在出口按调用方语言翻译错误；`Localization.InMemory` 与 `Localization.Database`（数据库翻译，多实例同步）

### 领域与持久化

- **新增** 领域模型 `Domain`：实体协议接口、值对象、领域事件缓冲与规约
- **新增** 持久化：仓储与查询、工作单元与 Transaction 阶段、批量方法、雪花标识、领域事件派发、实体过滤器（行级数据范围）、命名连接
- **新增** `Persistence.InMemory`、`Persistence.EntityFrameworkCore`、`Persistence.SqlSugar`（多库、分表、读写分离、差异日志）与仓储登记生成器 `Persistence.Generators`

### 多租户与安全

- **新增** 多租户：租户解析与 Tenant 阶段、租户分片与分库、租户管理；`MultiTenancy.InMemory`、`MultiTenancy.Database`
- **新增** 安全：凭据处理器与 Authenticate 阶段、权限与策略、RBAC 授予与授予管理、条件引擎、敏感操作的二次验证
- **新增** `Security.InMemory`、`Security.Database`、`Security.Jwt`、`Security.OpenIdConnect`、`Security.WebAuthn`（通行密钥）与 `Security.Ip2Region`（IP 归属地）

### 缓存与消息

- **新增** 缓存：字节存储、类型化缓存（同键并发只回源一次）、分布式锁（等待获取、自动续期、失锁通知）、Idempotency 阶段、分区限流、`IDistributedCache` 适配、键管理
- **新增** `Caching.InMemory`、`Caching.Redis`、`Caching.Hybrid`（两级缓存）与 `Caching.Remote`（Experimental，由其他语言实现缓存后端）
- **新增** 消息：CloudEvents 信封、竞争消费与广播订阅、经管道的派发、重试与死信、事务性发件箱、延迟投递、领域事件到消息的映射
- **新增** `Messaging.InMemory`、`Messaging.RabbitMQ`、`Messaging.Kafka`（流与按时刻重放）与 `Messaging.Redis`（Redis Streams）

### 调度与工作流

- **新增** 调度：作业与触发器，间隔 / cron / 一次 / 手动计划，日历与 misfire，集群分发与失联恢复，领导选举，重试与执行时限；`Scheduling.InMemory`、`Scheduling.Database`、`Scheduling.Kubernetes`
- **新增** 工作流：JSON 定义、定义目录、引擎、内置活动与表达式、用户任务、外部任务、补偿与事件；`Workflow.InMemory`、`Workflow.Database`

### 对象存储、配置、审计与可观测性

- **新增** 对象存储：批量写入与删除、按前缀列举、范围读取、分片上传、预签名、命名实例；`ObjectStorage.FileSystem`、`ObjectStorage.S3`
- **新增** 远程配置与密钥：接入 `IConfigurationBuilder` 的配置源，轮询重载、失败保留最后一份；`Configuration.Nacos`
- **新增** 审计：Observe 阶段的审计中间件与查询；`Auditing.InMemory`、`Auditing.Database`
- **新增** 可观测性：`Observability.OpenTelemetry` 导出追踪、指标与日志，`Observability.Host` 读取进程与主机运行信息

### AI

- **新增** 基于 `Microsoft.Extensions.AI` 的 Provider 目录、`IAIChat`、护栏、操作契约直接成为模型工具、知识库流水线；`AI.OpenAI`、`AI.VectorData`

### 宿主与协议

- **新增** 宿主 `Hosting.AspNetCore`（请求桥接、探针、本地化的 Problem Details）与 `Hosting.CommandLine`（`graph` / `pipeline` / `operations` / `invoke`）
- **新增** 协议适配器 `Protocols.Http`（路由推导、OpenAPI 3.1）、`Protocols.Grpc`（由 Schema 推出 protobuf）、`Protocols.Mcp`（Streamable HTTP 与 stdio）、`Protocols.CloudEvents`（入站事件与出站 Webhook）、`Protocols.Webhooks`（第三方回调的验签、存档与重放）

### 插件与跨语言

- **新增** 插件协议 `xihan.plugin.v1` 与三级隔离的宿主：`Plugins.InProcess`、`Plugins.OutOfProcess`（独立进程，崩溃不拖垮宿主）、`Plugins.Wasm`（Experimental）；黑盒套件 `Plugins.Conformance`
- **新增** Go、TypeScript、Rust、Java、Python、PHP 六个语言 SDK（预发布）：原语、清单、调用上下文、管道、操作契约与进程外插件运行时，见[多语言 SDK](/sdks/go)
- **新增** 规范 XiHan Spec `v1.0.0`：RFC、术语表、清单 Schema、协议映射与一致性向量，.NET 与各语言 SDK 回放同一套向量，见[规范](/appendix/spec)

### 组合包与工具链

- **新增** 组合包 `Profiles.Minimal`、`Profiles.Standard`、`Profiles.Full`
- **新增** 命令行工具 `xihan`：`pack` 从 `xihan.app.json` 生成 Dockerfile、Kustomize、Compose 与 Aspire 产物，`graph` / `pipeline` / `operations` / `invoke` 转发给应用，`mcp` 以 stdio 给 AI 编码助手提供框架知识库
- **新增** 测试基座 `Testing` 与每个领域的一致性套件 `<领域>.Conformance`
- **新增** 每个包带 SPDX 2.2 软件物料清单，包验证以 5.0.0 为基线

### 相对 rc.9

- **修复** SqlSugar 仓储的批量写入与按主键取行按数据库的上限分成几条命令，在同一事务里依次执行，几百上千行不再超过 SQL Server 2100 个参数、Oracle `IN` 列表 1000 项等上限（ADR-0371）
