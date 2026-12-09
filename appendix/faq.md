来源：https://framework.docs.xihanfun.com/appendix/faq

# 常见问题

本页收集使用框架时最常遇到的问题与排查方法，按环境、装配、操作与协议、数据与安全、版本与能力范围分组。多数问题都带一个错误码，先看错误码定位方向：

> 图：排查从错误码开始：DOMAIN 段指出是哪个子系统，KIND 段决定 HTTP 状态码与命令行退出码；先分清是启动期失败还是调用期失败，再到对应章节找原因

错误码的完整规则与各 KIND 对应的 HTTP 状态码见[结果与错误处理](/web/errors)。

## 环境

### 新建的项目目标框架是 net11.0，能用吗

能。框架包以 `net10.0` 为目标，更新的 SDK 与目标框架照样能引用。想与文档示例完全一致，新建项目时加 `-f net10.0`，见[环境与安装](/getting-started/installation#环境要求)。

### 启动时控制台打印了一大段字符画，怎样关掉

那是启动横幅，打印 Logo、框架版本、应用、环境、运行时与操作系统。配置 `XiHan:Kernel:Banner:Enabled` 设为 `false` 即关闭；命令行宿主默认就不打印。

### Wasm 插件宿主在 Windows 上报 PLUGINS_UNAVAILABLE_003，或进程以 0xC0000409 退出

wasmtime 与 Windows 的用户态影子栈（CET）冲突。宿主应用、测试项目与跑一致性套件的项目都要在项目文件里设 `<CETCompat>false</CETCompat>`，见 [Wasm 插件](/plugins/wasm#windows-上关闭-cet-兼容)。Linux 与 macOS 不受影响。

## 装配

### 启动时报 KERNEL_CAPABILITY_004，说某个能力有多个候选

同一能力有两个以上显式 Provider，内核不替应用选择。在配置里指定提供者，或在代码里调用 `UseProvider`：

```json
{ "XiHan": { "Providers": { "caching.distributed": "xihan.caching.redis" } } }
```

清单 ID 写在各包页的信息表里；规则见[能力图谱与 Provider](/startup/capabilities#选择-provider)。

### 启动时报 KERNEL_CAPABILITY_001，说依赖没有提供者

某个特性的 `Requires` 里有一个必需能力，但应用没有加入任何提供它的特性。错误信息给出需求方与能力 ID，加入对应的默认实现或 Provider（`UseFeature<...>()`）即可；不需要它时把依赖标为可选。

### 引用了 Provider 包，但运行时仍在用内存实现

只引用包不会生效，还要在 `AddXiHan` 里 `UseFeature<...>()` 加入它的特性。加入后看启动日志里的能力图谱：被顶替的默认实现在该能力上标 `(not selected)`，整个被顶替的节点标 `(shadowed)`，不装配。

### 中间件要自己登记到容器吗

不用。特性里用 `context.AddMiddleware<T>(stage)` 登记的中间件，内核以单例注册进容器；应用级用 `AppBuilder.ConfigurePipeline` 或 `Pipeline.UseAt<T>` 按类型登记的，在构建应用时以单例补登记，应用自己先登记了的不覆盖。要用别的生命周期，就先自己登记。见[执行管道](/startup/pipeline)。

### 中间件里取不到主体或租户

主体在 Authenticate 阶段、租户在 Tenant 阶段之后才写入上下文。中间件要放在这些阶段之后；同一阶段内依赖另一个包中间件的产出时，用 `After<TMiddleware, TOther>()` 声明次序，不要依赖按归属清单 ID 排出的基础顺序。见[执行管道](/startup/pipeline)。

### 怎样查看最终的能力图谱与管道顺序

启动日志在 Information 级别打印两者。接了命令行宿主时运行 `graph` 与 `pipeline` 命令；代码里用 `App.DescribeGraph()` 与 `App.DescribePipeline()`。

## 操作与协议

### 编译报 XHG002

操作的请求或响应类型没有登记到本项目的任何 `JsonSerializerContext`。在项目的序列化上下文上加 `[JsonSerializable(typeof(...))]`；生成器只读本项目的上下文，别的程序集里的不算，见[操作契约](/web/operations)。

### 想防止新操作被意外暴露到全部协议

没写 `Expose`、程序集也没有缺省时，操作暴露到全部协议，包括 MCP 与 AI 工具。在项目里写一行 `[assembly: OperationDefaults(Expose = …)]`，并在 `.editorconfig` 里加 `dotnet_diagnostic.XHG004.severity = error`，让没写明暴露协议的操作编译失败，见[操作契约](/web/operations#程序集级缺省)。

### 操作没有出现在 HTTP 路由或 OpenAPI 里

逐项检查：

1. 特性的 `Configure` 调用了 `context.AddGeneratedOperations()`，项目以分析器方式引用了 `Kernel.Generators`。
2. 操作的 `Expose` 包含 `Expose.Http`；没写 `Expose` 时看程序集级 `OperationDefaults`。
3. 操作的 `Stability` 不是 `Internal`。
4. 应用加入了 `HttpProtocolFeature`，并在 `app.UseXiHan()` 之后调用了 `app.MapXiHanOperations()`。
5. 节点配置了 `XiHan:Hosting:Roles` 时，角色里有 `http`。

### 两个操作启动时报 PROTOCOLS_CONFLICT_002

两个操作推导出了同一条 HTTP 路由（方法与模板都相同），或普通端点与操作共用同一条路由，典型情况是请求都不含 `id` 的 `get` 与 `list`。用 `XiHan:Protocols:Http:Routes` 覆盖其中一条，见 [HTTP 路由与载荷](/web/routing#覆盖与前缀)。

### 调用返回 503 与 KERNEL_UNAVAILABLE_001

应用还没有就绪或正在停止。`/health/ready` 的响应里有 `status` 与应用的聚合状态 `state`；哪个特性没有就绪、启动失败的原因记录在启动日志里；映射了 `MapXiHanHealthDetails()` 时，逐个特性的状态见 `/health/details`。

### 返回 429 与 KERNEL_UNAVAILABLE_002，或 503 与 003、004

分别是限流、并发上限与熔断拒绝，来自 `XiHan:Kernel:Resilience` 的配置。限流是 429，另外两种是 503；带建议重试秒数的拒绝在响应头 `Retry-After` 里给出秒数，与 `details.retryAfter` 相同，见[弹性与限流](/common/resilience)。

### Problem Details 的 detail 总是英文

宿主按请求头 `Accept-Language` 选择区域，协商不到时用默认区域，默认是 `en-US`，可用 `XiHan:Localization:DefaultLocale` 改。应用自己的消息键要在对应语言的 `Localization/<区域>.json` 里有译文，并用 `AddMessageCatalog` 登记目录，见[全球化和本地化](/common/localization)。

### 什么时候是 401，什么时候是 403

`SECURITY_DENIED_001`（未认证）与 `SECURITY_DENIED_003`（凭据无效、过期或签名不符）是 401，并带 `WWW-Authenticate` 质询；需要二次验证的 `SECURITY_DENIED_007` 也是 401，带二次验证的质询。已认证但缺少权限（`SECURITY_DENIED_004`）或被策略拒绝（`SECURITY_DENIED_002`）是 403。见[认证](/security/authentication#凭据无效与-401-质询)与[二次验证](/security/authorization#二次验证)。

## 数据与安全

### 启动时报 KERNEL_VALIDATION_005，说权限码没有登记

操作契约的 `Permission` 引用了一个没有登记的权限码。在特性的 `Configure` 里用 `context.AddPermission(new PermissionDefinition("orders.write", "Place orders"))` 登记它，或改正拼写。

### 启动时报 KERNEL_VALIDATION_006，说要求授权而没有判定者

操作声明了权限码或策略，管道的 Authorize 阶段却没有中间件，或端点挂了授权要求而没有装配授权能力。典型情况是用 Minimal 组合写了带 `Permission` 的操作：加入安全子系统（如 Standard 组合里的 `Security.InMemory`），或去掉权限要求。

### 启动时报 SECURITY_VALIDATION_004，说策略不存在

操作契约的 `Policy` 或端点上的授权要求引用了没有注册的策略或没有登记的权限码。检查名字拼写与策略的注册，见[授权](/security/authorization#启动时核对策略引用)。

### 在后台任务里使用仓储报 PERSISTENCE_UNAVAILABLE_001

仓储只能在活动的工作单元内使用。操作调用由 Transaction 阶段自动开启工作单元；管道之外（后台循环、`IHostedFeature.StartAsync`、单例服务）用 `UnitOfWorkScope.RunAsync` 在新作用域里开工作单元，写法见[工作单元与事务](/persistence/unit-of-work#在管道外开工作单元)。

### 重启后内存里的数据都没了

`Persistence.InMemory` 是开发与测试用的默认实现，数据只在进程内且容量有界。生产环境加入 `Persistence.EntityFrameworkCore` 或 `Persistence.SqlSugar`，见[组合包与选包](/getting-started/profiles#加-provider)。

### 写入多租户实体时报 PERSISTENCE_VALIDATION_001

实体实现了 `IMultiTenant`，但当前调用没有租户。检查认证主体是否带租户声明、调用方是否在 Baggage 里给出租户，或把配置 `XiHan:MultiTenancy:RequireTenant` 打开，让没有租户的调用在 Tenant 阶段就被拒绝，见[租户解析与隔离](/multi-tenancy/resolution)。

## 版本与能力范围

### 框架能用于生产吗

能。标为 `Stable` 的公开面在大版本内不破坏；多数公开面仍标为 `Preview` 或 `Experimental`，可能在小版本里调整，每次调整都在[更新日志](/changelog)写明怎么改，换小版本前先读一遍。各版本线的支持期见[路线图](/appendix/roadmap#版本策略)。

### 框架不提供哪些能力

下列能力不由框架包装，原因是它们属于应用层需求，或 .NET 与成熟的专门组件已经覆盖。开发指南不为它们设章节。其中一部分并进了配套应用 [XiHan.BasicApp](https://basicapp.docs.xihanfun.com)，表里给出了对应页面，要现成实现可以参考。

| 能力 | 做法 |
| --- | --- |
| 机器人与消息通知渠道（邮件、短信、Telegram、钉钉、飞书、企业微信） | 应用直接使用各渠道的 SDK 或 HTTP 接口，封装成应用自己的服务；需要异步发送时经消息子系统投递。`Messaging` 是队列、流与发布订阅子系统，不是通知渠道。BasicApp 的[消息通知](https://basicapp.docs.xihanfun.com/backend/messaging)提供站内通知、邮件、短信、群机器人与 Telegram 通道 |
| 实时通信（SignalR 封装） | 直接使用 ASP.NET Core SignalR，Hub 的认证经 `XiHan` 认证方案交给内核，见[实时通信](/web/realtime)。BasicApp 的[实时推送](https://basicapp.docs.xihanfun.com/backend/realtime)是一份现成实现 |
| 网关与流量治理 | 反向代理与转发用 YARP 等专门组件；按操作的熔断、限流、并发上限由内核的 Resilience 阶段提供，见[弹性与限流](/common/resilience) |
| 模板引擎 | 直接使用 Scriban、Fluid 等模板库 |
| 脚本引擎 | 不提供。需要隔离执行第三方逻辑时用插件，见[隔离级别与清单](/plugins/overview) |
| 搜索引擎 | 直接使用 Elasticsearch、OpenSearch 等的官方客户端 |
| HTTP 客户端封装 | 使用 `IHttpClientFactory` 与 `Microsoft.Extensions.Http.Resilience` |
| 数据加解密 | 使用 `System.Security.Cryptography` 与 ASP.NET Core Data Protection。`Security` 是认证与授权子系统 |
| 对象映射 | 显式映射，或编译期生成代码的映射库，见[JSON 序列化与 Native AOT](/common/serialization) |
| 序列化封装 | 直接使用 System.Text.Json 的源生成上下文 |
| 虚拟文件系统 | 使用 .NET 的 `IFileProvider` 与嵌入资源 |
| 设置 | 使用 .NET 配置与 `IOptionsMonitor`，远程配置见[配置模型与选项](/configuration/options)。运行时可调的参数、字典与业务编号见 BasicApp 的[系统设置](https://basicapp.docs.xihanfun.com/backend/settings) |
| 声明式缓存特性 | 不提供，用 `ICacheStore`、`ICache`、`ISharedCache` 显式读写，见[缓存读写](/caching/basics) |
| 版本升级编排 | 由应用实现，需要单点执行时用调度子系统的领导选举。BasicApp 的[表结构升级](https://basicapp.docs.xihanfun.com/backend/upgrade)是一份现成实现 |
| 开发工具 | 命令行宿主的 `graph`、`pipeline`、`operations`、`invoke` 与 `xihan` 工具，见[命令行宿主](/protocols/command-line) |

## 下一步

- [路线图](/appendix/roadmap)：还没实现、计划中的能力
- [贡献指南](/appendix/contributing)：想补充一条问答，或发现文档与行为不符
