来源：https://framework.docs.xihanfun.com/changelog

# 更新日志 · XiHan Framework

本页记录 XiHan Framework 各版本中使用者可感知的变更，每条标注 **新增 / 修复 / 优化 / 调整 / 移除** 类别；仓库自身的 CI、测试工程与构建脚本不列入。

## v5.2.0（2026-12-10）

本版钉在规范 XiHan Spec `v1.2.0` 上：工作流的用户任务支持减签、撤销本人的一票、退回发起人与重新提交，并新增不建实例的流程推演；依赖的 .NET 包升到 10.0.16，修复 CVE-2026-128145。

::: tip 升级须知
- `IWorkflowTaskService`（`Preview`）加了 `RemoveAssigneesAsync`、`RevokeAsync`、`ResubmitAsync`，自己实现这个接口的要补上这三个成员
- 订阅 `workflow.task.*` 的消费方会收到新主题 `workflow.task.removed`、`workflow.task.revoked`
:::

- **新增** `Workflow.Abstractions` 的用户任务支持减签 `RemoveAssigneesAsync`：`Any` / `All` 删掉被减的人的任务，`Sequential` 只能减还没轮到的人，`All` 按剩下的人数重算阈值，发布 `workflow.task.removed`
- **新增** 撤销本人的一票 `RevokeAsync`：节点等待中收回这一票；节点已完成、下一步还没人办理时重新打开节点、作废下一步的任务，别人的票保留；发布 `workflow.task.revoked`，不能撤销时返回 `WORKFLOW_CONFLICT_006`
- **新增** 退回发起人 `UserTaskReturn.ToStarter` 与重新提交 `ResubmitAsync`：发起人在开始节点上拿到一个只能重新提交的任务（`UserTask.Resubmit`），重新提交合并变量后从开始节点再走，实例不结束
- **新增** 推演 `IWorkflowSimulator`：按变量与假定的用户任务结果走出路径与每个用户任务的指派人，不建实例、不写存储
- **修复** 依赖的 `Microsoft.Extensions.*`、`System.Formats.Cbor` 等 .NET 包升到 10.0.16，`Microsoft.Bcl.Cryptography` 抬到 10.0.16，修复 CVE-2026-128145（.NET 拒绝服务漏洞）

## v5.1.1（2026-12-09）

本版仍钉在规范 XiHan Spec `v1.1.0` 上，修复 SqlSugar 在 SQLite 上启动建表与分表首写互相锁住的问题。

- **修复** `Persistence.SqlSugar` 的 `SqlSugarConventions.InitTables`（含开着 `InitTables` 时的启动建表）在 SQLite 上与同一个库的分表首写（如按月分表的日志当月第一次写入）同时发生时，建表等满忙等超时（缺省 30 秒）后以 `database is locked` 失败；现在每个实体的表先开事务再建，与分表写入同一锁序

## v5.1.0（2026-12-04）

本版钉在规范 XiHan Spec `v1.1.0` 上：`Configuration.Nacos` 支持 Nacos 3.x，`xihan pack` 的依赖服务镜像升到最新，另修复 SqlSugar 分表写入期间别的请求丢失创建人、修改人与删除人等一批问题。

::: tip 升级须知
- `XiHan.Framework.Protocols.Http` 对 `XiHan.Framework.Hosting.AspNetCore` 的依赖改为精确版本，两个包要同版本一起升级
- 用 `xihan pack` 生成的编排、PostgreSQL 数据卷里已有数据的，按下面「调整」一条先导出再换镜像
:::

- **新增** `Configuration.Nacos` 支持 Nacos 3.x：缺省按地址自动选 v1 或 v3 接口，也可用 `ApiVersion` 写死；连 3.x 时配置变化按 `PollInterval` 轮询感知
- **修复** HTTP 操作端点的成功响应改在 Transaction 阶段提交之后写出：领域事件派发或事务提交失败时，调用方收到对应错误码的 Problem Details，不再收到 201 / 200；`XiHan.Framework.Protocols.Http` 对 `XiHan.Framework.Hosting.AspNetCore` 的依赖改为精确版本
- **修复** 进程外与 Wasm 插件在时间窗内用完重启次数之后停在 `Failed`：之后的调用与投递是 `PLUGINS_UNAVAILABLE_001`，不再按需拉起进程或重建实例；改正配置后要 `UnloadAsync` 再 `LoadAsync`，重新加载的插件从零开始计重启次数
- **修复** `xihan mcp` 启动时把启动 Banner 写进 stdout、排在 JSON-RPC 消息之前；现在 stdout 只有协议消息，Banner 不再打印
- **修复** 要合并的客户端配置读不了（JSONC、顶层不是对象、不是合法 UTF-8）时 `xihan setup --dry-run` 也报 `CLI_VALIDATION_006`、打印不出失败文案让手工合并的片段；现在试运行照样打印这一项的片段并在 stderr 说明原因，退出码 0、不写文件，不带 `--dry-run` 时照旧失败
- **修复** `Scheduling.Kubernetes` 获取、续约或释放 Lease 时 API Server 返回失败状态（如权限不够的 403）、不可达或超时，按 Lease 名与原因写日志：同一原因第一次记 Warning、持续时记 Debug，恢复时记 Information
- **修复** `Protocols.CloudEvents` 出站 Webhook 的 `HttpClient.Timeout` 到期时返回 `PROTOCOLS_UNAVAILABLE_002`（`reason` 为 `System.TimeoutException`）并记 Warning，不再抛出 `TaskCanceledException`；调用方取消时照常抛出 `OperationCanceledException`
- **修复** 远程配置（如 Nacos）首次加载超过 `LoadTimeout` 时，`Optional` 为假的源带着空配置照常启动、`OnError` 也不回调；现在按 `CONFIGURATION_UNAVAILABLE_001`（`reason` 为 `load timeout`）回调 `OnError` 并让启动失败，可选的源照旧为空
- **修复** `Persistence.SqlSugar` 方式一在没配从库时让所有作用域共用一份连接配置，一个请求做分表写入（如按月分表的日志）时 SqlSugar 临时置空配置上的 `AopEvents.DataExecuting`，同一时刻别的请求的新增、更新与软删除跳过这个回调，回调里填的创建人、修改人、删除人留空；现在每个作用域都用一份配置副本，与配了从库时相同
- **调整** `xihan pack` 生成的依赖服务镜像升到最新：PostgreSQL `19-alpine`（数据卷改挂 `/var/lib/postgresql`）、Redis `8-alpine`、RustFS `1.0.7`、Kafka `4.4.0`、Nacos `v3.3.1`（鉴权全关）；PostgreSQL 数据卷里已有数据的，先用旧编排 `pg_dumpall` 导出，删卷后用新编排起库再导入

## v5.0.0（2026-12-01）

本版代号「浴火」，XiHan Framework 5 是完全重写后的第一个正式版。
XiHan Framework 是面向 .NET 10 的微内核应用框架，83 个 NuGet 包共享一条版本线，钉在规范 XiHan Spec `v1.0.0` 上，按 LTS 支持（三年活跃支持加一年安全修复）。

- 能力按环层拆成独立的包，特性在清单里按能力 ID 声明提供与依赖，内核启动前求解能力图谱，缺失、循环与冲突在启动期报错
- 业务接口是与协议无关的操作契约，声明一次，同时经 HTTP、gRPC、MCP、CloudEvents 与命令行暴露，共用一份 Schema、授权要求与错误码
- 每次调用依次经过十一个固定阶段，认证、租户、授权、校验、幂等、事务都是阶段里的中间件
- 每个抽象配一个零外部设施、容量有界的默认实现，数据库、缓存、消息等由 Provider 包提供，默认实现与 Provider 通过同一套一致性套件
- 原语层与内核零第三方依赖、零反射，注册与 Schema 在编译期生成，支持 Native AOT

::: tip 升级须知
- 安装不再带 `--prerelease`
- 从 4.x 升级：5.0 是新的一条线，包、命名空间与 API 都重新设计，没有迁移工具与兼容层，按[第一个应用](/getting-started/first-app)重新接入；4.x 继续维护 12 个月
- 公开面转入 `PublicAPI.Shipped.txt`：`Stable` 在 5.x 内不破坏，`Preview` 与 `Experimental` 在小版本里调整时在这里给出迁移方式
:::

### 应用启动与内核

- **新增** 原语层 `Primitives`：`Result` / `Result<T>`、`Error` 与错误码文法、`Maybe<T>`、`TypedId`、`InvocationContext`、`TraceParent`、清单模型、管道阶段、生命周期状态与稳定性标记 `[ApiLevel]`，只增不改
- **新增** 装配入口 `AddXiHan` + `UseFeature<T>()`：特性 `IFeature` 带一份清单，在 `Configure` 里显式登记服务、权限、中间件与操作，不靠程序集扫描；启动时打印 Banner、能力图谱与管道
- **新增** 能力图谱：能力 ID 带接口版本，内核按六个步骤求解，可选依赖缺失时以 `Degraded` 运行，同一能力有多个候选时按 `XiHan:Providers:<能力 ID>`、`UseProvider` 或清单角色选出 Provider
- **新增** 十一个固定阶段的执行管道：Ingress → Observe → Resilience → Authenticate → Tenant → Authorize → Validate → Idempotency → Transaction → Handle → Egress，同一阶段内排序确定，可成组改动、可打印
- **新增** 九态生命周期：有序启动与停止、特性启动失败的两种策略、容器建好后的启动核对，`/health/startup|ready|live` 探针与 `IHealthContributor` 健康项
- **新增** 调用上下文 `InvocationContext`：截止时间、Baggage、安全上下文、调用来源 `InvocationOrigin` 与类型化条目，跨进程以 W3C `traceparent` 与 Baggage 传递
- **新增** 按节点角色装配：节点在 `XiHan:Hosting:Roles` 声明 `http` 与 `worker`，同一份代码可分成 API 节点与后台节点部署
- **新增** 常驻循环 `BackgroundLoop` 管好停止信号与停止等待；管道之外的代码按约定取得作用域服务

### 配置

- **新增** 统一的 `XiHan:<领域>` 配置节与选项校验，写了却不合法的值在启动时报出完整的配置键
- **新增** 配置目录 `XIHAN_CONFIG_PATH`：按顺序装载挂载的配置文件并热更新，适配 Kubernetes ConfigMap
- **新增** 资源绑定：特性在清单里声明数据库、Redis、消息代理等绑定，宿主从 Service Binding 目录或 `XiHan:Bindings` 解析，缺了必需绑定在启动时报错
- **新增** 远程配置与密钥：`IRemoteConfigurationClient` 与 `ISecretStore` 接进 `IConfiguration`，轮询重载、失败保留最后一份；`Configuration.Nacos`

### Web 与接口

- **新增** 操作契约：`[Operation]` 与 `IOperation<TRequest, TResponse>` 声明业务动作，`Kernel.Generators` 在编译期生成登记代码与请求 / 响应 JSON Schema，按 `Expose` 发布到各协议
- **新增** ASP.NET Core 宿主 `Hosting.AspNetCore`：每个请求翻译成调用上下文送进管道，`Accept-Language` 协商区域，映射探针，失败写成 Problem Details；普通最小 API 端点也能读主体与租户、挂授权要求
- **新增** HTTP 适配器 `Protocols.Http`：由操作 ID 与请求形状推导路由，合并路由值、请求体与查询串，按结果写状态码
- **新增** OpenAPI 3.1：从操作契约生成文档，带权限与认证方案、本地化的标题描述与分组，可接 Scalar 或 Swagger UI
- **新增** 结果与错误：可恢复的失败返回 `Result` / `Error`，错误码文法统一，`Error` 只带消息键与参数，宿主翻译成调用方语言并映射成 HTTP 状态、gRPC 状态与命令行退出码
- **新增** 数据校验：Validate 阶段先按 JSON Schema、再按 `IValidatableObject` 校验请求，失败时返回字段级错误

### 多协议暴露

- **新增** `Protocols.Grpc`：操作成为一元方法，protobuf 线格式由 JSON Schema 推出，发布 `/operations.proto` 供客户端生成代码
- **新增** `Protocols.Mcp`：操作成为大模型可调用的 MCP tool，名字、Schema、标题描述与注解取自契约，支持 Streamable HTTP 与 stdio
- **新增** `Protocols.CloudEvents`：CloudEvents 1.0 的入站 `/events`（structured、batch、binary 三种内容模式）与出站 Webhook
- **新增** `Protocols.Webhooks`：支付通知、短信回执这类第三方回调经验签后以服务身份调用内部操作，按对方格式应答，报文可存下与批量重放
- **新增** 命令行宿主 `Hosting.CommandLine`：同一份操作经命令行调用，内置 `graph` / `pipeline` / `operations` / `invoke`，按错误种类给退出码，可经 stdio 提供 MCP

### 数据库

- **新增** 领域模型 `Domain`：实体协议接口（多租户、时间列、软删除等）、值对象、领域事件缓冲与规约
- **新增** 仓储 `IRepository<TEntity, TKey>`：查找、查询、分页与批量方法，批量返回逐项结果；软删除、租户过滤与实体过滤器（行级数据范围）自动施加
- **新增** 工作单元与 Transaction 阶段：每次调用一个工作单元，第一次写入才开数据库事务，提交前派发领域事件；管道之外用 `UnitOfWorkScope.RunAsync`
- **新增** 建表约定与索引：主键、并发戳、时间列、可空列与字符串长度的约定，`[EntityIndex]` 声明索引，软删除实体的唯一索引是部分唯一索引
- **新增** 连接：默认连接经绑定 `db`，命名连接放另一个库，`DataSourceRegistry` 在运行时按记录连外部库，`ISchemaReader` 读库结构
- **新增** 标识生成：缺省 UUID v7，可选雪花 `long` 标识（机器位自动分配与租约、时钟回拨处理）
- **新增** `Persistence.InMemory`、`Persistence.EntityFrameworkCore`（接入应用自己的 `DbContext`）、`Persistence.SqlSugar`（多库、按时间分表、读写分离、差异日志、命令超时）与仓储登记生成器 `Persistence.Generators`

### SaaS 多租户

- **新增** 租户解析与 Tenant 阶段：租户来自认证，也可登记自己的 `ITenantResolver`；确定租户之后持久化自动按租户隔离
- **新增** 租户分片与分库：`ITenantShardResolver` 让每个租户的数据落到自己的库，管道之外用 `TenantShardScope` 绑定分片
- **新增** 租户目录：`MultiTenancy.InMemory` 与 `MultiTenancy.Database`，管理操作在运行时增删、停用租户，多个实例共享同一份目录

### 安全鉴权

- **新增** 认证：凭据处理器与 Authenticate 阶段，API Key、JWT（`Security.Jwt`）与 OpenID Connect（`Security.OpenIdConnect`）三种认证，失败时按协议质询
- **新增** 授权：权限的定义与登记，操作与端点上声明授权要求，Authorize 阶段判定，自定义策略与资源名，启动时核对策略引用
- **新增** RBAC 授予：`Security.InMemory` 与 `Security.Database` 两种授予存储与授予管理，`IPermissionFilter` 收窄、`IPermissionGrantSource` 扩展，与存储无关的条件引擎
- **新增** 敏感操作的二次验证：操作要求调用者最近认证过，不满足时按 RFC 9470 质询
- **新增** 通行密钥 `Security.WebAuthn`：WebAuthn 依赖方的注册与认证仪式，挑战、来源与签名由框架核对
- **新增** IP 归属地 `Security.Ip2Region`：用离线 xdb 库把调用方地址解析成国家、省份、城市与运营商，可配合条件引擎
- **新增** 出站地址策略：防服务端请求伪造，向用户给的地址发请求缺省只能连公网，回环与内网要在配置里放行

### 分布式缓存

- **新增** 字节存储与类型化缓存：过期、批量读写、同键并发只回源一次、按范围失效的缓存区 `GenerationCache<T>`，序列化器可选
- **新增** 分布式锁：租约锁，支持等待获取、自动续期与失锁通知
- **新增** Idempotency 阶段：按幂等键给调用去重并回放首次结果；`IDistributedCache` 适配让既有代码接到同一个存储
- **新增** 分区限流：按操作、来源地址、租户或主体分区计额度，配了 Redis 时多个实例共用一份额度
- **新增** `Caching.InMemory`、`Caching.Redis`、`Caching.Hybrid`（进程内与共享缓存叠成两级）与 `Caching.Remote`（Experimental，任意语言写的缓存后端）；键管理与变更订阅

### 消息与事件

- **新增** 发布与订阅：CloudEvents 信封，`IMessagePublisher` 发布、`IMessageHandler` 订阅，消息经管道派发，竞争消费与广播两种订阅，重试与死信
- **新增** 领域事件与事务性发件箱：聚合里的领域事件在提交前映射成消息，写业务数据与发消息落进同一个事务，死信可批量重投
- **新增** 延迟投递：`IMessageScheduler` 让消息不早于给定时刻投递，在工作单元里随事务提交
- **新增** `Messaging.InMemory`、`Messaging.RabbitMQ`、`Messaging.Kafka`（消费组位点、分区键有序、按时刻重放）与 `Messaging.Redis`（Redis Streams）

### 定时任务

- **新增** 作业、触发器与运行：间隔、cron、一次、手动四种计划，起止窗口与排除日历，misfire、并发控制、失联恢复、重试与执行时限
- **新增** 运行时管理 `IJobScheduler`：登记、暂停、恢复、触发、取消作业与查运行历史；多实例轮询与抢占、领导选举
- **新增** `Scheduling.InMemory`、`Scheduling.Database` 与 `Scheduling.Kubernetes`（用 Lease 做领导选举）

### 工作流

- **新增** 流程定义：用构造器或 JSON 写定义，校验、发布与版本管理，定义目录
- **新增** 实例与待办：信号启动与定时启动；认领、释放、退回、催办、会签阈值、截止与提醒；自定义指派规则；书签、信号与外部任务唤醒实例
- **新增** 19 个内置活动与表达式语言，节点失败后重试、继续或补偿，自定义活动与引擎事件
- **新增** `Workflow.InMemory` 与 `Workflow.Database`

### 对象存储

- **新增** 读写、删除与按前缀分页列举，批量写入与删除；范围读取、分片上传与断点续传、预签名地址、命名存储实例
- **新增** `ObjectStorage.FileSystem` 与 `ObjectStorage.S3`（S3 兼容服务）

### 通用能力

- **新增** 本地化：消息键与 `key.L()`，每种语言一个 `Localization/<区域>.json`，内置 10 种区域（默认 `en-US`）；`Localization.InMemory` 与 `Localization.Database`（运营在数据库里改翻译，多实例同步）
- **新增** 审计：Observe 阶段把调用记成审计事件，处理器补充动作与资源，按条件分页查询；`Auditing.InMemory` 与 `Auditing.Database`
- **新增** 可观测性：内核为每次调用发出追踪与指标；`Observability.OpenTelemetry` 导出追踪、指标与日志并控制采样，`Observability.Host` 读取进程与主机运行信息
- **新增** 弹性：Resilience 阶段的截止时间、熔断、限流与并发上限，按操作配置
- **新增** 源生成的 JSON 序列化，应用可以 Native AOT 发布

### AI

- **新增** 以 `Microsoft.Extensions.AI` 为线格式：Provider 目录按名字解析模型客户端，`IAIChat` 把提示词、护栏与工具叠在模型调用之上；`AI.OpenAI` 接 OpenAI 兼容服务
- **新增** 操作即工具：`Expose.Ai` 把已有的操作契约变成模型可调用的工具，工具经完整管道执行
- **新增** 知识库：文档切块、嵌入、写入向量存储，检索后拼进提示词；`AI.VectorData` 接 Microsoft.Extensions.VectorData 的向量库连接器

### 插件

- **新增** 三种隔离级别：`Plugins.InProcess`（可收集的 `AssemblyLoadContext`）、`Plugins.OutOfProcess`（子进程经本机 gRPC 通信，崩溃时宿主降级不退出）、`Plugins.Wasm`（Experimental，wasmtime 沙箱，限制内存与 CPU）
- **新增** 插件清单 `xihan.manifest.json`：权限声明与授予，按目录发现，运行期加载与卸载；插件的操作经完整管道执行，可订阅事件、回调宿主
- **新增** 插件协议 `xihan.plugin.v1` 与黑盒套件 `Plugins.Conformance`

### 规范与多语言 SDK

- **新增** 规范 XiHan Spec `v1.0.0`：RFC、术语表、清单 Schema、协议映射、插件协议与一致性向量，独立仓库 [XiHanFun/framework-spec](https://github.com/XiHanFun/framework-spec)
- **新增** Go、TypeScript、Rust、Java、Python、PHP 六个 SDK（预发布）：原语、清单、调用上下文、管道、操作契约与进程外插件运行时，回放同一套一致性向量，见[多语言 SDK](/sdks/go)

### 部署

- **新增** 组合包 `Profiles.Minimal`、`Profiles.Standard`、`Profiles.Full`，多数应用从其中一个开始
- **新增** 应用清单 `xihan.app.json` 与 `xihan pack`：生成 Dockerfile、Kustomize、Compose 与 Aspire 产物
- **新增** Kubernetes：三个探针与有序停机、ConfigMap 配置热更新、Lease 领导选举

### 测试与工具链

- **新增** 测试基座 `Testing`：在内存里装配应用并经完整管道调用，收集日志、追踪与指标，提供工作单元与仓储替身
- **新增** 一致性套件 `<领域>.Conformance`：自写的 Provider 继承抽象套件，与默认实现跑同一套用例
- **新增** 分析器 `Kernel.Analyzers`（XH0001～XH0008）守护稳定性标记、命名与零反射
- **新增** AI 辅助开发：`xihan mcp` 以 stdio 给 AI 编码助手提供框架离线知识库，`xihan setup` 接入常用客户端，文档站提供 LLMs.txt
- **新增** 每个包带 SPDX 2.2 软件物料清单，包验证以 5.0.0 为基线

## 旧版日志

4.x 及更早版本的更新日志见 [release/v4 分支的 changelog.md](https://github.com/XiHanFun/XiHan.Framework/blob/release/v4/docs/changelog.md)。
