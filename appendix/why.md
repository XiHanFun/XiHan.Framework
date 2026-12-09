来源：https://framework.docs.xihanfun.com/appendix/why

# 为什么是曦寒

.NET 上不缺应用框架。这一页回答两个问题：XiHan Framework 解决了哪些别的框架没解决好的问题，以及为此你要付出什么代价。它是选型说明，适合正在评估后端框架的团队；已经决定使用的读者可以直接去[环境与安装](/getting-started/installation)。

## 先说结论

| 情况 | 建议 |
| --- | --- |
| 中大型、长期维护、多人协作的 .NET 后端，重视依赖边界与可替换性 | 适合 |
| 多租户 SaaS、企业中后台，需要租户、权限、审计、工作流、调度这类通用能力 | 适合 |
| 同一业务要同时提供 REST、gRPC、MCP tool 或命令行 | 适合 |
| 需要第三方用其他语言写插件，或要求插件崩溃不拖垮宿主 | 适合 |
| 目标是 Native AOT 发布或冷启动敏感的服务 | 适合；不兼容 AOT 的 Provider 要换掉，或接受 JIT |
| 短期项目，只要几个 CRUD 接口 | 直接用 ASP.NET Core 最小 API 更省事 |
| 要求用到的 API 在大版本内不变 | 只用标为 `Stable` 的公开面；`Preview` 与 `Experimental` 可能在小版本调整，见本页末尾的「当前限制」 |

## 五个痛点与解法

> 图：五个常见痛点与框架给出的解法：每个解法都落在一个可以被机器检查的位置上

### 依赖关系到运行时才知道

多数模块化框架把依赖写在模块特性或基类上，谁依赖谁、缺了什么、接口版本是否匹配，要跑起来才知道。这里每个特性带一份清单，按能力 ID 声明依赖，启动日志打印解析结果：

```text
xihan.persistence.inmemory <版本> (default)
  provides persistence.relational@1
  requires kernel.hosting@1 -> xihan.kernel.core
```

内核在构建应用时求解全部清单，缺失依赖、循环、接口版本不符、同一能力多个候选都会带着双方信息报错；启动日志与命令行宿主的 `graph` 命令打印同一份已解析图。同一能力有多个 Provider 时，选择写在配置或 `UseProvider` 里，不靠注册顺序，见[能力图谱与 Provider](/startup/capabilities)。

### 横切逻辑没有固定位置

认证、租户、授权、校验、幂等、事务分别散在过滤器、拦截器、基类虚方法里，顺序靠约定。这里它们落在管道的固定阶段，任何协议进来的调用都经过同一条管道。中间件只声明自己在哪个阶段，同一阶段内的顺序由位置、前后约束与所属清单 ID 确定，启动时打印，不依赖动态代理，见[执行管道](/startup/pipeline)。

### 一个业务三份胶水

要同时提供 REST、gRPC 与 MCP，通常得写控制器、proto 与 tool 描述三份东西，还要各自维护授权与错误码。这里操作以 `[Operation]` 声明一次，源生成器产出 JSON Schema。HTTP 路由、OpenAPI 文档、gRPC 的 `.proto`、MCP 的 tool 描述、命令行参数都由同一份契约推出，授权要求与错误码在各协议上一致，见[操作契约](/web/operations)。

### 开发环境离不开基础设施

很多框架的抽象没有能用的默认实现，本地跑起来要先装数据库、Redis 和消息代理。这里每个子系统的抽象都有一个零外部依赖、容量有界的默认实现。上线时加 Provider 包与一行 `UseFeature`，对应能力的默认实现自动让位；Provider 与默认实现通过同一套一致性套件，行为差异在套件里可见，见[组合包与选包](/getting-started/profiles)。

### 架构约束靠人记

依赖方向、命名、分层这些规则写在文档里，靠代码评审记忆，三个月后就松了。这里依赖方向、包 ID 文法、命名空间、零反射、公开签名不泄漏第三方类型、XML 文档写法、消息键与语言文件的一致性都由架构测试与分析器执行，违反即 CI 失败。

## 与同类框架的对比

下面两张表只列差异点，不评价优劣。它们各自解决的问题不同，适合的团队也不同；对方的细节以其官方文档为准。

### ABP Framework

| 维度 | ABP | XiHan |
| --- | --- | --- |
| 模块化 | 模块系统，`[DependsOn]` 加生命周期钩子 | 特性 `IFeature` 加 `UseFeature<T>()` 显式组合，依赖写在清单里按能力 ID 解析 |
| 实体 | 继承 `Entity<TKey>` 等基类 | 只提供接口（`IEntity<TKey>`、`ISoftDeletable`、`IMultiTenant`），按需组合 |
| 扩展机制 | 拦截器加虚方法重写 | 固定阶段的管道中间件加源生成器 |
| 动态代理 | 运行时代理 | 不用代理，登记代码在编译期生成 |
| 包结构 | 按模块分包 | 内核只有 `Primitives` 与 `Kernel`，其余按领域分抽象包、默认实现包与 Provider 包，组合包收口 |
| 依赖注入 | 按约定自动注册 | 原生 MS DI 加显式注册，生成器产出的登记由特性显式调用 |
| 对外暴露 | 自动 API 控制器（HTTP） | 操作契约，一份契约暴露为 HTTP、gRPC、MCP、命令行 |
| 跨语言 | 无 | 规范、一致性向量与六种语言的 SDK |

### MASA Framework

| 维度 | MASA | XiHan |
| --- | --- | --- |
| 设计理念 | 云原生、微服务优先 | 部署形态中立，应用清单经 `xihan pack` 生成容器、Compose 与 Kubernetes 产物 |
| 模块化 | Building Blocks | 能力图谱加管道阶段 |
| 数据访问 | 多 ORM | `Persistence.Abstractions` 加内存默认实现，Provider 有 EF Core 与 SqlSugar |
| 可观测性 | 集成 OpenTelemetry | 内核直接基于 `System.Diagnostics` 的 `ActivitySource` 与 `Meter`，`Observability.OpenTelemetry` 只负责导出 |
| 多租户 | 内置 | `MultiTenancy.*` 子系统，管道 Tenant 阶段 |

## 换来的代价

| 代价 | 说明 |
| --- | --- |
| 写法更显式 | 每个特性要写清单；服务、权限、操作、消息处理器都要在 `Configure` 里显式登记，源生成器的登记也要显式调用 |
| 序列化要源生成 | 操作的请求与响应、领域事件的载荷要登记到 `JsonSerializerContext`；类型没有登记时生成器报 `XHG002` |
| 失败用 `Result` 表达 | 仓储、缓存、消息等端口返回 `Result` 而不是抛异常，调用方要处理失败分支 |
| 文案不写在代码里 | 面向人的文字以消息键引用，每种支持的语言一个模板文件 |
| 概念更多 | 能力 ID、清单、管道阶段、操作契约、协议适配器是新概念，团队需要时间统一认识，见[核心概念](/getting-started/concepts) |

我认为这些代价都是值得的，因为它们换来的是十年尺度上的可维护性。但如果你的项目生命周期只有几个月，这些约束就只是负担。

## 当前限制

- 公开面多数仍标为 `Preview` 或 `Experimental`，可能在小版本里调整，每次调整都在[更新日志](/changelog)写明怎么改。
- 框架不提供机器人、消息通知渠道、模板引擎、脚本引擎、搜索引擎、HTTP 客户端封装、网关、SignalR 封装、对象映射，替代做法见[常见问题](/appendix/faq)；其中消息通知、实时推送、系统设置与表结构升级并进了配套应用 [XiHan.BasicApp](https://basicapp.docs.xihanfun.com)，要现成实现可以参考它。
- Provider 覆盖面以[包参考](/packages/)列出的为准：持久化有 EF Core 与 SqlSugar，没有 MongoDB；远程配置有 Nacos，没有 Apollo 与 Vault；对象存储有文件系统与 S3 兼容服务。

## 用最小成本验证

1. 按[第一个应用](/getting-started/first-app)写一个操作，确认装配、管道与 Problem Details 的行为。
2. 运行[示例](/appendix/samples)里的 `SimpleApp`：同一份订单契约同时在 HTTP、gRPC、MCP 上服务，带租户、认证、权限、事务与发件箱，零外部设施。
3. 把其中一个默认实现换成团队要用的 Provider，确认业务代码不需要改。

## 下一步

- [设计哲学](/appendix/philosophy)：这些取舍背后的原则
