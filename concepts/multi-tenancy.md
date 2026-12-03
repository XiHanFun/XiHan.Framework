来源：https://framework.docs.xihanfun.com/concepts/multi-tenancy

# 多租户

这一页讲多租户的基本概念：租户怎样从请求里解析出来，共享表、独立 Schema、独立数据库三种隔离模型怎么取舍，数据会从哪些缝隙泄露；再对应到本框架的 Tenant 阶段、持久化层的自动租户过滤、租户分片与租户目录。读完你能为自己的系统选定隔离模型，并知道哪些地方框架替你管住了、哪些地方要自己当心。

## 概念

多租户是一套应用同时服务多个客户（租户），每个租户只能看到、改到自己的数据，彼此感觉不到对方的存在。与「每个客户部署一套」相比，它把部署、升级与运维的成本摊给所有租户，代价是隔离要靠软件来保证。

套餐、计费、租户开通与租户管理界面这些 SaaS 业务能力属于应用层，在[基础应用文档](https://basicapp.docs.xihanfun.com/concepts/)里讲；框架提供的是它们底下的租户解析、数据隔离与分库机制。

### 租户解析

每个请求都要先回答「这是哪个租户的请求」。常见的来源：

| 来源 | 例子 | 是否可信 |
| --- | --- | --- |
| 认证后的身份 | 令牌里的租户声明 | 可信，由签发方保证 |
| 子域名或路径 | `acme.example.com`、`/t/acme/...` | 只说明「想访问哪个租户」，还要核对用户是否属于它 |
| 请求头或查询参数 | `X-Tenant: acme` | 调用方可以随便写，同样要核对 |
| 进程内的上下文 | 消息上携带的租户、作业发起时的租户 | 可信，由系统自己写入 |

解析出租户之后还要核对：租户存在吗、启用了吗。整个调用期间租户只解析这一次，之后的代码只读结果，不必各自去猜。

### 隔离模型

> 图：三种隔离模型：越往右隔离越强、每个租户的成本与运维负担越高，常见做法是共享表打底、个别大客户独立库

- **共享表 + 租户列**：所有租户共用一套表，每张租户数据表多一列租户 ID，每条查询都带上租户条件。成本最低、升级最简单，隔离完全依赖代码不漏条件。
- **独立 Schema**：同一个库里每个租户一套表。隔离比租户列强，但 Schema 数量多了以后，升级与连接管理都变复杂。
- **独立数据库**：每个租户一个库，甚至一个实例。隔离最强，便于按租户备份、迁出、满足合规要求；代价是成本、连接数与表结构升级的编排。

它们可以混用：大多数租户共享表，签了独立部署条款的大客户单独一个库。

### 数据泄露的缝隙

多租户系统最严重的缺陷是 A 租户看到 B 租户的数据。漏洞往往不在主流程，而在这些地方：

- **绕过数据访问层的查询**：手写 SQL、报表直连、批处理脚本，忘了加租户条件。
- **缓存**：键里没有租户，A 租户的结果被 B 租户读到。
- **后台任务与消息**：没有请求上下文，租户丢了或用错了。
- **信任了调用方自报的租户**：请求头里写个别人的租户 ID 就进去了。
- **全局唯一约束**：在共享表上按业务编号建唯一索引，B 租户新建时撞上 A 租户的编号，从报错里得知它存在。
- **文件、搜索索引、导出文件**：存储路径或索引里没有租户维度。
- **连接选错库**：分库时取连接的逻辑出错，退回了默认库，把租户数据写进了公共库。

### 解决什么问题

- 一套代码、一次部署服务大量客户，按租户摊薄成本。
- 新客户开通只是加一条租户记录，不需要部署新环境。
- 统一升级：所有租户同时用上新版本。

## 优缺点与适用场景

| 优点 | 缺点 |
| --- | --- |
| 部署、升级、运维成本由所有租户分摊 | 隔离靠软件保证，一处疏漏就是越权 |
| 开通快，租户只是一条记录 | 大租户可能拖慢所有人 |
| 资源利用率高 | 按租户定制、按租户备份恢复都更难 |
| 统一的数据便于平台级统计 | 合规要求高的客户可能不接受共享存储 |

适合：面向多个企业客户的 SaaS、内部多个事业部共用的平台、需要快速开通大量相似客户的系统。

不适合：只有一个客户的系统（多租户只增加复杂度）；每个客户都要求深度定制代码或独立发版的场景（更适合每客户一套部署）。

## 怎么取舍

| 情况 | 建议 |
| --- | --- |
| 租户多、单个租户数据量不大 | 共享表 + 租户列 |
| 少数大客户要求物理隔离、独立备份 | 在共享表之上，给这些租户单独配库 |
| 所有租户都要求物理隔离、租户数不多 | 独立数据库，表结构升级要有工具编排 |
| 租户随配置发布、只有一个实例 | 租户目录放在配置里 |
| 租户在后台开通与停用，或多实例部署 | 租户目录放进数据库，并让缓存跨实例失效 |

建议：

- 网络调用方的租户只从认证得到，按域名或请求头选租户时必须核对调用方属于这个租户。
- 租户过滤放在数据访问层统一做，业务代码不要自己拼租户条件。
- 实体主键用全局唯一的标识（如 GUID），业务编号的唯一约束带上租户列。
- 缓存键、文件路径、搜索索引、导出文件都带租户。
- 分库取连接失败时让请求失败，不要退回默认库。

## 本框架怎么落地

### Tenant 阶段

> 图：租户在每次调用里解析一次、核对一次，写进安全上下文；工作单元与仓储据此过滤数据，配了分片的租户连到自己的库

执行管道的 Tenant 阶段在 Authenticate 之后、Authorize 之前，每次调用解析一次租户：

1. 按顺序调用租户解析器：先 `ClaimTenantResolver` 读已认证主体的租户声明（类型由 `TenantClaim` 决定，缺省 `tenant`），再 `BaggageTenantResolver` 读 Baggage `xihan.tenant`；应用自己的 `ITenantResolver` 按登记先后排，在依赖 `multitenancy.context` 的特性里登记时排在它们之后，见[租户解析](/multi-tenancy/resolution#解析流程)。
2. 都没有时用 `DefaultTenant`；仍没有而 `RequireTenant` 为真时拒绝调用。
3. 校验租户 ID 文法（小写字母、数字与 `.`、`_`、`-`，最长 64 个字符），再按 `ValidateAgainstStore`（缺省开启）查租户目录：不存在、已停用、目录不可达各有错误码。
4. 写进安全上下文，读取只有一个入口：`context.GetSecurity().Tenant`。框架没有全局的「当前租户」访问器。

HTTP、gRPC、MCP 的网络入站不收 Baggage 里的 `xihan.tenant`：调用方自己写的值不作数，租户只来自令牌或 ApiKey 的声明。Baggage 里的租户只来自进程内：消息派发时取信封的 `xihantenant`，作业与工作流带上发起时的租户。配置节是 `XiHan:MultiTenancy`，解析流程与错误码见[租户解析与隔离](/multi-tenancy/resolution)。

### 自动租户过滤

实体实现 `IMultiTenant` 就成了租户数据：

```csharp
using XiHan.Framework.Domain.Entities;

public sealed class Invoice : IEntity<Guid>, IMultiTenant
{
    public Guid Id { get; set; }

    // 新增时由持久化 Provider 写入当前租户，调用方不用赋值
    public string TenantId { get; set; } = string.Empty;

    public decimal Amount { get; set; }
}
```

Transaction 阶段用安全上下文里的租户开工作单元（`UnitOfWorkOptions.TenantId`），仓储据此：

- 新增时写入当前租户；没有租户的调用新增多租户实体会失败。
- 查询只返回当前租户的行；没有租户的调用看不到任何多租户实体。
- 更新、删除别的租户的实体，与实体不存在一样返回 `PERSISTENCE_NOTFOUND_001`。
- 租户列只在新增时写入，不能借更新把实体搬到别的租户。

过滤由仓储显式施加在每个查询上，不依赖 ORM 的全局过滤器。绕开仓储时要留意：EF Core 的 `DbContext` 在工作单元里自动按租户过滤，SqlSugar 要从 `VisibleAsync` 起手才带上租户条件，直接用 `ISqlSugarClient` 时条件要自己加，见[仓储读写](/persistence/repositories#软删除与租户过滤)。租户目录、权限授予、审计记录这类平台数据不实现 `IMultiTenant`，不受当前租户过滤。

### 分库：租户分片

能力 `multitenancy.sharding@1` 让个别租户的数据落进自己的库：给租户的属性配 `ConnectionString`（可选 `DatabaseProvider`），缺省的 `TenantStoreShardResolver` 就从中推出 `TenantShard`。Tenant 阶段解析一次分片写进调用上下文，持久化 Provider 创建客户端时按它选连接：

- 分片解析失败时调用失败（`MULTITENANCY_UNAVAILABLE_002`，HTTP 503），不降级为共库，避免把租户数据写进公共库。
- SqlSugar 让多租户实体走分片连接、平台表仍走默认连接；EF Core 一个 `DbContext` 一个连接，整个上下文切到分片。
- 租户库的建表与升级由应用负责，框架的建表开关只作用于默认连接；不经管道的代码用 `TenantShardScope` 显式绑定分片。

框架只做库级与行级隔离；独立 Schema 不内置，可以把 Schema 名写进 `Shard.<key>` 属性，由持久化 Provider 的配置回调处理。细节见[租户分片与分库](/multi-tenancy/sharding)。

### 租户目录

| 包 | 租户存在哪里 | 适合 |
| --- | --- | --- |
| `MultiTenancy.InMemory`（`Profiles.Standard` 已带） | 启动时从 `XiHan:MultiTenancy:Tenants` 装载，最多 `MaxTenants`（缺省 1000）个 | 租户随配置发布、单实例 |
| `MultiTenancy.Database` | 表 `TenantRecord`，经持久化 Provider 读写 | 后台开通与停用、多实例部署 |

数据库目录的查找结果经 `ICache` 按租户缓存，写入时按代数失效；多实例部署装上 Redis 与两级缓存后，一个实例停用租户，其他实例立即生效。删除是软删除，被删的 ID 不能再用来新建，防止新租户接手旧租户留下的数据。管理租户用 `ITenantAdministration`，见[数据库租户目录](/multi-tenancy/database)。

### 其他地方的租户

| 位置 | 框架的处理 |
| --- | --- |
| 消息 | 发布时补上信封扩展 `xihantenant`，处理器的调用据此解析租户，仓储照常过滤 |
| 幂等键 | 按（租户、主体、键）去重，不同租户的同名键互不影响 |
| 缓存 | 不自动按租户隔离，键里要自己带租户，见[缓存](/concepts/caching) |
| 发件箱 | 带分片的调用里，发件箱行与业务写入在同一个事务，落在哪个库由持久化 Provider 决定 |

### 框架不提供的

| 框架不提供 | 应用可以这样做 |
| --- | --- |
| 套餐、计费、配额、租户管理界面 | 由应用实现，见[基础应用文档](https://basicapp.docs.xihanfun.com/concepts/) |
| 按子域名或请求头解析租户 | 写自己的 `ITenantResolver`，并核对调用方属于这个租户 |
| 独立 Schema 的隔离 | 经 `Shard.<key>` 属性透传，在 Provider 的配置回调里切换 |
| 租户库的建表与升级编排 | 用 `TenantShardScope` 逐个连到租户库执行 |
| 跨租户的查询开关 | 平台级统计用 Provider 客户端直接查询，并只开放给平台账号 |

## 常见问题

### 后台任务里查不到数据

不经管道的代码没有安全上下文，也就没有租户，仓储看不到任何多租户实体。把任务写成[作业](/scheduling/jobs)，或在建工作单元时显式给出租户，见[工作单元与事务](/persistence/unit-of-work)。

### 平台管理员要看所有租户的数据

不要通过 `DefaultTenant` 或关闭目录核对来绕过隔离。平台级的统计用 Provider 客户端直接查询，并只授权给平台账号；要以某个租户的身份操作，由登录服务核对权限后换发带该租户声明的令牌。

### 某个租户要迁到独立库

先建好租户库并导入它的数据，再给租户属性配上 `ConnectionString`。经租户管理写入后，下一次调用就按新分片选连接；迁移期间可以先停用这个租户，避免两边同时写。

### 不需要多租户的应用要关掉它吗

不用。实体不实现 `IMultiTenant` 就不受租户过滤，没有租户声明的调用就是无租户调用，`RequireTenant` 缺省为假。

## 延伸阅读

- 站内：[租户解析与隔离](/multi-tenancy/resolution)、[租户分片与分库](/multi-tenancy/sharding)、[数据库租户目录](/multi-tenancy/database)、[仓储读写](/persistence/repositories)、[执行管道](/startup/pipeline)、[MultiTenancy.Abstractions 包](/packages/multitenancy-abstractions)
- 相关概念：[领域驱动设计](/concepts/ddd)、[缓存](/concepts/caching)、[事件驱动](/concepts/event-driven)、[管道与中间件](/concepts/middleware)
- 基础应用的 SaaS 能力：[基础应用文档](https://basicapp.docs.xihanfun.com/concepts/)
- [多租户 SaaS 模式](https://learn.microsoft.com/zh-cn/azure/azure-sql/database/saas-tenancy-app-design-patterns)、[多租户解决方案的体系结构方法](https://learn.microsoft.com/zh-cn/azure/architecture/guide/multitenant/overview)
- [EF Core 中的多租户](https://learn.microsoft.com/zh-cn/ef/core/miscellaneous/multitenancy)
- 维基百科：[多租户技术](https://zh.wikipedia.org/wiki/多租户技术)
