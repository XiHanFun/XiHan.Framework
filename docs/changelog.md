# 更新日志 · XiHan Framework

这里只列影响使用与升级的变更，用法见链接的章节。升级前先看对应版本的「升级须知」，没有这一栏的版本可以直接升级。

## 未发布

::: tip 升级须知
- 用 `Scheduling.Database` 的，升级前给 `JobRunEntity` 表加一列 `ConcurrencyStamp`：长度 32 的可空文本，不用回填；EF Core 生成并应用一次迁移，开了 `InitTables` 的自动加上
:::

- **调整** 特性实现了 `IAsyncDisposable` 或 `IDisposable` 的，现在由内核释放，启动失败时也会调用，见[释放特性](/startup/lifecycle#释放特性)
- **修复** 定时作业到期时数据库短暂不可用，触发器被删除或一直停在已抢占，作业从此不再运行
- **修复** 父流程挂起期间子流程结束，恢复后父流程一直等待；并行 `ForEach` 的几个子流程同时结束时漏收回调
- **修复** 发件箱的一轮投递因数据库或租户目录超时取消而失败时，投递循环不再就此停止
- **修复** RabbitMQ 建连途中失败（连接已建、通道没建成）之后，发布一直报错；现在下一次发布重新连接
- **修复** 带幂等键的操作执行完、调用方恰好断开时结果没有记下，过期后的重试会再执行一次
- **修复** Nacos 只发来响应头、正文一直不到时，取配置会永远挂住；现在按 `RequestTimeoutSeconds` 超时并换下一个地址
- **修复** HTTP 查询串与路由里的 `double` / `float` 参数，极小的数（如 `1e-30`）变成 0，极大的数（如 `1e300`）被拒
- **修复** 授权条件里写成 `12-25-2024` 的日期、以 `GMT` 或 `+5` 结尾的时间，按服务器本机时区算错
- **修复** `xihan pack` 生成的清单把 `YES`、`Null`、`1e5` 这类文本写成不带引号的标量，被读成布尔、空值或数字；含换行的值变成一行
- **修复** 身份提供方轮换签名密钥时，触发刷新的请求中途断开会让新令牌在 5 分钟内全部被拒
- **修复** 通行密钥的客户端数据里有非法转义时，校验以未处理异常结束；现在按格式不对拒绝
- **修复** 插件往输出里写了一行转义不配对的 JSON 日志之后，宿主不再停止读它的输出：这一行按普通文本记下，后面的日志照常记录
- **修复** 插件的工作目录建不出来或不安全时，只有这个插件停在 `Failed` 并按退避重试；以前整个宿主启动失败，重启时遇到则插件不再重启、没有任何日志
- **修复** 首次调用在按需启动 Wasm 插件的中途断开时，半途的实例会被丢弃，下一次调用从握手重新启动；以前留着这个实例，下一次调用跳过握手或重复配置
- **修复** 停止时限用完或卸载中途取消时，进程外与 Wasm 插件照样停掉，只是不再有收尾的宽限；以前停止就此中断，剩下的插件进程留在系统里没人管
- **修复** RabbitMQ 代理只关闭一个通道而连接还在时（一条消息超过大小上限、处理时间超过代理的确认时限等）会重建通道：此前该实例要到重启才能再发布，或再也收不到那个主题的消息。健康项 `messaging.rabbitmq.connection` 也看消费通道
- **修复** 客户端在请求途中断开不再计入熔断失败，以前几次断开就会让熔断器打开、拒绝所有调用方；插件操作超时以前不计，现在算失败（ADR-0391）
- **修复** EF Core 仓储保存时撞上并发冲突后，同一次调用里重读仍是旧值、保存别的行也会抛异常；现在重读拿到最新的行，其余写入照常
- **修复** 数据库调度里取消一次正要结束的运行，记录不再停在运行中；被误判失联的节点恰好写回结果时，结果不再被改成丢失、作业也不再重跑（ADR-0392）
- **修复** 测试用的 `MetricCapture` 会留下并行用例在 `RestrictToCurrentFlow()` 之前记下的值；现在调用它时丢掉此前收到的全部
- **修复** SqlSugar 分表实体被两个事务同时更新时报并发冲突，以前后提交的会盖掉先提交的改动；批量更新里改了分表字段的项也报冲突，以前报成功而实际没写（ADR-0393）
- **修复** 源生成器写进契约的属性名与实际序列化的不一致：`CamelCase` 下的 `IP4` 现在是 `iP4`，`SnakeCaseLower` 下的 `Address1` 现在是 `address1`；名字里带数字的属性受影响，线上的 JSON 没有变
- **修复** 远程配置与密钥配置里，同一级的键既有数字又有文本时，子键次序不再随文档里键的先后变化：数字在前、按数值排，与内置的配置源相同
- **修复** 在一个操作里再用 `IOperationInvoker.ExecuteAsync` 执行另一个操作时，外层的请求与操作不再被内层换掉：以前幂等重试会报键被别的操作用过，审计记成内层的操作；同一上下文先类型化调用、再以载荷调用时也不再执行前一次的请求
- **修复** `RunOnEveryInstance` 且不允许并发的作业，同一实例上两个触发器同时到期、或暂停后恢复时不再同时运行两次：后到的等前一次结束再按 misfire 策略运行
- **修复** 作业结束时存储短暂不可用、结果没写回去，之后的周期会补写；以前这次运行一直停在运行中，不允许并发的作业从此不再运行
- **修复** `IWorkflowDefinitionCatalog.PublishAsync` 同一批里有重复的 ID 时不再排两个定时启动（以前到点会启动两个实例）：第二项按状态冲突返回，`DisableAsync` 同样
- **修复** 内存版消息代理的队列快满时，重试放回的消息不再占掉发布算好的空位：以前 `PublishManyAsync` 报了成功，最后一条却没有进队列、也没有日志
- **修复** Redis 按前缀删除缓存中途失败或被取消时，也通知其他实例丢掉本地副本；以前已经删掉的键在别的实例上还读得到，直到本地副本过期
- **修复** Nacos 服务端重启或换了密钥、令牌提前失效时，客户端重新登录再取一次；以前要等到令牌的有效期过完（缺省 5 小时）才恢复，期间配置一直取不到
- **修复** 应用调用 `IConfigurationRoot.Reload()` 重新加载时，可选的密钥源里这次没读到的项保留旧值；以前这一项变成空的，直到下一次读到
- **修复** 进程内插件在加载中途被取消时，已经建好的容器与加载上下文也释放；插件启动时自己抛出的 `OperationCanceledException`（例如它的请求超时）按加载失败返回，不再当成调用方取消抛出
- **修复** 释放进程内插件宿主时，一个插件停止或释放出错不再让其余插件停不下来、不释放；出错的插件记一条带异常的日志
- **修复** 进程外插件启动中途被取消时，作废为它签发的会话令牌；以前每取消一次就在宿主里多留一个有效的令牌，直到宿主退出
- **修复** 流程推演里几条并行路径不经汇合节点汇到同一个节点时不再报 `Looped`，其余路径照常走完；真的绕回上游（如驳回回到上一步）才报（ADR-0394）
- **修复** 应用启动失败时，已经启动的进程外插件进程与 Wasm 插件实例一并停掉；以前要等宿主进程退出
- **修复** 子流程结束时父流程正被别的操作占着、几次都等不到锁，回调不再丢失：存下来由轮询补送，以前父流程从此一直等待（ADR-0395）

## v5.3.2（2026-12-19）

- **修复** SqlSugar 分表实体在换月（换日、换年）后的第一批并发写入互相等待到命令超时，见[分表](/persistence/sqlsugar#分表)

## v5.3.1（2026-12-16）

- **修复** OpenAPI 文档里被别的程序集中的操作引用的类型，组件说明有时丢失

## v5.3.0（2026-12-14）

::: tip 升级须知
- 两个操作的路由只差参数名或大小写（`/orders/{id}` 与 `/orders/{no}`）时，以前请求到来才报 500，现在启动失败；给其中一个换一条路由
:::

- **新增** `[Operation]` 可以用 `HttpRoute` 声明自己的 HTTP 路由，如 `HttpRoute = "/open/v1/orders"`，见[在操作上声明路由](/web/routing#在操作上声明路由)

## v5.2.0（2026-12-10）

::: tip 升级须知
- 自己实现了 `IWorkflowTaskService` 的，要补上 `RemoveAssigneesAsync`、`RevokeAsync`、`ResubmitAsync`
- 订阅 `workflow.task.*` 的，会多收到 `workflow.task.removed` 与 `workflow.task.revoked`
:::

- **新增** 工作流用户任务支持减签、撤销自己的一票、退回发起人后重新提交，见[处理用户任务](/workflow/instances#处理用户任务)
- **新增** 流程推演 `IWorkflowSimulator`：不建实例就能看到流程怎么走、每一步派给谁，见[推演](/workflow/definitions#推演)
- **修复** .NET 依赖包升到 10.0.16，修复拒绝服务漏洞 CVE-2026-128145

## v5.1.1（2026-12-09）

- **修复** SqlSugar 在 SQLite 上启动建表时，遇上分表的首次写入会以 `database is locked` 失败

## v5.1.0（2026-12-04）

::: tip 升级须知
- `Protocols.Http` 与 `Hosting.AspNetCore` 两个包必须同版本一起升级
- 重新执行 `xihan pack` 会把 PostgreSQL 从 17 换成 19，旧数据卷不能直接沿用：先用旧编排 `pg_dumpall` 导出，删卷后用新编排起库再导入
- 必需的远程配置（如 Nacos）首次加载超时，现在会让应用启动失败；允许缺失的源把 `Optional` 设为真
- 插件用完重启次数后停在 `Failed`，不再随调用自动拉起；改正配置后先 `UnloadAsync` 再 `LoadAsync`
:::

- **新增** `Configuration.Nacos` 支持 Nacos 3.x，自动识别服务端版本，见[远程配置与密钥](/configuration/remote)
- **调整** `xihan pack` 的依赖服务镜像升到 PostgreSQL 19、Redis 8、RustFS 1.0.7、Kafka 4.4.0、Nacos 3.3.1
- **修复** HTTP 操作在事务提交失败时仍返回 200 / 201，现在返回对应的错误
- **修复** SqlSugar 写分表期间，并发请求的创建人、修改人、删除人可能留空
- **修复** CloudEvents 出站 Webhook 超时抛出 `TaskCanceledException`，现在返回 `PROTOCOLS_UNAVAILABLE_002`
- **修复** Kubernetes 领导选举请求失败（如权限不够）时没有日志
- **修复** `xihan mcp` 把启动 Banner 写进 stdout，干扰 MCP 客户端
- **修复** `xihan setup --dry-run` 遇到读不了的客户端配置直接报错，现在照样打印供手工合并的片段

## v5.0.0（2026-12-01）

代号「浴火」，面向 .NET 10 完全重写后的第一个正式版，按 LTS 支持：三年活跃支持加一年安全修复。

::: tip 升级须知
- 从 4.x 升级：包、命名空间与 API 都重新设计，没有迁移工具与兼容层，按[第一个应用](/getting-started/first-app)重新接入；4.x 继续维护 12 个月
- 从 5.0 预览版升级：安装不再带 `--prerelease`
- `Stable` 的 API 在 5.x 内不破坏；`Preview` 与 `Experimental` 可能在小版本里调整，迁移方式写在本页
:::

整体变化：

- 能力拆成 83 个按需引用的 NuGet 包，共用一个版本号；也可以从组合包 `Profiles.Minimal`、`Profiles.Standard`、`Profiles.Full` 开始
- 业务接口只写一次，同时经 HTTP、gRPC、MCP、CloudEvents 与命令行提供
- 每种能力都有不依赖外部服务的默认实现，需要时再换成数据库、Redis、消息队列等实现
- 缺少依赖、能力冲突与配置错误在启动时报出；支持 Native AOT

各领域的能力：

- **[应用启动](/startup/bootstrap)**：`AddXiHan` + `UseFeature<T>()` 显式装配，固定阶段的执行管道，健康探针，API 与后台节点可分开部署
- **[配置](/configuration/options)**：统一的 `XiHan:<领域>` 配置节与启动校验，配置目录热更新，资源绑定，Nacos 远程配置
- **[Web 与接口](/web/operations)**：操作契约、自动路由、OpenAPI 3.1、统一的错误响应与数据校验
- **[多协议](/protocols/grpc)**：gRPC、MCP、CloudEvents、第三方 Webhook 回调、命令行
- **[数据库](/persistence/overview)**：EF Core 与 SqlSugar，仓储、工作单元、软删除、分表、读写分离、运行时数据源
- **[多租户](/multi-tenancy/resolution)**：租户解析与自动隔离，分片分库，数据库租户目录
- **[安全](/security/authentication)**：API Key、JWT、OpenID Connect 与通行密钥，RBAC 与数据范围，二次验证，IP 归属地，出站地址策略
- **[缓存](/caching/basics)**：内存、Redis 与两级缓存，分布式锁，幂等，分区限流
- **[消息](/messaging/pubsub)**：RabbitMQ、Kafka 与 Redis Streams，领域事件，事务性发件箱，延迟投递，重试与死信
- **[定时任务](/scheduling/jobs)**：间隔、cron、一次与手动触发，运行时管理，多实例抢占与领导选举
- **[工作流](/workflow/definitions)**：构造器或 JSON 定义流程，待办、会签、退回、催办、截止与补偿
- **[对象存储](/object-storage/basics)**：本地文件与 S3 兼容服务，分片上传、断点续传、预签名地址
- **[通用能力](/common/localization)**：10 种语言的本地化，审计，OpenTelemetry 可观测性，熔断与限流
- **[AI](/ai/chat)**：接入 OpenAI 兼容服务，已有操作可直接作为模型工具，知识库检索
- **[插件](/plugins/overview)**：进程内、进程外与 Wasm（`Experimental`）三种隔离级别，运行期加载与卸载
- **[多语言 SDK](/sdks/go)**：Go、TypeScript、Rust、Java、Python、PHP
- **[部署](/deployment/pack)**：`xihan pack` 生成 Dockerfile、Compose、Kustomize 与 Aspire 产物
- **[测试](/testing/basics)与 [AI 辅助开发](/agents/mcp)**：内存测试基座与一致性套件，`xihan mcp` 与 `xihan setup` 接入 AI 编码助手

## 旧版日志

4.x 及更早版本见 [release/v4 分支的更新日志](https://github.com/XiHanFun/XiHan.Framework/blob/release/v4/docs/changelog.md)。
