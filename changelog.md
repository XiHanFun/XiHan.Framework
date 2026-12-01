来源：https://framework.docs.xihanfun.com/changelog

# 更新日志 · XiHan Framework

本页记录 XiHan Framework 各版本中使用者可感知的变更，每条标注 **新增 / 修复 / 优化 / 调整 / 移除** 类别；仓库自身的 CI、测试工程与构建脚本不列入。

## v5.0.0（2026-12-01）

::: tip 正式版须知
- 5.x 的首个正式版，按 LTS 支持；安装不再带 `--prerelease`
- 从 `5.0.0-rc.9` 升级没有破坏性变更，公开面与 rc.9 相同
- 4.x 不能原地升级：5.0 是新的一条线，没有迁移工具与兼容层，4.x 单独维护
:::

### 版本与兼容

- **调整** 框架钉在规范 `v1.0.0` 上
- **调整** 公开面转入 `PublicAPI.Shipped.txt`：`Stable` 在 5.x 内不破坏，`Preview` 与 `Experimental` 在小版本里调整时在这里给出迁移方式

### 持久化与消息

- **修复** SqlSugar 仓储的批量方法行多时按数据库的上限分成几条命令，在同一事务里依次执行：以前一次 `AddRangeAsync` / `UpdateRangeAsync` 写几百上千行在 SQL Server 上超过一次请求 2100 个参数的上限（8003，`DateTimeOffset` 等经转换器写入的列每行各占一个参数），开了差异日志的批量更新在 SQLite 上超过表达式深度 1000，按主键取行在 Oracle 19c 及以前超过 `IN` 列表的 1000 项。写入每条命令的行数是参数预算除以实体的列数、最多 500 行，取行每段最多 500 个主键；逐项结果、冲突报告与回滚不变，开了差异日志的实体每段各自触发回调（ADR-0371）

## v5.0.0-rc.9（2026-12-01）

::: warning 候选版须知
- 这是候选版，安装要带 `--prerelease`
- 被限流的 HTTP 调用改为 429（以前 503）：按 503 识别限流的网关、监控与客户端改看 429 或 `Retry-After`
- 发件箱表加了可空列 `NotBefore`、索引换了列：SqlSugar 启动时按实体补列建索引，EF Core 的应用加一次迁移，旧索引 `IX_OutboxMessage_DiAt_DeLeAt_CrAt` 由运维删除
- SqlSugar 的 PostgreSQL 连接会话时区固定为 UTC：连接串里写了 `Timezone` 或 `-c TimeZone` 为别的时区的，装配即失败，删掉或改成 `UTC`；原生 SQL 里按会话时区切日的（`now()::date`、`date_trunc` 等）改写 `AT TIME ZONE`
:::

### 版本与兼容

- **调整** 框架钉在规范 `v1.0.0-rc.5` 上

### 内核与原语

- **新增** 按节点角色装配（Preview）：节点在 `XiHan:Hosting:Roles` 声明角色，不写就是全部角色、行为不变；没有 `http` 的节点不映射协议端点（探针照常），没有 `worker` 的节点不消费消息、调度不轮询也不参与选主、工作流不轮询到期书签，发件箱的投递循环照常运行；清单的 `NodeRoles` 让特性只在角色相交的节点上启动，`NodeRoles`、`FeatureContext.NodeRoles` 供应用决定登记哪些宿主服务；配置写错即构建失败（`KERNEL_HOSTING_006`），插件清单不能声明（ADR-0370）
- **新增** `BackgroundLoop`（Preview）管好常驻循环的停止信号、循环任务与停止等待：`Periodic` 按间隔逐个周期调用，`Continuous` 由执行体自己循环，周期抛出记日志后继续（ADR-0354）
- **修复** 发件箱、数据库审计与数据库翻译的后台循环停止时只在宿主给的期限内等，执行体漏出的异常不再在停止时抛给宿主（ADR-0354）
- **调整** 调度引擎与工作流书签轮询的周期抛出改记 `BackgroundLoop` 类别的一条 Error 日志，带循环名；按原消息配的告警跟着改（ADR-0354）
- **调整** 熔断器不再把下游写下的限流结果 `KERNEL_UNAVAILABLE_002` 算作失败，半开时让出试探名额，一个调用方用超额度不再让熔断器打开（ADR-0361）

### 缓存

- **新增** 分区限流（Preview）：在 `XiHan:Caching:RateLimiting:Rules` 配规则，按操作、来源地址、租户或主体分区，配了 Redis 时多实例共用一份额度；被拒绝时与内核限流同为 `KERNEL_UNAVAILABLE_002`，HTTP 429（ADR-0361）
- **新增** 限流存储 `IRateLimitStore`（GCRA）与内存实现 `InMemoryRateLimitStore`、Redis 实现 `RedisRateLimitStore`，应用可按数据库里的额度自己限流；一致性套件 `RateLimitStoreConformance`（ADR-0361）
- **调整** 远程缓存 Provider 被选中时配置了限流规则即启动失败，它不提供限流存储（ADR-0361）
- **新增** 分布式锁的等待获取、自动续期与失锁通知（Preview）：`LockOptions` 交给 `TryAcquireAsync` / `AcquireAsync(resource, options, clock, loggerFactory, ct)`，按 `WaitTime` 与 `RetryInterval` 等待，按 `RenewInterval`（小于存活时间的一半）自动续期；这样获取的句柄的 `Lost` 在续约失败、令牌不匹配或本地到期 `ExpiresAt` 到了还没续上时触发，续期失败不重试，失锁之后再续返回 `false`、不再访问存储；不带选项获取的句柄续约的约定不变；等待超时返回 `CACHING_CONFLICT_004`；任何锁实现都直接获得（ADR-0369）
- **新增** `CacheStoreConformance` 增加锁的自动续期、失锁通知与等待获取用例，用假时钟驱动（ADR-0369）

### 安全

- **新增** 敏感操作的二次验证（Preview）：`[Operation(..., StepUpMaxAge = 300)]` 要求调用者最近 300 秒内认证过（令牌的 `auth_time`），与权限一同判定；不满足是 `SECURITY_DENIED_007`，HTTP 401 带 RFC 9470 的 `insufficient_user_authentication` 质询；带 `act` 声明的模仿身份一律不满足（`SECURITY_DENIED_008`，403）；OpenAPI 带 `x-xihan-step-up-max-age`，写负数是编译错误 `XHG007`（ADR-0365）

### 宿主、协议与插件

- **新增** 入站 Webhook 协议适配器 `Protocols.Webhooks`（Preview）：第三方回调按 `services.AddWebhookReceiver<T>(kind)` 登记的接收方进来，`MapXiHanWebhooks()` 映射 `/webhooks/{kind}`，原始报文先进存储钩子 `IInboundWebhookStore`（缺省有上限的内存环形缓冲）再验签，验过以服务身份经完整管道调用内部操作并按对方格式应答；`Dispatch` 与 `Defer` 两种处理方式，`WebhookReplayer` 按标识批量重放；内核 `InvocationProtocols.Webhooks`（ADR-0368）
- **新增** 为运行期才加载的插件预先订阅主题：`AddOutOfProcessPluginSubscription` / `AddWasmPluginSubscription`（Preview）；`PluginStatus.Subscriptions` 带上插件握手声明的订阅（ADR-0363）
- **调整** 配置阶段之后才登记的插件，握手里宿主没订阅的主题在登记时记一条列出主题与方式的警告；以前运行期 `LoadAsync` 不记，重试成功那一路说「重启后生效」（ADR-0363）
- **修复** 宿主调用插件时元数据里的 `xihan.principal` 取认证过的主体 ID：以前只复制 Baggage，经 HTTP、gRPC、MCP 认证的调用到了插件不带主体，插件不知道调用方是谁；进程外与 Wasm 插件都是（ADR-0362）
- **调整** 限流（`KERNEL_UNAVAILABLE_002`）的 HTTP 状态码由 503 改为 429；429 与 503 的错误详情带 `retryAfter` 时写 `Retry-After` 头，熔断也带上了（ADR-0360）
- **修复** ASP.NET Core 宿主幂等回放的响应写不出时回 `KERNEL_UNEXPECTED_001` 的 Problem Details 并记一条 Error 日志，异常不再抛给 ASP.NET Core（ADR-0357）

### 持久化与消息

- **新增** 实体过滤器（Preview）：`AddEntityFilter<TEntity, TFilter>()` 按实体登记行级过滤（数据范围、归属等），三家仓储的查找、列表、计数与更新、删除自动施加，范围外的行视为不存在；过滤器失败时调用以它的错误结束；`EntityFilters.Suspend(name, reason)` 按名暂停、记日志并通知观察者；SqlSugar 的直查入口 `VisibleAsync<TEntity>(filters, ct)` 施加同一组条件（ADR-0367）
- **新增** 消息延迟投递（Preview）：`IMessageScheduler.ScheduleManyAsync(topic, messages)` 让消息不早于给定时刻投递，能力 `messaging.delayed@1`，四个代理都提供（内存是有上限的最小堆，Redis 是与流同槽的有序集合按服务端时间搬进流，RabbitMQ 是按档位的 TTL 队列加死信交换机，Kafka 是按档位的延迟主题）；在工作单元里排期写进发件箱、随事务提交；没有提供它的 Provider 时启动失败，不退化成立即投递；排满时 `MESSAGING_UNAVAILABLE_006`；一致性套件 `MessageSchedulerConformance`（ADR-0366）
- **调整** 发件箱表加可空列 `NotBefore`，取到期行的索引换成 `(DispatchedAt, DeadLetteredAt, NextAttemptAt, CreatedAt)`；健康项 `messaging.outbox.backlog` 不再把排在以后、还没到期的行算作积压，等待时间从最早投递时刻起算，立即发布的行与以前相同（ADR-0366）
- **修复** SqlSugar 的 PostgreSQL 连接在连接串写上 `Timezone=UTC`，会话时区固定为 UTC：以前随服务器缺省，库装在非 UTC 时区的系统上时 `DateTimeOffset` 存下的时刻早了这个时区的偏移，读回的时间对不上、短时效的会话与令牌一建出就过期（ADR-0364）
- **修复** 雪花机器位的续约周期里漏出不是停止引起的取消时，续约循环不再悄悄停掉（ADR-0354）
- **优化** 雪花机器位租约改用自动续期的锁句柄：失锁即重新分配，不再等下一个续约周期；存储不可达时隔一个续约间隔再试（ADR-0369）

### 调度

- **调整** Kubernetes 领导选举配置的 `Namespace` 不是 RFC 1123 标签时启动失败（`ArgumentException`），不再等到请求 API Server 时才失败；代码里给 `Namespace = ""` 的改为不给或给 `null`（ADR-0358）

## v5.0.0-rc.8（2026-11-29）

::: warning 候选版须知
- 这是候选版，安装要带 `--prerelease`
- `IMessageHandler.HandleAsync`、`ICredentialHandler.AuthenticateAsync`、`ITenantResolver.ResolveAsync`、`IInvocationAuthenticationFilter.AuthenticatedAsync` 不再收 `CancellationToken`：实现删掉最后一个参数，令牌改读 `context.CancellationToken`
- 三处改名，查找替换：`IAuthenticationHandler` → `ICredentialHandler`（三个实现改成 `ApiKeyCredentialHandler` / `JwtCredentialHandler` / `OpenIdConnectCredentialHandler`），内核 `AuthorizationResult` → `AuthorizationDecision`，内核插件的 `PermissionGrant` → `PluginPermissions`（`Security.Abstractions` 的 `PermissionGrant` 不变）
- 仓储与工作单元的异步方法返回 `ValueTask`：自写的仓储、工作单元与测试替身把 `Task` 换成 `ValueTask`；把返回值交给 `Task.WhenAll`、`Func<Task>` 形参或要等待多次的调用加 `.AsTask()`
- `BlobSignedUrl`、`BindingValue`、`MiddlewareDescriptor`、`SecurityContext`、`TenantContext`、`PermissionGrant`、`AuthorizationRequirement` 的位置构造、构造重载与解构删除：改用对象初始化器（`new SecurityContext { Principal = p, Tenant = t }`、`new TenantContext { Id = id }`、`new PermissionGrant { Subject = s, Permission = p, TenantId = t }`、`new AuthorizationRequirement { Policy = policy, Resource = resource }`），解构改成读属性
- `SecurityContext.Tenant` 是必填成员：没写 `Tenant` 的 `new SecurityContext { Principal = p }` 编译报 CS9035，新建的无租户上下文补 `Tenant = null`，换主体的写 `Tenant = existing.Tenant` 或改用 `existing with { Principal = p }`
- `JsonText.Check(utf8)` 改成 `JsonText.FindProblem(utf8)`，返回 `Maybe<JsonTextProblem>`：`is { } problem` 改成 `.TryGetValue(out var problem)`，`is null` 改成 `!….HasValue`；`JsonTextProblem` 改成记录类，`IsSyntax` 换成 `Kind`（`!IsSyntax` 即 `Kind == JsonTextProblemKind.DuplicateMember`），位置构造与解构删除
- 对象存储：`BlobStores.RemoveAsync(name, ct)` 改成 `(await RemoveAsync([name], ct))[0]`；`new S3BlobStore(…)` 改为装配特性并向容器注册 `IAmazonS3`，或经 `BlobStores` 按定义建；自写的分片上传 Provider 改实现批量的 `AbortAsync(uploads)`；命名实例超过 64 个的应用配 `XiHan:ObjectStorage:StoreMaxCount`
- 调度：`RunsAsync` → `ListRunsAsync`，`StatusesAsync` → `FindStatusesAsync`，`StatusAsync` → `FindStatusAsync`；自写的 `IJobStore` 六个读取改名为 `List…Async`
- 缓存键长度按 UTF-8 字节计（不超过 512 字节）：`CacheKey.MaxLength` → `MaxBytes`、`GenerationCache<T>.MaxRegionLength` → `MaxRegionBytes`，与它们比较的 `text.Length` 换成 `Encoding.UTF8.GetByteCount(text)`；含非 ASCII 字符的长键按字节重新核对
- `GetOrCreateAsync` 合并同键并发，被合并的调用拿到先到那次的结果：缓存键里带上租户这类区分数据的维度；自写的 `ICache` 用 `InFlightLoadTable` 跟上
- `xihan-deadline` 只认 `2026-11-18T03:25:00Z` 或带 `±HH:MM` 偏移的写法（必须有 `T`、秒与偏移），其余写法读不出、静默当作没有截止时间：自己写这个头的调用方逐个核对，.NET 用 `DeadlineText.Format`
- 下发给插件的绑定按字面比配置键的大小写：写成 `XiHan__Bindings__<绑定名>__value` / `__type`，不要全大写
- 指标 `xihan.invocations`、`xihan.invocation.duration` 多了 `xihan.operation` 维度：按结果取单条序列的看板与告警查询加 `sum`
- 发件箱表里已有死信的部署，升级后健康项 `messaging.outbox.backlog` 降级：重投或删除死信，或调大 `XiHan:Messaging:Outbox:HealthMaxDeadLettered`
- 继承 `MessageBrokerConformance` 或 `MessageStreamConformance` 的测试类实现 `ReadDeadLettersAsync`
- `ISecretStore.GetAsync(names)` 返回与入参同序的 `Result<SecretValue>` 列表，`SecretLookup` 已删除：自写的密钥库改返回类型，读 `lookups[i].Result` 的地方改成 `lookups[i]`
- `MapXiHanHealth()`、`MapXiHanBlobs()` 返回 `IEndpointConventionBuilder`：把别的 `Map*` 链在它们后面的写法拆成两条语句
- 配置里写成空串的键不再当作没写，枚举键不再接受数字写法：启动时报 `ArgumentException` 并带完整配置键，按提示改配置
- 对象键、查询前缀与保存的文件名的长度按 UTF-8 字节计（键与前缀不超过 1024 字节，文件名不超过 255 字节）：`BlobKey.MaxLength` → `MaxBytes`、`BlobUrlRequest.MaxDownloadFileNameLength` → `MaxDownloadFileNameBytes`，与它们比较的 `text.Length` 换成 `Encoding.UTF8.GetByteCount(text)`；含非 ASCII 字符的长键与长文件名按字节重新核对
- S3 的写入与分片上传的发起遇到 AWS SDK 写不出原值的内容类型（`text/plain;` 这类空参数，`text/plain;charset=utf-8` 这类 `;` 两侧空格与 `; ` 不同的，`text/plain;  charset=utf-8` 这类多了连续空格的）返回 `OBJECTSTORAGE_VALIDATION_007`，不发请求：改成 `text/plain; charset=utf-8` 这种写法
- 以空格结尾的内容类型（`text/plain; `、`text/plain; charset=utf-8 `）不再合法，构造 `BlobPutOptions` 或 `BlobUrlRequest.ForUpload` 抛 `ArgumentException`：去掉结尾的空格；文件系统存储里已有的这类内容类型照旧读出，写回之前先去掉结尾的空格
- 宿主代收的上传只把首尾的空格与制表符当空白去掉，只有不换行空格等别的空白的 `Content-Type` 回 400（`OBJECTSTORAGE_VALIDATION_006`），不再存成缺省类型：客户端改发合法的值，或不带这个头
- S3 命名实例的设置里配了代理（`ProxyHost` 等）的，由运营方在配置节写 `XiHan:ObjectStorage:S3:NamedInstancesAllowProxy: true`，否则登记失败（`OBJECTSTORAGE_VALIDATION_003`）
- S3 缺省实例只给 `AccessKey` 或 `SecretKey` 其中一项时启动失败（以前悄悄走默认凭据链）：两项都给，或两项都删
- S3 的 `ServiceUrl`（配置节或命名实例的设置）与绑定 `objectstorage` 的主值带用户信息时，缺省实例启动失败、命名实例登记失败（`OBJECTSTORAGE_VALIDATION_003`）：去掉 `user:pass@`，凭据写进 `AccessKey` / `SecretKey`（绑定写属性 `accessKey` / `secretKey`）
- 消息信封的 `time` 与 binary 模式的 `ce-time` 只认带 `T`、秒与偏移的 RFC 3339 时刻（`2026-01-02T03:04:05Z`、`…+08:00`），空格代替 `T`、没有偏移、没有秒、只有日期、`+0800`、首尾空白、HTTP 日期都是信封不合法：自己写结构化 JSON 或 `ce-time` 的发送方逐个核对
- 信封里重复的成员（含 `data` 内部）、`data` 与 `data_base64` 同时出现、值为对象或数组的扩展属性现在是信封不合法，竞争订阅进死信、广播订阅丢弃：升级前带这类信封的队列先排空
- 读出的 `MessageEnvelope.Time` 一律是 UTC（`Offset` 为零），值为 `null` 的扩展属性读成没有这个扩展：取 `Offset` 的处理器改为按时刻使用，扩展的有无用 `Extension(name)` 判断
- `CloudEventsFormat.Encode` 对带重复成员或孤立代理项的 JSON 数据、字符串属性（含扩展属性）有孤立代理项的信封抛出 `MESSAGING_VALIDATION_002`：发布之前改正数据与属性
- 名为 `id`、`source`、`type`、`time`、`subject`、`data`、`data_base64`、`specversion`、`datacontenttype`、`dataschema` 的扩展属性，构造信封或 `WithExtension` 时就抛 `ArgumentException`：改名（如加 `xihan` 前缀）
- 下发给插件的绑定有属性名不在 `[A-Za-z0-9._-]` 之内（1–253 个字符、不以 `.` 开头）、属性多于 64 个或名与值合计超过 256 KiB 时，这个插件配置失败：把多余的文件挪出绑定目录或改属性名
- 绑定目录里单个文件超过 512 KiB、或一个绑定目录的文件合计超过 1 MiB 时应用启动失败（`KERNEL_HOSTING_005`）：把不属于绑定的文件移出绑定目录
- 插件清单声明的绑定没写 `required`（缺省必需）、部署里又没给或只给了类型时，进程外与 Wasm 插件配置失败，进程内插件加载失败：补上绑定，或在清单写 `"required": false`
- 来源声明的绑定类型与插件清单不同时插件配置或加载失败（以前下发来源的类型）：改正或去掉来源的 `type`
- 特性声明的必需绑定只给了类型，或可选绑定给了内容而 `type` 与清单不同时，应用启动失败（`KERNEL_HOSTING_001`）：补上主值或属性，改正或去掉 `type`；按消息文本匹配的改认 `Feature '<清单 ID>' is not configured: <reason>.`
- 一个绑定目录多于 128 个文件（以 `.` 开头的不计），或绑定根目录下多于 128 个绑定（以 `.` 开头的子目录不计）时应用启动失败（`KERNEL_HOSTING_005`），插件的绑定多于 128 个文件时插件配置或加载失败：挪走不属于绑定的文件与目录，或改正 `SERVICE_BINDING_ROOT`
- 用了 `UseServiceBindingRoot` 又用进程内插件的，把同一个值作 `InProcessPluginHost` 的第三个参数；插件里 `BindingResolver.Resolve(context.Configuration)` 改成 `Resolve(context.Configuration, context.ServiceBindingRoot)`
- 绑定根目录下以 `.` 开头的子目录不再读成绑定：放在这类目录里的绑定改成不以 `.` 开头的名字
- 插件发布的信封 `time` 只认带秒与偏移的 RFC 3339，不合的那一项以 `messaging.envelope.invalid_time` 不发布：插件作者改用 `2026-11-25T03:25:00Z` 或带 `±HH:MM` 偏移的写法
- Wasm 插件写来的消息有非法的 UTF-8 字节序列时，响应按崩溃处理（`PLUGINS_UNEXPECTED_001`）、导入函数的请求以 `PLUGINS_VALIDATION_005` 应答，不再换成 U+FFFD 读入：自己拼消息的插件改写合法的 UTF-8，按 SDK 写的不受影响
- 不经 SDK 手写的进程外与 Wasm 插件，交回的操作应答必须是合法的 JSON 文本（无重复成员、合法 UTF-8、不超过 64 层），否则这次调用是 `PLUGINS_UNEXPECTED_001`：修插件的输出
- 把整个 stderr 当一行 JSON 解析的命令行脚本，调用弃用的操作且失败时会多读到一行提示，取最后一行；按行匹配 `.proto` 里以分号结束的 `rpc` 的脚本要认带花括号的形式（只影响已声明弃用的操作）
- 照抄 `Caching.Remote` 消息目录的远程缓存插件，把 `caching.remote.key_invalid` 改成宿主的新模板（不含空白、控制字符与孤立的代理项、按 UTF-8 编码后不超过 512 字节，10 个区域），否则与宿主的目录冲突（`LOCALIZATION_CONFLICT_001`）（ADR-0274、ADR-0321）
- Nacos 文档里展平后同一个键出现两次（含只差大小写的）整份文档不合法（`CONFIGURATION_VALIDATION_001`）：升级前在 Nacos 里把重复的键删到只剩一个
- cron 表达式只按空格与制表符分段，结尾的换行、夹在中间的不换行空格等不再照收：从配置或文件读表达式的地方先 `Trim()`
- cron 步长不能超过这一段的最大值（秒、分 59，时 23，日 31，月 12，周 7，年 2099）：`*/60` 这类表达式改写成起点本身（`*/n` 改成段的最小值，`a/n`、`a-b/n` 改成 `a`）；`Scheduling.Database` 里已持久化的，先在旧版本上改写
- `JobSchedule.FromCron` 只收 IANA 时区名，`China Standard Time`、`UTC+12` 这类 Windows ID 抛 `ArgumentException`：改用 `Asia/Shanghai`、`Etc/GMT-12`；数据库里已经存了 Windows ID 的行，直接改 `Schedule` 列
- `JobSchedule.Parse` / `TryParse` 只收 `ToString()` 写出的形状（时刻另按 RFC 3339 读）：自己拼计划文本的地方改用工厂方法加 `ToString()`
- `FixedWindowChunkingStrategy` 的窗口与重叠改按 Unicode 码位计，含表情等平面以外字符的文本块边界会变：要按新边界切的旧文档重新摄入
- 工作流表达式里数字的文本只取决于数值：`1.50` 写 `1.5`、`1.5 + 1.5` 写 `3`（模板、拼接、`toString`、`WorkflowValues.AsString`）；要固定小数位数的展示改用 `format(x, n)`
- `now()` 与 `date()` 返回字符串 `2026-01-02T03:04:05.0000000+00:00`，进程内读结果改用 `WorkflowValues.TryConvert<DateTimeOffset>`；`date()` 与比较只认 `YYYY-MM-DD` 或再加 `T` / 空格与 `HH:MM[:SS[.小数]][偏移]`，`01/02/2026`、`Jan 2, 2026`、`12:30` 不再是时间
- 工作流表达式里数组与对象的文本改为成员按名字排序的紧凑 JSON，非 ASCII 字符原样、数字写规范文本：按文本匹配容器的条件照新写法改
- 工作流表达式的成员名与变量名一律区分大小写，不随 `JsonObject` 的选项：靠大小写不敏感取成员的表达式改成准确的名字
- 工作流表达式一次求值（一次渲染的全部占位合计）的工作量上限是 16777216，超过是 `WORKFLOW_VALIDATION_003`（`workflow.expression.budget_exceeded`）：整个渲染几十万个值的变量、在很大的数组里 `contains`、比两个很大的容器，这类写法改在活动里处理
- 工作流表达式读数字按它的写法的长度计入工作量，反复读几十万位以上数字的表达式可能以 `budget_exceeded` 失败：这类数据改在活动里处理
- 工作流表达式的 `len` 读字符串按长度计入工作量，一次求值里对百万码元的字符串求十几次、对四百万码元的求四次就以 `budget_exceeded` 失败：这类数据改在活动里处理，或只取需要的部分
- 工作流表达式的 `upper('ı')` 是 `I`、`lower('İ')` 是 `i`（与关键字的折叠同一份 Unicode 简单大小写映射）：要保留这两个字符原样的在流程之外处理
- 列表查询关键字的折叠改成逐个码位的 Unicode 简单小写映射（`İ` 折成 `i`，平面以外的字母同样折叠）：`Workflow.Database` 的应用升级之后为平台与每个租户调用一次 `DatabaseWorkflowBackfill.RunAsync` 重新算出已有行的查询列，`Busy` 不为零时再跑一次
- `Delay.Until`、`UserTask.DueAt` 与 `WorkflowValues.TryConvert<DateTimeOffset>` / `<DateTime>` 只认表达式的时间文法，`12:30`、`01/02/2026`、`Jan 2, 2026` 不再被接受：写成 `2026-01-02T12:30` 这类完整的时刻；读出的时刻是 UTC，任务视图的 `DueAt` 不再保留属性里写的偏移
- `Security.InMemory` 的 API Key 不能有孤立的代理项，有这种 key 的配置装载时报 `ArgumentException`：换成合法的 key
- JWT 的 `Secret` 与 `XiHan:ObjectStorage:SignedUrls:Secret` 按严格的 UTF-8 计长与编码，有孤立代理项的密钥启动时报 `ArgumentException`：换成合法的密钥
- `BlobKey`、`BlobQuery.Prefix`、`BlobUrlRequest.ForDownload` 的文件名、`BlobMultipartUpload` 的上传标识与 `CacheKey` 不再收孤立的代理项（构造抛 `ArgumentException`，`IsValid*` 为假）：从用户输入拼键的代码先用 `IsValid` 判断；以前经 S3、Redis 或远程缓存写下的这类键实际存成了 U+FFFD，改用 U+FFFD 的键读写
- 幂等键或主体 ID 含孤立的代理项时，幂等调用返回 `CACHING_VALIDATION_001`、不执行处理器：客户端改发合法的幂等键
- S3 条件写入探测的发起拿到缺上传标识的应答时，重试从 `HealthProbeIntervalSeconds` 起加倍、最长 1 小时，其间写入不就地探测；累计 10 次后不再探测、缺省实例健康项 Failed，修好服务后要重启：给 `HealthBucket` 配放弃未完成分片上传的生命周期规则
- CloudEvents Webhook 以 binary（缺省）发布时，信封的字符串属性有孤立的代理项即抛出 `MESSAGING_VALIDATION_002`、不发请求，`CloudEventsHttpBinding.EncodeHeaderValue` 遇孤立的代理项抛 `ArgumentException`：发布之前改正属性
- 操作的响应里有孤立的代理项时，经 HTTP、gRPC、MCP、命令行、AI 工具与插件回调的调用以 `KERNEL_UNEXPECTED_001` 失败、没有载荷（HTTP 500），不再写成 U+FFFD 照常成功：修处理器，别让响应里出现孤立的代理项；类型化入口不变
- 扩展数据与属性同名、字典键按命名策略撞名、转换器或原样嵌入的文本里有重复成员、放宽 `MaxDepth` 写出超过 64 层的响应，以前照常成功，现在以 `KERNEL_UNEXPECTED_001`（HTTP 500）失败：改正响应类型或嵌入的文本（ADR-0319）
- 转换器以 `WriteRawValue` 原样写出、或预先编码成 `JsonEncodedText` 的 `�` 转义，经 XGI 入口写出时同样算写不出：原样写的文本里不要带这个转义（ADR-0318）
- `McpStdioTransport.RunAsync` 的输入由 `TextReader` 改为 stdin 的字节流 `Stream`：传 `Console.In` 的改传 `Console.OpenStandardInput()`，传 `StringReader` 的改传 `new MemoryStream(Encoding.UTF8.GetBytes(text))`，流由调用方释放（ADR-0320）
- 直接调 `OperationDescriptor.EncodeResponse` 的代码改接 `ArgumentException`：超过写出深度时原来的 `JsonException` 在 `InnerException` 里（ADR-0320）
- `ResultJson.Write` / `WriteMaybe` / `WriteError` 遇到孤立的代理项、超过 64 层（从结果的根算起）、重复成员或超过序列化上下文的深度上限时抛 `ArgumentException`，以前写成 U+FFFD 或照写对方读不进的文本：写出之前改正结果（ADR-0320）
- 已登记 Baggage 键的值有孤立的代理项时进上下文被丢弃、`WithBaggage` 抛出，`HttpInvocation.FormatBaggage` 遇到这样的值抛 `ArgumentException`：从外部输入拼值之前先用 `UnicodeText.HasLoneSurrogate` 判断（ADR-0321）
- `ResourceName` 的 ID 段、`AddAuditDetail` 的键有孤立的代理项时抛 `ArgumentException`（ADR-0321）
- 工作流的关联 ID（启动、信号、实例查询）有孤立的代理项时返回 `WORKFLOW_VALIDATION_002`（ADR-0321）
- 知识库的文档 ID 有孤立的代理项时，摄入与删除返回 `AI_VALIDATION_001`，`RetrievalFilter` 构造时抛出（ADR-0321）
- 运行时登记的作业与触发器的说明或数据有孤立的代理项时返回 `SCHEDULING_VALIDATION_001`：改正定义（ADR-0321）
- 下发给插件的绑定的主值或属性值有孤立的代理项时，插件配置失败：改正绑定（ADR-0321）
- 以下配置有孤立的代理项时启动失败，去掉即可：Redis 缓存与 Redis 消息的 `KeyPrefix`、`XiHan:Messaging:DeadLetterSuffix`、Kafka 的 `TopicPrefix` 与 `ConsumerGroup`、RabbitMQ 的 `QueuePrefix` 与 `Exchange`、远程配置的命名空间、Nacos 的 `Group` 与 `Tenant`（ADR-0321）
- 自定义元数据的值有孤立的代理项时构造 `BlobPutOptions` 抛 `ArgumentException`（以前文件系统存储收下、读回 U+FFFD）：写入之前先清理这类值（ADR-0322）
- CloudEvents 入站 binary 的 `ce-*` 头值按百分号解码严格读，不合法的 UTF-8 序列（`%ED%A0%80`、结尾的 `%C3`）、`%` 后不是两位十六进制数字、空的 `ce-dataschema` 头都回 400 `MESSAGING_VALIDATION_002`：发送方改正头值（`%` 写成 `%25`），不带空头（ADR-0323）
- CloudEvents 入站 binary 声明为 JSON 的数据（含没有 `Content-Type` 的）有重复成员、超过 63 层、不是 JSON 或字符串不是合法的 Unicode 时回 400 `MESSAGING_VALIDATION_002`：发送方发合法的 JSON，或给出不是 JSON 的 `Content-Type`（ADR-0323）
- `CloudEventsHttpBinding.DecodeHeaderValue` 返回 `Maybe<string>`：改用 `.TryGetValue(out var value)`，没有值即这个头读不出（ADR-0323）
- 定义目录的 `UpdateAsync`、`PublishAsync`、`DisableAsync`、`ArchiveAsync`、`DeleteAsync` 改写已有定义时取定义 ID 的锁、持有到调用结束：同时改同一份定义的调用，后到的那一项等 `XiHan:Workflow:LockTimeoutSeconds` 后以 `WORKFLOW_TIMEOUT_001` 失败，按等锁超时处理或重试（ADR-0326）
- `Plugins.Conformance` 的 `SampleRequests` 有孤立的代理项时用例以 `InvalidOperationException` 失败，以前照发 U+FFFD：改正样例（ADR-0327）
- `DataSourceRegistry.DisposeAsync` 等进行中的后台探测结束才释放数据源并返回：Provider 的探测不响应取消时，释放随之变慢（ADR-0327）
- `ResourceName` 的 ID 段有控制字符（U+0000–U+001F、U+007F–U+009F）时构造抛 `ArgumentException`、`TryParse` 为假：从外部输入拼 ID 段的代码先去掉或编码这些字符（ADR-0330）
- `mcp` 命令的 stdin 一行超过 4 MiB 时答复解析错误（-32700）、这一行不执行：要收更长的消息，配大 `XiHan:Protocols:Mcp:MaxStdioLineBytes`（ADR-0331）
- MCP 消息里任何一层的重复成员、`arguments` 里的孤立代理项或重复成员答复解析错误（-32700，HTTP 400），以前取最后一个照常执行或成为 `isError` 结果：客户端发合法的 JSON（ADR-0331）
- CloudEvents Webhook 以 binary（缺省）发布时，头值里的空格与双引号写成 `%20` / `%22`：不按 CloudEvents 解码头值的接收方改成解码（ADR-0332）
- CloudEvents 入站 binary 先解开双引号括起的头值，引号不配对、引号里有控制字符或反斜杠在末尾的头值回 400 `MESSAGING_VALIDATION_002`：发送方改正头值（ADR-0332）
- binary 的空 `ce-subject` / `ce-time` 头与 structured / batch 的 `"subject": ""` 回 400 `MESSAGING_VALIDATION_002`：发送方不带空头，没有 `subject` 就省略（ADR-0332）
- `MessageEnvelope { Subject = "" }` 抛 `ArgumentException`：领域事件的 `subject` 选择器改为返回 `null`（ADR-0332）
- 升级前写进发件箱的 `"subject": ""` 行升级后直接进死信（`LastError` 是 `MESSAGING_VALIDATION_002`，原因带 `The subject must not be empty.`）：先在旧版本上改掉产生空 `subject` 的代码，等 `OutboxMessage` 里这类未投递的行投递完再升级；来不及的按[领域事件与发件箱](/messaging/domain-events#升级前写进的空-subject)的语句删掉 `Payload` 里顶层的 `,"subject":""`，再用 `OutboxDeadLetters.RedriveManyAsync` 重投（ADR-0332）
- RabbitMQ、Kafka、Redis 里升级前写进的 `"subject": ""` 消息升级后读不出（消息体是结构化 JSON，没有单独的 `subject` 头）：竞争订阅原样转进死信（队列、主题或流名加 `DeadLetterSuffix`，缺省 `.dlq`），广播订阅确认丢弃；升级前先把这类消息消费完，已进死信的照发件箱的做法删掉这一成员后自行重新发布（ADR-0332）
- 别的客户端以 UTF-8 以外的字符集写进 RFC 2047 encoded-word 的 S3 元数据，经 S3 Provider 读取与 `Head` 返回 `OBJECTSTORAGE_UNAVAILABLE_001`（列举与删除不受影响）：把这类对象的元数据改用 UTF-8 重写（ADR-0333）
- S3 整读的流没读到末尾就释放时不再抛 `FrameworkException`、只记 Warning：要拿到「内容对不上 `ETag`」的报告就读到读返回 0（`ReadToEnd`、`CopyTo`）（ADR-0333）
- 上下文的幂等键有孤立的代理项时，调用进程外与 Wasm 插件、投递给插件与经过 Wasm 中间件以 `PLUGINS_UNEXPECTED_001` 结束，以前 gRPC 写成 U+FFFD 照常调用：拼幂等键的代码先用 `UnicodeText.HasLoneSurrogate` 判断（ADR-0334）
- 工作流启动与实例查询的发起人有孤立的代理项时返回 `WORKFLOW_VALIDATION_002`（`workflow.instance.starter_invalid`）：从外部输入拼发起人的先用 `UnicodeText.HasLoneSurrogate` 判断（ADR-0334）
- `XiHan:Workflow:Database:HolderId`、`XiHan:Observability:OpenTelemetry:ServiceName` 有孤立的代理项时启动失败，`SetAuditAction` 的动作有控制字符或孤立的代理项时抛 `ArgumentException`：去掉这些字符（ADR-0334）
- 代码登记的作业说明或数据有孤立的代理项、触发器名重复时 `AddJob` 抛 `ArgumentException`，触发器引用的日历没登记时调度特性启动失败：按消息里的作业名改定义，或补 `AddJobCalendar`（ADR-0335）
- Wasm 插件启动阶段失败后按退避重建实例，退避期间的调用是 `PLUGINS_UNAVAILABLE_001`，以前是下一次调用按需再试：改正配置之后等下一次退避结束即恢复，不靠调用带起来（ADR-0337）
- 按 `xihan.outcome` 算成功率的看板与告警，会把写不出响应的 XGI 调用（gRPC、MCP、命令行 `invoke`、AI 工具、插件回调）算作失败；这类调用的 Span 与耗时包括编码响应（ADR-0341）
- S3 的写入与分片上传的发起遇到整个是 RFC 2047 encoded-word 形状的 ASCII 元数据值（如 `=?UTF-8?B?5Lit?=`）时返回 `OBJECTSTORAGE_VALIDATION_009`（参数 `name`），不发请求：把这类值先解开再写，或换一个值；文件系统存储不受影响（ADR-0343）
- Wasm 插件写来的消息有重复成员或嵌套超过 64 层时按读不出的消息处理，应答是 `PLUGINS_UNEXPECTED_001` 并重建实例，回调与发布以 `PLUGINS_VALIDATION_005` 应答，以前后一个覆盖前一个、照常读入：自己拼消息的插件改正输出（ADR-0345）
- `XiHan:Scheduling:NodeId` 与 `XiHan:Scheduling:Kubernetes:Holder` 有孤立的代理项时启动失败（以前节点 ID 照收，数据库实现上作业一次也不运行；Kubernetes 的持有者写成 U+FFFD）：去掉这些字符（ADR-0348）
- 应用自己的宿主服务（含 `BackgroundService`）改在特性就绪之后启动、特性停止之前停止：`StartAsync` 里有特性启动时要用的准备工作的，改成登记在 `AddXiHan` 之前的 `IHostedLifecycleService.StartingAsync`，或做成特性（ADR-0353）
:::

### 版本与兼容

- **调整** 框架钉在规范 `v1.0.0-rc.4` 上
- **调整** 收调用上下文的四个处理器契约不再另收 `CancellationToken`：`IMessageHandler.HandleAsync`、`ICredentialHandler.AuthenticateAsync`、`ITenantResolver.ResolveAsync`、`IInvocationAuthenticationFilter.AuthenticatedAsync` 删掉最后一个参数，取消与截止时间只看 `context.CancellationToken`（ADR-0263）

### 内核与原语

- **新增** `ConfigurationValues`：从配置逐键读秒数、整数、布尔与枚举，写了却不合法时抛带完整配置键的 `ArgumentException`；框架各包的选项类都改用它（ADR-0255）
- **调整** 配置里的整数接受两侧空白与前导 `+`；秒数写成 `Infinity`、`NaN` 或超出 `TimeSpan` 范围时报带配置键的错误，以前是不带配置键的 `OverflowException`（ADR-0255）
- **修复** 操作 ID 结尾带换行的操作在编译时报 XHG003，以前到启动才失败（ADR-0254）
- **调整** `BindingValue`、`MiddlewareDescriptor` 改为 `required` 初始化成员，位置构造与解构删除（ADR-0267）
- **新增** `DeadlineText`：截止时间文本的解析与写出，HTTP 的 `xihan-deadline` 与插件协议共用（ADR-0278）
- **调整** 清单 `activation` 的 `onEvent:` 模式可以带下划线，文法收成 `ActivationEvent.IsValid`（ADR-0276、ADR-0278）
- **新增** `FeatureContext.ServiceBindingRoot`：应用指定的 Service Binding 根目录，装配之后还要解析绑定的特性用它（ADR-0268）
- **新增** `TimestampText`：RFC 3339 时间戳文本的解析，截止时间的文本与消息信封的 `time` 共用（ADR-0283）
- **新增** 内核的 `JsonText`（`FindProblem`）、`JsonTextProblem` 与 `JsonTextProblemKind` 公开（Stable）：读取 JSON 文本的共同检查，操作载荷、清单与消息信封共用，问题带种类（语法、嵌套过深、非法 UTF-8、孤立代理项、重复成员）（ADR-0283、ADR-0291）
- **新增** 绑定目录的文件大小上限 `BindingResolver.MaxFileBytes`（512 KiB）与 `MaxBindingBytes`（1 MiB）：读到上限即停，超限以 `KERNEL_HOSTING_005`（`KernelErrors.BindingTooLarge`）启动失败（ADR-0292）
- **新增** `BindingRules`（`Kernel.Hosting`，Preview）：插件宿主共用的绑定核对（ADR-0292、ADR-0311）
- **调整** 装配特性时的绑定核对改用 `BindingRules`，与插件宿主同一套规则：只给了类型的必需绑定算没给，可选绑定也核对类型，`KERNEL_HOSTING_001` 的消息改为 `Feature '<清单 ID>' is not configured: <reason>.`（ADR-0301）
- **新增** 绑定目录的条目数上限 `BindingResolver.MaxBindingFiles`（一个绑定 128 个文件）与 `MaxBindings`（根目录下 128 个绑定）：先数后读，超限以 `KERNEL_HOSTING_005` 启动失败（ADR-0301）
- **新增** `PluginContext.ServiceBindingRoot`：宿主解析绑定所用的根目录，进程内插件读绑定时交给 `BindingResolver.Resolve`（ADR-0301）
- **新增** `UnreadableDeadlineLog`（Preview）：调用方给的截止时间读不出时的限频告警，内核登记为单例，自写载体读不出截止时间时经它报告（ADR-0279）
- **调整** `BindingValue.ToString()` 的 `Properties` 只列属性名，属性值不打印（ADR-0285）
- **调整** 绑定根目录下以 `.` 开头的子目录不是绑定，解析全部与点名都不读、不计入 128 个；Kubernetes 把 projected volume 直接挂到根目录时的 `..data` 与带时间戳的目录不再出现在解析结果里（ADR-0311）
- **调整** XGI 入口把响应写成载荷时，字符串（成员名、值、字典的键）有孤立的代理项即写不出，以 `KERNEL_UNEXPECTED_001` 结束、没有载荷，不再写成 U+FFFD；类型化入口不经 JSON，不受影响（ADR-0318）
- **调整** XGI 入口写出的响应文本过 JSON 文本的共同检查，嵌套超过 64 层（从响应的根算起）或任何一层有重复成员即以 `KERNEL_UNEXPECTED_001` 结束；序列化上下文放宽 `MaxDepth` 也只写到 64 层（ADR-0319）
- **修复** 64 层、最里层有值的响应经 XGI 入口照常写出，以前写不出、请求却读得进同样层数的文本（ADR-0319）
- **优化** `JsonText.FindProblem` 少分配（约 1 MB 的文本由 5.1 MB 降到 1.1 MB），结果不变
- **调整** `OperationDescriptor.EncodeResponse` 写不出只抛 `ArgumentException`，超过写出深度时 System.Text.Json 的 `JsonException` 放进 `InnerException`；经 XGI 入口的结果不变（ADR-0320）
- **调整** `ResultJson.Write` / `WriteMaybe` / `WriteError` 写出严格：字符串有孤立的代理项、整段文本没过 JSON 文本的共同检查（64 层从结果的根算起、重复成员）时抛 `ArgumentException`，不再写成 U+FFFD（ADR-0320）
- **修复** 带 Schema 的操作经类型化入口调用、请求里有孤立的代理项时以 `KERNEL_VALIDATION_001`（`reason` 为 `$`）结束，不再校验换成 U+FFFD 的请求；没有 Schema 的类型化调用不再把请求编成 JSON（ADR-0320）
- **新增** 原语 `UnicodeText.HasLoneSurrogate`（Stable）：孤立代理项的判定，标识、Baggage 的值与运营方配置的前缀后缀都用它（ADR-0321）
- **调整** `BaggageKeys.IsAcceptableValue` 拒收孤立的代理项，已登记键的这类值进上下文时丢弃（幂等键照留），`WithBaggage` 抛出；`HttpInvocation.FormatBaggage` 遇到这样的值抛 `ArgumentException`，不再写成 `%EF%BF%BD`（ADR-0321）
- **修复** 只差在孤立代理项上的 Baggage 值、资源名、审计细节的键、关联 ID、文档 ID、插件绑定值、作业定义与配置的前缀后缀，不再在下游撞成同一个（ADR-0321）
- **修复** 带 Schema 的类型化调用，请求里的浮点是 NaN 或无穷、或超过序列化上下文的深度上限时返回 `KERNEL_VALIDATION_001`（`reason` 为 `$`），不再是 `KERNEL_UNEXPECTED_001`；64 层、最里层有值的请求照常执行（ADR-0329）
- **修复** 序列化上下文走源生成快速路径时，64 层、最里层是可空值的响应照常写出；更深的 `EncodeResponse` 只抛 `ArgumentException`，不再抛 `InvalidOperationException`（ADR-0329）
- **新增** XGI 入口写不出响应时记一条 Error 日志（类别 `OperationInvoker`，带操作 ID、Trace ID 与错误码，不带响应内容）（ADR-0329）
- **调整** 内核的清单读取不再经源生成反序列化，内核程序集小约 43 KB，读出的清单不变（ADR-0329）
- **修复** 只生成快速路径（`GenerationMode = Serialization`）的序列化上下文用作响应或带 Schema 的请求时恢复能写，不用再去掉这个设置；64 层、最里层是可空值或更深的仍写不出（ADR-0342）
- **优化** 响应与带 Schema 的请求先走源生成快速路径写出，只在 64 层、最里层是可空值或更深时按元数据再写一遍，写出的字节与写不出时的异常不变，正常的响应少分配（基准里每次少 312 B，ADR-0342）
- **调整** 内核在宿主的 `StartingAsync` 里执行启动核对并启动特性、`StoppedAsync` 里停止：应用的宿主服务可以直接写成 `BackgroundService`，开始时特性已就绪，启动核对不过时不会开始（ADR-0353）

### 宿主、协议与插件

- **调整** `MapXiHanHealth()` 与 `MapXiHanBlobs()` 返回约定构建器，可以给探针与对象端点加 `RequireHost`、限流豁免等端点约定（ADR-0256）
- **新增** `HttpInvocation.ReadBodyAsync` 限长读取请求体，HTTP、MCP 与 CloudEvents 入口共用（ADR-0254）
- **修复** MCP 与 CloudEvents 入口的请求体超过服务器自己的上限时答复各自的错误，以前是不带错误体的 413（ADR-0254）
- **调整** `McpStdioTransport.RunAsync` 改收 stdin 的字节流 `Stream`，按 LF、CR 或 CR LF 分行、逐行严格解码成 UTF-8，与控制台代码页无关；命令行工具的 `mcp` 命令不再按 BOM 改用别的编码（ADR-0254、ADR-0320）
- **修复** `XiHan:Protocols:Http:MaxRequestBodyBytes` 写成 `0` 时的报错带上配置键（ADR-0254）
- **修复** Wasm 宿主拒收不是 Wasm 插件的清单时文案不再说「不是进程外插件」，消息键改为 `plugins.module.not_wasm`（ADR-0254）
- **修复** 运行期加载或卸载插件时，正在进行的事件投递与健康检查不再抛出「集合已修改」；投递途中被卸载的插件跳过，不再投给正在停止的插件（ADR-0260）
- **调整** `xihan-deadline` 只认一种写法（HTTP、gRPC 元数据、MCP 的 Streamable HTTP 与认证方案 `XiHan` 同时生效）：必须有 `T`、秒与 `Z` 或 `±HH:MM` 偏移，空格代替 `T`、没有偏移、没有秒、只有日期、`+0800`、首尾空白、HTTP 日期都读不出；读不出当作没有这个头、不报错，`grpc-timeout` 照常生效（ADR-0276、ADR-0278）
- **调整** `xihan-deadline` 比 100 纳秒细的小数截断、不再四舍五入，`9999-12-31T23:59:59.999999999Z` 不再因进位溢出读不出（ADR-0278）
- **新增** OpenAPI 给 `Stability.Deprecated` 的操作写标准的 `deprecated: true`（ADR-0273）
- **调整** 内核插件的 `PermissionGrant` 改名 `PluginPermissions`，`Security.Abstractions` 的 `PermissionGrant` 不变（ADR-0264）
- **修复** 只经 Service Binding 目录给出的绑定现在能下发给进程外与 Wasm 插件（清单声明且授予 `binding:<绑定名>`）；每次配置插件时重新解析，重启与运行期加载的插件拿到那一刻的值（ADR-0268）
- **调整** 下发给插件的绑定里，配置来源的绑定名与 `type` / `value` 子键按字面比：绑定名大小写不同的（`XiHan:Bindings:Db`）不下发，子键大小写写错的（`XiHan:Bindings:db:VALUE`）只是一个属性、主值为空；`type` 写成空串时取清单声明的类型（ADR-0268、ADR-0285）
- **新增** `OutOfProcessPluginHost`、`WasmPluginHost` 的构造新增可选参数 `serviceBindingRoot`（ADR-0268）
- **修复** 只挂属性文件、没有 `uri` 的绑定现在能下发给进程外与 Wasm 插件：绑定连同全部属性随 `Configure` 下发，主值为空；带主值的绑定里另放的凭据属性也一并到达（ADR-0285）
- **调整** 下发给插件的绑定的属性名须是 1–253 个 ASCII 字母、数字、`.`、`_`、`-` 且不以 `.` 开头，一个绑定最多 64 个属性、名与值合计不超过 256 KiB，不合时这个插件配置失败、不少发不截断；宿主进程里的特性不受影响（ADR-0285）
- **新增** `xihan-deadline`、`grpc-timeout` 与插件回调的 `deadline` 不为空而读不出时记一条 Warning（类别 `XiHan.Framework.Kernel.Diagnostics.UnreadableDeadlineLog`）：不带原值，请求头与插件回调各 1 分钟最多一条并带被压掉的条数；调用结果不变（ADR-0279）
- **新增** `/operations.proto` 里弃用操作的 `rpc` 带 `option deprecated = true;`，重新生成的客户端会给对应方法加弃用标记（ADR-0280）
- **新增** 命令行调用弃用的操作时 stderr 多一行本地化提示（`hosting.commandline.operation_deprecated`），stdout 与退出码不变；`<resource> <verb> --help` 指向弃用的操作时帮助末尾多一句（ADR-0280）
- **调整** 插件宿主在下发或加载之前按清单核对绑定：必需的绑定没有内容、来源声明的类型与清单不同即配置或加载失败，下发的 `type` 总是清单的；进程内宿主也核对（ADR-0292）
- **调整** 进程外与 Wasm 插件的 `Configure` 请求按 protobuf 编码超过 2 MiB 时配置失败，`reason` 写明是整个请求，不再失败在传输层（ADR-0292）
- **调整** 插件发布的信封 `time` 与消息信封同一条文法，读不出的那一项是 `messaging.envelope.invalid_time`（参数 `time` 是原文），以前没有偏移的按 UTC 读（ADR-0293）
- **新增** `InProcessPluginHost` 构造的可选参数 `serviceBindingRoot`：加载前按它解析绑定，插件经 `PluginContext.ServiceBindingRoot` 拿到同一个值，不给时取环境变量（ADR-0301）
- **调整** 插件的绑定目录多于 128 个文件时配置失败，`reason` 为 `binding '<绑定名>' has more than 128 files`（ADR-0301）
- **修复** 插件写来的错误细节里有孤立代理项时当作没有细节，不再换成 U+FFFD（ADR-0301）
- **修复** 宿主写给插件的错误细节有孤立的代理项或没过 JSON 文本检查时不带细节，其余照写，不再写成 U+FFFD（ADR-0320）
- **新增** 规范的 `plugin` 档新增向量 `plugin/sdk-envelope-times.json`（SDK 按四种时间类型精度读写信封 `time` 的期望值），`plugin/envelope-times.json` 也进 `plugin` 档；框架不认领 `plugin` 档，行为不变（ADR-0310）
- **调整** Wasm 宿主按严格的 UTF-8 解码客体写来的消息：有非法字节序列的响应按崩溃处理，导入函数的请求以 `PLUGINS_VALIDATION_005` 应答，不再换成 U+FFFD（ADR-0312）
- **调整** `invoke --json` 的文本有孤立代理项时是用法错误（退出码 64），不再换成 U+FFFD 照常调用（ADR-0312）
- **修复** `mcp` 命令 stdin 的一行里有非法的 UTF-8（含编码成 UTF-8 的代理项）时答复解析错误（-32700）、接着读下一行，不再换成 U+FFFD 执行（ADR-0312、ADR-0320）
- **修复** `xihan setup` 要合并的配置不是合法的 UTF-8 时报 `CLI_VALIDATION_006`、一个文件都不写，不再换成 U+FFFD 后改写用户文件（ADR-0312）
- **调整** 进程外与 Wasm 插件交回的操作应答载荷不为空时先过 JSON 文本的共同检查，没过时这次调用是 `PLUGINS_UNEXPECTED_001`（`reason` 带路径），不再原样交给调用方；不按崩溃处理（ADR-0315）
- **调整** `invoke` 的字段选项名字或值有孤立代理项时是用法错误（退出码 64），不再写成 U+FFFD 照常调用（ADR-0315）
- **调整** 插件配置节的键或值有孤立代理项时插件配置失败，不再写成 U+FFFD 下发（ADR-0315）
- **调整** CloudEvents Webhook 的 binary 模式写任何头之前核对字符串属性，有孤立的代理项即抛出 `MESSAGING_VALIDATION_002`（消息带属性名），与 structured 相同；`EncodeHeaderValue` 遇孤立的代理项抛 `ArgumentException`，不再编成 `%EF%BF%BD`（ADR-0318）
- **调整** `invoke` 的字段选项有孤立代理项时，用法错误的文案换成说字段选项的一句，新增消息键 `hosting.commandline.invoke_field_invalid`（`CommandLineMessages.InvokeFieldInvalid`），错误码与退出码不变（ADR-0318）
- **调整** 下发给插件的绑定的主值或属性值有孤立的代理项时插件配置失败，`reason` 为 `binding '<绑定名>' has a lone surrogate and cannot be encoded as UTF-8`，不再写成 U+FFFD 下发（ADR-0321）
- **调整** CloudEvents 入站 binary 的头值按百分号解码严格读，读不出是 400 `MESSAGING_VALIDATION_002`（新消息键 `protocols.cloudevents.header_invalid`）；空的 `ce-dataschema` 头不合法；声明为 JSON 的数据照 structured 读同一个事件核对（ADR-0323）
- **调整** `CloudEventsHttpBinding.DecodeHeaderValue` 返回 `Maybe<string>`，读不出时无值（ADR-0323）
- **调整** CloudEvents Webhook 以 binary（缺省）发布时，structured 写不出的 JSON 数据在发出之前抛 `MESSAGING_VALIDATION_002`，与 structured 相同（ADR-0323）
- **修复** 命令行没有发起调用就返回的失败（用法错误、未暴露的操作、未知命令、`mcp` 的会话选项）的 stderr `detail` 也按 `--locale` 翻译，以前总是默认区域；新增 `CommandLineFailure.WriteAsync(CommandContext, Error, int?)`（ADR-0325）
- **调整** 进程外插件回调的会话令牌按 SHA-256 查找，再常数时间比较（ADR-0325）
- **新增** `McpProtocolOptions.MaxStdioLineBytes`（`XiHan:Protocols:Mcp:MaxStdioLineBytes`，缺省 4 MiB）：stdio 一行的字节上限，超过的一行读到行尾丢弃、答复解析错误、会话继续（ADR-0331）
- **调整** MCP 两种传输的每条消息先过 JSON 文本的共同检查，重复成员、孤立代理项、非法 UTF-8 都答复解析错误（-32700，HTTP 400），不执行 tool（ADR-0331）
- **修复** MCP Streamable HTTP 正文字符串里的非法 UTF-8、`method` / `id` 里的孤立代理项由 500 改为 400 解析错误；stdio 不再因此结束会话（ADR-0331）
- **修复** `McpStdioTransport.RunAsync` 每读一块之前核对取消，读一行的中途取消即抛 `OperationCanceledException`（ADR-0331）
- **调整** CloudEvents binary 的头值照 HTTP 绑定 1.0.2 编解码：出站编码空格与双引号，入站先解开双引号括起的部分再做一轮百分号解码，坏的双引号字符串是 `header_invalid`（ADR-0332）
- **调整** CloudEvents 入站的空 `ce-subject` 头与 `"subject": ""`、空 `ce-time` 头是信封不合法（ADR-0332）
- **调整** 宿主写给插件的元数据里已登记 Baggage 的值有孤立的代理项时，这一次调用、投递或 Wasm 中间件钩子不交给插件，以 `PLUGINS_UNEXPECTED_001` 结束，插件照常服务（ADR-0334）
- **调整** Wasm 插件启动阶段失败（组装 `Configure` 请求、`xihan_configure`、`xihan_start`）后按退避重建实例、计入重启次数，退避期间的调用是 `PLUGINS_UNAVAILABLE_001`，与进程外插件一致（ADR-0337）
- **修复** 宿主写给 Wasm 插件的错误文案有孤立代理项时换成 U+FFFD 照写，回调的插件不再陷阱，中间件 `after` 阶段的调用不再以 `KERNEL_UNEXPECTED_001` 结束（ADR-0339）
- **调整** Wasm 宿主读客体写来的每条消息整条过 JSON 文本的共同检查（孤立代理项的转义、任何一层的重复成员、64 层，未知字段里的也算），没过与有非法 UTF-8 的消息同一处置（ADR-0345）
- **新增** 规范的 `plugin` 档新增向量 `plugin/error-text-writing.json`（写进插件协议的 `Error` 文案按最大子部分换成 U+FFFD，UTF-16、码点、字节三组输入），.NET 回放，行为不变（ADR-0346）
- **调整** 规范写明 SDK 回调宿主之前核对写进元数据的 Baggage，有孤立的代理项即本地以 `PLUGINS_UNEXPECTED_001` 结束、不发请求，`reason` 与宿主一侧相同；.NET 宿主不变，各语言 SDK 跟进（ADR-0347）

### 配置

- **调整** `ISecretStore.GetAsync(names)` 返回同序、等长的 `Result<SecretValue>` 列表，删除 `SecretLookup`（ADR-0257）
- **调整** Nacos 文档展平后重复的键（含只差大小写的）与空的键是文档不合法（`CONFIGURATION_VALIDATION_001`），不再悄悄取最后一个（ADR-0286）
- **修复** Nacos 文档里落单的代理项转义与空的键返回 `CONFIGURATION_VALIDATION_001`，不再以异常漏出、被记成远端不可达；properties 键为空的原因不再带出配置的值（ADR-0286）
- **调整** 远程配置的命名空间有孤立的代理项时 `RemoteConfigurationOptions` 构造抛出，Nacos 的 `Group` 与 `Tenant` 有孤立的代理项时启动失败（ADR-0321）

### 安全

- **调整** `IAuthenticationHandler` 改名 `ICredentialHandler`，三个实现改名 `ApiKeyCredentialHandler` / `JwtCredentialHandler` / `OpenIdConnectCredentialHandler`（ADR-0264）
- **调整** 内核 `AuthorizationResult` 改名 `AuthorizationDecision`（ADR-0264）
- **调整** `SecurityContext`、`TenantContext`、`PermissionGrant`、`AuthorizationRequirement` 改为初始化成员（`Principal`、`Id`、`Subject` 与 `Permission`、`Policy` 标 `required`），位置构造、构造重载与解构删除；原先只读的成员可以经 `with` 换，校验异常的 `ParamName` 变成 `value`（ADR-0288）
- **调整** `SecurityContext.Tenant` 是必填成员，可为 `null`（ADR-0290）
- **修复** `Security.WebAuthn` 的 `WebAuthnAttestationResponse.Transports` 与 `WebAuthnAssertionResponse.UserHandle` 的构造参数缺省为 `null`，严格绑定也接受省略它们的 JSON（ADR-0289）
- **修复** `Security.InMemory` 按严格的 UTF-8 字节比较 API Key，两个只差在孤立代理项上的 key 不再被当成同一个
- **修复** JWT 的 `Secret` 按严格的 UTF-8 计长与编码，几个孤立代理项不再换成 U+FFFD 凑够 32 字节
- **调整** `ResourceName` 的 ID 段拒收孤立的代理项（构造抛出、`TryParse` 为假），规范新增向量 `security/resource-names.json`（ADR-0321）
- **调整** `ResourceName` 的 ID 段拒收控制字符（U+0000–U+001F 与 U+007F–U+009F），构造抛出、`TryParse` 为假，规范向量补用例（ADR-0330）
- **调整** `SetAuditAction` 的动作有控制字符或孤立的代理项时抛 `ArgumentException`（ADR-0334）

### 持久化与消息

- **新增** `UnitOfWorkScope.RunAsync`：管道之外（单例存储、后台循环、健康探针）在新作用域里开工作单元，成功提交、失败或抛出回滚；带 `fault` 的重载把异常映射成自己的错误，带 `prepare` 的重载在取工作单元之前绑定租户分片（ADR-0259）
- **修复** 数据库断开时回滚与释放作用域再抛出的异常不再盖掉原结果：租户目录、授予、审计、调度与工作流的租约读写、发件箱投递循环（ADR-0259）
- **调整** 调度与工作流「存储不可达」错误的 `reason` 不再带数据库驱动的异常消息，只写异常类型全名或框架错误码，完整异常记日志（ADR-0259）
- **调整** 驱动把命令超时报告成取消时，审计查询、调度租约释放与工作流租约返回各自的存储不可达错误，以前抛出 `OperationCanceledException`（ADR-0259）
- **调整** `IRepository<TEntity, TKey>` 除 `FindAsync` 之外的九个方法与 `IUnitOfWork` 的 `BeginAsync` / `CommitAsync` / `RollbackAsync` 改返回 `ValueTask`：直接 `await` 的代码重新编译即可，自写的实现与要转成 `Task` 的调用见升级须知（ADR-0265）
- **调整** `RepositoryConformance.RunAsync` 的动作改为返回 `ValueTask<Result>`，`MessageTranslationStore.ListAsync` 改返回 `ValueTask`（ADR-0265）
- **新增** `MessageDeliveryAttempt.RunAsync`：代理一侧的一次投递尝试，给出确认、重投、进死信、丢弃或放弃的结论；自写 `IMessageBroker` 的 Provider 可以改用它，四个内置代理已改用（ADR-0261）
- **修复** 应用停止时被取消的处理器不再被记成一次失败：内存代理不再把它送进死信或丢弃，Kafka 不再原位重试到上限后写死信并提交位点，RabbitMQ 不再记不实的死信日志（ADR-0261）
- **修复** Kafka 与 Redis 在应用排空期间不再原位重试把尝试次数用完后进死信（ADR-0261）
- **修复** 内存代理停止时，已从队列取出、还在等应用进入服务状态的投递放回队列，以前丢失（ADR-0261）
- **调整** 派发抛出的异常转成的 `MESSAGING_UNEXPECTED_001` 里 `reason` 不再带异常消息，只写异常类型全名或框架错误码，另记一条带完整异常的 Warning（ADR-0261）
- **修复** 应用开始排空的那一刻被管道以 `KERNEL_HOSTING_004` 拒绝的派发不再计一次尝试：赶上最后一次尝试时竞争投递不再进死信、广播投递不再被丢弃（ADR-0275）
- **新增** `MessageDeliveryAttempt.Undecodable`：无法解码的消息的结论，自写的代理按它的 `Disposition` 了结；三个代理的竞争订阅日志统一成 `it was dead-lettered`（ADR-0275）
- **新增** 发件箱健康项 `messaging.outbox.backlog` 与四个阈值 `XiHan:Messaging:Outbox:Health*`：积压超限以 `MESSAGING_UNAVAILABLE_004` 降级，死信超限（缺省有死信就算）以 `MESSAGING_UNAVAILABLE_005` 降级（ADR-0272）
- **新增** `OutboxDeadLetters.RedriveManyAsync(ids)`：批量重投发件箱死信，逐项结果与入参同序，尝试次数归零；不存在的行是 `MESSAGING_NOTFOUND_001`，不在死信里的行是 `MESSAGING_CONFLICT_001`（ADR-0272）
- **调整** 消息信封的读取收紧：`time`（含 binary 模式的 `ce-time`）只认 RFC 3339 时刻并读成 UTC，任何一层重复的成员、`data` 与 `data_base64` 同时出现、值为对象或数组的扩展属性是信封不合法（新消息键 `messaging.envelope.data_conflict`、`messaging.envelope.invalid_extension_value`），`invalid_json` 的 `reason` 改为出错的路径（ADR-0283）
- **调整** `CloudEventsFormat.Encode` 写不出读得回来的文档时抛出 `MESSAGING_VALIDATION_002`：JSON 数据里重复的成员或孤立的代理项、超过 64 层的文档（ADR-0283）
- **修复** 文档带 `data_base64` 而不写 `datacontenttype` 时读成 `application/octet-stream`，读出的信封写得回去（ADR-0283）
- **修复** 发件箱的退避对任何尝试次数都饱和在 `MaxRetryDelay`；以前上限大于间隔的 2 的 30 次方倍时到不了上限（ADR-0283）
- **修复** Redis 上被停止打断的投递不计尝试：重启后仍是原来的尝试号，最后一次尝试上被打断的消息不再不经处理就进死信（ADR-0284）
- **新增** `EnvelopeExtensions.ReservedNames`：扩展属性名不能是 CloudEvents 的规范属性名与结构化 JSON 的成员名，构造信封时就拒绝，四个代理一致（ADR-0298）
- **调整** binary 的 `ce-data` 头是信封不合法，以前读成同名的扩展属性（ADR-0298）
- **优化** Redis 收到停止信号后不再读取新条目，没读走的留在流里，由别的实例直接读到（ADR-0298）
- **优化** Redis 上被停止打断的条目，别的实例下一次维护就接手，不用等满 `ClaimIdleTimeSeconds`（ADR-0298）
- **新增** `MessageEnvelope.DataSchema` 承载 CloudEvents 的 `dataschema`：structured 的成员、binary 的 `ce-dataschema` 头、插件协议的 `Envelope.data_schema` 原样收发，空串或只有空白抛 `ArgumentException`（ADR-0305）
- **调整** 结构化 JSON 里 `dataschema` 为空串、只有空白或不是字符串时信封不合法（`MESSAGING_VALIDATION_002`）（ADR-0305）
- **调整** `CloudEventsFormat.Encode` 在规范属性或扩展属性的字符串值有孤立代理项时抛出 `MESSAGING_VALIDATION_002`（消息带属性名），RabbitMQ、Kafka、Redis、发件箱与 CloudEvents 的 structured / batch 写出在发布时即拒绝（ADR-0315）
- **修复** `CloudEventsFormat.Encode` 遇 JSON 数据字符串里不合法的 UTF-8 字节抛 `MESSAGING_VALIDATION_002`，不再写成 U+FFFD（ADR-0323）
- **新增** `services.AddMessageDataSchema(type, dataSchema)` 与 `MessageDataSchemas`（Preview）：领域事件、调度与工作流发布的信封按 `type` 带上 `dataschema`，不登记与以前相同（ADR-0323）
- **调整** Redis 消息的 `KeyPrefix`、死信后缀、Kafka 的 `TopicPrefix` 与 `ConsumerGroup`、RabbitMQ 的 `QueuePrefix` 与 `Exchange` 有孤立的代理项时启动失败（ADR-0321）
- **调整** `DataSourceRegistry.DisposeAsync` 先取消并等进行中的后台探测结束，再释放数据源，返回之后不再有它开的连接留在库上（ADR-0327）
- **新增** 配置节 `XiHan:Messaging:DataSchemas`（数组，每项 `Type` / `DataSchema`，对应 `MessagingOptions.DataSchemas`）登记框架事件的数据模式，与代码登记的同一个 `type` 值不同时启动失败（ADR-0332）
- **调整** `MessageEnvelope.Subject` 不收空串（抛 `ArgumentException`），只有空白的照收（ADR-0332）

### 缓存

- **调整** 缓存键与键前缀的长度按 UTF-8 字节计（不超过 512 字节），`CacheKey.MaxLength` 改名 `MaxBytes`；含非 ASCII 字符的长键比原来更早被拒绝，全是汉字的键由 512 个字降到 170 个（ADR-0274）
- **调整** `GenerationCache<T>` 的区名与直接写出的范围、条目各按 128 字节计，`MaxRegionLength` 改名 `MaxRegionBytes`；含非 ASCII 字符且超过 128 字节的范围或条目改用摘要，滚动升级期间新旧实例对这类范围的失效不互通，最长一个存活时间（ADR-0274）
- **新增** `ICache.GetOrCreateAsync` 合并同键并发：同一个缓存实例上同一个键、同一种结果类型的并发未命中只回源一次，热点键过期时不再一起回源；新增 `InFlightLoadTable` 与 `InFlightLoad` 供自写的 `ICache` 使用（ADR-0271）
- **调整** 两级缓存自己合并同键并发，对 L2 改为分开读写，不再调用 L2 的 `GetOrCreateAsync`；L1 同时未命中只读一次 L2（ADR-0271）
- **调整** `GetOrCreateAsync` 的过期选项改在回源之前校验，令牌已取消且未命中时不再执行工厂（ADR-0271）
- **调整** 远程缓存的 `caching.remote.key_invalid` 文案改为「不含空白、控制字符与孤立的代理项、按 UTF-8 编码后不超过 512 字节」（10 个区域），与 Go SDK `examples/cache` 的目录逐字一致（ADR-0274、ADR-0321）
- **调整** 缓存键与键前缀拒收孤立的代理项，成对的照常合法（ADR-0316）
- **调整** 远程缓存的适配器写出请求之前严格编码键，绕过文法的键按编程错误抛 `ArgumentException`、不发请求（ADR-0316）
- **修复** `GenerationCache<T>` 散列含孤立代理项的范围与条目时按 WTF-8 取字节，只差在孤立代理项上的范围不再撞成一个键；合法文本的键不变（ADR-0316）
- **修复** 开了幂等的插件操作交回空载荷时照常记录并回放空载荷，不再以 `KERNEL_UNEXPECTED_001` 失败、留下「处理中」标记（ADR-0318）
- **调整** `caching.idempotency.invalid_key`、`caching.inspector.prefix_invalid` 的模板补上孤立的代理项（10 个区域）；Redis 缓存的 `KeyPrefix` 有孤立的代理项时启动失败（ADR-0321）
- **修复** 开了幂等的操作调用响应写不出（NaN、孤立的代理项、超过 64 层、重复成员）时，记下 `KERNEL_UNEXPECTED_001` 并在 `TimeToLive` 内回放、不再执行；以前 60 秒内的重试得 `CACHING_CONFLICT_002`，之后会再执行一次（ADR-0324）
- **新增** 幂等记录写不出响应时首次调用记一条 Error 日志（类别 `IdempotencyMiddleware`），重试回放时不再记（ADR-0329）

### 调度

- **调整** `IJobScheduler.RunsAsync` 改名 `ListRunsAsync`，`StatusesAsync(names)` 改名 `FindStatusesAsync`，扩展方法 `StatusAsync(name)` 改名 `FindStatusAsync`（ADR-0270）
- **调整** `IJobStore` 的六个读取改名为 `ListTriggersAsync`、`ListRunsAsync`、`ListRunningRunsAsync`、`ListLastRunsAsync`、`ListCancelRequestedRunsAsync`、`ListNodesAsync`，`JobSchedulerConformance.StatusAsync` 改名 `GetStatusAsync`（ADR-0270）
- **调整** cron 只按空格与制表符分段，别的空白出现即不合法；下一次触发与起点相差超过 1830 天一律无值，以前多收最多一个月（ADR-0286）
- **调整** cron 步长不超过这一段能写的最大值，与 Quartz、cronie 一致，超过即不合法；以前收到 2147483647，很大的步长让 `TryParse` 抛 `IndexOutOfRangeException`（ADR-0286、ADR-0297）
- **调整** 计划文本的读法与写法相同：只认单个空格，间隔是 `[d.]hh:mm:ss[.fffffff]`，次数不带前导 0，选项按 `tz=`、`start=`、`end=`、`calendar=` 的次序且不重复，时刻按 RFC 3339 读（ADR-0297）
- **修复** `JobSchedule.FromCron` 只收 IANA 时区名，不再写出读不回来的 `tz=China Standard Time`（ADR-0297）
- **修复** 跟在 cron 以外的计划后面的 `tz=` 读成不合法，不再悄悄丢掉（ADR-0297）
- **调整** 作业与触发器的说明与数据有孤立的代理项是 `SCHEDULING_VALIDATION_001`（ADR-0321）
- **调整** 代码登记的作业不合法即失败：孤立的代理项、触发器名重复在 `AddJob` 时抛 `ArgumentException`，日历未登记在调度器启动时以 `SCHEDULING_VALIDATION_001` 失败，不再每个周期记日志重试、挡住排在后面的代码作业（ADR-0335）
- **调整** 节点 ID（`XiHan:Scheduling:NodeId`）与 Kubernetes 配置的持有者（`XiHan:Scheduling:Kubernetes:Holder`）拒收孤立的代理项，构造选项或从配置读取即抛 `ArgumentException`、启动失败；按 Pod 约定解析出的持有者不核对（ADR-0348）

### 工作流

- **修复** 表达式的结果放不下、`round` 的位数越界、下标超出整数范围返回 `WORKFLOW_VALIDATION_003`（新消息键 `workflow.expression.number_out_of_range`），不再抛出异常（ADR-0287）
- **调整** 表达式的二元运算符与函数先求值全部操作数再核对：`'x' / 0` 报操作数不是数字而不是除以零（ADR-0287）
- **调整** 模板渲染出的文本不超过 4194304 个字符，超过是 `workflow.expression.string_too_long`；表达式错误里带出的文本一律最多 200 个码元（ADR-0287）
- **新增** 表达式小语言的规则逐条写进规范 RFC-0021「表达式」，`workflow` 档新增五个表达式向量文件（ADR-0287）
- **新增** 表达式内置函数 `format(x, n)`：数字按 `round` 舍入后写成恰好 `n` 位小数的字符串（`format(19.9, 2)` 是 `19.90`），不随区域（ADR-0296）
- **调整** 表达式一次求值的工作量上限 16777216，超过是 `workflow.expression.budget_exceeded`（新消息键）（ADR-0296）
- **调整** 列表关键字的折叠改成逐个码位的 Unicode 简单小写映射，`İ` 与平面以外的大写字母也折叠（ADR-0296）
- **调整** `Delay.Until`、`UserTask.DueAt` 与按时间读的值改用表达式的时间文法、读成 UTC，不再随机器的日子与时区变（ADR-0296）
- **调整** 表达式的 `upper` / `lower` 改用与关键字折叠同一份的 Unicode 简单大小写映射，`İ` 与 `ı` 也转换（ADR-0303）
- **调整** 表达式读数字按它的写法的长度计入工作量，`len` 读数字也计入（ADR-0303）
- **调整** 表达式的 `len` 读字符串也按长度计入工作量，`isNullOrEmpty` 只读到能判定为止（非空的字符串记 1，空串、数字、布尔与容器不读）（ADR-0309）
- **调整** 表达式算出的数字写进变量时不再带结尾的零（`1.5 + 1.5` 存成 `3`），数值不变（ADR-0303）
- **新增** `DatabaseWorkflowBackfill`、`DatabaseWorkflowBackfillReport`（Preview）：按分区分批回填已有行的查询列，可以重复运行、与引擎互斥（ADR-0304）
- **优化** 表达式里读字符串的运算（`len`、`upper` 等文本函数、拼接、比较、相等、算术、下标与渲染）只取一次文本，从 JSON 读来的长字符串求值更快，结果与工作量不变
- **优化** 表达式里数组与对象作文本实参、`contains` 在数组里找时每个字符串只取一次文本，从 JSON 读来的长字符串少解码一到两遍（ADR-0326）
- **调整** 启动与信号的关联 ID 有孤立的代理项时返回 `WORKFLOW_VALIDATION_002`（新消息键 `workflow.instance.correlation_invalid`），实例查询的关联 ID 同样拒收，`workflow.instance.query_correlations_invalid` 的模板补上这一条（10 个区域，ADR-0321）
- **调整** 定义目录改写已有定义的五个操作取定义 ID 的锁、持有到调用结束，同时改同一份定义的调用由此串行，后提交的不再悄悄覆盖先提交的（ADR-0326）
- **修复** `Workflow.Database` 的查询列回填改写定义行也在定义 ID 的锁内，与同时进行的定义编辑不再有窗口，可以在有人编辑定义时运行，`Busy` 计入锁被占用的定义（ADR-0326）
- **调整** 启动与实例查询的发起人有孤立的代理项时返回 `WORKFLOW_VALIDATION_002`（新消息键 `workflow.instance.starter_invalid`，10 个区域）；`Workflow.Database` 的 `HolderId` 有孤立的代理项时启动失败（ADR-0334）
- **调整** `WORKFLOW_TIMEOUT_001` 的文案改成「工作流的锁」，不再说实例：按文案匹配的改按错误码判断（ADR-0336）
- **优化** 表达式里两个容器比较、`contains` 找容器时，字符串只解码一次（ADR-0336）

### AI

- **调整** `FixedWindowChunkingStrategy` 的窗口与重叠按 Unicode 码位计，不再切出半个字符；含平面以外字符的文本块边界与块数会变（ADR-0286）
- **调整** 知识库的文档 ID 有孤立的代理项时摄入逐篇、删除整批返回 `AI_VALIDATION_001`，`RetrievalFilter` 构造抛出（ADR-0321）

### 对象存储

- **新增** `BlobMultipart.ValidateParts`：完成清单非空、编号严格升序的校验，自写分片上传的 Provider 在访问存储前调用（ADR-0254）
- **修复** S3 存储的完成清单里有 `null` 时抛 `ArgumentException`，以前是 `NullReferenceException`（ADR-0254）
- **调整** 文件系统存储先查完成清单、再看上传是否存在：上传不存在且清单为空或乱序时返回 `OBJECTSTORAGE_VALIDATION_002`，与 S3 一致（ADR-0254）
- **调整** `BlobStores.RemoveAsync` 改为批量，逐项返回是否存在过，单条重载删除；移除的实例释放失败只记 Warning，不再抛给调用方（ADR-0266）
- **新增** 命名存储实例的登记数上限 `XiHan:ObjectStorage:StoreMaxCount`（缺省 64，1–1024），满了再登记新名字返回 `OBJECTSTORAGE_UNAVAILABLE_005`（ADR-0266）
- **移除** `S3BlobStore` 的公开构造，S3 包的公开面不再有 AWS SDK 的类型：缺省实例由特性建出，命名实例经 `BlobStores` 按定义建（ADR-0266）
- **调整** `IBlobMultipartStore.AbortAsync` 改为批量，逐项返回 `Result`；单条成了扩展方法，调用点不用改，自写的 Provider 改实现批量方法并用新增的 `BlobMultipart.ValidateUploads` 核对入参（ADR-0266）
- **调整** `BlobSignedUrl` 改为 `required` 初始化成员，位置构造与解构删除（ADR-0266）
- **新增** S3 的会话令牌、请求超时、尝试次数与 HTTP 代理做成配置：`SessionToken`、`RequestTimeoutSeconds`、`MaxAttempts`、`ProxyHost` / `ProxyPort` / `ProxyUserName` / `ProxyPassword`，配置节与命名实例都能写，绑定新增 `sessionToken`；不写时与以前相同（ADR-0281）
- **修复** S3 SDK 请求超时抛的 `TimeoutException` 归为存储故障 `OBJECTSTORAGE_UNAVAILABLE_001`（ADR-0281）
- **调整** 对象键、查询前缀与保存的文件名的长度按 UTF-8 字节计，`BlobKey.MaxLength` 改名 `MaxBytes`、`BlobUrlRequest.MaxDownloadFileNameLength` 改名 `MaxDownloadFileNameBytes`；全是汉字的键由 1024 个字降到 341 个，文件名由 255 个降到 85 个（ADR-0282）
- **新增** 错误码 `OBJECTSTORAGE_VALIDATION_007`：存储写不出原值的内容类型，S3 的写入与分片上传的发起在发请求之前返回它，不再在请求发出一半时抛 `FormatException`（ADR-0295）
- **新增** 运营方开关 `XiHan:ObjectStorage:S3:NamedInstancesAllowProxy`（缺省 `false`）：打开之后 S3 命名实例才能在设置里配代理（ADR-0294）
- **调整** S3 的 `AccessKey` 与 `SecretKey` 必须成对，缺省实例只给一项时启动失败，不再悄悄走默认凭据链（ADR-0294）
- **修复** S3 的 `ServiceUrl` 与绑定主值不合法时，报错不再带原值（ADR-0294）
- **新增** `xihan pack` 的 `bindings.example.yaml` 为 `blob` 绑定列出 `sessionToken`（ADR-0294）
- **调整** S3 的 `ServiceUrl` 与绑定 `objectstorage` 的主值不再收用户信息，凭据只走密钥配置，报错只写键名（ADR-0302）
- **修复** S3 发起分片上传时服务回成功却没有可用的上传标识，返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不再抛异常（ADR-0302）
- **新增** 命令行工具的配置索引收进 S3 的两个运营方开关，MCP tool `xihan_framework_config` 查得到，由 Provider 读取的键带 `readBy`（ADR-0302）
- **调整** 内容类型不能以空格结尾（`text/plain; `、`text/plain; charset=utf-8 ` 不合法，`text/plain ;` 照收），对所有存储生效；`BlobPutOptions.ContentType` 与 `BlobUrlRequest.ForUpload` 的异常消息写明这一条（ADR-0308）
- **修复** S3 上传分片的应答没有可用的 `ETag`、列出分片的应答里分片没有可用的编号或 `ETag`、长度为负时返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不再抛异常（ADR-0308）
- **修复** S3 列出分片的应答截断却不给能前进的续页标记、或同一编号出现两次时返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不再循环不止或交出重复的分片（ADR-0313、ADR-0322）
- **修复** S3 列举的应答截断却没有新的续页标记、或对象缺 `ETag`、修改时间或长度时返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不再交出看似列完的一页或长度 0（ADR-0313、ADR-0322）
- **修复** S3 批量删除的应答有认不出键的错误项时，这一批要删的项各报 `OBJECTSTORAGE_UNAVAILABLE_001`，不再抛 `ArgumentNullException`（ADR-0313）
- **修复** S3 读取与 `Head` 的应答缺 `ETag`、修改时间或 `Content-Length`，写入的应答缺 `ETag` 时返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不再填空串、最小时刻与 0（ADR-0313、ADR-0322）
- **修复** S3 条件写入探测拿到没有上传标识的发起应答时按尚未确认处理、`reason` 写明这一步，不再发出不带标识的上传分片（ADR-0313）
- **调整** 宿主代收的上传先去掉 `Content-Type` 首尾的空格与制表符再与签名比较、核对与写入，测试服务器与 Kestrel 结果一致；只有不换行空格等别的空白的值回 400（ADR-0314）
- **修复** 预签名地址的 `XiHan:ObjectStorage:SignedUrls:Secret` 按严格的 UTF-8 读取，几个孤立代理项不再换成 U+FFFD 凑够 32 字节
- **调整** 对象键、查询前缀、保存的文件名与上传标识拒收孤立的代理项，成对的照常合法（ADR-0316）
- **调整** 宿主代签的预签名把规范串严格编码成 UTF-8，绕过文法的值按编程错误抛 `ArgumentException`，不再换成 U+FFFD 签出打开另一个对象的地址（ADR-0316）
- **修复** S3 整读的应答里 `ETag` 不是十六进制时返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不再抛出 SDK 的 `ArgumentOutOfRangeException` / `FormatException`（ADR-0317）
- **调整** S3 条件写入探测的发起拿到缺上传标识的应答时单独退避（从 `HealthProbeIntervalSeconds` 起加倍、最长 1 小时，其间写入不就地探测），累计 10 次后不再探测、缺省实例健康项 Failed（ADR-0317）
- **调整** 自定义元数据的值拒收孤立的代理项，成对的照常合法，对所有存储生效（ADR-0322）
- **修复** S3 应答里的值 SDK 解析不了（`Last-Modified`、`Content-Length`、`x-amz-mp-parts-count` 等写错）时各步返回 `OBJECTSTORAGE_UNAVAILABLE_001`，不再抛 `FormatException` / `OverflowException`（ADR-0322）
- **修复** S3 整读的内容对不上 `ETag` 时，读内容的流抛携带 `OBJECTSTORAGE_UNAVAILABLE_001` 的 `FrameworkException`，不再抛 SDK 的 `AmazonClientException`；`ETag` 不是十六进制的识别不再依赖调用栈（ADR-0322）
- **修复** S3 条件写入探测里上传分片缺 `ETag` 时按尚未确认处理并放弃上传，不再发出带条件的完成（ADR-0322）
- **修复** S3 的自定义元数据值能写进非 ASCII 字符与首尾空格：写不出原样的值照 RFC 2047 编码写入、读回时解码，解不了的 encoded-word 返回 `OBJECTSTORAGE_UNAVAILABLE_001`（ADR-0333）
- **修复** S3 批量删除在 SDK 抛 `DeleteObjectsException` 时逐项报告，只有出错的那几项失败，不再整批报存储故障（ADR-0333）
- **修复** S3 应答体不是良构的 XML、放弃分片上传与建桶的应答解析不了、列出分片交出不比起点大的编号时返回 `OBJECTSTORAGE_UNAVAILABLE_001`；发起分片上传时建桶失败不再抛出 SDK 的异常（ADR-0333）
- **调整** S3 整读的流没读到末尾就释放时不再抛 `FrameworkException`，只记 Warning；读到末尾的那次读照旧抛出（ADR-0333）
- **新增** 错误码 `OBJECTSTORAGE_VALIDATION_008`（存储按自己的计法拒收合上限的自定义元数据）与 `OBJECTSTORAGE_VALIDATION_009`（存储会把元数据的值存成另一个值，参数 `name`）（ADR-0343）
- **调整** S3 被服务以 `MetadataTooLarge` 拒收元数据时，返回校验错误 `OBJECTSTORAGE_VALIDATION_008`，不再按存储故障返回 `OBJECTSTORAGE_UNAVAILABLE_001`（ADR-0343）
- **调整** S3 的写入与分片上传的发起遇到整个是 encoded-word 形状的只有 ASCII 的元数据值时返回 `OBJECTSTORAGE_VALIDATION_009`、不发请求，以 `=?` 开头且以 `?=` 结尾的其余值照旧编码写出（ADR-0343）
- **修复** S3 读回别的写入方原样写进头的 UTF-8 元数据，交出原值而不是 Latin-1 乱码；解不出的返回 `OBJECTSTORAGE_UNAVAILABLE_001`（ADR-0343）
- **修复** S3 批量删除的错误项没有错误码时，那一项的 `reason` 是固定文字，不再为空（ADR-0344）

### 可观测

- **新增** Span `xihan.plugin.invoke`：宿主调用插件的操作与向插件投递事件各记一条，是 `xihan.invoke` 的子 Span，写给插件的 `traceparent` 以它为父级（ADR-0269）
- **调整** 操作调用的 `xihan.invoke`、`xihan.invocations`、`xihan.invocation.duration` 新增标签 `xihan.operation`（操作 ID），两个指标的序列按操作分开；不是操作调用时不带这个标签（ADR-0269）
- **修复** Linux 上的系统运行时长按十进制读，不再差一个计时单位；带符号、指数的 `/proc/uptime` 读成空（ADR-0286）
- **调整** `OpenTelemetryOptions.ServiceName` 有孤立的代理项时装配失败（ADR-0334）
- **修复** 经完整管道的 XGI 入口（gRPC、MCP、命令行 `invoke`、AI 工具、插件回调）写不出响应时，`xihan.invoke` 状态为 Error，`xihan.outcome` 与 `xihan.invocations`、`xihan.invocation.duration` 记 `failure`，以前记 `success`（ADR-0341）
- **调整** OpenTelemetry 的提供者在内核的启动核对里建出，特性启动期间的 Span 与指标照常收到；导出器配置有误时以启动核对失败终止启动（ADR-0353）

### 测试

- **新增** `XiHan.Framework.Testing` 的 `ScriptedUnitOfWork` 与 `ScriptedRepository<TEntity, TKey>`：按脚本失败的工作单元与仓储替身，测管道外的代码在数据库故障时的收尾（ADR-0259）
- **新增** `XiHan.Framework.Testing` 的 `LogCapture`：把日志收进内存的日志工厂，按级别、类别、消息与异常断言组件写了哪条日志（ADR-0262）
- **新增** `XiHan.Framework.Testing` 的 `SpanCapture` / `SpanSamplingRequest` 与 `MetricCapture` / `MetricCaptureEntry`：按源名与 Meter 名收集 Span、采样询问与测量值，有条数上限，可按 trace-id 或异步流只取本用例的（ADR-0289）
- **新增** `MessageBrokerConformance.ReadDeadLettersAsync`（抽象，继承代理套件的测试类要实现）与两条用例：用完尝试次数进死信、停止打断的投递不进死信（ADR-0275）
- **新增** 消息一致性套件的用例「最后一次尝试被停止打断，重新开始消费后再处理一次」与 `DeliveryLog.BlockingAttempts`：靠代理一侧的计数得出尝试号的自写 Provider 要在放弃时退回这一次（ADR-0284）
- **新增** `MessageLocalizerConformance` 的用例：取文案先按区域、再按目录，先按目录查的自写本地化器过不了（ADR-0286）
- **新增** `BlobStoreConformance` 的用例「内容类型原样存取」：写不出原值的存储要在写入之前以 `OBJECTSTORAGE_VALIDATION_007` 拒绝；空格之后还有字符的 `text/plain ;`、`text/plain; charset=utf-8 ;` 同样核对（ADR-0295、ADR-0308）
- **新增** 一致性套件的用例：`BlobStoreConformance` 的批量放弃、`OutboxConformance` 的死信重投、`CacheStoreConformance` 的恰好 512 字节的多字节键（给键加前缀的夹具覆写 `KeyPrefixBytes`）（ADR-0266、ADR-0272、ADR-0274）
- **新增** `Workflow.Conformance` 引擎套件用例 43：目录改写定义时持有定义 ID 的锁到调用结束、回滚后释放（ADR-0326）
- **新增** `Plugins.Conformance` 的 `EnvelopeOperation` 与用例 `HandleEvent_HandsTheDataSchemaToTheHandler`；`unsubscribed` 另核对读不出的信封 `time` 以 `InvalidArgument` 拒绝；`SampleRequests` 严格编码成 UTF-8（ADR-0327）
- **新增** `BlobStoreConformance` 用例 16：非 ASCII 的自定义元数据值往返，自写的 Provider 要能原样存取这类值（ADR-0344）

## v5.0.0-rc.7（2026-11-23）

::: warning 候选版须知
- 这是候选版，安装要带 `--prerelease`
- 运行期加载的插件从这一版起对外可用：有 HTTP 路由、进接口文档、是 MCP tool，失败文案与权限码显示名随插件登记与撤回
- 插件卸载之后它的地址按未匹配地址处理（通常是 404），不再答复 `KERNEL_NOTFOUND_001`；按错误码判断插件已卸载的客户端要改看状态码
:::

### 版本与兼容

- **调整** 框架钉在规范 `v1.0.0-rc.3` 上

### 内核与原语

- **新增** `OperationRegistry.GetChangeToken()`：登记表的内容每变一次触发一次；`EnforceAdditions(check)` 把新增的一组与已登记的放在一起核对，不通过整组不登记（ADR-0251）

### 宿主、协议与插件

- **调整** `MapXiHanOperations()` 的端点随操作登记表增减：运行期登记的操作立即有路由，撤回即没有路由；此后登记的操作推导出已有的路由时整组被拒，返回 `PROTOCOLS_CONFLICT_002`（ADR-0251）
- **调整** OpenAPI 文档在登记表或分组来源变了之后重新生成；分组文档改为一条带参数的路由 `<地址>/{group}.json`，按请求时的分组答复，不是当时的组名答复 404（ADR-0251）
- **新增** `IOpenApiGroupSource` 提供运行期才有的分组，与 `OpenApiOptions.Groups` 合在一起按原来的规则核对（ADR-0251）
- **调整** MCP 的 tool 表随登记表重建，`tools/list` 与 `tools/call` 用处理这条消息时的那一份；此后登记的 tool 名不合法或重复整组被拒，`listChanged` 仍为 `false`。gRPC 方法与 AI 工具目录仍只在启动时建成（ADR-0251）
- **调整** 进程外与 Wasm 插件的消息目录以清单 ID 为归属，与权限码、代理操作一次登记、全进或全不进；运行期加载与首次握手失败后重试成功的插件也有目录，卸载随之撤回，再加载按新版本的目录登记。目录与宿主已有的同名目录冲突时整个插件登记失败，返回 `LOCALIZATION_CONFLICT_001`（ADR-0252）

### 本地化

- **新增** `MessageCatalogRegistry` 按归属登记与撤回消息目录，`AddMessageCatalog(owner, catalog)` 在配置阶段按归属注册；按归属登记的目录排在注册的目录之后，同名目录只核对冲突、不合并成一份（ADR-0252）
- **调整** `InMemoryMessageLocalizer` 与 `DatabaseMessageLocalizer` 从登记表读目录，每次查找取一份快照；两者各加一个接收登记表的构造函数，在容器里按类型自行登记本地化器的应用要改用工厂（ADR-0252）
- **调整** 容器里的 `MessageCatalog` 不再含插件的目录，要看插件的目录读 `MessageCatalogRegistry.Catalogs`（ADR-0252）

## v5.0.0-rc.6（2026-11-21）

::: warning 候选版须知
- 这是候选版，安装要带 `--prerelease`；正式版前只收修复与文档
- 用 SqlSugar 的应用直接升到这一版：按时刻比较的条件以前在一种常见写法下静默查不到数据，见下面的修复
:::

### 持久化

- **修复** SqlSugar 按 `DateTimeOffset` 列比较时，条件右边嵌套闭包里的变量（如方法参数与循环变量各在一层）不再被写成 NULL。以前这类条件静默查不到任何行，按它做的删除与核对跟着落空。传 `DateTime` 按隐式转换成 `DateTimeOffset` 的规则解释，传别的类型抛 `NotSupportedException`（ADR-0250）

## v5.0.0-rc.5（2026-11-20）

::: warning 候选版须知
- 这是候选版，安装要带 `--prerelease`
- SqlSugar 应用在 MySQL 或 Oracle 上登记了带唯一索引的软删除实体，以前启动即失败，这一版起建出函数索引
:::

### 版本与兼容

- **调整** 框架钉在规范 `v1.0.0-rc.2` 上

### 持久化

- **修复** SqlSugar 的实体映射按数据库类型分开缓存：`ConfigId` 相同、数据库类型不同的连接（如同一进程里先连 SQLite 再连 SQL Server，或租户分片 `shard` 连到不同类型的库）不再沿用先建好的那份映射，SQL Server 的时间不再被截成 1/300 秒（ADR-0248）
- **新增** `[EntityIndex]` 可以用 `Name` 显式给出索引名（字母开头，只含 ASCII 字母、数字与下划线），没给照旧按规则推出；已经按自己的规则建好索引的库换用 `[EntityIndex]` 后名字不变，库不用动（ADR-0249）
- **调整** SqlSugar 在 MySQL（8.0.13 起）与 Oracle 上以函数索引建软删除实体的部分唯一索引，写入撞上时同样返回 `PERSISTENCE_CONFLICT_003`；更早的 MySQL 与 MariaDB 上建索引的语句失败，EF Core 在这两种库上仍不支持（ADR-0249）
- **调整** `SqlSugarConventions.InitTables` 在建表之前核对一起建表的实体之间 `[EntityIndex]` 不同名，同名即抛 `InvalidOperationException`：PostgreSQL、SQLite 与 Oracle 的索引名按架构唯一，以前后建的那个会被静默跳过（ADR-0249）

## v5.0.0-rc.4（2026-11-20）

::: warning 候选版须知
- 这是候选版，安装要带 `--prerelease`；正式版前只收修复与文档
- 用了字符串枚举的应用不要停在 rc.3，直接升到这一版
:::

### 内核与原语

- **修复** 操作载荷里的字符串枚举重新能解码：rc.3 起，枚举类型上标了 `JsonStringEnumConverter<T>` 或源生成上下文写了 `UseStringEnumConverter = true` 时，载荷里的成员名一律以 `KERNEL_VALIDATION_001` 失败（框架自己的工作流状态枚举也受影响）；现在由枚举自己的转换器判定，整数枚举收到字符串照旧报该成员的路径，报错的先后仍按文本顺序

## v5.0.0-rc.3（2026-11-20）

::: warning 候选版须知
- 这是候选版，安装要带 `--prerelease`；正式版前只收修复与文档
- 进程外插件要换成新版 SDK 才连得上宿主；SQL Server 的库要打开 `READ_COMMITTED_SNAPSHOT`；清单、载荷、消息模板与 ID 的校验按规范收紧，升级前看下面的迁移写法
:::

### 版本与兼容

- **调整** 框架钉在规范 `v1.0.0-rc.1` 上，与六个语言 SDK 的线上行为、消息与校验全部一致
- **新增** 文档新增「[多语言 SDK](/sdks/go)」一章，Go、TypeScript、Rust、Java、Python、PHP 各一页

### 内核与原语

- **新增** `Kernel.Json.ResultJson`：`Result` 与 `Error` 的线上 JSON 编码，与各语言 SDK 逐字一致（见[内核包页](/packages/kernel)）
- **新增** 原语 `TraceParent`（W3C `traceparent` 的解析与写出）与 `InvocationContext.OutgoingTraceParent()`
- **调整** 清单按 Schema 严格读取：大小写不对、未知或重复成员、`null`、不合文法的操作 ID 与空的 `activation` 以 `KERNEL_CAPABILITY_006` 失败，错误的 `reason` 改为出错的路径
- **调整** 载荷校验：重复成员与孤立代理项是 `KERNEL_VALIDATION_001`，语法错误与空载荷的 `reason` 为 `$`，按文本顺序报第一处问题
- **调整** 消息模板与 `Describe` 里的布尔写 `true` / `false`；模板只认 `D` / `X` / `F` / `N` 加两位精度，`{when:yyyy-MM-dd}` 这类 .NET 格式串按无格式输出，要格式就传已格式化的文本
- **调整** 键、ID、`traceparent` 与框架内置的正则按整串匹配，结尾带换行的值不再通过；能力依赖的版本不接受前导零
- **调整** `InvocationContext.WithBaggage` 对已登记键的不合法值抛出 `ArgumentException`
- **修复** XGI 入口写不出响应时以 `unhandled_exception` 结束，不再抛给调用方

### 插件

- **调整** 进程外插件的 `XIHAN_PLUGIN_HOST_ADDRESS` 改为 `;` 分隔的端点列表，只读一项的旧插件连不上宿主，插件要换成新版 SDK；`OutOfProcessPluginHost.HostEndpoint` 改为 `HostEndpoints`（列表）
- **调整** 回调的截止时间取元数据与 gRPC 截止时间中较早的，宽松写法的 `deadline` 不再生效；带两个会话令牌值的回调以 `Unauthenticated` 拒绝；握手行里 `127.1`、前导零端口这类 `tcp` 地址不再合法
- **修复** `Host.Publish` 与 `xihan.publish` 发布的事件带上回调上下文的租户、主体、关联 ID、区域与追踪，租户越界时整批不发布；插件收到的 `traceparent` 标志随调用的采样决定
- **修复** 插件错误的 `details` 为空对象、有重复成员或溢出的数时当作没有细节，只有空白的 `text` 取错误码，不再让宿主抛异常
- **调整** 插件一致性套件的 lifecycle 在 `Start` 之后只认 `Ready` 或 `Degraded`，新增调用次序、启动前调用、未订阅事件、流式调用、配置节与启动前停止的用例

### 持久化与审计

- **调整** SQL Server 的库要执行一次 `ALTER DATABASE [库名] SET READ_COMMITTED_SNAPSHOT ON`，否则读未提交的行要等写入方结束（见 [Persistence.SqlSugar](/packages/persistence-sqlsugar)）
- **修复** MySQL、Oracle 的日期时间列与 SQL Server 的 `DateTime` 列建成微秒精度，SQL Server 写入不再截到 1/300 秒；已经建成的列不改，要精度的库自己改列（`datetime(6)` / `timestamp(6)`）
- **修复** SQL Server 与 Oracle 上有长度的字符串列建成 `nvarchar(n)` / `nvarchar2(n)`，中文不再存成 `?`、按字符计长；已经建成的 `varchar` 列不改，Oracle 上超过 2000 个字符的列改用 `[LongText]`
- **修复** 审计记录的资源列收到 512，MySQL 上 `audit_record` 建得出来；资源名超过 512 个字符的事件写入失败

### 对象存储

- **修复** 文件系统存储正在读的对象照样能覆盖（Windows 上原先以 `OBJECTSTORAGE_UNAVAILABLE_001` 失败），一次读取的元数据总属于打开的内容；读取期间被删的对象 `Head` 报 `OBJECTSTORAGE_NOTFOUND_001`、列举跳过它
- **修复** 文件系统存储并发覆盖同一个键都成功、留下的元数据属于盘上的内容；配额将满时并发写入至少有一个写得成
- **修复** 文件系统存储启动时清掉崩溃留在元数据目录里的临时文件

## v5.0.0-rc.2（2026-11-15）

::: warning 候选版须知
- 这是候选版，安装要带 `--prerelease`；正式版前只收修复与文档
- 自己实现存储接口的 Provider 要在入口核对查询修订号，数据库授予与租户目录的缓存配置与失效调用有变，升级前看下面的迁移写法
:::

### 版本与兼容

- **调整** 交给 Provider 的查询（`AuditQuery`、`EntityQuery<T>`、`WorkflowInstanceQuery` 等 12 个）带修订号常量 `Revision`，`Validate()` 改为 `Validate(int supportedRevision)`：以后查询加了条件而 Provider 没升级时返回 `KERNEL_VALIDATION_007`，不再静默忽略新条件。自己实现存储接口的 Provider 在入口加一行 `query.Validate(XxxQuery.Revision)`，仓储写成 `query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure()`（见[写一个 Provider](/extending/provider#跟上抽象包的新版本)）

### 缓存与多实例

- 多实例部署要装 `Caching.Redis` 与 `Caching.Hybrid`，下面几条「所有实例」才成立；`Security.Database`、`MultiTenancy.Database`、`Localization.Database` 都依赖 `caching.local@1`，不用 Standard / Full 组合包的宿主要加 `InMemoryCachingFeature`
- **修复** 两级缓存读 L2 的途中收到失效时不再把读回的旧值回填 L1：原先旧值留到 `LocalTimeToLive`
- **新增** `GenerationCache<T>`：按范围失效、丢弃失效之前开始的读取的读穿缓存区；`CacheSerializerRegistration.AddTypeInfo` 让组件登记自己的缓存类型，应用的序列化上下文不必认识它们；测试支持 `FaultyCache` 模拟缓存后端不可达
- **调整** 数据库授予的缓存改走 `ICache`，授予与撤销之后所有实例立即生效，缓存后端故障时直接查库；`XiHan:Security:Database:CacheSize` 删除（容量看 `XiHan:Caching:InMemory:MaxEntries` 或 `XiHan:Caching:Hybrid:LocalCapacity`），`CacheTimeToLiveSeconds` 不再接受 0；`Invalidate` / `InvalidateAll` 改为 `await InvalidateAsync(…, ct)` / `InvalidateAllAsync(ct)`，`CachedEntryCount` 删除
- **调整** 数据库租户目录的缓存改走 `ICache`，停用、改连接串、删除租户之后所有实例立即生效；`XiHan:MultiTenancy:Database:CacheSize` 删除，`CacheTimeToLiveSeconds` 不再接受 0；`Invalidate` / `InvalidateAll` 改为异步，`CachedCount` 删除
- **移除** 分片解析器自己的缓存：`TenantStoreShardResolver` 每次读租户存储，`XiHan:MultiTenancy:ShardCacheSize` 与 `ShardCacheTimeToLiveSeconds` 删除，构造改为 `(store, loggerFactory)`
- **新增** 授予与租户管理的一致性套件验证写入之前读过的判定看得见写入；覆写 `StartPeerAsync` 再验证另一个实例看得见
- **新增** 数据库翻译写入之后各实例在 `XiHan:Localization:Database:ChangeCheckIntervalSeconds`（缺省 1 秒）内重新加载；直接改表后调用 `MessageTranslationLoader.PublishChangeAsync`

## v5.0.0-rc.1（2026-11-13）

::: warning 候选版须知
- 这是候选版，安装要带 `--prerelease`；正式版前只收修复与文档
- 这一版集中修复 5.0 安全审查的发现，多条要改配置或调用代码，升级前逐条看下面的迁移写法
:::

### 版本与兼容

- **新增** 每个包带 SPDX 2.2 软件物料清单（包内 `_manifest/spdx_2.2/manifest.spdx.json`），列出包的组成与依赖

### 安全

- **修复** 端点或路由组上的授权约定原先顶替了操作契约的权限：在 `MapXiHanOperations()` 上加 `RequireXiHanAuthentication()` 后，没有授予的已登录用户能调用全部操作；现在两者叠加判定，全部满足才放行。`FindAuthorizationRequirement` 改为 `GetAuthorizationRequirements`，返回全部已写入的要求
- **修复** 端点上的授权要求不再被静默跳过：挂在绕过管道的端点（OpenAPI、`.proto`、健康探针、自己标注绕过的）上时宿主启动失败（`SECURITY_VALIDATION_008`），原先从不判定；`UseXiHan()` 没调或排在 `UseRouting()` 之前时，带要求的端点拒绝执行；`MapXiHanGrpc()` 上的授权约定现在每次调用都判定
- **修复** HTTP 操作的请求体改在授权之后才读，原先进管道前就整读解析，匿名调用方也能让宿主为每个请求缓冲几十 MB；请求体上限 `XiHan:Protocols:Http:MaxRequestBodyBytes`（缺省 4 MiB，超过为 `PROTOCOLS_VALIDATION_011`），有请求体时 `Content-Type` 必须是 JSON（否则 `PROTOCOLS_VALIDATION_012`）：以 `text/plain` 或表单发 JSON 的客户端要改成 `application/json`
- **修复** 进程外与 Wasm 插件读宿主配置节与绑定要运营方授予：原先插件在清单里点名哪个 `XiHan:*` 节、哪个绑定就拿到哪个，零权限的插件也能拿到 JWT 密钥、连接串与签名密钥；现在要在 `XiHan:Plugins:<OutOfProcess|Wasm>:Grants:<清单 ID>` 里授予 `config:<配置节>` 与 `binding:<绑定名>`，没有授予即拒绝加载（`PLUGINS_DENIED_001`）
- **修复** S3 命名实例必须给出 `AccessKey` 与 `SecretKey`：原先没给密钥就用宿主的 AWS 凭据链，能登记存储实例的租户管理员可以以宿主的身份读写任何桶；要用环境凭据由运营方打开 `XiHan:ObjectStorage:S3:NamedInstancesUseAmbientCredentials`
- **修复** WebAuthn 认证核对凭据属于谁：原先只在存储与响应都带用户句柄时才比对，知道口令的攻击者能用自己账号下的通行密钥完成别人的登录。`WebAuthnStoredCredential.UserHandle` 改为必填，`VerifyAuthentication` 增加 `expectedUserHandle`（先认出用户时传他，免用户名传 `null`，此时响应必须带句柄），结果新增 `UserHandle`
- **修复** OpenID Connect 缺省校验受众：原先没配 `Audience` 就不校验，共用身份提供方时发给别的应用的令牌也被接受。现在 `XiHan:Security:OpenIdConnect:Audience` 必填，没有即启动失败；签发者只为本 API 签发令牌时可以显式设 `ValidateAudience: false`
- **修复** 工作流 `Http` 活动的正文读到 4 MiB 即停：原先先整体缓冲（上限约 2 GiB）再截断，能发布流程定义的租户用户把地址指向自己的服务器就能耗尽宿主内存。`TimeoutSeconds` 不超过 `XiHan:Workflow:MaxHttpTimeoutSeconds`（缺省 300），不是正的秒数时发布即校验失败，原先静默取缺省值
- **修复** 工作流的扇出与变量大小有了上限：原先并行 `ForEach` 的子实例数不受限，`s + s` 几十步就能拼出上 GB 的字符串，级联取消只处理最新的 1000 个子实例。现在 `ForEach` 最多 `XiHan:Workflow:MaxForEachItems` 项（缺省 1000），实例变量序列化后最多 `MaxVariablesBytes`（缺省 8 MiB），`+` 拼出的字符串最长 4194304 个字符，级联覆盖全部子实例
- **修复** 文件系统对象存储的配额改为边写边预留：原先只检查不预留，并发写入能合计超出 `MaxTotalBytes`，并发覆盖或删除同一个键会少记用量、之后一直能写到重启。覆盖写入现在需要新内容全长的余量
- **修复** 文件系统对象存储的分片暂存有了上限：原先暂存的分片不计入配额、上传数不限，过期的上传只在启动时清掉且之前照样能传分片。现在暂存计入 `MaxTotalBytes`，未完成的上传最多 `XiHan:ObjectStorage:FileSystem:MaxMultipartUploads`（缺省 1000），过期的上传拒绝再传分片与完成，运行期间也会清掉
- **修复** 进程外插件的 stdout / stderr 一行最多 16384 个字符：原先宿主按行整读，插件写一行不带换行的几十 MB 输出就让宿主整行装进内存。超过的部分丢弃并记一条告警，握手行超长即握手失败
- **修复** Wasm 插件沙箱补齐资源上限：睡在 WASI `poll_oneoff` 里的调用原先中断不了，宿主要等它睡完，现在最多睡到调用的截止时间即以 `KERNEL_TIMEOUT_001` 结束；`table.grow` 受 `XiHan:Plugins:Wasm:MaxTableElements`（缺省 100000）约束；`xihan.log` 一条最多 16384 字节；stdout / stderr 不再写进工作目录的文件，日志走 `xihan.log`
- **修复** CloudEvents 入站端点的请求体与 batch 条数有了上限：原先整读请求体、batch 不限条数，派发模式下每个事件都走一次完整管道。现在请求体最多 `XiHan:Protocols:CloudEvents:MaxRequestBodyBytes`（缺省 1 MiB，超过为 `PROTOCOLS_VALIDATION_013`），batch 最多 `MaxBatchSize` 个事件（缺省 100，超过为 `PROTOCOLS_VALIDATION_014`）；`CloudEventsHttpBinding.ReadAsync` 多了 `options` 参数
- **修复** CloudEvents Webhook 发布方不再读接收方的响应体：原先先把整个响应缓冲进内存（上限约 2 GiB）再看状态码，接收方返回超大正文就能耗尽宿主内存；现在读到响应头即判定
- **修复** gRPC 解码嵌套消息最多 64 层：原先递归的消息描述能嵌套到第 1000 层，写 JSON 时以非预期异常失败，调用方得到 `Internal`；现在超过即 `InvalidArgument` + `PROTOCOLS_VALIDATION_005`
- **修复** 知识库检索的条数与文档过滤有了上限：`Top` 最多 1000（`KnowledgeSearch.MaxTop`），`RetrievalFilter.DocumentIds` 最多 1000 个（`MaxDocumentIds`），超过在构造时抛出；原先条数不限、带元数据过滤时乘以超取倍数会溢出，向量存储把文档 ID 逐个左接成过滤表达式，现在拼成平衡的或树
- **修复** 审计不再把被 Tenant 阶段拒绝的租户记成事件的租户：原先安全上下文没有租户就回退到调用方自报的 Baggage，失败的调用落进不存在或已禁用的租户的审计；现在装配了多租户时只取安全上下文，自报的租户在结果的错误参数里。内核新增 `MarkTenantResolved()` / `IsTenantResolved()`
- **修复** 配了 `XiHan:MultiTenancy:DefaultTenant` 或 `RequireTenant` 的宿主里，工作流轮询平台分区不再失败：原先平台分区的调用被补上缺省租户（存储发现分区不符即抛出）或因不带租户被拒绝。内核新增 `MarkPlatformCall()` / `IsPlatformCall()`，Tenant 阶段对声明的平台调用不补缺省租户、不要求带租户
- **修复** 租户分片的解析缓存过了 `XiHan:MultiTenancy:ShardCacheTimeToLiveSeconds`（缺省 30 秒）即重新读租户存储：原先从不过期，多实例部署里别的实例改了租户的连接串，本实例一直往旧库写。`TenantStoreShardResolver` 的构造多了 `TimeProvider`
- **修复** 数据库授予的撤销在提交之后立即生效：原先只在写入时清缓存，撤销提交之前的判定会把已撤销的授予写回缓存，保留到存活时间结束（`CacheTimeToLiveSeconds` 为 0 时永久保留）；现在作用域结束时再失效一次，缓存丢弃失效之前开始的读取
- **修复** 数据库租户目录的停用与改连接串在提交之后立即生效：原先只在写入时清目录与分片缓存，提交之前的解析会把旧租户写回缓存，停用的租户在存活时间内仍被当作启用、仍指向旧库
- **修复** 插件回调与发布只能带宿主交给插件的租户：原先回调元数据里的 `xihan.tenant` 原样采用、Wasm 中间件也能改写它，插件能在任何启用的租户里调用宿主操作、发布消息。越界的回调与信封为 `PLUGINS_DENIED_002`，中间件改写租户被丢弃；原样转发收到的元数据的插件不受影响
- **修复** 租户 ID 只用小写（`^[a-z0-9][a-z0-9._-]{0,63}$`，整串匹配）：原先区分大小写，数据库缺省排序规则下 `ACME` 的调用能读写 `acme` 的行；`acme\n` 这类结尾带换行的 ID 也曾被放过。含大写的 ID 为 `MULTITENANCY_VALIDATION_001`。升级前把租户目录、`TenantId` 列、授予与资源名里的租户 ID 改成小写，只有大小写不同的两个租户先拆开数据
- **修复** 没有租户的授予只对平台调用生效：原先它对每个租户生效，平台授给 `role:admin` 的权限落到每个租户里带同名角色、同一用户 ID 的人身上。要对每个租户生效的授予把范围写成 `*`（`PermissionGrant.AnyTenant`，数据库租户列存 `*`，内存配置写在 `XiHan:Security:InMemory:AnyTenantGrants`）；`GrantTenantFilter.Global` 改名 `Platform`，`PermissionGrantRecord.GlobalTenantId` 改名 `PlatformTenantId`
- **修复** 多租户实体的唯一索引必须含 `TenantId`：原先不要求，撞上不含租户的唯一索引会告诉调用方别的租户已有这个键。不含又没写 `AcrossTenants = true` 的声明在启动时失败；主键仍全局唯一，多租户实体的标识应由服务端生成
- **修复** MCP 的 HTTP 端点校验 `Origin`、`Content-Type` 与请求体大小：原先任意网页都能用 `text/plain` 的简单请求调用本机 MCP 服务的匿名 tool，请求体也只受 Kestrel 的 30 MB 限制。带 `Origin` 的请求要在 `XiHan:Protocols:Mcp:AllowedOrigins` 里（否则 403），只收 `application/json`（否则 415），请求体最多 `MaxRequestBodyBytes`（缺省 4 MiB，否则 413）；浏览器里的 MCP 客户端要把它的源配进去
- **修复** CloudEvents 入站缺省只收 `XiHan:Protocols:CloudEvents:Topics` 映射过的事件类型：原先没有映射的类型以它本身为主题，只被允许投递某一种事件的发送方能投进任何有订阅的主题，包括插件订阅的主题。依赖类型直接当主题的应用把类型映射进 `Topics`，或在发送方可信时打开 `AcceptUnmappedTypes`
- **修复** Kubernetes 租约客户端校验 API Server 证书的主机名与服务端认证用途：原先只核对证书链通到集群 CA，持有集群 CA 签发的任意证书就能冒充 API Server、拿到 ServiceAccount 令牌并伪造租约
- **修复** 宿主调用进程外插件时每次都带会话令牌，回调套接字放进私有目录：原先只有回调带令牌，本机其他用户或同一 Pod 的边车直接连插件端点就能冒充宿主，宿主的回调套接字也直接放在共享的临时目录下。插件必须校验 `xihan-plugin-session`，不符即 `Unauthenticated`；自己实现协议的插件要补上这道校验（.NET 写法见 `samples/EchoPlugin/SessionGuard.cs`）
- **修复** 极远的截止时间不再让调用以 500 结束：原先 `grpc-timeout` 的大数值溢出时间范围，超过约 49.7 天的截止时间让定时器构造抛出，匿名调用方能随意制造错误日志；现在前者截到最远的时刻，后者不起定时器
- **修复** Baggage 的值在建调用上下文时核对：原先原样进上下文，调用方能把换行写进关联 ID 伪造日志行，超长的值进日志、审计与信封。为空、超过 256 个字符或含控制字符的值丢弃（幂等键除外，照旧由 Idempotency 阶段拒绝）；HTTP 入站不合文法的 `xihan.locale` 当作没给，`Accept-Language` 照常协商
- **修复** 幂等的作用域键里主体带长度前缀：原先主体 ID 直接拼接，主体 `a:b` 配键 `c` 与主体 `a` 配键 `b:c` 共用一条记录，能回放别人的结果；升级前写下的幂等记录不再命中（保留期内的重试会再执行一次）。MCP 的 HTTP 传输把幂等键交给 `tools/call`：原先外层请求先写下「处理中」，同一个键的工具调用一次也执行不了
- **修复** 出站地址策略在开了私网时同样拒绝 GCP（`fd20:ce::254`）与 Oracle（`fd00:c1::a9fe:a9fe`）的 IPv6 元数据地址：原先只拒绝 AWS 的，另两个能连到并取得实例凭据
- **修复** 插件工作目录缺省按用户分开（`<临时目录>/xihan-plugins-<用户名>`、`xihan-plugins-wasm-<用户名>`），Unix 上必须是本用户私有的真实目录：原先是临时目录下名字固定的目录，别的用户能抢先建成指向别处的链接。插件留在旧缺省目录里的数据不会自动搬过去，要保留就把 `WorkDirectory` 配回旧位置
- **修复** 进程外插件不再按 `GO` 前缀继承宿主的环境变量：原先 `GOOGLE_APPLICATION_CREDENTIALS` 等 Google 云凭据随之交给了插件；现在 Go 只继承 `GOMAXPROCS`、`GOGC`、`GOMEMLIMIT`、`GODEBUG`、`GOTRACEBACK`
- **调整** 健康探针只给 `status` 与 `state`：原先匿名访问者能读到全部特性、健康条目与它们的描述和数据。详情改由新的 `MapXiHanHealthDetails()`（`/health/details`）给出，它经内核管道、能加访问要求。MCP 的 `serverInfo.version` 缺省改为应用的版本，不再是框架版本
- **修复** 知识库的默认集合按租户分开：原先请求不指明集合时所有租户共用 `knowledge`，一个租户摄入的内容别的租户检索得到。带租户的调用现在用 `knowledge.<租户 ID>`，要共享就显式指明集合；`IKnowledgeIngestor` 与 `IKnowledgeRetriever` 改为作用域服务，在根容器里直接取用的代码要先建作用域；已经摄入在共享集合里的内容要重新按租户摄入
- **修复** 发件箱投递循环覆盖租户分片库：原先只轮询默认库，EF Core 在带分片的调用里写进租户库的消息发不出去。每轮先投递默认库，再逐个投递分片库；新增 `XiHan:Messaging:Outbox:IncludeShards`（默认 `true`）与 `ShardRefreshIntervalSeconds`（默认 60）。EF Core 下带分片的调用要发消息，分片库要建发件箱表
- **修复** 文件系统对象存储不再把键里含 `.xihan-tmp-` 的对象当作临时文件：原先这样的对象列举不到、重启时被删除，根路径含这段文字时整个存储重启后清空。临时文件片段改为 `~xihan-tmp-`，只按文件名判定
- **修复** 文件系统对象存储按首个点之前判定 Windows 设备名并补上 `com0`、`lpt0`，`RootPath` 去掉结尾的分隔符：原先 `con.tar.gz` 这样的键段在 Windows 上写不进去，`RootPath` 以分隔符结尾时每个操作都抛异常。Linux 与 macOS 上已有的这类键（如 `nul.tar.gz`、`com0`）换了文件名，升级后要重新写入，或把文件与元数据文件的首字符改成 `%XX`
- **调整** 对象的内容类型按媒体类型文法（最长 255 个字符），自定义元数据值不含控制字符、名与值合计不超过 2048 个 UTF-8 字节：原先换行能进 S3 的请求头，元数据不限大小。不合法时 `BlobPutOptions` 抛出 `ArgumentException`；把客户端给的内容类型交给它之前先用 `BlobPutOptions.IsValidContentType` 判断。宿主直传端点对不合法的请求内容类型返回 `OBJECTSTORAGE_VALIDATION_006`（HTTP 400）
- **修复** 雪花机器位租约改为原子续约：原先续约是释放再获取，释放的那一刻别的实例能拿到同一机器位，两边会发出相同的 ID。`ICacheStore` 新增 `TryRefreshAsync`（比较后重设到期），`LockHandle` 新增 `TryExtendAsync`；自己实现 `ICacheStore` 或派生 `LockHandle` 的要补上这两个成员。远程缓存插件的操作集新增 `cache-entries.try-refresh`，插件要实现它
- **修复** WebAuthn 认证在验签之后才判定凭据属于谁，RSA 公钥的模长不超过 4096 位：原先没有私钥的人能从失败原因分辨凭据属于哪个用户，几万位的模数让每次验签都很慢。文档不再建议拿 `Aaguid` 做型号白名单（`none` 证明下它是认证器自报的）
- **调整** 没有装配授权能力时，契约声明了权限或策略的操作、挂了 `RequireXiHan*` 的端点让启动失败（`KERNEL_VALIDATION_006`）：原先要求静默失效，操作与端点等于敞开。之后登记的这类插件操作登记失败，启动之后才写入的 `RequireAuthorization` 抛出 `InvalidOperationException`。迁移：装配 `Security.InMemory` 或 `Security.Database`，或去掉这些要求
- **调整** 已认证主体带多个值不同的租户声明时拒绝调用（`MULTITENANCY_VALIDATION_004`）：原先取第一个，签发方给出矛盾的身份时调用落进其中任意一个租户
- **调整** 预签名限定的内容类型须合内容类型文法，保存的文件名不含控制字符、最长 255 个字符：原先只要求不空白，带换行的值能在宿主签名的规范串里把一项挪成另一项
- **调整** Nacos 的令牌改走 `Authorization: Bearer` 请求头、不进查询串，失败原因不再带响应正文；配置了用户名密码时非本机的 `http` 地址默认拒绝，链路另有保护时设 `XiHan:Configuration:Nacos:AllowInsecureHttp` 为 `true`
- **修复** `xihan migrate` 与 `xihan setup` 遍历时不再跟随符号链接与目录联接：原先链接指向 `--path` 之外时迁移会改写别处的文件，链接成环时遍历到路径过长才失败
- **调整** `xihan pack` 发现进 ConfigMap 的配置文件里有带值的凭据键时失败（`CLI_VALIDATION_007`），只列键的路径、不带值：原先配置文件原样进不加密的 ConfigMap。凭据改放绑定的 Secret 或环境变量，或在这些文件里留空
- **修复** 客户端建在租户分片上时，工作单元的租户必须是这个分片的租户，不一致即抛出 `PERSISTENCE_VALIDATION_010`：原先不核对，管道外以别的租户开工作单元会把那个租户的行写进这个分片库
- **修复** EF Core 的多租户实体加全局查询过滤器 `xihan:tenant`：原先只有仓储按租户过滤，直接用工作单元的 `Context` 或注入的 DbContext 查询能读到别的租户的行。有意跨租户时用 `IgnoreQueryFilters([ModelBuilderExtensions.TenantQueryFilter])`；多租户实体上已有匿名过滤器的要给它起名
- **调整** 删除租户留墓碑：删除的 ID 读不到，也不能再新建（`MULTITENANCY_CONFLICT_001`）。原先删了再建同一个 ID，新租户会接手旧租户留下的数据。`TenantRecord` 改为软删除，已有的表要加 `IsDeleted`、`DeletedAt` 两列；内存实现的墓碑计入 `MaxTenants`

### 宿主、协议与插件

- **新增** 插件协议的 `HandleEventRequest` 带这次投递的订阅方式 `mode`，宿主总是填写，插件只交给以这种方式订阅的处理器。原先同一主题的不同类型各用一种方式时，插件分不出投递来自哪种订阅。自己从 `plugin.proto` 生成桩的插件要重新生成，并在 `HandleEvent` 里按 `mode` 分派
- **修复** 进程外插件在握手期间被取消时先终止并回收进程：原先取消越过释放，已启动的插件进程无人回收；插件进程先退出时，终止与握手的等待随即结束，不再空等到时限

## v5.0.0-preview.3（2026-11-12）

::: warning 预览须知
- 这是预览版，安装要带 `--prerelease`；公开面多数标为 `Preview` 或 `Experimental`，正式版前仍可能调整
- 这一版集中调整了正式版前的公共 API，多数条目要改调用代码，升级前逐条看下面的迁移写法
:::

### 版本与兼容

- **调整** 稳定性级别的承诺：`Stable` 大版本内不破坏；`Preview` 与 `Experimental` 可能在小版本变更，补丁版本不变，每次变更在本页写明迁移方式；要求升级不改代码就只用 `Stable` 的 API（见 [稳定性分级](/getting-started/concepts#稳定性分级)）
- **调整** 5.0 的级别定准：配置、对象存储、审计的抽象，七个默认实现与 Redis 缓存、RabbitMQ、SqlSugar、OpenTelemetry，调度的应用面（`IJob`、`IJobScheduler`、作业定义、计划与日历）、工作流的定义模型与 `WebApplicationBuilder.AddXiHan` 升为 `Stable`；三个 Profile、发件箱与全部一致性套件降为 `Preview`；`HttpActivity`、`WorkflowHttpClient` 与 SqlSugar 的读写分离、差异日志降为 `Experimental`。各包页的「稳定性」一行写明例外

### 原语与内核

- **新增** 宿主启动时向标准输出打印启动 Banner（版式同 4.x），`XiHan:Kernel:Banner:Enabled=false` 关闭，以 JSON 行收集 stdout 的部署应关掉；命令行宿主缺省不打印（见[装配入口](/startup/bootstrap#启动-banner)）
- **移除** `CapabilityAttribute`：没有使用者，运行期也不读，随清单生成器一起提供；`CapabilityResolver` 与 `NullAuditSink` 不再公开，能力求解经 `AddXiHan` 装配，结果从 `ResolvedGraph` 读取
- **调整** `OperationContract` 构造只收 ID，其余字段改为初始化器：手写的 `new OperationContract(id, stability, expose, policy, permission, readOnly)` 改成 `new OperationContract(id) { Stability = …, Expose = …, Policy = …, Permission = …, IsReadOnly = … }`；用生成器的项目重新编译即可，生成的 `GeneratedOperations` 变为 internal
- **调整** `Expose.All` 冻结为 5.0 的五个协议：以后新增的协议不并入 `All`，要在新协议上发布须显式开启；现有行为不变
- **调整** 清单记录的可选字段改为初始化器：`new Binding(name, type) { Required = false }`、`new CapabilityRequirement(id, version) { Optional = true }`、`new ConfigContribution(section) { Schema = … }`、`new PipelineContribution(middleware, stage) { Before = …, After = … }`（`PipelineContribution` 不再是位置记录）
- **调整** `Error.Unexpected` 的参数顺序改为 `(code, messageKey, details, inner)`，与构造函数一致；只传内部错误的写成 `Error.Unexpected(code, messageKey, null, inner)`
- **调整** `Stable` 的公开方法与构造不再带可选参数，改为重载（`Error` 的构造与工厂、`PipelineBuilder.UseAt` / `UseInstance` / `UseNamedInstance`、`FeatureContext.AddMiddleware`、`ProblemResponse.FromError`、`BlobUrlRequest.ForDownload` / `ForUpload` 等）：用命名实参跳过前面参数的调用补上被跳过的参数，如 `UseAt<T>(stage, Placement.End, owner)`、`ForDownload(null, fileName)`
- **调整** `SchemaViolation` 的消息键与参数改为初始化器：`new SchemaViolation(path, reason, key, args)` 改成 `new SchemaViolation(path, reason) { MessageKey = key, Arguments = args }`
- **新增** 分析器规则 XH0006～XH0008：`Stable` 的签名不得引用 `Preview` / `Experimental` 类型，成员级别不得高于所在类型，`Stable` 不得声明可选参数
- **修复** `CapabilityDeclaration.TryParse` 与 `CapabilityRequirement.TryParse` 的输出标注为可空（`[NotNullWhen(true)]`），失败时为 `null`
- **修复** `InvocationContext.Baggage` 构造时复制成只读副本，调用方之后改原字典不再影响上下文；`Items` 在派生上下文之间共享，并行写入时不再损坏
- **调整** 匿名主体的 `Principal.Id` 由空字符串改为 `null`，`new Principal(id, scheme)` 只创建已认证主体（两者都不得为空），匿名用 `Principal.Anonymous`；判断 `IsAuthenticated` 之后可直接用 `Id`。`ResourceName.Tenant` 的全局资源由空字符串改为 `null`，构造时校验每一段
- **调整** 内核的数据类型不再是位置记录：`AuditEvent`、`HealthSnapshot`、`OperationResponse`、`FeatureStatus` 按属性名写初始化器（`new AuditEvent { Timestamp = …, Action = …, Outcome = …, TraceId = … }`）；`AuthorizationRequest`、`ContributorStatus`、`PluginSource` 只保留两参构造，第三个实参改成初始化器（`new ContributorStatus(name, state) { Error = … }`）；这些类型都不再能解构
- **调整** 返回 `Maybe` 的查找统一叫 `Find…`：`GetOutcome` / `GetOrigin` / `GetOperation…` / `GetCredential` / `GetAuthorizationRequirement` / `GetTenantShard` / `GetAuditAction` / `GetAuditResource` / `GetDelivery` / `GetRun` / `GetXiHanContext` 与按键读条目的 `Get<T>` 改成对应的 `Find…`，`TryGetBinding` 改成 `FindBinding`，插件宿主的 `Describe` 改成返回 `Maybe` 的 `FindStatus`；`GetAuditDetails` 改成 `FindAuditDetails` 并返回只读副本；`WorkflowVariables` 删掉 `Get` / `Get<T>`，改用索引器与 `TryGet<T>`
- **调整** `App.CreateContext` 的可选参数收进新的 `InvocationContextOptions`：`App.CreateContext(sp, ct, deadline: d, baggage: b)` 改成 `App.CreateContext(sp, new InvocationContextOptions { Deadline = d, Baggage = b }, ct)`，只传服务与令牌的不用改；`DomainEventBuffer` 改为无参与 `(int capacity)` 两个构造，`Items` 交出只读视图

### 子系统

- **新增** `Security.WebAuthn`：通行密钥的依赖方实现，提供 `security.webauthn@1`。`WebAuthnCeremonies` 生成与 WebAuthn Level 3 JSON 同形的注册与认证选项，按 RFC-0008 的顺序核对响应（ES256 / PS256 / RS256，证明一律按 `none`）；无状态，挑战与凭据由应用保存。配置节 `XiHan:Security:WebAuthn`，`RelyingPartyId` 与 `Origins` 必填。新错误码 `SECURITY_VALIDATION_006` / `007`、`SECURITY_DENIED_005` / `006`（签名计数没有增加）（ADR-0170）
- **新增** `Testing` 的 `WebAuthnTestAuthenticator` 与 `WebAuthnTestCeremony`：测试里生成合法或篡改过的通行密钥响应；`Testing` 随之依赖 `Security.WebAuthn` 与 `System.Formats.Cbor`
- **新增** `Messaging.Redis`：用 Redis Streams 提供 `messaging.queue@1`，只有 Redis 的部署也能跨进程收发消息；需显式 `UseFeature<RedisMessagingFeature>()`，配置节 `XiHan:Messaging:Redis`，可选绑定 `queue`（类型 `cache:distributed`），需要 Redis 6.2+，不提供 `messaging.stream@1`（见 [Messaging.Redis](/packages/messaging-redis)）
- **修复** 工作流启动请求不再公开 `InstanceId`、`ParentInstanceId`、`ParentNodeInstanceId` 与 `Depth`：调用方原先能借它们伪造子流程的父链接、绕过嵌套深度上限；这几个字段只由引擎为子流程设置，给它们赋值的代码删掉即可，要幂等启动用 `CorrelationId` 与 `ReusePolicy`
- **修复** 活动、结果处理器与指派规则拿到的 `Instance`、`NodeInstance` 改为只读视图 `WorkflowInstanceView` / `WorkflowNodeInstanceView`：原先交出的是引擎随后写回的对象，扩展代码改了状态或租户会被持久化；只读的代码不用改，要读变量与私有状态改用上下文的 `Variables` 与 `State`
- **修复** 用户任务与外部任务的书签不能再经 `IWorkflowEngine.ResumeAsync` 直接消费：原先绕过指派人与持锁工作者的校验、也不发完成事件，现在返回 `WORKFLOW_CONFLICT_003`；办理任务改用 `IWorkflowTaskService.CompleteAsync`，外部任务改用 `IWorkflowExternalTaskService.CompleteAsync` / `FailAsync`
- **调整** 工作流的引擎、定义目录、任务与外部任务服务的实现类型，`ActivityRegistry.Add` 与 `GetActivityRegistry`，实例的 `JoinStates` 与 `WorkflowJoinState`，以及 `Workflow.Database` 的实例锁与轮询类型不再公开：经 `IWorkflowEngine` 等接口与 `AddActivity<TActivity>` 使用；`WorkflowEngine.LastErrorVariable` 等常量移到 `WorkflowReservedNames`，成员名不变，只改类名
- **调整** 调度与配置的实现细节不再公开：`JobPlanner`、`InMemorySchedulingHealthContributor`、`NacosDocumentParser`，以及 `KubernetesSchedulingOptions` 的 `ResolveNamespace` / `ResolveHolder` / `ResolveApiServer` / `LeaseNameFor`；它们只在各自的包里用
- **调整** `JobRegistry`、`JobTypeRegistry`、`JobCalendars` 的 `Add` 不再公开：装配之后只读，登记作业、作业类型与日历用 `AddJob`、`AddJobType`、`AddJobCalendar`
- **调整** 持久化、本地化、缓存与消息的实现类型不再公开：三个 Provider 的仓储实现、`InMemoryUnitOfWork`、`InMemoryTable` 与 `InMemoryStore.Table`、`LeasedWorkerIdSource`、`RepositoryRegistrations.Items`、`MessageCatalog.ParseLocaleFile`、`CacheStoreDistributedCache.Translate`、领域事件的登记表、映射与派发器、三个消息代理的连接与探测成员、`OpenIdConnectMetadataCache.FailureRetryDelay`；照常经 `IRepository`、`IUnitOfWork`、`AddDomainEvent<TEvent>` 等入口使用
- **调整** `IPermissionGrantStore` 改为批量读取 `GetManyAsync(subjects, tenantId)`，权限判定把用户与全部角色一次读出；实现授予存储的 Provider 把 `GetGrantsAsync` 换成 `GetManyAsync`，单主体的 `GetGrantsAsync` 仍可调用（扩展方法）
- **新增** 授予管理的可选接口 `IPermissionGrantAdministration`，内存与数据库实现都提供：`GrantAsync` / `RevokeAsync` 与入参同序的逐项结果（撤销不存在是 `SECURITY_NOTFOUND_002`），`ListAsync(PermissionGrantQuery)` 按主体与租户（`GrantTenantFilter.Any` / `Global` / `Of(tenantId)`）过滤、分页并计数，越界为新错误码 `SECURITY_VALIDATION_005`；`InMemoryPermissionGrantStore.Grant` / `Revoke` 不再公开，`PermissionGrantRecordStore.ListAsync(subject, tenantId, skip, take)` 删除，改用接口
- **调整** 审计查询新增 `AuditQuery.Resource`（`xrn:` 文本精确匹配），数据库实现加 `(Resource, Sequence)` 索引；审计细节统一为 JSON 值：`AddAuditDetail(key, JsonNode?)`（简单值写法不变），`AuditEvent.Details` 改为 `IReadOnlyDictionary<string, JsonElement>?`，内存与数据库读回同一类型，读细节的代码改用 `GetDecimal()` / `GetString()` 等
- **调整** `AuditQuery` 的 `PrincipalId` / `TenantId` 改为显式过滤 `Principal`（`AuditPrincipalFilter`）与 `Tenant`（`AuditTenantFilter`），能只查匿名调用或平台级事件：`new AuditQuery { TenantId = id }` 改成 `new AuditQuery { Tenant = AuditTenantFilter.Of(id) }`，主体同理
- **调整** `ITenantStore.FindAsync` 返回 `Result<Maybe<TenantInfo>>`，存储不可达是 `MULTITENANCY_UNAVAILABLE_003`（Tenant 阶段以 503 结束，不再当作 500 抛出）；`ListAsync(TenantQuery)` 改为分页，逐页读到 `ContinuationToken` 为空；自己实现租户存储的 Provider 改这两个方法
- **新增** 租户管理的可选接口 `ITenantAdministration`（`UpsertAsync` / `RemoveAsync` 与入参同序的逐项结果，写后失效目录与分片缓存），内存与数据库实现都提供；`InMemoryTenantStore.Set` / `Remove` 不再公开（内存实现写入后也会失效分片缓存了），`TenantRecordStore.ListAsync(skip, take)` 删除，改用 `ITenantStore.ListAsync`
- **调整** 缓存失效统一为 `Invalidate(ids)` 加 `InvalidateAll()`，不再以 `null` 表示全部：`ITenantShardResolver`、`IAIProviderCatalog`、`DatabaseTenantStore`、`DatabasePermissionGrantStore`；`Invalidate("acme")` 改为 `Invalidate(["acme"])`，无参调用改为 `InvalidateAll()`
- **调整** `ITenantResolver.ResolveAsync` 返回 `Result<Maybe<string>>`，自定义解析器可以返回失败拒绝调用（以该错误结束，后面的解析器与默认租户不再顶替）；实现解析器的应用把返回值包进 `Result.Success(…)`
- **调整** `IMessageLocalizer` 只留 `Options`、`Find`、`Resolve(key, locale, arguments)`，其余 `Localize` / `Resolve(error, …)` 改为 `MessageLocalizerExtensions` 的扩展方法：调用方不用改，自己实现本地化器的 Provider 删掉这 5 个成员
- **调整** `IAuditSink.WriteAsync` 的契约写明不抛出：接收不下或落地失败时由实现自己丢弃、计数并告警，返回只表示已接收；自己实现接收器的 Provider 需通过一致性套件新增的用例
- **移除** `XiHan:MultiTenancy:Database:MaxListedTenants`：租户列表分页之后不再截断，删掉这个配置键
- **调整** `MessageDelivery` 改为初始化器（`new MessageDelivery { Topic = …, Envelope = …, Attempt = …, Mode = … }`），`MessageSubscription` 只保留 `(topic, mode)` 构造；`IdempotencyRecord` 不再公开，记录格式与回放不变
- **调整** 调度器的状态与历史改为只读视图：`RunsAsync` 返回 `JobRunView`（失败结果在 `Outcome`），`JobStatus.Job` 是 `JobView`；`StatusesAsync()` 改为分页的 `ListStatusesAsync(new JobStatusQuery())`，按名批量用 `StatusesAsync(names)`，`StatusAsync(name)` 不变；`new JobTriggerRequest(name, data)` 改为 `new JobTriggerRequest(name) { Data = data }`，`JobRun`、`JobOutcome`、`JobTriggerStatus`、`JobStatus` 按属性名初始化
- **调整** 调度器的批量方法中途取消不再抛出：已开始的项照常给出结果，未开始的项以 `KERNEL_CANCELLED_001` 结束；开始前已取消时仍抛出
- **移除** `IWorkflowTaskService.PendingAsync` 与 `PendingByInstanceAsync`：待办一律分页读取，改为 `QueryAsync(new UserTaskQuery { AssigneeId = … })` 或 `{ InstanceId = … }`
- **调整** 工作流的批量方法传空集合时直接返回空结果，不再开一次调用
- **调整** `IBlobStoreProvider.CreateAsync` 与 `IDataSourceProvider.CreateAsync` 以结果报告失败（`Result<IBlobStore>` / `Result<IDataSource>`），不再抛出：自己写存储或数据源 Provider 的改返回类型，拒绝定义用 `BlobStoreFailures` / `DataSourceFailures`；经注册表使用的应用不受影响
- **调整** 工作流的任务与控制请求改为初始化器：`new UserTaskCompletion(taskId, actorId) { Outcome = …, Comment = … }`，外部任务请求保留 `(taskId, workerId)`，`new WorkflowJump(instanceId, targetNodeId) { Reason = … }`、`new WorkflowVariableUpdate(instanceId) { Variables = …, Remove = … }`；`UserTaskPage`、`BlobMetadata`、`BlobPage`、`EntityColumnMapping`、`SqlSugarDiffLogData` 按属性名初始化，这些类型都不再能解构
- **调整** 待办查询的 `UserTaskQuery.Descending` 改为排序项列表 `Sorts`（`UserTaskSort` / `UserTaskSortField`，与定义、实例查询同一写法）：`Descending = true` 改成 `Sorts = [new(UserTaskSortField.CreatedAt, Descending: true)]`；状态序号 `WorkflowStatusOrder.Of` 移到 `Workflow.Abstractions` 公开一份，存储实现共用
- **调整** 字符串承载的标识（`CacheKey`、`BlobKey`、`ContainerName`、`JobName`、`WorkflowName`、`ActivityType`、`SecretName`）不再从 `string` 隐式转换：传字符串的地方写 `new JobName("cleanup")` 或 `(JobName)"cleanup"`；这些类型与 `GrantSubject`、`TriggerKey` 的 `default` 值读文本抛 `InvalidOperationException`，`PermissionGrant` 与 `TriggerKey` 拒收 `default` 成员
- **调整** 分页统一成两种形状：偏移分页 `Skip` / `Take`（`MaxTake`，页为 `Items` 与 `long Total`），续页分页 `PageSize` / `ContinuationToken`（页为 `Items` 与 `ContinuationToken`）；调度运行历史与工作流的定义、实例、待办查询的 `Limit` / `MaxLimit` 改为 `Take` / `MaxTake`，`CacheKeyQuery` 的 `Limit` / `Continuation` 改为 `PageSize` / `ContinuationToken`，`CacheKeyPage.Keys` 与 `AuditPage.Events` 改为 `Items`，分页错误的参数 `limit` 改为 `take` / `pageSize`
- **调整** 批量的逐项结果统一为与入参同序的 `Result` 列表：`BlobPutResult`、`BlobDeleteResult`、`JobTriggerResult`、`TenantRecordResult`、`MessageTranslationResult`、`PermissionGrantResult` 删除，读 `result.Outcome` 的地方直接用列表元素，要键时按下标取入参；实现 `IBlobStore` 的 Provider 改 `PutAsync` / `DeleteAsync` 的返回类型
- **修复** 分片上传句柄 `BlobMultipartUpload` 的覆盖标志改为必填的初始化成员：原先重建句柄时漏传参数会把「不覆盖」静默变成「覆盖」（S3 完成时按句柄决定条件写入），写成 `new BlobMultipartUpload(container, key, uploadId) { Overwrite = … }`；`FileSystemBlobStore` 只经 `CreateAsync` 创建（扫描已用量后才交出），`BlobStoreConformance.CreateStore()` 改为 `CreateStoreAsync()`
- **修复** 文件系统对象存储在 Linux 与 macOS 上并发的不覆盖写入（含分片上传的完成）偶发两个都成功、后写的覆盖先写的：改为先独占创建占位文件再替换内容；Windows 上仍用不替换的改名
- **调整** `SnowflakeId` 不再能逐项构造，只经 `SnowflakeId.Parse(value, epoch)` 得到（值与分量总是一致）；`SqlSugarPersistenceOptions.CommandTimeoutSeconds` 改为 `TimeSpan CommandTimeout`（缺省 `StandardCommandTimeout`），配置键 `CommandTimeoutSeconds` 不变
- **调整** `Caching.Hybrid.HybridCache` 改名 `HybridObjectCache`（与 BCL 的 `HybridCache` 不再同名），`Localization.InMemory.MessageLocalizer` 改名 `InMemoryMessageLocalizer`；Redis 缓存、Redis 消息与 Nacos 选项的用户名统一为 `UserName`，Kafka 的 `GroupId` 与 Redis 消息的 `GroupName` 统一为 `ConsumerGroup`，配置键改为 `XiHan:Messaging:Kafka:ConsumerGroup`、`XiHan:Messaging:Redis:ConsumerGroup`、`XiHan:Configuration:Nacos:UserName`（值不变，位点照常接续）
- **调整** `MessageSubscriptions` 在消息运行时启动后只读：再 `Add` 抛 `InvalidOperationException`，`All` 与 `HandlersFor` 交出只读视图；订阅照旧在 `Configure` 里用 `AddMessageHandler` 登记
- **调整** 缓存键管理的 `RemoveByPrefixAsync` 返回 `Result<long>`，空前缀或不合法的前缀返回新错误码 `CACHING_VALIDATION_004`（HTTP 400）而不是抛 `ArgumentException`；`CacheKeyQuery.Prefix` 不合法不再在构造时抛出，由 `ListKeysAsync` 以同一错误码返回；实现键管理的 Provider 在开头调 `CacheKeyQuery.ValidateRemovalPrefix`
- **调整** `LockHandle` 改为抽象基类：包外实现 `IDistributedLock` 时派生它并实现 `ReleaseCoreAsync`，基类保证并发释放也只执行一次；只经 `TryAcquireAsync` 取句柄的调用方不用改
- **调整** AI 护栏的 `InspectAsync` 改收 `GuardrailInspection`（`Direction` 与 `Messages`），`CompleteAsync` 拿到响应后再以输出方向检查一次；自写护栏改签名，只看输入的在 `Direction` 不是 `Input` 时放行。`IKnowledgeStore.SearchAsync` 改收 `KnowledgeSearch`（最低得分由存储施加），`TrimAsync` 改收 `KnowledgeTrim` 列表；自写存储按新签名实现
- **调整** `IJob.RunAsync(run, context)` 去掉与 `context.CancellationToken` 重复的令牌参数，实现里的 `cancellationToken` 改为 `context.CancellationToken`；`LeaderLease.ReleaseAsync(cancellationToken)` 收令牌并返回 `Result`（幂等，后端没删掉时返回那个失败），实现租约的 Provider 改签名
- **调整** `JobSchedule.Interval` 与 `At` 改为可空，不适用的计划为 `null`；`JobRunQuery.Trigger` 改名 `TriggerName`（与运行记录同名），新增按触发来源过滤的 `Triggers`；`IHostMonitor` 的七个方法改为 `Read…Async(cancellationToken)`，可能阻塞的读取不占调用方线程、可取消等待；`ConfigurationDocument` 与 `SecretsConfigurationOptions` 构造时复制调用方的字典，只差大小写的重复键抛 `ArgumentException`
- **调整** `UnitOfWorkOptions` 改为初始化器：`new UnitOfWorkOptions { TenantId = …, IsReadOnly = true, Connection = … }`；`IUnitOfWork.TenantId` / `IsReadOnly` 改为 `unitOfWork.Options.TenantId` / `Options.IsReadOnly`，自己实现工作单元的 Provider 实现 `Options`

### 宿主、协议与插件

- **调整** AI、协议与宿主的实现类型不再公开：AI 的对话、知识库摄入与检索、提示增强、Provider / 工具 / 提示目录的默认实现，`McpServer` 的构造与 `HandleAsync`、`McpReply`、`McpStdioCommand`，命令行内置的 `graph` / `pipeline` / `operations` / `invoke` 命令，`HttpRouteConvention.Derive` 的布尔重载、`OpenApiDocumentBuilder.Build` 的五参重载，`ProtoMessage` 的构造与 `S3ObjectStorageFeature.CreateClient`；经接口与特性使用的写法不变
- **调整** `McpTool`、`McpToolAnnotations`（提示缺省为假，只写为真的项）、`OutOfProcessPluginStatus`、`WasmPluginStatus`、`ParsedCommandLine` 改为初始化器；`new OpenApiServer(url) { Description = … }`、`new OpenApiDocumentSource(registry, options) { Permissions = … }`
- **调整** `MapXiHanOperations()` 返回 `IEndpointConventionBuilder` 而不是端点数，可以在返回值上给全部操作端点统一加 CORS、限流等约定
- **调整** `ProblemResponse`、`HealthResponse`、`FeatureHealth` 改为初始化器，按属性名赋值；响应的 JSON 不变
- **修复** `Plugins.OutOfProcess`、`Plugins.Wasm`、`Plugins.Conformance` 对 `Plugins.Protocol`（以及 Conformance 对两个宿主）改为精确版本依赖：原先单独升级其中一个包，还原能通过，运行时才缺成员；这几个包要用同一版本

### 包

- **优化** NuGet 包换用新图标

## v5.0.0-preview.2（2026-11-06）

::: warning 预览须知
- 这是预览版，安装要带 `--prerelease`；公开面多数标为 `Preview` 或 `Experimental`，正式版前仍可能调整
:::

### 宿主、协议与插件

- **修复** `invoke` 的字段选项按操作的请求 Schema 写成布尔、数字与数组，`--times 2` 进载荷是 `"times":2`；操作没有 Schema 时值仍是字符串（见[命令行](/protocols/command-line)）

### 包

- **优化** 全部包的描述与 README 重写，NuGet 包恢复图标并附更新日志链接

## v5.0.0-preview.1（2026-11-05）

::: warning 预览须知
- 这是预览版，安装要带 `--prerelease`；公开面多数标为 `Preview` 或 `Experimental`，正式版前仍可能调整
:::

### 原语与内核

- **新增** 原语层 `Primitives`：`Result` / `Result<T>`、`Error` 与错误码文法、`Maybe<T>`、`TypedId`、`InvocationContext`、清单模型、`PipelineStage`、`LifecycleState`、`Stability` 与 `[ApiLevel]`，只增不改
- **新增** 内核 `Kernel`：`AddXiHan` + `UseFeature<T>()` 装配特性，按能力 ID 求解能力图谱，`XiHan:Providers:<能力 ID>` 或 `UseProvider` 选择 Provider，启动日志打印图谱与管道
- **新增** 十一个阶段的执行管道与内置中间件：截止时间、按操作 ID 的熔断 / 限流 / 并发上限（`XiHan:Kernel:Resilience`）、按 JSON Schema 与 `IValidatableObject` 的契约校验
- **新增** 操作契约与调用器：`[Operation]`、`IOperation<TRequest, TResponse>`、`OperationRegistry`、`IOperationInvoker`；`Kernel.Generators` 生成登记代码与请求 / 响应 JSON Schema（`XHG001`–`XHG006`），程序集级 `OperationDefaults` 与只读声明
- **新增** 九态生命周期、`/health/startup|ready|live` 探针、`IHealthContributor` 与周期探测的 `PeriodicHealthContributor`，健康条目带说明、检查时刻、耗时与标量数据
- **新增** 资源绑定（`XiHan:Bindings`、`SERVICE_BINDING_ROOT`）与配置目录 `XIHAN_CONFIG_PATH` 热更新
- **新增** `IInvocationAccessor` 与调用来源 `InvocationOrigin`（协议、请求目标、远端地址、User-Agent、端点路由与名字）
- **新增** 分析器 `Kernel.Analyzers`（XH0001–XH0005）与测试基座 `Testing`
- **新增** `OutboundAddressPolicy.ConnectAsync(host, port, ct)`：不是 HTTP 但地址来自用户的连接（SMTP）用同样的规则，返回连好的 `Socket`
- **修复** `MapXiHanBlobs` 的响应带 `X-Content-Type-Options: nosniff`，写出内容时除 PDF 外带沙箱的 `Content-Security-Policy`，用户上传的 HTML、SVG 不能在应用的源上运行脚本
- **修复** 载荷解码错误的 `reason` 只写 JSON 路径，不再把请求类型的全名回给调用方
- **修复** SqlSugar 的数据库健康项与运行时数据源探测走一次数据库往返并按配置超时：连接池里有空闲连接时不再在库宕了之后报健康，服务器不回话时不再卡住启动；`persistence.sqlsugar.database` 的错误码由 `PERSISTENCE_UNAVAILABLE_003` 变成 `KERNEL_UNAVAILABLE_005`；`TestAsync` 单次上限是运行时数据源的 `HealthProbeIntervalSeconds`
- **修复** 配了从库时授予与租户目录读主库，撤销授予、停用租户的生效时间不再多出复制延迟；新增 `UnitOfWorkOptions.ReadsPrimary`
- **调整** HTTP、gRPC、MCP 入站丢弃 Baggage 里的 `xihan.tenant` 与 `xihan.principal`，这些调用方的租户只来自认证（CloudEvents 入站不变，端点权限由宿主自己加）；要按主机名或请求头选租户时登记自己的 `ITenantResolver`
- **新增** 出站地址策略 `OutboundAddressPolicy`：工作流 `Http` 活动、CloudEvents Webhook 与 S3 命名实例缺省只能连公网地址，连接时按实际 IP 判定；连本机或内网要在 `XiHan:Security:Outbound` 放行，本地开发写 `AllowLoopback: true`（见[出站地址策略](/security/outbound)）

### 子系统

- **新增** 本地化：消息键与 `key.L()`、每种语言一个 `Localization/<区域>.json`、内置 10 种区域（默认 `en-US`）、宿主按 `Accept-Language` 翻译 Problem Details；`Localization.InMemory` 与 `Localization.Database`
- **新增** 领域模型 `Domain`：实体协议接口、值对象、领域事件缓冲与规约
- **新增** 持久化：仓储、查询、工作单元与 Transaction 阶段、批量方法、雪花标识生成器；`Persistence.InMemory`、`Persistence.EntityFrameworkCore`、`Persistence.SqlSugar`（多库、分表、差异日志）与 `Persistence.Generators`
- **新增** SqlSugar 读写分离：只读工作单元读从库，其余读写走主库；从库权重归一化与周期探测，不可读的自动摘除、全部不可读时读回到主库，健康项 `persistence.sqlsugar.replicas`（见[持久化](/persistence/sqlsugar)）
- **新增** 缓存：字节存储、类型化缓存、分布式锁、Idempotency 阶段、`IDistributedCache` 适配、键管理；`Caching.InMemory`、`Caching.Redis`、`Caching.Hybrid`、`Caching.Remote`（Experimental）
- **新增** 多租户：租户解析与 Tenant 阶段、租户分片与管道外的 `TenantShardScope`；`MultiTenancy.InMemory`、`MultiTenancy.Database`
- **新增** 安全：认证处理器与 Authenticate 阶段、权限与策略、RBAC 授予、权限收窄过滤器、授予来源、条件引擎、IP 归属地；`Security.InMemory`、`Security.Database`、`Security.Jwt`、`Security.OpenIdConnect`、`Security.Ip2Region`
- **新增** 消息：CloudEvents 信封、发布与订阅（竞争消费与每个实例都收到的广播订阅）、经管道的派发、重试与死信、事务性发件箱、领域事件到消息的登记；`Messaging.InMemory`、`Messaging.RabbitMQ`、`Messaging.Kafka`（流与按时刻重放）
- **新增** 对象存储：批量写入与删除、按前缀列举、范围读取、分片上传、预签名、命名存储实例；`ObjectStorage.FileSystem`、`ObjectStorage.S3`
- **新增** 调度：作业与触发器、间隔 / cron / 一次 / 手动计划、日历、misfire、集群分发与失联恢复、领导选举、重试与执行时限；`Scheduling.InMemory`、`Scheduling.Database`、`Scheduling.Kubernetes`
- **新增** 远程配置与密钥：`Configuration.Abstractions` 的配置源（轮询重载、失败保留最后一份）与 `Configuration.Nacos`
- **新增** 审计：Observe 阶段审计中间件与查询契约；`Auditing.InMemory`、`Auditing.Database`
- **新增** 可观测性：`Observability.OpenTelemetry` 导出追踪、指标与日志，`Observability.Host` 读取进程与主机运行信息
- **新增** 工作流：JSON 定义模型、定义目录、引擎、内置活动、用户任务、补偿与事件；`Workflow.InMemory`、`Workflow.Database`
- **新增** AI：基于 `Microsoft.Extensions.AI` 的 Provider 目录、`IAIChat`、护栏、操作桥接成模型工具、知识库流水线；`AI.OpenAI`、`AI.VectorData`
- **新增** 每个领域的一致性套件 `<领域>.Conformance`，默认实现与 Provider 通过同一套用例

### 宿主、协议与插件

- **新增** 宿主 `Hosting.AspNetCore`（请求桥接、探针、本地化的 Problem Details、绕过管道端点的 `XiHan` 认证方案）与 `Hosting.CommandLine`（`help` / `graph` / `pipeline` / `operations` / `invoke`，按错误 KIND 的退出码）
- **新增** 协议适配器 `Protocols.Http`（路由推导、OpenAPI 3.1 与权限扩展）、`Protocols.Grpc`（由 Schema 推出 protobuf、`/operations.proto`）、`Protocols.Mcp`（Streamable HTTP 与 stdio）、`Protocols.CloudEvents`（入站 `/events` 与出站 Webhook）
- **新增** 插件协议 `xihan.plugin.v1` 与三种宿主：`Plugins.InProcess`、`Plugins.OutOfProcess`、`Plugins.Wasm`（Experimental），黑盒套件 `Plugins.Conformance`
- **新增** 组合包 `Profiles.Minimal`、`Profiles.Standard`、`Profiles.Full`
- **新增** 命令行工具 `xihan`：`pack` 从 `xihan.app.json` 生成 Dockerfile、Kustomize、Compose 与 Aspire 产物，`graph` / `pipeline` / `operations` / `invoke` 转发给应用
