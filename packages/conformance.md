来源：https://framework.docs.xihanfun.com/packages/conformance

# 一致性套件

全部 `<领域>.Conformance` 包与插件协议的 `Plugins.Conformance` 汇总：每个包是一组 xUnit v3 抽象测试类，Provider（或插件）的测试项目继承基类、给出被测对象，全部用例随之执行。读完这页你能找到自己要继承的基类、要实现与可覆写的成员，以及每个套件核对哪些语义。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.<领域>.Conformance`（领域见下表）与 `XiHan.Framework.Plugins.Conformance` |
| 环层 | 工具链 |
| 能力 | — |
| 特性入口 | —（抽象测试基类；个别套件自带夹具特性，如 `HashingEmbeddingFeature`） |
| 配置节 | — |
| 依赖 | 各领域的 `.Abstractions`（部分套件另引用 `XiHan.Framework.Testing`）；`xunit.v3.assert`、`xunit.v3.extensibility.core`（不引用元包 `xunit.v3`，套件包不是可执行测试项目） |
| AOT | 不兼容（测试项目不以 AOT 发布） |
| 稳定性 | Preview，`WasmPluginConformance` 是 Experimental：套件随子系统演进追加用例与夹具成员 |

## 概念

同一个抽象有默认实现与多个 Provider，文档写得再细也挡不住实现之间的语义漂移：一个把「键不存在」当失败、另一个当成功无值，应用换 Provider 时就会出错。一致性套件把契约语义写成可执行的用例，放在抽象包旁边；每个实现的测试项目继承同一个基类、只给出被测对象，跑的是同一批用例。全部通过，换实现就只改包引用与配置。

> 图：套件把契约语义写成一组抽象用例；默认实现与每个 Provider 各写一个派生类、只给出被测对象，跑的是同一批用例

套件的约定：

- **基类是抽象类**：抽象成员（`CreateStore()`、`CreateFeature()`、`StartAsync()` 等）给出被测对象；虚成员（超时、宽限、可选能力的开关）按 Provider 的特点调整。
- **依赖外部服务的场景缺省跳过**：故障注入（`CreateUnavailable…`）、多实例（`StartPeerAsync()`）、可选接口（如 `ICacheStoreInspector`）都由派生类选择是否参与；不覆写时用例显示为跳过，而不是失败。
- **时间可控**：到期、重试、租约这类用例尽量用可推进的时钟（`FakeTimeProvider`、`RewindableTimeProvider`），结果与机器快慢无关；必须走真实时间的用例给出可调的宽限。
- **只验语义，不验实现**：用例只经公开契约读写，不检查后端的数据布局。

| 套件包 | 基类 | 通过的实现 |
| --- | --- | --- |
| [AI](#ai) | `KnowledgeStoreConformance`、`AIProviderConformance` | `AI.VectorData`（知识库）、`AI.OpenAI`（聊天与嵌入） |
| [Auditing](#auditing) | `AuditTrailConformance` | `Auditing.InMemory`、`Auditing.Database` |
| [Caching](#caching) | `CacheStoreConformance`、`RateLimitStoreConformance` | `Caching.InMemory`、`Caching.Redis`、`Caching.Remote` |
| [Configuration](#configuration) | `RemoteConfigurationClientConformance`、`SecretStoreConformance` | `Configuration.Nacos`（远程配置）；框架没有密钥库 Provider |
| [Localization](#localization) | `MessageLocalizerConformance` | `Localization.InMemory`、`Localization.Database` |
| [Messaging](#messaging) | `MessageBrokerConformance`、`MessageStreamConformance`、`MessageSchedulerConformance`、`OutboxConformance` | `Messaging.InMemory`、`Messaging.Redis`、`Messaging.RabbitMQ`、`Messaging.Kafka`；发件箱另有持久化 Provider |
| [MultiTenancy](#multitenancy) | `TenantStoreConformance`、`TenantShardResolverConformance`、`TenantAdministrationConformance` | `MultiTenancy.InMemory`、`MultiTenancy.Database` |
| [ObjectStorage](#objectstorage) | `BlobStoreConformance`、`BlobStoreProviderConformance` | `ObjectStorage.FileSystem`、`ObjectStorage.S3` |
| [Persistence](#persistence) | `RepositoryConformance`、`DataSourceConformance`、`SchemaConformance`、`IdGeneratorConformance<TKey>` | `Persistence.InMemory`、`Persistence.EntityFrameworkCore`、`Persistence.SqlSugar`；标识生成器 `GuidV7IdGenerator`、`SnowflakeIdGenerator` |
| [Plugins](#plugins) | `PluginProtocolConformance`、`WasmPluginConformance` | `samples/EchoPlugin`、`samples/EchoGoPlugin`、`samples/EchoWasmPlugin` |
| [Scheduling](#scheduling) | `JobSchedulerConformance`、`JobStoreConformance`、`LeaderElectionConformance` | `Scheduling.InMemory`、`Scheduling.Database`、`Scheduling.Kubernetes`（领导选举） |
| [Security](#security) | `PermissionGrantStoreConformance`、`PermissionGrantAdministrationConformance` | `Security.InMemory`、`Security.Database` |
| [Workflow](#workflow) | `WorkflowStoreConformance`、`WorkflowEngineConformance`、`WorkflowTaskConformance` | `Workflow.InMemory`、`Workflow.Database` |

## 快速开始

测试项目是普通的 xUnit v3 项目，引用被测实现与对应的套件包：

```bash
dotnet add package XiHan.Framework.Caching.Conformance
```

继承基类、实现工厂方法即可，下面以内存缓存为例：

```csharp
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Caching.Conformance;
using XiHan.Framework.Caching.InMemory;

namespace Contoso.Caching.Tests;

public sealed class InMemoryCacheStoreConformanceTests : CacheStoreConformance
{
    protected override ICacheStore CreateStore() => new InMemoryCacheStore(new InMemoryCachingOptions(), TimeProvider.System);
}
```

`dotnet test` 之后，测试资源管理器里出现基类的全部用例。测试项目的建法、依赖真实服务时的跳过约定与插件协议的黑盒核对，见[一致性套件与门禁](/testing/conformance)；从源码或本地包源引用见[环境与安装](/getting-started/installation)。

## 详细用法

各套件的基类、要实现的成员与用例覆盖面如下。宿主类套件（消息、调度、工作流、持久化）以 [Testing](/packages/testing) 的 `TestHost` 走完整管道，被测 Provider 经 `CreateFeature()` 或 `StartAsync(...)` 交给套件。

### AI

包 ID `XiHan.Framework.AI.Conformance`（RFC-0022），命名空间按功能区分为 `.Knowledge`、`.Providers`、`.Embeddings`。

| 基类 | 被测接口 | 实现 | 覆盖 |
| --- | --- | --- | --- |
| `KnowledgeStoreConformance` | `IKnowledgeStore` | `StartAsync()` 返回 `KnowledgeStoreHost(store, dimensions, host)` | 写入与按相似度排序、`top`、按文档与元数据过滤、同 ID 重写入替换、按文档删除、按块序号裁剪、集合隔离、空集合搜索 |
| `AIProviderConformance` | `IAIProviderCatalog` 上的聊天与嵌入 Provider | `StartAsync()`（被测 Provider 是聊天与嵌入的默认）与 `StartWithoutDefaultAsync()`（目录没有默认）返回 `AIProviderHost(services, providerName, embeddingDimensions, host)`；能把聊天与嵌入的默认分开的目录再覆写 `StartWithSeparateDefaultsAsync()`，夹具以 `EmbeddingProviderName` 给出默认嵌入 Provider，不覆写时该例跳过 | 应答、嵌入维度与批量条数、缓存与 `Invalidate`、未知名字 `AI_NOTFOUND_001`；默认名：有默认时不写名字的解析与 `IAIChat` 用它，没有默认时 `AI_NOTFOUND_001`（`ai.provider.default_missing` / `ai.provider.embedding_default_missing`），分开的默认各按各的解析 |

`HashingEmbeddingGenerator`、`HashingEmbeddingGeneratorFactory` 与提供 `ai.embedding@1` 的 `HashingEmbeddingFeature` 是确定性的词袋哈希嵌入（`Kind = hashing`），让知识库 Provider 的测试不依赖外部模型。`AI.VectorData` 通过知识库套件，`AI.OpenAI` 通过 Provider 套件。

### Auditing

包 ID `XiHan.Framework.Auditing.Conformance`（RFC-0015）。基类 `AuditTrailConformance`，实现 `CreateFixtureAsync()` 返回 `AuditTrailFixture`（抽象属性 `Sink` 是被测 `IAuditSink`，`Trail` 是被测 `IAuditTrail`）。用例覆盖写入后按写入顺序读回且字段完整往返、各过滤项取交集、分页与续页令牌、不合法查询是 VALIDATION、接收器带着已取消的令牌也不抛出（ADR-0147）。用例以 trace-id 隔离数据，夹具可以共用一个存储。`Auditing.InMemory` 与 `Auditing.Database` 通过本套件。

### Caching

包 ID `XiHan.Framework.Caching.Conformance`（RFC-0006）。任何 `ICacheStore` 实现（无论提供 `caching.local` 还是 `caching.distributed`）都继承 `CacheStoreConformance`，实现 `CreateStore()`，每个用例创建一个新存储。

| 可覆写成员 | 缺省 | 用途 |
| --- | --- | --- |
| `ExpirationGrace` | 300 毫秒 | 过期用例用真实时间等待，按 Provider 的过期精度调整 |
| `SupportsRefresh` | `true` | 只在接入尚未跟上契约的外部实现时临时关掉 |
| `KeyPrefixBytes` | 0 | 夹具用加前缀的包装隔离各用例时，前缀占的 UTF-8 字节数；最长键的用例据此让出字节 |

`Key()`、`Bytes(text)`、`Text(value)` 是供派生类补充用例的辅助方法。

::: details 用例覆盖
读写与未命中、覆盖、键区分大小写、含多字节字符且 UTF-8 编码后恰好 512 字节的键完整往返（两个只差最后一个字节的键是两个条目，ADR-0274）、删除并报告是否存在、批量读写保持顺序与后写覆盖、批量的逐项过期与滑动延长、批量删除逐项结果、空批量、不存在才写只有一个赢家（含并发）、比较删、比较后重设到期（值不同、不存在、已到期都不重设）、绝对过期、滑动过期在读取时延长、大值。

基于存储的分布式锁：互斥、释放、到期与续约（释放后、到期被他人取得后续不回来；不带选项获取的句柄续约失败或抛出之后照常再续、不触发 `Lost`）；带 `LockOptions` 获取的锁按间隔自动续约且释放后不再续约，锁被他人取得、续约时存储不可达或续约没在本地到期之前完成即触发 `Lost`；等待期间持有者释放即取得，截止时仍被占用返回 `CACHING_CONFLICT_004`。这几个用例用假时钟驱动续期与等待，存储侧的过期不参与（ADR-0369）。

存储实现 `ICacheStoreInspector` 时：按前缀分页列键、读元数据与按前缀删除，每页上限越界（0、1001）返回 `CACHING_VALIDATION_003` 而边界值（1、1000）照常；不实现即跳过。
:::

提供限流存储的 Provider 另继承 `RateLimitStoreConformance`，实现 `CreateStore()` 返回被测 `IRateLimitStore`。覆盖：从空开始放行 `Burst` 个之后拒绝、剩余许可逐个减少、重试等待大于 0 且不超过补充间隔，分区互不影响，并发取许可恰好放行 `Burst` 个，一次取多个许可、不够时不扣减，等过补充间隔后再放行，许可数越界时抛出且不动分区。补充用例用真实时间等待，`ReplenishGrace`（缺省 300 毫秒）可按 Provider 调整；`Partition()` 给出用例独占的随机分区（ADR-0361）。

`Caching.InMemory`、`Caching.Redis` 与 `Caching.Remote`（适配器 + Go 插件 `samples/CacheGoPlugin`）通过 `CacheStoreConformance`；`Caching.InMemory` 与 `Caching.Redis` 通过 `RateLimitStoreConformance`，远程 Provider 不提供限流存储。

### Configuration

包 ID `XiHan.Framework.Configuration.Conformance`（RFC-0014），命名空间 `.Remote` 与 `.Secrets`。

| 基类 | 被测接口 | 实现 | 覆盖 |
| --- | --- | --- | --- |
| `RemoteConfigurationClientConformance` | `IRemoteConfigurationClient` | `CreateFixtureAsync()` 返回 `RemoteConfigurationFixture`：抽象属性 `Client` 与向远端发布文档的 `PublishAsync(namespaceName, values, cancellationToken)` | 取整份文档与版本、已知版本未变化返回无值（长轮询实现须在 `UnchangedWait` 内返回，缺省 3 秒）、再次发布后版本变化、未知命名空间 NOTFOUND |
| `SecretStoreConformance` | `ISecretStore` | `CreateFixtureAsync()` 返回 `SecretStoreFixture`：抽象属性 `Store` 与写入密钥的 `PutAsync(name, value, cancellationToken)` | 批量逐项按序返回、重复项、缺失 NOTFOUND、空集合、遮蔽的文本表示、覆盖后读新值 |

`Configuration.Nacos` 通过远程配置套件。框架没有密钥库 Provider，密钥套件由框架测试项目里的进程内实现验证；应用自己写的 `ISecretStore` 用它核对。

### Localization

包 ID `XiHan.Framework.Localization.Conformance`（RFC-0010）。基类 `MessageLocalizerConformance`，实现 `CreateLocalizer(catalogs, options)` 返回被测 `IMessageLocalizer`，实现同时必须是 `IMessageResolver`。用例覆盖回退链（精确区域 → 同语言的启用区域 → 默认区域 → 源语言）、按命中区域的文化格式化、缺模板或缺参数时退回描述、错误按键与细节翻译、按调用上下文的 Baggage 区域、同一区域里先注册的目录优先、解析器按启用列表协商调用方区域（与按上下文翻译同一区域），以及取文案先按区域、再按目录（后注册的目录有回退链上更靠前的区域的模板时，优先于先注册的目录里更靠后的区域，ADR-0286）。`Localization.InMemory` 与 `Localization.Database` 通过本套件。

### Messaging

包 ID `XiHan.Framework.Messaging.Conformance`（RFC-0009）。

| 基类 | 被测能力 | 要实现 | 可覆写 |
| --- | --- | --- | --- |
| `MessageBrokerConformance` | `messaging.queue@1` | `CreateFeature()` 返回提供该能力的特性；`ReadDeadLettersAsync(host, topic, ct)` 按自己的介质读出一个主题此刻的死信：竞争订阅的死信里能解码的信封，按进入顺序，不取走、可以反复调用，还没有死信时返回空列表 | `Configuration`；`DeliveryTimeout`（缺省 10 秒）；`RedeliveryTimeout`（缺省同 `DeliveryTimeout`：没有确认的消息要等超时才重新可见的代理把它调大，或在 `Configuration` 里把那个超时调小）；`SupportsMultipleInstances`（缺省真：两个宿主不能共用代理的 Provider 覆写为假，多实例用例跳过） |
| `MessageStreamConformance` | `messaging.stream@1` | 继承 `MessageBrokerConformance`，同样实现 `CreateFeature()` 与 `ReadDeadLettersAsync` | 同上 |
| `MessageSchedulerConformance` | `messaging.delayed@1` | `CreateFeature()` | `Configuration`；`DeliveryTimeout`（缺省 10 秒，不含排期的延迟）；`Delay`（实时用例排到多久以后，缺省 2 秒）；`FarDelay`（远在用例之后、只占排期的延迟，缺省 1 小时）；`BurstSize`（同一时刻到期的条数，缺省 250）；`UsesHostClock`（判定到期只看宿主时钟，缺省假）；`IsDurable`（排期持久，缺省假）；`Capacity`（容量上限，缺省 `null` 不跑容量用例）与 `CapacityConfiguration`（容量用例另加的配置） |
| `OutboxConformance` | 发件箱 | `CreateFeature()` 返回持久化特性（发件箱的存储经仓储） | `Configuration` |

::: details 队列与流的用例覆盖
信封属性、扩展与数据（含二进制）完整到达处理器；同一主题按发布顺序投递；主题互不串扰；批量发布逐项结果、空批量、非法主题整批拒绝；处理器失败或抛异常时重试到 `MaxAttempts`（2）后停止且不阻塞后续消息；租户、关联与追踪进入调用上下文；非法主题被发布者拒绝；发布到没人订阅的主题（单条与批量）成功；同一主题的竞争与广播订阅各收到一次、各自重试；两个宿主时广播每个实例都收到、竞争每条只有一个实例收到；竞争订阅的投递用完尝试次数后带原信封进死信、只进一次，处理成功的消息与别的主题不受牵连；处理器正在处理时停止消费，这次投递不在原位重试、不进死信，重新开始消费后再到达并处理成功（ADR-0275）；前几次尝试失败、第 `MaxAttempts` 次正在处理时停止，这一次不进死信，重新开始消费后处理器再执行一次并成功，尝试号不超过上限（ADR-0284）。靠代理一侧的计数得出尝试号的 Provider 要在放弃时把这一次退掉，否则过不了最后这条。

流套件在队列用例之上再验证：同一分区键按发布顺序投递、按时刻重放。
:::

::: details 延迟投递与发件箱的用例覆盖
延迟投递（ADR-0366）：逐项结果同序等长、空集合与不合法主题；不早于 `NotBefore` 到达且信封完整（以处理器收到时的 `ReceivedMessage.ReceivedAt` 核对）；已过期的尽快投递；同一时刻大量到期全部投递；排到没人订阅的主题照常成功；持久的排期停掉宿主再起之后照样投递；排满时整批失败、已排的照常投递；宿主时钟推进到 `NotBefore` 才投递，回拨之后不提前（`RewindableTimeProvider`：计时器按单调时间走、墙上时钟可以往回拨）。

发件箱：代理对某条消息一直抛出时按尝试上限与退避进死信，同批与排在后面的照常发出；返回失败与抛出逐轮状态相同；调用方取消回滚本轮、不计尝试；不是调用方取消的 `OperationCanceledException` 计为失败（ADR-0108）；死信行经 `OutboxDeadLetters.RedriveManyAsync` 回到待投递（进死信时间写回空值、尝试次数归零），逐项结果与入参同序，下一轮照常发出（ADR-0272）；工作单元内排期写进发件箱、到期才按主题成批发出，工作单元外交给 Provider、不写行，时钟回拨不提前发出，还没到期的行不算积压（ADR-0366）。套件登记发件箱仓储与可推进的时钟，逐轮驱动 `OutboxDispatcher`，不起后台循环。
:::

用例以 `TestHost` 走完整管道，主题常量 `OrdersTopic`、`ShipmentsTopic`、`UnsubscribedTopic`、`NoticesTopic`；`StartWithSubscriptionsAsync` 按给定订阅启动宿主，`WarmUpBroadcastAsync` 等每个实例的广播订阅都接上，`DeliveryLog` / `RecordingHandler` / `ReceivedMessage` 是套件登记的记录器（`DeliveryLog.BlockingIds` 里的消息让处理器等到调用被取消，`DeliveryLog.BlockingAttempts` 按事件 ID 指定只在哪一次尝试上等到取消），`WaitForDeadLetterAsync` 等某条消息出现在死信里。提供流能力的 Provider 只继承 `MessageStreamConformance`，不必再继承队列套件。

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Conformance;
using XiHan.Framework.Messaging.InMemory;
using XiHan.Framework.Testing;

namespace Contoso.Messaging.Tests;

public sealed class InMemoryMessageBrokerConformanceTests : MessageBrokerConformance
{
    protected override bool SupportsMultipleInstances => false;

    protected override IFeature CreateFeature() => new InMemoryMessagingFeature();

    // 读出一个主题此刻的死信，不取走：套件靠它核对哪些消息进了死信
    protected override ValueTask<IReadOnlyList<MessageEnvelope>> ReadDeadLettersAsync(TestHost host, string topic, CancellationToken cancellationToken)
    {
        var broker = host.Services.GetRequiredService<InMemoryMessageBroker>();
        return ValueTask.FromResult<IReadOnlyList<MessageEnvelope>>([.. broker.DeadLetters(topic).Select(static delivery => delivery.Envelope)]);
    }
}
```

`Messaging.InMemory`、`Messaging.Redis`、`Messaging.RabbitMQ` 通过队列套件，`Messaging.Kafka` 通过流套件；`Messaging.InMemory`、`Messaging.Redis`、`Messaging.RabbitMQ`、`Messaging.Kafka` 都通过延迟投递套件（内存实现判定到期只看宿主时钟，另跑推进与回拨时钟的用例；Redis 用服务端时间、RabbitMQ 与 Kafka 的停留由代理计时，不跑）。内存持久化、SqlSugar 的 SQLite 与 PostgreSQL、EF Core 的 SQLite 通过发件箱套件（EF Core 的上下文要把 `OutboxMessage` 放进模型）。

### MultiTenancy

包 ID `XiHan.Framework.MultiTenancy.Conformance`（RFC-0007）。

| 基类 | 实现 | 覆盖 |
| --- | --- | --- |
| `TenantStoreConformance` | `CreateStoreAsync(tenants)` 返回装好给定租户的 `ITenantStore`；种子租户 `Acme`、`Dormant` | 按 ID 查找、不存在为无值、大写的 ID 找不到小写的租户、显示名、启用标记与属性完整往返、分页列出全部租户与只列启用的租户、越界的每页条数与外来令牌被拒 |
| `TenantShardResolverConformance` | `CreateResolverAsync(tenants)` 返回 `ITenantShardResolver`；种子租户 `Sharded`、`Shared` | 分库租户解析出连接串、小写的提供者名与去前缀的透传属性；共库与未知租户为成功无值；失效单个或全部后重解析结果一致 |
| `TenantAdministrationConformance` | `StartAsync()` 返回读空租户表的 `ITenantStore`，`AdministerAsync(action)` 在一次调用里使用 `ITenantAdministration`（持久化的实现在调用的事务里写入）；可覆写 `StartPeerAsync()` 与 `PeerVisibilityTimeout` | 写入逐项同序、同一批后者覆盖前者；删除逐项报告不存在；删除的 ID 留墓碑不能再建；写入之前查过的租户在写入之后立即看见新增、停用与删除；另一个实例在时限内看见同样的变化 |

`MultiTenancy.InMemory` 与 `MultiTenancy.Database` 通过三个套件。

`TenantAdministrationConformance` 的多实例用例验证跨实例一致：`StartPeerAsync()` 在 `StartAsync()` 之后调用，返回与被测实例共用持久化与缓存后端的另一个实例的目录，另一个实例在写入之前已经查过（缓存了旧结果），要在 `PeerVisibilityTimeout`（缺省 5 秒，远小于缓存存活时间）内看见变化。默认返回 `null`，表示实现不承诺多实例一致，用例跳过。`MultiTenancy.Database` 的测试让两个宿主连同一个 SQLite 文件、登记同一个 `ICache` 实例来模拟两个实例。

### ObjectStorage

包 ID `XiHan.Framework.ObjectStorage.Conformance`（RFC-0012）。

| 基类 | 实现 | 覆盖 |
| --- | --- | --- |
| `BlobStoreConformance` | `CreateStoreAsync()` 返回 `ValueTask<IBlobStore>`（被测存储初始化好再交出）；`PlantOutsideContractAsync(container, key, content)` 绕过契约直接写一个对象；可覆写 `Container`（缺省 `conformance`） | 见下方详情 |
| `BlobStoreProviderConformance` | `CreateProvider()` 返回 `IBlobStoreProvider`，`ValidSettings()` 与 `OtherValidSettings()` 给两组可用设置 | 按定义建出的实例可读写且探测通过、未知设置键以 `OBJECTSTORAGE_VALIDATION_003` 结果拒绝（不抛出）、经注册表同定义复用 / 定义变了替换 / 批量移除逐项报告、移除后不存在、定义错误翻译为 `OBJECTSTORAGE_VALIDATION_003` 且不影响已有实例 |

::: details BlobStoreConformance 的用例覆盖
读写往返与元数据、覆盖与不覆盖、并发的不覆盖写入只有一个成功、保留前缀 `.xihan` 下的键构造时拒绝且列举跳过存储里已有的这类对象、键区分大小写与嵌套段、批量写入逐项结果、批量删除逐项结果、按前缀分页列举、范围读取、分片上传（任意顺序上传、原子完成、非法分片列表、覆盖与中止，批量放弃的逐项结果、重复与已放弃的上传、空集合、`null` 与已取消）、非法标识提前拒绝、列举的页大小越界是校验错误（`OBJECTSTORAGE_VALIDATION_005`，边界照常）、大对象流式读写。

内容类型原样存取：多种写法（含空参数、`;` 两侧的空格、空格之后还有字符的 `text/plain ;` 与引号里的 `;`），写入、读出与写回都原样，或在写入之前以 `OBJECTSTORAGE_VALIDATION_007` 拒绝且对象不存在，分片上传的发起同此。

非 ASCII 的自定义元数据值原样往返：中文、平面以外的字符、带变音符号的拉丁字母与西里尔字母、超过 45 个 UTF-8 字节的长值、非 ASCII 的文字里夹着 encoded-word，写入结果、读取、`Head`、写回另一个键与分片上传的完成都不变（ADR-0344）。
:::

`ObjectStorage.FileSystem` 与 `ObjectStorage.S3` 通过两个套件。

### Persistence

包 ID `XiHan.Framework.Persistence.Conformance`（RFC-0005）。

| 基类 | 实现 | 可覆写 |
| --- | --- | --- |
| `RepositoryConformance` | `CreateFeature()` 返回提供 `persistence.relational@1` 的特性 | `Configuration`、`ConfigureServices`、`ConfigureApp`；`EnsureTransaction`（Provider 的直接写入入口）与 `NamedConnection`（套件可用的命名连接，配置里要声明它），不覆写这两个的用例跳过；`SupportsConditionalWrites`、`SupportsLockingReads`（缺省为真，没有实现这两项可选能力的返回假，相关用例跳过）；`LockingReadsWait`（两个工作单元锁同一行时后到的是否等待，缺省为真，没有锁的 Provider 返回假） |
| `DataSourceConformance` | `CreateFeature()`；`CreateDefinition(name)`（连得上的运行时数据源，连接串末尾加分号仍连得上）与 `CreateUnreachableDefinition(name)`（连不上、带口令）；不支持运行时数据源的 Provider 两个都返回 `null` | `Configuration`、`ConfigureServices` |
| `SchemaConformance` | `CreateFeature()`；`ReadsSchema`（是否读库结构）；`CreateDefinition(name)`（指向应用自己库的运行时数据源，不支持时 `null`） | `Configuration`、`ConfigureServices` |
| `IdGeneratorConformance<TKey>` | `CreateGenerator(TimeProvider clock)` 返回 `IIdGenerator<TKey>`（`TKey : IComparable<TKey>`） | — |

::: details RepositoryConformance 的用例覆盖
读己之写与提交可见性、回滚不留痕迹、标识重复（含两个工作单元并发新增同一标识，只有一个成功）、审计字段与并发戳、更新沿用存储的创建时间、租户与删除标记、软删除与物理删除、租户必填与隔离。

过滤排序分页与计数：可空值类型与 null 的相等 / 不等按 `IS NULL` 语义，判空与取反嵌套在与 / 或条件里照常过滤；规约里字符串的 `Contains` / `StartsWith` / `EndsWith` 按字面匹配，实参里的 `%`、`_`、`[`、反斜杠、`!` 与单引号不是通配符或转义符，不断言大小写；三个方法与闭包变量、常量、列三种实参在 ASCII 字母的大小写上一致，全都区分或全都不区分；一次最多取 1000 条，更大的取出条数以 `PERSISTENCE_VALIDATION_005` 拒绝，调用里是校验结果、已做的写入回滚。

读全超过 1000 行且次序稳定、按条件更新与清除（范围、受保护的列、审计字段、并发戳、`AsModification = false`、只读拒绝、回滚）、锁行读取（两个工作单元锁同一行不丢更新、次序与缺失、只读拒绝）。

失败结果与异常回滚、Transaction 阶段之外使用仓储抛错、只读操作拒绝全部写入（单条与批量，忽略拒绝的调用仍以 `PERSISTENCE_UNEXPECTED_001` 结束）、只读操作在新作用域里调用写操作照常提交、同一作用域的嵌套调用以 `PERSISTENCE_VALIDATION_002` 结束。

`IUnitOfWork.HasTransaction`：开始与读取后为假，第一次写入后为真，提交与回滚后为假，只读工作单元恒为假；直接写入入口开启事务；绑定命名连接的工作单元只报告那个连接，与业务调用各报各的（ADR-0109）。
:::

`Fixtures` 命名空间里的 `ConformanceOrder`、`ConformanceNote`、`ConformanceItem` 等是套件自带的实体，`ConformanceFeature` 登记它们；EF Core、SqlSugar 这类需要映射的 Provider 在 `ConfigureServices` / `ConfigureApp` 里为这些实体建模。`ConformanceLease` 只在给出 `NamedConnection` 时登记到那个连接，EF Core 的 `DbContext` 模型要包含它。`RunAsync`、`FindAsync`、`ListAsync`、`CountAsync` 等静态辅助方法供派生类补充用例；`RunAsync(host, action, tenantId)` 的动作返回 `ValueTask<Result>`，可以直接写成转出仓储调用的 lambda。只读与嵌套的用例经 `ConformanceFeature` 登记的两个操作（只读的 `conformance-scripts.get`、可写的 `conformance-scripts.run`）走真实的操作契约。

`DataSourceConformance` 是运行时数据源的套件（ADR-0078），每个 `persistence.relational@1` Provider 都继承它。用例验证测试连接成功且不登记、同定义复用 / 定义变了替换 / 批量移除逐项报告、连不上返回 `PERSISTENCE_UNAVAILABLE_006` 且错误里没有连接串与口令、每个数据源一条健康项；不支持的 Provider（EF Core、内存实现）两个方法都返回 `null`，用例断言取用与测试连接返回 `PERSISTENCE_UNAVAILABLE_008`，不返回空结果冒充。SqlSugar 在 SQLite 与 PostgreSQL（`XIHAN_TEST_POSTGRES`）上都跑。

`SchemaConformance` 是库结构读取与实体目录的套件（ADR-0078），每个 Provider 都继承它。宿主登记套件的三种实体（订单登记两次），用例验证实体目录每个实体一条、标识类型 / 协议 / 主键列对、领域事件不列；读结构的 Provider 列出三张表、关键字与分页，表列表的分页越界以结果返回（`Skip` = -1、`Take` = 0 → `PERSISTENCE_VALIDATION_007`，`Take` = 1001 → `PERSISTENCE_VALIDATION_005`，经运行时数据源时不登记）而边界值照常，读到不可空的主键列，不存在的表该项 `PERSISTENCE_NOTFOUND_003`，超过 100 张整批 `PERSISTENCE_VALIDATION_005`，空集合空列表，经运行时数据源读到的结果与缺省连接一致；不读结构的 Provider 断言 `PERSISTENCE_UNAVAILABLE_008`。

`IdGeneratorConformance<TKey>` 是标识生成器自己的套件，应用自定义的 `IIdGenerator<TKey>` 也应继承它：顺序生成与多线程并发生成不重复（真实时钟）、时钟前进后标识更大（`ConformanceClock`）。

`Persistence.InMemory`、`Persistence.EntityFrameworkCore`（SQLite）、`Persistence.SqlSugar`（SQLite，设置了 `XIHAN_TEST_POSTGRES` 时另跑 PostgreSQL）通过仓储套件（内存实现没有直接写入入口、不支持命名连接，那两例跳过；SqlSugar 与 EF Core 在 SQLite 上把命名连接放在另一个库文件，SqlSugar 在 PostgreSQL 上指向同一个临时库）；`Persistence.SqlSugar` 的库结构套件另在 PostgreSQL、MySQL、SQL Server、Oracle 上跑（`XIHAN_TEST_POSTGRES`、`XIHAN_TEST_MYSQL`、`XIHAN_TEST_SQLSERVER`、`XIHAN_TEST_ORACLE`）；`GuidV7IdGenerator`（`Guid`）与 `SnowflakeIdGenerator`（`long`）通过标识生成器套件。

### Plugins

包 ID `XiHan.Framework.Plugins.Conformance`（RFC-0017、RFC-0018）：`xihan.plugin.v1` 插件的黑盒套件，以插件的构建产物目录为输入，任何语言写的插件都用它验证。依赖 `Plugins.Protocol`、`Plugins.OutOfProcess`（进程启动）、`Plugins.Wasm`（模块校验与实例）与 `Wasmtime`。

| 基类 | 稳定性 | 实现 | 可覆写 |
| --- | --- | --- | --- |
| `PluginProtocolConformance` | Preview | `PluginDirectory`：含 `xihan.manifest.json` 与 `entry` 指向的可执行文件 | `Timeout`（每次协议调用，缺省 15 秒）、`ConfigurationJson`（缺省 `{}`）、`SampleRequests`（没有样例的操作以 `{}` 调用；样例严格编码成 UTF-8，有孤立的代理项即用例以 `InvalidOperationException` 失败，不换成 U+FFFD 发出）、`ExcludedOperations`（故意崩溃或依赖宿主回调的操作）、`EnvelopeOperation`（回显交给处理器的信封的操作，缺省为空，见下文）、`VerifiesSessionToken`（缺省为真，只在插件 SDK 还没有发布校验会话令牌的版本时临时关掉，令牌用例随之跳过） |
| `WasmPluginConformance` | Experimental | `PluginDirectory`：含清单与模块文件 | `ConfigurationJson`、`SampleRequests`（同上严格编码）、`ExcludedOperations`、`TrapOperation`（故意陷阱的操作，给出时才跑陷阱后重建用例） |

::: details 进程外用例
以宿主身份启动进程：握手行合法、协商出宿主支持的版本、原语层版本相同、清单与目录里的文件一致、操作与订阅在清单声明范围内；没有共同协议版本时以 `FailedPrecondition` 拒绝；`Configure` 与 `Start` 成功，之后 `Health` 与 `WatchHealth` 的第一次推送报 `Ready` 或 `Degraded` 且健康项都已声明，`Stop` 后进程在宽限内退出；未声明的操作以 gRPC `Unimplemented` 结束；每个声明的一元操作都返回带 `status` 的应答（成功时载荷是 JSON，失败时错误码合法）；向声明的订阅投递消息得到确认；stdin 关闭后进程自行退出；不带、带错或带了两个会话令牌值的调用以 `Unauthenticated` 拒绝。

插件一侧的规则（ADR-0237）：握手的 `primitives` 取自清单、清单原文不以 BOM 开头、只声明一元操作、订阅的方式总是写出；调用次序不对以 `FailedPrecondition` 拒绝，`Start` 之前的 `Health` 报本地状态且没有健康项，`Start` 应答后是 `Ready` 或 `Degraded`；`Start` 之前的调用与投递报 `plugins.process.unavailable`（未声明的操作仍先报 `Unimplemented`）；投递找不到订阅报 `plugins.event.unsubscribed`，未知的方式、没有信封与信封的 `time` 读不出（逐条取规范向量 `plugin/envelope-times.json` 的 `invalid` 与 `plugin/sdk-envelope-times.json` 的 `unreadable`，排在找订阅之前）为 `InvalidArgument`；`InvokeStream` 第一帧不是 `start` 为 `InvalidArgument`、是 `start` 为 `Unimplemented`；配置节不是 JSON 对象时进入 `Failed`、`Stop` 后以退出码 0 退出；`Start` 之前的 `Stop` 应答后以退出码 0 退出。失败的错误都核对码、消息键、`text` 为空，`details` 按 JSON 值比较。

给了 `EnvelopeOperation` 时，向第一个订阅投递三条 `data_schema` 不同的信封（会被 URI 库改写的写法、带非 ASCII 字符的 URN、空串）都得到确认，再以 `{}` 调用那个操作，它交回的 `{"envelopes":[{"id":…,"dataSchema":…}]}` 里三条的 `dataSchema` 与投递时逐字符相同、空串那条为 `null`（用例 `HandleEvent_HandsTheDataSchemaToTheHandler`，对应运行器的 `event-envelope`，ADR-0327），没有订阅或没给时跳过。

每个用例都以两项的 `XIHAN_PLUGIN_HOST_ADDRESS`（首选端点加回环 TCP，都没人监听）启动插件。清单不得写 `contributes.pipeline`（进程外插件不能贡献中间件，宿主在发现时拒绝）。
:::

::: details Wasm 用例
在进程内实例化模块：模块是 reactor、导出与导入表符合 ABI v1、`xihan_abi_version` 返回 1；握手协商出版本 1、清单一致、声明在范围内、没有流式操作，声明了订阅 / 中间件就导出了对应函数；`xihan_configure` / `xihan_start` 成功、`xihan_health` 报可服务状态、`xihan_stop` 成功；未声明的操作以 `KERNEL_NOTFOUND_001` 的失败状态应答；每个声明的操作都返回带 `status` 的应答；订阅投递得到确认；每个贡献的中间件在 before 阶段返回合法动作（短路时带失败结果），在 after 阶段也应答；`TrapOperation` 陷阱之后，从同一个模块重建的实例重走握手、声明与首次相同，配置、启动后报可服务状态并照常应答。
:::

两个套件都不提供宿主回调服务：Wasm 套件提供的宿主导入只有 `xihan.log`，`xihan.invoke` / `xihan.publish` 返回不可用状态；回调的令牌与权限、崩溃重启由宿主实现的测试覆盖。Wasm 套件会故意触发陷阱，Windows 上影子栈强制时整个进程会 fail-fast，所以跑 Wasm 套件的测试项目在 Windows 上要设 `<CETCompat>false</CETCompat>`，否则套件先以 `PLUGINS_UNAVAILABLE_003` 拒绝。不写 .NET 测试项目时用命令 `xihan plugin verify` 核对进程外插件，用的是同一份核对逻辑（[Cli 包](/packages/cli#plugin-verify)）。`samples/EchoPlugin`、`samples/EchoGoPlugin` 通过进程外用例，`samples/EchoWasmPlugin` 通过 Wasm 用例。

### Scheduling

包 ID `XiHan.Framework.Scheduling.Conformance`（RFC-0013）。

| 基类 | 实现 | 覆盖 |
| --- | --- | --- |
| `JobSchedulerConformance` | `StartAsync(configure, configuration)` 启动装配了被测调度器的宿主并返回 `JobSchedulerHost(scheduler, poll, host)`，`poll` 轮询一次并等本周期起的运行结束（`JobSchedulerEngine.PollOnceAsync`）；轮询周期设得很长（如 3600 秒），后台循环不动作；回调 `configure` 里套件登记 `RecordingJob`、`RecordingJobLog` 与本用例的时钟，要在 Provider 装配之前应用；可覆写 `WaitTimeout`（缺省 10 秒，只防挂死） | 手动触发经管道运行并记录结果、未登记的作业、间隔计划反复运行、不允许并发时的冲突、作业异常翻译为失败、状态报告、失败重试（成功即止、次数用尽即止、每实例作业在本实例重试）、执行时限超时与取消不重试、重试策略与时限的运行时修改和恢复、运行历史的分页越界是校验错误（`SCHEDULING_VALIDATION_002`，计数不看分页）、按名批量取状态与入参同序且分页按名字读完（越界与外来令牌为 `SCHEDULING_VALIDATION_003`）、批量在开始前已取消时抛出且不改变作业 |
| `JobStoreConformance` | `CreateAsync()` 返回 `(IJobStore Store, IAsyncDisposable Host)` | 作业写入 / 查找 / 列表 / 替换 / 级联删除与快照语义、触发器全字段往返、到期抢占跨节点原子且按到期时刻与优先级排序、独占运行与阻塞 / 完成解除 / 查询 / 取消 / 清理、节点心跳与失联恢复 |
| `LeaderElectionConformance` | `CreateElection(clock)` 返回 `ILeaderElection`，选举与它产生的租约按传入的时钟判定到期（用例推进时钟，不等真实时间）；可覆写 `LeaseTimeToLive`（缺省 400 毫秒，整数秒粒度的 Provider 如 Kubernetes Lease 改为 1 秒）；`StartNodeAsync(clock, probe)` 返回 `(ILeaderElection Competitor, IAsyncDisposable Host)`：起一个调度引擎用被测选举的节点（登记套件的时钟、轮询周期设得很长、`UseFeature(probe)` 装配套件给的探针特性），`Competitor` 是与节点争同一租约、节点启动到停止期间都在服务的另一个持有者（数据库实现是同一个库上的另一个节点，进程内实现是节点自己的选举），`Host` 释放这一切（节点可能已被用例停止） | 获取、被占用时拒绝、释放后可再获取、过期后可被他人获取且原持有者续约失败、续约延长到期；应用生命周期（ADR-0094）：启动中的周期不拿租约，进入服务后竞争者放手即由节点拿到，排空中的周期释放、竞争者在租约到期之前就拿到 |

调度器用例由用例驱动时间（ADR-0074）：套件登记一个只由用例推进的时钟（`FakeTimeProvider`），引擎的到期判定、领导租约、作业的停留与执行时限都按它计时；用例推进时钟、调用 `JobSchedulerHost.PollAsync` 轮询一次再断言，不靠后台循环、也不按墙钟等待，结果与机器快慢和负载无关。等作业开始用 `RecordingJobLog.WaitAsync`，由作业的记录唤醒。`RecordingJob` 认运行数据里的 `failBeforeAttempt` 与 `delayMilliseconds`（按注入的时钟停留），用来构造重试与超时场景。作业要等时钟推进才结束时（停留、执行时限），先发起轮询或触发，等作业开始，再推进时钟，最后等调用完成。

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Conformance;
using XiHan.Framework.Scheduling.InMemory;
using XiHan.Framework.Testing;

namespace Contoso.Scheduling.Tests;

public sealed class InMemoryJobSchedulerConformanceTests : JobSchedulerConformance
{
    protected override async Task<JobSchedulerHost> StartAsync(Action<IServiceCollection> configure, IEnumerable<KeyValuePair<string, string?>>? configuration = null)
    {
        // 轮询周期设得很长，后台循环不动作，时间由用例推进
        var settings = new List<KeyValuePair<string, string?>> { new("XiHan:Scheduling:PollIntervalSeconds", "3600") };
        settings.AddRange(configuration ?? []);
        var host = await TestHost.StartAsync(static b => b.UseFeature<InMemorySchedulingFeature>(), settings, configure);
        var engine = host.Services.GetRequiredService<JobSchedulerEngine>();
        return new JobSchedulerHost(engine, engine.PollOnceAsync, host);
    }
}
```

`Scheduling.InMemory`、`Scheduling.Database` 通过三个套件，`Scheduling.Kubernetes` 通过领导选举套件（以内存 API Server 桩验证，应用生命周期用例的节点装配内存调度与 Kubernetes 选举）。领导选举的应用生命周期用例要求 `Release` 在应用不在服务状态时也真正生效：经管道释放的实现（排空与停止时管道拒绝调用）过不了。

### Security

包 ID `XiHan.Framework.Security.Conformance`（RFC-0008）。

| 基类 | 实现 | 可覆写 |
| --- | --- | --- |
| `PermissionGrantStoreConformance` | `CreateStoreAsync(grants)` 返回装好给定授予的 `IPermissionGrantStore` | `CreateUnavailableStoreAsync()`：返回一个后端不可达的存储，缺省 `null`（不可达用例跳过） |
| `PermissionGrantAdministrationConformance` | `StartAsync()` 返回读空授予表的 `IPermissionGrantStore`，`AdministerAsync(action)` 在一次调用里使用 `IPermissionGrantAdministration`（持久化的实现在调用的事务里写入） | `StartPeerAsync()`（与被测实例共用持久化与缓存后端的另一个实例，在 `StartAsync()` 之后调用，缺省 `null`）、`PeerVisibilityTimeout`（缺省 5 秒） |

授予存储的用例覆盖用户与角色授予、平台授予只对不带租户的调用生效、每个租户的授予只对带租户的调用生效、租户专属授予只对该租户生效、未知主体为空、主体与权限区分大小写、通配授予 `*` 原样返回、空存储，以及存储不可达时返回 `SECURITY_UNAVAILABLE_001` 而不是空集合。`GetManyAsync` 返回与入参等长的 `Result<IReadOnlyList<IReadOnlyCollection<string>>>`：没有授予是成功的空集合，存储故障整批失败；批量用例核对顺序、重复项、种类不串与空集合。只有进程内、读取不会失败的存储可以不覆写 `CreateUnavailableStoreAsync`。

授予管理的用例覆盖授予逐项同序且已存在的幂等成功、撤销逐项报告不存在（`SECURITY_NOTFOUND_002`）、列出按主体与范围过滤并按序数分页、分页越界为 `SECURITY_VALIDATION_005`，以及写入之前读过的判定在写入之后立即看见授予与撤销、另一个实例在时限内看见同样的变化（`StartPeerAsync()` 返回 `null` 时这一例跳过）。

`Security.InMemory` 与 `Security.Database` 通过两个套件，后者在 SQLite 上让两个宿主共用一个文件与一个 `ICache` 实例跑多实例用例。写自己的授权 Provider 时怎样继承它们，见[写一个 Provider](/extending/provider#通过一致性套件)。

::: warning 不可达的存储只让被测连接不可达
在完整的应用宿主上给不可达的存储时，不要让整个宿主的库不可达（删库、断开默认连接）：宿主里别的子系统的后台循环——工作流轮询与它的领导权、发件箱、调度、翻译加载——在服务状态下会如实报存储不可达（如 `WORKFLOW_UNAVAILABLE_001`），那是真实的故障信号。用只装被测特性的最小宿主（框架 `Security.Database` 的测试就是这样），或只让被测存储用的连接不可达。
:::

### Workflow

包 ID `XiHan.Framework.Workflow.Conformance`（RFC-0021），命名空间 `.Storage` 与 `.Engine`。

| 基类 | 实现 | 覆盖 |
| --- | --- | --- |
| `WorkflowStoreConformance` | `StartAsync()` 返回 `WorkflowStoreHost(services, host)`；存储是作用域服务，用例在 `InPartitionAsync(tenantId, …)` 开的调用里使用它们 | 定义、实例、书签与待办的读写、查询、排序、分页与分区隔离，实例锁的互斥与超时（见下方详情） |
| `WorkflowEngineConformance` | `StartAsync(configure, configuration)` 返回 `WorkflowEngineHost(services, poll, host)`，`poll` 轮询一次到期书签；可覆写 `WaitTimeout`（缺省 10 秒）、`JoinsCallerTransaction` | 各类活动与流程控制、事务与并发、查询与排序、本地化的错误（见下方详情） |
| `WorkflowTaskConformance` | 同 `WorkflowEngineConformance` 的 `StartAsync` | 会签阈值（按人数或百分比）、认领与释放、减签、撤销、退回与历史、退回发起人与重新提交、催办事件、推演不建实例、条件查询的分页结果与总数（越界是校验错误、挂起的实例的任务不出现）、任务元数据（优先级、到期、表单键）与周期提醒、外部任务的领取 / 完成 / 失败 / 锁、按创建先后限量领取与条数上限 |

::: details WorkflowStoreConformance 的用例覆盖
定义按 ID / 名字 / 版本 / 最新已发布查找、列表排序与过滤、批量写与删、级联、快照语义、书签按到期 / 种类与键 / 信号查询、可领取书签按到期时刻限量查询、待办查询的过滤 / 升降序 / 分页 / 计数且随实例状态进出、定义查询的过滤 / 分页 / 计数与关键字按字面且不跨字段匹配、实例列表的关联 ID 集合 / 只取顶层 / 关键字（标题或关联 ID）、定义查询的创建时间区间与每个排序字段的升降序、实例列表每个排序字段的升降序（次序键补成全序、标题按前 256 个字符、可空时间只比较有值的行，ADR-0102；状态按生命周期、状态变了位置随之变化，ADR-0103）、多字段排序（主次字段的组合、升降混合、含状态、分页稳定、空列表等于缺省，ADR-0104）、待办的关键字（任务标题、实例标题、定义名或关联 ID）、按分区的名字空间、分区互不可见、写入别的分区的记录即抛出、实例锁的互斥与超时（锁等待上限配置在 1 秒以内）。
:::

::: details WorkflowEngineConformance 的用例覆盖
顺序流与事件、决策与默认出边、并行与汇合、用户任务 Any / All / Sequential、转办与加签、延时与超时、信号、子流程与 ForEach、等不到父实例锁的子流程回调由轮询送达、重试与继续、挂起 / 恢复 / 取消 / 终止与补偿、定义生命周期与结果处理器、死循环保护、分区隔离（平台与租户对等：任务、信号、定义的名字空间与实例的控制和查询）。

并发的拒绝重复启动只建一个实例（套件给实例存储与锁套装饰器，Provider 要以具体类型登记它们、再以 `TryAdd` 把接口转给具体类型）、业务回滚丢弃引擎写入、办理任务随业务提交或回滚、实例锁持有到调用结束、只读调用在执行活动之前拒绝写入、轮询覆盖平台与每个启用的租户。

实例查询的分页与清理的条数越界是校验错误（`WORKFLOW_VALIDATION_002`）、目录的定义查询（摘要的一页与总数、分页越界）、实例查询只取顶层与一组关联 ID（子流程继承发起人与关联 ID、集合越界与空集合）、按实例列出全部等待点（全部书签种类、分区隔离）、目录与实例查询的排序经引擎下推且排序项越界——字段不在白名单、重复、超过上限——是校验错误（ADR-0102、ADR-0104）、按状态排序是生命周期的先后且经目录与引擎改了状态之后位置随之变化（ADR-0103）。

故障存消息键与参数并按调用方的区域本地化——发起即故障、完成任务之后活动失败、子流程故障（子实例的故障是内层原因），经存储与事件往返之后仍在——以及返回的校验错误只带消息键与参数（ADR-0105）；设计期诊断与活动描述符、`lastError`、表达式的运行期错误、子流程被取消与状态不允许操作都按调用方的区域渲染（ADR-0106）；宿主里别的发布端的消息照常确认且不当工作流事件解析（ADR-0096）。不加入调用方事务的 Provider 覆写 `JoinsCallerTransaction => false`（只读调用的用例两种 Provider 同一断言，ADR-0099）。
:::

`ConformanceLog`（兼消息代理）、`RecordActivity`、`RecordingOutcomeHandler` 是套件登记进容器的记录器、活动与结果处理器。自写宿主跑套件时，`WorkflowEngineHost` / `WorkflowStoreHost` 的释放句柄要先停宿主（应用排空：数据库工作流的轮询器释放领导权、后台循环退出，ADR-0087）再删库或删库文件；先删库再停，还在服务的宿主会如实报 `WORKFLOW_UNAVAILABLE_001`。`Workflow.InMemory` 与 `Workflow.Database` 通过三个套件，引擎与任务两个套件在装了发件箱的宿主上也通过，引擎套件在同时装了调度的宿主上也通过（调度不记告警）。

租户相关的用例经 `ITenantStore` 取租户：套件以 `TryAdd` 登记一份固定的租户目录（`t1`、`t2`、`t-other` 启用，`t-off` 停用），夹具不必装配多租户。`WorkflowEngineHost` 的 `AsTenantAsync` 以租户开一次调用（可选回滚），`PublishManyAsync` 在一个分区里批量发布。延时启动、外部任务的锁到期与重试时刻由用例推进时钟判定：`configure` 里登记手动推进的 `TimeProvider`，Provider 的引擎、存储与轮询器须从容器取时钟，不读墙钟。只读调用的用例两种 Provider 同一断言：写入在执行活动之前以 `PERSISTENCE_UNEXPECTED_001` 拒绝，调用本身成功（ADR-0099）。

事件在代理一侧记录（ADR-0096）：`Register` 把 `ConformanceLog` 登记成 `IMessageBroker`——消息 Provider 以 `TryAdd` 登记代理与直接发布者（框架的内存、RabbitMQ、Kafka、Redis 都是），先登记的记录器不被顶替；没装消息 Provider 的宿主由套件补上 `DirectPublisher`。宿主装了发件箱（`OutboxFeature`）也照常：事件随事务写进发件箱，夹具的 `InScopeAsync`、`AsTenantAsync` 在操作结束之后、`PollAsync` 在轮询之后调 `WorkflowEngineHost.DrainOutboxAsync`，把已提交的事件立即投递给记录器，回滚的不送达；同一信封按 ID 只记一次。所以应用可以在自己装着发件箱的真实宿主上跑这两个套件，不用另起不装发件箱的宿主。记录器只把工作流事件（信封来源是 `WorkflowTopics.Source`，即 `/workflow`）解析进 `Events`；宿主里别的发布端（调度的作业事件、应用自己的消息）送来的照常确认成功、不解析，主题按送达顺序记进 `OtherTopics`——调度等发布端不会因套件记告警，发件箱的投递轮次也不会因别的主题失败。记录器只记录、不消费：套件运行时宿主别的消息订阅仍收不到消息。在夹具之外操作引擎后要读事件，先调 `DrainOutboxAsync`。

## 进阶与大型项目

- **按套件拆测试类**：一个 Provider 包通过几个套件时，每个基类一个派生类，放在同一个测试项目里（如 `Caching.Redis.Tests` 同时有缓存存储与限流存储两个派生类）。
- **真实服务按环境变量接入**：依赖数据库、Redis、消息代理的套件，夹具读 `XIHAN_TEST_POSTGRES`、`XIHAN_TEST_REDIS`、`XIHAN_TEST_RABBITMQ`、`XIHAN_TEST_KAFKA` 这类变量取连接串，没设置时跳过，本地不装服务也能跑通其余用例；CI 起服务后设置变量，同一批用例在真实后端上跑。约定见[一致性套件与门禁](/testing/conformance#依赖真实服务的套件)。
- **多实例一致性**：承诺跨实例一致的 Provider（租户管理、授予管理）覆写 `StartPeerAsync()`，在测试里用两个宿主共用同一个后端模拟两个实例。
- **并行与隔离**：用例以随机键、分区、trace-id 或独立宿主隔离，夹具可以共用一个后端；不要在派生类里加全局清库的步骤。
- **超时只防挂死**：`WaitTimeout`、`DeliveryTimeout` 这类值是上限，不是等待时间；慢的 CI 机器上调大它们不会拖慢通过的用例。

## 扩展与二次开发

- **给自己的 Provider 跑套件**：继承基类、实现抽象成员，见[写一个 Provider](/extending/provider#通过一致性套件)。
- **补充 Provider 专属的用例**：在派生类里直接写 `[Fact]`，用套件的辅助方法（`Key()`、`RunAsync(...)`、`Partition()` 等）构造数据；专属用例不改变套件本身的语义。
- **给自己的抽象写套件**：照这里的形状写抽象基类，工厂方法给出被测对象、故障与多实例场景缺省跳过，放在 `<领域>.Conformance` 包里，引用 `xunit.v3.assert` 与 `xunit.v3.extensibility.core`，不引用元包 `xunit.v3`。
- **非 .NET 实现**：插件用 `xihan plugin verify` 或 `Plugins.Conformance`；远程 Provider 由宿主侧适配器接入后跑对应子系统的套件（如 `Caching.Remote` 跑 `CacheStoreConformance`）。

## 常见问题

### 不少用例显示「跳过」

是预期行为：没设置对应的 `XIHAN_TEST_*` 环境变量、没覆写 `CreateUnavailable…` / `StartPeerAsync()`、存储不实现可选接口时，相关用例跳过。发布 Provider 前在真实后端上跑一遍，确认没有该跑却被跳过的用例。

### 过期或补充类的用例在 CI 上偶尔失败

这些用例用真实时间等待，按 Provider 的精度调大 `ExpirationGrace`、`ReplenishGrace`；不要把等待写进派生类的用例里。

### 消息套件的重投用例一直超时

代理要等确认超时才把消息重新变为可见时，把 `RedeliveryTimeout` 调大到那个超时之上，或在 `Configuration` 里把代理的超时调小。

### 工作流套件报 WORKFLOW_UNAVAILABLE_001

释放顺序反了：先删了库再停宿主。让 `WorkflowEngineHost` / `WorkflowStoreHost` 的释放句柄先停宿主、再删库。

## 延伸阅读

- [一致性套件与门禁](/testing/conformance)、[测试基础](/testing/basics)、[写一个 Provider](/extending/provider)
- 包参考：[Testing](/packages/testing)
- 外部：[使用 xUnit 测试 .NET 代码](https://learn.microsoft.com/zh-cn/dotnet/core/testing/unit-testing-csharp-with-xunit)
