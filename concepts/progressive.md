来源：https://framework.docs.xihanfun.com/concepts/progressive

# 渐进式框架

这一页讲后端意义上的「渐进式」是什么：从最小可用开始、需要什么再加什么、默认实现到生产实现可以逐个替换；它的好处与代价；以及本框架怎样用组合包、默认实现与 Provider、可选依赖与 `Degraded` 支撑这条路，最后给出一个项目从原型长到大规模部署的演进路线。读完你能为当前阶段的项目选对起点，并知道下一步该加什么。

## 是什么

「渐进式框架」最早用来形容前端框架：可以只在页面的一小块用它，也可以用它搭整个应用，采用多少由你决定（前端意义上的说法见[视图组件站的概念总览](https://ui.docs.xihanfun.com/concepts/)）。放到后端，说的是同一个意思：

- **最小可用的起点**：不装数据库、不起消息队列，几行代码就能跑起一个能用的服务。
- **按需加包**：每项能力是独立的包，需要时才引用；不需要的不进进程，不占依赖、不增加启动时间与攻击面。
- **逐个替换**：开发期用的简单实现，上线前一个一个换成生产实现，业务代码不跟着改。
- **随时可退**：任何一层的「开箱即用」都可以拆开，换成更细的组合。

与它相对的有两种极端：一种是「全家桶」，第一天就把所有能力和基础设施装上；另一种是「从零拼装」，每个能力都自己挑库、自己写胶水。渐进式介于两者之间：组合是现成的，但每一块都可以单独拿掉或换掉。

## 解决什么问题

- **起步快**：原型阶段不必先搭数据库、缓存和消息队列，先把业务跑通。
- **用多少付多少**：依赖、启动时间、发布体积与攻击面只随真正用到的能力增长。
- **长大不推倒重来**：从单机原型到多实例部署，每一步只加包、加一行装配或改配置，而不是换框架、重写业务。
- **决定可以推迟**：用哪种数据库、哪种消息队列，等需求清楚了再定。

## 优点与代价

| 优点 | 代价 |
| --- | --- |
| 起点低，新人当天能跑起来 | 要做的选择多：该加哪个包、用哪个 Provider |
| 依赖与体积跟着需求走 | 组合多，能力之间的搭配要靠一致性测试与集成测试兜底 |
| 演进是增量的，风险小 | 容易把开发期的默认实现误当成生产可用 |
| 每一块都能单独替换 | 有些能力要等需要时才知道它存在，需要好的文档与选包指南 |

## 适用与不适用

适合：

- 规模与形态还不确定的项目：先做小，再按实际负载长大。
- 同一产品要以多种形态部署：单机版、集群版、只要几个接口的边缘服务。
- 团队边学边用，希望一次只引入一个新概念。

不适合：

- 组织已经定死一整套技术栈，只想要一个开箱就配齐、不需要选择的方案（这时直接用最大的组合，忽略可选性即可）。
- 一次性的小脚本，连最小组合都嫌多。

## 怎么取舍

- **起点选「够用的最小」**。拿不准时从 Standard 起步：它在零外部设施下就能运行，又覆盖了多数业务需要的横切能力。
- **业务只依赖能力，不依赖实现**。清单里写 `persistence.relational@1`，不写某个数据库包，这是之后能无痛替换的前提。
- **上线前替换默认实现**。默认实现是内存或文件系统，容量有界，进程重启数据就没了，多实例之间也不共享。
- **有了具体需要再加**。不为「以后可能用到」提前装 Full；需要对象存储、调度或 gRPC 时，再加对应的包。

## 本框架怎么落地

### 组合包：现成的起点

组合包是元包，只引用、不含代码，等于预先写好的一串 `UseFeature`，任何时候都可以换回逐个引用单包：

| 组合包 | 装配方法 | 包含 | 适合 |
| --- | --- | --- | --- |
| `Profiles.Minimal` | `UseMinimalProfile()` | 原语层、内核、ASP.NET Core 宿主、内存本地化 | 边缘服务、工具、插件宿主、只要几个操作的服务 |
| `Profiles.Standard` | `UseStandardProfile()` | Minimal 加领域模型，以及持久化、缓存、多租户、安全、消息的抽象与内存默认实现 | 大多数业务服务 |
| `Profiles.Full` | `UseFullProfile()` | Standard 加对象存储、调度、审计、工作流的默认实现，AI 工具目录，OpenTelemetry 导出与运行信息，HTTP、gRPC、MCP、CloudEvents 协议适配器 | 中后台、SaaS |

Minimal 与 Standard 不含协议适配器，按对外暴露的方式另加；Full 装配了协议特性，端点仍要在宿主上映射。各组合包展开后的完整 `UseFeature` 列表见[组合包与选包](/getting-started/profiles)。

### 默认实现到 Provider：逐个替换

每个子系统都有一个零外部依赖、容量有界的默认实现（清单 `role: default`）。上线前按外部设施加 Provider：引用包、`UseFeature` 加入，默认实现自动让位，业务代码不变：

| 子系统 | 默认实现 | 换成 |
| --- | --- | --- |
| 持久化 | `Persistence.InMemory` | `Persistence.EntityFrameworkCore`、`Persistence.SqlSugar` |
| 缓存与分布式锁 | `Caching.InMemory` | `Caching.Redis`、`Caching.Hybrid` |
| 消息 | `Messaging.InMemory` | `Messaging.RabbitMQ`、`Messaging.Kafka`、`Messaging.Redis` |
| 认证 | `Security.InMemory` | `Security.Jwt`、`Security.OpenIdConnect` |
| 对象存储 | `ObjectStorage.FileSystem` | `ObjectStorage.S3` |

全部子系统的对照见[组合包与选包](/getting-started/profiles)。默认实现与 Provider 通过同一套一致性套件，替换前后契约上的行为一致，选择规则见[能力图谱与 Provider](/startup/capabilities#选择-provider)。

### 可选依赖：能力晚一点到也不要紧

特性可以把一项能力声明为可选依赖（`new CapabilityRequirement(id, version) { Optional = true }`）。这项能力还没装配时，特性照常装配与启动，状态是 `Degraded` 而不是 `Ready`，健康详情里看得到是谁缺了什么；特性在 `Configure` 里用 `context.Node.IsDegraded` 跳过相关部分。等以后加入提供这项能力的包，特性自动回到 `Ready`，代码不用改。写法与健康输出见[能力图谱与 Provider](/startup/capabilities#可选依赖与-degraded)。

### 从小项目到大项目

> 图：从最小组合出发，每一步只加包、加 UseFeature 或改配置；业务能力包从第一天起就按能力声明依赖，整条路上不用改写

前四个阶段只是 `AddXiHan` 回调里的几行在变，`BillingFeature` 这样的业务能力包从头到尾不改：

::: code-group

```csharp [原型]
// 最小组合加一个协议，零外部设施
builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<HttpProtocolFeature>());
```

```csharp [业务服务]
// 持久化、缓存、多租户、安全、消息都有了内存默认实现
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<BillingFeature>());
```

```csharp [上线]
// 按外部设施加 Provider，默认实现自动让位，BillingFeature 一行不改
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<SqlSugarPersistenceFeature>()
    .UseFeature<RedisCachingFeature>()
    .UseFeature<RabbitMQMessagingFeature>()
    .UseFeature<JwtSecurityFeature>()
    .UseFeature<BillingFeature>());
```

```csharp [平台化]
// Full 组合带上对象存储、调度、审计、工作流与各协议
builder.AddXiHan(xihan => xihan
    .UseFullProfile()
    .UseFeature<SqlSugarPersistenceFeature>()
    .UseFeature<RedisCachingFeature>()
    .UseFeature<BillingFeature>());
```

:::

Provider 的连接串、端点这些外部资源经资源绑定给出，不写在代码里，见[资源绑定](/configuration/bindings)。

到了规模化阶段，变化主要在部署与配置上：

- **按节点角色拆分**：同一个应用部署成多组实例，`XiHan:Hosting:Roles` 让一组只接请求（`http`），一组只消费消息、运行调度与工作流（`worker`），两类节点各自扩容。分角色部署要用 Redis、RabbitMQ、Kafka、数据库调度这类共享的实现，见[生命周期与健康](/startup/lifecycle#按节点角色启动)。
- **产出部署物**：用应用清单 `xihan.app.json` 描述应用，`xihan pack` 生成 Dockerfile、Kustomize、Compose 与 Aspire 产物，见[应用清单与 xihan pack](/deployment/pack)。
- **接纳插件与别的语言**：第三方扩展、不可信代码或别的语言写的实现，以插件的形式在运行期接进来，见[微内核](/concepts/microkernel)与[语言中立规范与多语言 SDK](/concepts/language-neutral)。

## 何时该用，何时不该用

- **新项目**：从 Standard 加一个协议适配器起步；只要几个操作、不碰持久化的服务用 Minimal。
- **准备上线**：逐个子系统换 Provider，每换一个跑一遍集成测试；没换的默认实现要确认它的容量与「重启即丢」能接受。
- **需求明确要多协议、调度、审计、工作流**：直接用 Full，再按设施换 Provider。
- **不要提前装用不到的东西**：每多一个包，就多一份要理解、要跟进版本、要排查的东西。
- **不要让业务依赖具体 Provider**：业务包的清单只写能力，具体用哪个实现由应用的装配决定。
- **前端与业务层的渐进式**：视图组件怎样按需引入见[视图组件站的概念总览](https://ui.docs.xihanfun.com/concepts/)，中后台业务模块怎样按需启用见[基础应用站的概念总览](https://basicapp.docs.xihanfun.com/concepts/)。

## 延伸阅读

- 站内：[组合包与选包](/getting-started/profiles)、[第一个应用](/getting-started/first-app)、[能力图谱与 Provider](/startup/capabilities)、[写一个 Provider](/extending/provider)、[一致性套件与门禁](/testing/conformance)、[模块化](/concepts/modularity)、[微内核](/concepts/microkernel)
- [.NET 通用主机](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/generic-host)、[.NET 中的选项模式](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/options)（Microsoft Learn）
- [You aren't gonna need it](https://en.wikipedia.org/wiki/You_aren%27t_gonna_need_it)（维基百科英文版）
