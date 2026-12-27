# XiHan Framework

XiHan Framework 的 .NET 参考实现。设计文档在仓库根的 [`plans/`](../plans/框架总体方案.md)，规范在本目录 `spec/`。

## 布局

```text
framework/
├─ XiHan.Framework.slnx             # 解决方案目录按环层分组
├─ Directory.Build.props            # 统一版本线、Nullable、警告即错误、文档文件
├─ Directory.Packages.props         # 中央包版本，Ring 0/1 只允许 Microsoft.Extensions.* 抽象包
├─ spec/                            # XiHan Spec：RFC、术语表、清单 Schema、命名约定、协议映射、插件协议
├─ scripts/                         # Sync-PublicApi.ps1 等维护脚本
├─ src/                             # 正式包，物理目录扁平，包名由术语表 + 文法推出
├─ test/                            # 单元、架构、集成测试
├─ samples/                         # SimpleApp（Standard 组合、Native AOT 冒烟）、SamplePlugin（进程内插件）、EchoPlugin（进程外插件子进程）、EchoWasmPlugin（Rust 写的 Wasm 插件）、EchoGoPlugin（用 framework-sdk-go 写的进程外插件）、CacheGoPlugin（Go 写的 caching.distributed 远程 Provider）
└─ incubator/                       # 实验包，只能标 Experimental
```

## 正式包

| 包 | 环 | 内容 |
| --- | --- | --- |
| `XiHan.Framework.Primitives` | 0 | 原语与契约，只增不改 |
| `XiHan.Framework.Kernel` | 1 | 宿主、能力图谱、管道、诊断薄桥、安全原语、插件抽象、操作契约与 XGI 调用器、Resilience 阶段的截止时间与按操作 ID 的熔断 / 限流 / 并发上限、Validate 阶段的契约校验（JSON Schema 子集 + `IValidatableObject`） |
| `XiHan.Framework.Domain` | 2 | 实体协议、值对象、领域事件缓冲、规约；纯契约 |
| `XiHan.Framework.Localization.Abstractions` | 2 | 区域名、内置 10 种区域（默认 `en-US`）、消息目录（每种语言一个文件）、显式区域的本地化接口；消息键、模板与 `key.L()` 在原语层 |
| `XiHan.Framework.Persistence.Abstractions` | 2 | 仓储、工作单元（登记写过的聚合）、查询（含时间范围提示）、标识生成、Transaction 阶段中间件（提交前经 `IDomainEventDispatcher` 派发领域事件）、实体登记 |
| `XiHan.Framework.Caching.Abstractions` | 2 | 字节存储、类型化缓存、序列化器、分布式锁、Idempotency 阶段中间件、`IDistributedCache` 适配 |
| `XiHan.Framework.MultiTenancy.Abstractions` | 2 | 租户信息与存储、租户解析器、租户分片契约与默认解析器、Tenant 阶段中间件 |
| `XiHan.Framework.Security.Abstractions` | 2 | 凭据与认证处理器、授权要求与策略目录、RBAC 授予，Authenticate / Authorize 阶段中间件 |
| `XiHan.Framework.Messaging.Abstractions` | 2 | CloudEvents 信封、代理与发布者、处理器订阅、经管道的派发、事务性发件箱、领域事件到消息的登记与派发 |
| `XiHan.Framework.ObjectStorage.Abstractions` | 2 | 对象存储契约：容器与键文法、批量写入与删除、按键读取、按前缀分页列举 |
| `XiHan.Framework.Scheduling.Abstractions` | 2 | 调度契约与引擎：作业与触发器、计划（间隔 / Quartz 文法 cron / 一次 / 手动，起止窗口与日历）、misfire 策略、经管道的派发、作业存储契约 `IJobStore`、集群分发引擎 `JobSchedulerEngine`（抢占、独占、失联恢复、历史）、租约式领导选举 |
| `XiHan.Framework.Configuration.Abstractions` | 2 | 远程配置客户端与密钥库契约，以及接进 `IConfigurationBuilder` 的配置源（轮询重载、失败保留最后一份） |
| `XiHan.Framework.Auditing.Abstractions` | 2 | Observe 阶段审计中间件、调用上下文的动作 / 资源 / 细节扩展、审计查询契约 |
| `XiHan.Framework.AI.Abstractions` | 2 | AI 契约：基于 `Microsoft.Extensions.AI` 的 Provider 目录、带提示词 / 护栏 / 工具的 `IAIChat`、`Expose.Ai` 操作桥接成模型工具的目录（`AIToolsFeature` 默认提供 `ai.tools@1`）、知识库流水线与 `IKnowledgeStore` 契约 |
| `XiHan.Framework.Workflow.Abstractions` | 2 | 工作流契约与引擎：JSON 定义模型、校验与目录、活动（经完整管道执行的 19 个内置活动，含事件网关 / 补偿 / Http / 外部任务）、实例 / 书签 / 故障、用户任务服务、表达式、`workflow.*` 事件、存储 / 事务 / 实例锁契约；引擎随调用方事务提交或回滚，数据按平台 / 租户分区隔离，待办查询下推到存储并带总数 |
| `XiHan.Framework.Localization.InMemory` | 3 | 内存本地化默认实现：汇集各包目录，精确区域 → 同语言 → 默认区域 → `en-US` 回退，设进程默认消息作用域 |
| `XiHan.Framework.Persistence.InMemory` | 3 | 内存持久化默认实现（`role: default`）：有界、读己之写、软删除与租户隔离 |
| `XiHan.Framework.Persistence.EntityFrameworkCore` | 3 | EF Core Provider：应用自有 DbContext、事务型工作单元、协议约定（非 AOT） |
| `XiHan.Framework.Caching.InMemory` | 3 | 内存缓存默认实现：有界 LRU、绝对与滑动过期，兼任单进程共享缓存 |
| `XiHan.Framework.Caching.Redis` | 3 | Redis Provider：共享缓存、分布式锁、幂等（非 AOT） |
| `XiHan.Framework.Caching.Hybrid` | 3 | 两级缓存 Provider：L1 进程内对象 LRU + L2 被选中的共享缓存，读穿透回填、写删先远后近、L1 存活上限 |
| `XiHan.Framework.Caching.Remote` | 3 | 远程 Provider 适配器（RFC-0019，Experimental）：`caching.distributed` 由实现操作集 `cache-entries.*` 的进程外插件提供（非 AOT） |
| `XiHan.Framework.MultiTenancy.InMemory` | 3 | 内存租户存储默认实现：从配置装载、有界 |
| `XiHan.Framework.MultiTenancy.Database` | 3 | 数据库租户目录 Provider：租户以实体经仓储读写，单例目录直接开工作单元读取并按租户有界缓存（带存活时间、写入即失效），分片从租户属性推出 |
| `XiHan.Framework.Security.InMemory` | 3 | 内存安全默认实现：ApiKey 主体与 RBAC 授予，从配置装载 |
| `XiHan.Framework.Security.Database` | 3 | 数据库授权 Provider：只提供 `security.authorization@1`，授予以实体经仓储读写（平台授予以空字符串、每个租户的授予以 `*` 落在租户列），授予存储带有界 TTL 缓存，`PermissionGrantRecordStore` 批量授予 / 撤销逐项结果 |
| `XiHan.Framework.Security.Jwt` | 3 | JWT Bearer 认证 Provider（非 AOT） |
| `XiHan.Framework.Security.OpenIdConnect` | 3 | OpenID Connect Bearer 认证 Provider：发现文档 + JWKS，密钥轮换时限速刷新（非 AOT） |
| `XiHan.Framework.Security.Ip2Region` | 3 | IP 归属地 Provider（`security.ip-region@1`）：ip2region 离线库，IPv4 / IPv6 xdb 由宿主提供，缺失只记警告 |
| `XiHan.Framework.Security.WebAuthn` | 3 | 通行密钥 Provider（`security.webauthn@1`）：WebAuthn 注册与认证的选项生成与响应核对，无状态，证明按 none、ES256 / PS256 / RS256 |
| `XiHan.Framework.Messaging.InMemory` | 3 | 内存消息代理默认实现：有界通道、顺序投递、重试与死信 |
| `XiHan.Framework.Messaging.RabbitMQ` | 3 | RabbitMQ Provider：持久队列、手动确认、重试与死信队列（非 AOT） |
| `XiHan.Framework.Messaging.Kafka` | 3 | Kafka Provider：队列与流，幂等生产者、消费组位点、`xihankey` 分区键有序、按时刻重放、原位重试与死信主题（非 AOT） |
| `XiHan.Framework.Messaging.Redis` | 3 | Redis Streams Provider：只提供队列，竞争订阅用消费组、广播每个实例一个组，原位重试、`XAUTOCLAIM` 回收超时未确认的条目、死信流，`MAXLEN ~` 封顶并整理已确认的条目（非 AOT） |
| `XiHan.Framework.Configuration.Nacos` | 3 | Nacos Provider：HTTP 接口直连取整份文档，`Content-MD5` 为版本并长轮询，JSON / properties 展平，登录续令牌，多地址 |
| `XiHan.Framework.Localization.Database` | 3 | 数据库本地化 Provider：翻译经仓储读写，启动后加载并周期刷新，优先于嵌入目录 |
| `XiHan.Framework.ObjectStorage.FileSystem` | 3 | 文件系统对象存储默认实现：原子替换写入、SHA-256 ETag、总量与单对象配额、范围读取、分片上传 |
| `XiHan.Framework.ObjectStorage.S3` | 3 | S3 Provider：Amazon S3 与兼容服务（MinIO / OSS / COS / R2），条件写入实现不覆盖，批量删除一次请求（非 AOT） |
| `XiHan.Framework.Scheduling.InMemory` | 3 | 内存调度默认实现：进程内作业存储（有界历史）+ 抽象包引擎、进程内租约领导选举 |
| `XiHan.Framework.Scheduling.Database` | 3 | 数据库 Provider：作业 / 触发器 / 运行 / 节点 / 租约五张表经仓储读写，并发戳 CAS 抢占的集群分发、节点心跳与失联恢复、数据库领导租约 |
| `XiHan.Framework.Scheduling.Kubernetes` | 3 | Kubernetes Provider：以 Lease 做跨 Pod 的领导选举，直接调用 API Server，无客户端库 |
| `XiHan.Framework.Auditing.InMemory` | 3 | 内存审计默认实现：有界环形缓冲、可查询、每条事件写日志 |
| `XiHan.Framework.Auditing.Database` | 3 | 数据库 Provider：审计事件经有界队列后台批量落库（满了丢弃并计数、失败只记日志不重试），`AuditRecord` 经仓储读写，按进程写入序号分页查询、续页令牌是序号 |
| `XiHan.Framework.AI.Mcp` | 3 | `ai.mcp@1` Provider：以 MCP 客户端的身份连接外部 MCP 服务，把应用选定的工具经 `AIChatRequest.ExtraTools` 交给模型 |
| `XiHan.Framework.AI.OpenAI` | 3 | OpenAI 兼容端点的 `ai.chat@1` / `ai.embedding@1` Provider：按配置创建客户端，工具调用在客户端循环里自动执行 |
| `XiHan.Framework.AI.VectorData` | 3 | `ai.knowledge@1` Provider：把 `IKnowledgeStore` 映射到应用注册的 `Microsoft.Extensions.VectorData` 向量存储 |
| `XiHan.Framework.Workflow.InMemory` | 3 | 内存工作流默认实现：按分区的有界内存定义 / 实例 / 书签存储（非事务）、进程内实例锁、单进程到期书签轮询 |
| `XiHan.Framework.Workflow.Database` | 3 | 数据库 Provider：定义 / 实例 / 节点实例 / 书签以 JSON 文档加查询列在调用方的工作单元里经仓储读写（随业务提交或回滚），租户的记录随租户分库，租约行实例锁（续约、CAS 接管），轮询只在持有租约的节点上逐个分区进行 |
| `XiHan.Framework.Observability.OpenTelemetry` | 3 | OpenTelemetry 导出：内核与运行时的追踪、指标、日志，OTLP 与控制台导出器 |
| `XiHan.Framework.Hosting.AspNetCore` | 4 | HTTP 请求桥接、`Accept-Language` 协商、探针端点、本地化的 Problem Details |
| `XiHan.Framework.Hosting.CommandLine` | 4 | 命令行宿主：`help` / `graph` / `pipeline` / `operations` / `invoke`，按错误 KIND 的退出码，Problem 写 stderr |
| `XiHan.Framework.Protocols.Http` | 5 | HTTP 协议适配器：操作 ID 推导路由（可覆盖）、路由值/请求体/查询串绑定为 XGI 载荷、`MapXiHanOperations()`、OpenAPI 带权限扩展 |
| `XiHan.Framework.Protocols.Grpc` | 5 | gRPC 协议适配器：操作成为一元方法，protobuf 线格式由 JSON Schema 推出，`/operations.proto` 发布 |
| `XiHan.Framework.Protocols.Mcp` | 5 | MCP 协议适配器：操作成为 tool，JSON-RPC 2.0 + Streamable HTTP 与 stdio 传输 |
| `XiHan.Framework.Protocols.CloudEvents` | 5 | CloudEvents 1.0 HTTP 绑定：入站 `/events` 派发或发布，出站 Webhook 发布者 |
| `XiHan.Framework.Protocols.Webhooks` | 5 | 入站 Webhook：第三方回调按接收方验签后以服务身份调用内部操作，按对方格式应答，报文可存下与重放 |
| `XiHan.Framework.Plugins.Protocol` | 3 | 插件协议 `xihan.plugin.v1` 的 .NET 类型：生成的消息与桩、错误码与消息键、握手核对与映射，各隔离级别的宿主共用（非 AOT） |
| `XiHan.Framework.Plugins.InProcess` | 5 | 可收集 AssemblyLoadContext 的插件宿主（非 AOT） |
| `XiHan.Framework.Plugins.OutOfProcess` | 5 | 进程外插件宿主：按 `xihan.plugin.v1` 启动、握手、监视与重启子进程，代理操作、事件投递、受权限约束的回调（非 AOT） |
| `XiHan.Framework.Plugins.Wasm` | 5 | Wasm 插件宿主（Experimental）：wasmtime 沙箱里的 WASI reactor 模块，同一套消息按 JSON 经导出函数 + 线性内存，可贡献中间件，内存 / CPU 上限与崩溃重建（非 AOT） |
| `XiHan.Framework.Profiles.Minimal` | 6 | 组合包：原语层 + 内核 + ASP.NET Core 宿主 + 内存本地化 |
| `XiHan.Framework.Profiles.Standard` | 6 | 组合包：Minimal + Domain + 五个子系统的抽象与内存默认实现，`UseStandardProfile()` |
| `XiHan.Framework.Profiles.Full` | 6 | 组合包：Standard + 对象存储、调度、审计、工作流的默认实现 + AI 工具桥 + OpenTelemetry 导出与运行信息 + 四种协议适配器，`UseFullProfile()` |
| `XiHan.Framework.Kernel.Analyzers` | 工具链 | Roslyn 分析器 XH0001–XH0008：ApiLevel 与成员级别、命名、Internal 引用、零反射、Stable 签名 |
| `XiHan.Framework.Kernel.Generators` | 工具链 | 源生成器：`[Operation]` → 登记代码与请求/响应 JSON Schema（XHG001–XHG009） |
| `XiHan.Framework.Persistence.Generators` | 工具链 | 源生成器：实体类 → 仓储登记、EF Core 实体登记、软删除 / 租户过滤规约（XHP001–XHP004） |
| `XiHan.Framework.Cli` | 工具链 | `xihan` 工具：`pack` 从 `xihan.app.json` 生成 Dockerfile / Kustomize / Compose / Aspire 产物，`graph` / `pipeline` / `operations` / `invoke` 转发给应用，`plugin verify` 核对任何语言写的进程外插件，`mcp` 以 stdio 提供框架离线知识库（包与特性清单、配置键、文档）的 MCP 服务 |
| `XiHan.Framework.Testing` | 工具链 | 测试宿主、特性桩、清单与上下文构造 |
| `XiHan.Framework.Persistence.Conformance` | 工具链 | `persistence.relational` Provider 必须通过的 xUnit 套件 |
| `XiHan.Framework.Caching.Conformance` | 工具链 | `ICacheStore` 实现必须通过的 xUnit 套件 |
| `XiHan.Framework.MultiTenancy.Conformance` | 工具链 | `ITenantStore` 实现必须通过的 xUnit 套件 |
| `XiHan.Framework.Security.Conformance` | 工具链 | `IPermissionGrantStore` 实现必须通过的 xUnit 套件 |
| `XiHan.Framework.Messaging.Conformance` | 工具链 | `messaging.queue` Provider 必须通过的 xUnit 套件 |
| `XiHan.Framework.Localization.Conformance` | 工具链 | `IMessageLocalizer` 实现必须通过的 xUnit 套件 |
| `XiHan.Framework.ObjectStorage.Conformance` | 工具链 | `IBlobStore` 实现必须通过的 xUnit 套件 |
| `XiHan.Framework.Scheduling.Conformance` | 工具链 | `IJobScheduler` 与 `ILeaderElection` 实现必须通过的 xUnit 套件 |
| `XiHan.Framework.Configuration.Conformance` | 工具链 | `IRemoteConfigurationClient` 与 `ISecretStore` 实现必须通过的 xUnit 套件 |
| `XiHan.Framework.Auditing.Conformance` | 工具链 | `IAuditSink` + `IAuditTrail` 实现必须通过的 xUnit 套件 |
| `XiHan.Framework.AI.Conformance` | 工具链 | 知识库存储与模型 Provider 目录必须通过的 xUnit 套件，含确定性的哈希嵌入 |
| `XiHan.Framework.Workflow.Conformance` | 工具链 | 工作流存储 / 实例锁与引擎装配必须通过的 xUnit 套件 |
| `XiHan.Framework.Plugins.Conformance` | 工具链 | 任何语言实现的 `xihan.plugin.v1` 进程外插件必须通过的 xUnit 黑盒套件 |

基准在 `benchmarks/XiHan.Framework.Benchmarks`，本地运行：`dotnet run -c Release --project framework/benchmarks/XiHan.Framework.Benchmarks -- --filter '*'`。

## 示例

`samples/SimpleApp` 用 Standard 组合零外部基础设施运行两个操作契约（`orders.create` → `POST /orders`、MCP tool `orders_create` 与 gRPC `Orders/Create`，`orders.list` → `GET /orders`、`orders_list` 与 `Orders/List`，带租户、鉴权、事务与消息；HTTP 在 5000，gRPC（h2c）在 5001；配置里的开发用 API Key 见 `appsettings.json`）：

```bash
dotnet run --project framework/samples/SimpleApp
curl -s localhost:5000/whoami -H "Authorization: ApiKey dev-alice-key"
curl -s -X POST localhost:5000/orders -H "Authorization: ApiKey dev-alice-key" -H "Content-Type: application/json" -d '{"name":"widget","amount":3}'
curl -s localhost:5000/orders -H "Authorization: ApiKey dev-bob-key"          # viewer 只能读
curl -s -X POST localhost:5000/orders -H "Authorization: ApiKey dev-bob-key" -H "Content-Type: application/json" -d '{"name":"x","amount":1}'   # 403 SECURITY_DENIED_004
curl -s localhost:5000/orders/stats -H "Authorization: ApiKey dev-alice-key"  # 发件箱投递后的消息处理计数
curl -s localhost:5000/missing -H "Accept-Language: zh-CN"                     # Problem Details 的 detail 按 Accept-Language 翻译，默认英文
curl -s localhost:5000/openapi.json                                             # 从操作契约与生成的 Schema 发布的 OpenAPI 3.1
dotnet run --project framework/src/XiHan.Framework.Cli -- pack --manifest framework/samples/SimpleApp/xihan.app.json --output /tmp/simple-app-deploy   # Dockerfile、Kustomize、Compose、Aspire
curl -s -X POST localhost:5000/mcp -H "Content-Type: application/json" -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'   # 同一份契约作为 MCP tool，描述取自消息目录
curl -s -X POST localhost:5000/mcp -H "Content-Type: application/json" -H "Authorization: ApiKey dev-alice-key" -d '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"orders_create","arguments":{"name":"widget","amount":3}}}'
curl -s localhost:5000/operations.proto                                         # 从同一份 Schema 生成的 .proto；gRPC 调用示例：grpcurl -plaintext -proto operations.proto -H "authorization: ApiKey dev-alice-key" localhost:5001 Orders/List
curl -s -o /dev/null -w "%{http_code}\n" -X POST localhost:5000/events -H "Authorization: ApiKey dev-relay-key" -H "ce-specversion: 1.0" -H "ce-id: evt-1" -H "ce-source: /external" -H "ce-type: orders.placed" -H "ce-xihantenant: acme" -H "Content-Type: application/json" -d '{"id":"evt-1"}'   # 入站 CloudEvent（binary 模式）→ 主题 orders → OrderPlacedHandler，202；端点要求 events.deliver，只有服务账号 relay 持有，匿名 401，alice、bob 403；再看 /orders/stats
```

`samples/SimpleCli` 用 Minimal 组合把同一份契约放到命令行与 MCP stdio 上：

```bash
dotnet run --project framework/samples/SimpleCli -- help                              # 用法与命令列表
dotnet run --project framework/samples/SimpleCli -- operations                        # greetings.create  Experimental  Mcp, CommandLine  -
dotnet run --project framework/samples/SimpleCli -- greetings create --name Ada --times 2   # {"message":"Hello, Ada! Hello, Ada!","traceId":"…"}
dotnet run --project framework/samples/SimpleCli -- invoke greetings.create --json '{"name":"Ada","times":99}'; echo $?   # stderr 为 Problem JSON，退出码 2
echo '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | dotnet run --project framework/samples/SimpleCli -- mcp   # MCP stdio：tool greetings_create 带本地化描述
```

`samples/KubernetesApp` 用 Full 组合演示云原生落地（P3-12）：探针（`/health/startup|ready|live`）、优雅停机（`XiHan:Kernel:StopTimeoutSeconds` 与 `terminationGracePeriodSeconds` 对齐）、ConfigMap 热更新（`XIHAN_CONFIG_PATH` → `IOptionsMonitor`，`/config`）、Lease 领导选举（`Scheduling.Kubernetes`，`/leader` 与只在领导 Pod 上运行的心跳作业）。`deploy/` 是 `xihan pack` 从 `xihan.app.json` 生成并提交的产物（测试保证不漂移）：

```bash
dotnet run --project framework/samples/KubernetesApp                                  # 本地：进程内选举，http://localhost:5100/leader
cd framework && docker build -f samples/KubernetesApp/deploy/Dockerfile -t ghcr.io/xihanfun/kubernetes-app:<tag> .   # 构建上下文是 framework/（build.context）
kind load docker-image ghcr.io/xihanfun/kubernetes-app:<tag> && kubectl apply -k framework/samples/KubernetesApp/deploy/kustomize
kubectl get lease kubernetes-app-scheduler                                         # 持有者是其中一个 Pod；删掉它后另一个 Pod 接管
kubectl edit configmap kubernetes-app-config                                       # 改 Sample:Banner，稍后 /config 返回新值，无需重启
```

文案不写在代码里：`SampleMessages` 只定义键，`Localization/<区域>.json` 每种语言一个文件，端点里 `SampleMessages.ResourceMissing.L()` 得到当前请求语言的文案，`Error.NotFound(code, SampleMessages.ResourceMissing)` 由宿主在 Egress 翻译（RFC-0010）。

换 Provider 只加包与配置：再 `UseFeature<EntityFrameworkCorePersistenceFeature<AppDbContext>>()`、`UseFeature<RedisCachingFeature>()`、`UseFeature<JwtSecurityFeature>()` 或 `UseFeature<RabbitMQMessagingFeature>()`，对应的内存默认实现自动让位。

## 命令

在仓库根执行：

```bash
dotnet restore framework/XiHan.Framework.slnx
pwsh -File framework/scripts/Test-Project.ps1 Caching.InMemory   # 跑一个测试项目，-List 列出全部
dotnet build framework/XiHan.Framework.slnx -c Release --no-restore
dotnet pack framework/XiHan.Framework.slnx -c Release --no-build
```

测试在本机一次只跑一个项目：几十个测试项目一起跑会占满开发机，直接 `dotnet test` 会被 `test/Directory.Build.targets` 拦下。只跑改动影响到的项目，通过后再跑构建与打包；全部测试由 CI 分片跑。

## 门禁

| 门禁 | 位置 |
| --- | --- |
| 警告即错误、Nullable、NU1903/NU1904 | `Directory.Build.props` |
| PublicAPI 文件、包验证、AOT 分析器 | `src/Directory.Build.props` |
| 依赖方向、包 ID 文法、命名空间、零反射、第三方类型泄漏、版权头、`<summary>` 三行写法与一句话写法 | `test/XiHan.Framework.Architecture.Tests` |
| CI | `.github/workflows/` |

## 阶段

P0～P5 已随 `5.0.0` 结束，各阶段的退出条件与经过见 [`docs/appendix/milestones.md`](../docs/appendix/milestones.md)。
