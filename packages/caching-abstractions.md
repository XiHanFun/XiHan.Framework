来源：https://framework.docs.xihanfun.com/packages/caching-abstractions

# XiHan.Framework.Caching.Abstractions

缓存子系统的抽象包：字节存储 `ICacheStore`、类型化缓存 `ICache` / `ISharedCache`、序列化器、分布式锁、Idempotency 阶段中间件、限流存储与限流中间件、`IDistributedCache` 适配都在这里；在特性里用缓存或锁、或者写自己的缓存 Provider 时引用它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Caching.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `caching.local@1`、`caching.distributed@1`（`CachingCapabilities`），本包不提供 |
| 特性入口 | 无，服务由 Provider 的特性登记 |
| 配置节 | `XiHan:Caching:Idempotency`、`XiHan:Caching:RateLimiting`（由提供 `caching.distributed` 的 Provider 读取） |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`；`Microsoft.Extensions.Caching.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions` |
| AOT | 兼容；`JsonCacheSerializer.CreateReflectionBased()` 标了 `RequiresUnreferencedCode` / `RequiresDynamicCode`，AOT 下不可用 |
| 稳定性 | Stable；`CacheStoreDistributedCache` 与 `AddXiHanDistributedCache`、键管理与变更通知类型、`GenerationCache<T>` 系列、`InFlightLoadTable` 与 `InFlightLoad`、`LockOptions` 与带选项的获取、`LockHandle.Lost` / `ExpiresAt`、`CacheSerializerRegistration.AddTypeInfo` 与 `CacheTypeInfoSource`、限流的全部类型（`XiHan.Framework.Caching.Abstractions.RateLimiting`）为 Preview |

## 概念

缓存的一般概念见[缓存](/concepts/caching)，本框架怎样组织缓存见[缓存读写](/caching/basics#概念)。

子系统只有一个存储契约 `ICacheStore`：读、写、不存在才写（`TryAddAsync`）、删、比较删（`TryRemoveAsync`）、比较后重设到期（`TryRefreshAsync`）六个原子操作，加上批量的 `GetManyAsync` / `SetManyAsync` / `RemoveManyAsync`。Provider 只实现这一个接口，其余都由本包建在它之上：

- `SerializingCache` 把存储与 `ICacheSerializer` 组合成 `ISharedCache`，跨进程的 Provider（Redis、Remote）直接用它。
- `StoreDistributedLock` 用 `TryAddAsync` 写入 `lock:<资源>` 与唯一令牌、用 `TryRemoveAsync` 按令牌释放、用 `TryRefreshAsync` 按令牌续约，任何存储都能复用；带 `LockOptions` 的获取在其上加了等待、本地到期、自动续期与失锁通知。
- `IdempotencyMiddleware` 用 `TryAddAsync` 写「处理中」标记，用 `SetAsync` 写完成记录，用 `TryRemoveAsync` 清理。
- `CacheStoreDistributedCache` 把 .NET 的 `IDistributedCache` 架在存储上。
- `GenerationCache<T>` 架在 `ICache` 上：按范围失效、丢弃失效之前开始的读取的读穿缓存区，框架的授予缓存与租户目录缓存用它。

限流要原子地读改写一个分区的状态，存储契约做不到，所以另有一个可选的契约 `IRateLimitStore`：提供它的 Provider（内存、Redis）用 `AddRateLimiting` 登记存储与按配置规则判定的两个限流中间件。本包还有两个给管理界面的可选接口（`ICacheStoreInspector`、`ICacheInspector`）和一个给两级缓存的变更通知接口（`ICacheChangeFeed`），存储或缓存能做就实现，业务代码不依赖它们。

> 图：抽象包按命名空间分区：Provider 实现 Stores 里的 ICacheStore（可选再实现 IRateLimitStore），其余各区都由本包建在它之上

同领域的包怎样选：

| 包 | 提供 | 适合 |
| --- | --- | --- |
| 本包 | 契约与建在契约上的通用实现 | 写特性、写 Provider |
| [Caching.InMemory](./caching-inmemory) | 两个能力的默认实现，进程内 | 单实例、开发、测试（`Profiles.Standard` 已装配） |
| [Caching.Redis](./caching-redis) | `caching.distributed`，Redis | 多实例部署 |
| [Caching.Hybrid](./caching-hybrid) | `caching.local`，L1 + L2 两级 | 多实例、读多写少 |
| [Caching.Remote](./caching-remote) | `caching.distributed`，进程外插件 | 后端由 .NET 以外的语言实现（Experimental） |

## 快速开始

```bash
dotnet add package XiHan.Framework.Caching.Abstractions
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。特性要用缓存时：

- 在清单的 `Requires` 里声明 `new CapabilityRequirement(CachingCapabilities.Local, CachingCapabilities.Version)`（进程内缓存）或 `CachingCapabilities.Distributed`（共享缓存、锁、幂等）。
- 从容器取 `ICache`、`ISharedCache`、`ICacheStore` 或 `IDistributedLock`。

完整的可运行例子见[缓存读写](/caching/basics#快速开始)。只需要一个能跑的缓存时直接用 `Profiles.Standard`，不必单独引用本包。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `ICacheStore` | 字节级存储，Provider 实现；返回的字节不可修改 |
| `ICache` | 类型化缓存：`GetAsync<T>`、`SetAsync<T>`、`RemoveAsync`、`GetOrCreateAsync<T>` 与批量方法；`Store` 暴露底层存储 |
| `ISharedCache` | 跨进程共享的 `ICache`（`caching.distributed`） |
| `SerializingCache` | `ICacheStore` + `ICacheSerializer` 组成的 `ISharedCache` |
| `InFlightLoadTable`、`InFlightLoad` | 同键并发回源的在途表：`RunAsync(key, load, ct)` 键上没有在途的回源就登记并执行 `load`、有就等它；`Supersede(key)` / `Supersede(keys)` / `SupersedePrefix(prefix)` 让在途的回源脱钩；`Count` 是在途的条数。`load` 收到的 `InFlightLoad` 用 `IsSuperseded` 给异步的写回核对、`TryWrite(state, write)` 给同步的写回 |
| `CacheKey` | 键：非空、无空白与控制字符、不含孤立的代理项、UTF-8 编码后不超过 `MaxBytes`（512 字节）、区分大小写；从字符串显式转换；`IsValid`、`IsValidPrefix`（允许空）、`Validate` |
| `CacheEntryOptions` | 过期：`Expires(ttl)`、`Sliding(window)`、`Default`（Provider 默认存活时间），二选一，`Validated()` 校验组合 |
| `CacheEntry` | `ICacheStore.SetManyAsync` 的一项：键、值、该项自己的过期选项 |
| `ICacheSerializer`、`JsonCacheSerializer` | 值序列化；`JsonCacheSerializer` 要求选项带 `TypeInfoResolver`，`CreateReflectionBased()` 是反射版 |
| `CacheSerializerRegistration` | `TryAddJsonSerializer(services)` 供 Provider 按已有登记选序列化器（应用登记的 `ICacheSerializer` 优先，其次用应用的 `JsonSerializerOptions` 并入组件的类型元数据，都没有返回 `false`）；`AddTypeInfo(services, resolver)` 供组件登记自己放进缓存的类型的源生成上下文，同一个解析器只登记一次 |
| `CacheTypeInfoSource` | `AddTypeInfo` 在容器里的登记（`Resolver`）；应用自己登记 `ICacheSerializer` 时从容器取出并进自己的解析器 |
| `GenerationCache<T>`、`GenerationCacheKey`、`GenerationCacheEntry<T>` | 按范围失效的读穿缓存区：`GetOrLoadManyAsync(keys, load)` 批量读、未命中一次查源，`InvalidateAsync(scopes)` / `InvalidateAllAsync()` 换代数让范围或整个区失效；键是（范围，条目），`ForScope(scope)` 只有范围；`GenerationCacheEntry<T>`（`Region`、`Scope`、`Value`）是跨进程缓存里的存储形状 |
| `IDistributedLock`、`LockHandle`、`StoreDistributedLock`、`DistributedLockExtensions` | 租约锁：`TryAcquireAsync(resource, ttl)` 返回 `Maybe<LockHandle>`，结果式的 `AcquireAsync` 被占用时返回 `CACHING_CONFLICT_001`；句柄 `ReleaseAsync` / `DisposeAsync` 释放，`TryExtendAsync` 续约，`Lost` 是失锁通知、`ExpiresAt` 是本地到期 |
| `LockOptions` | 带选项获取的存活时间、等待（`WaitTime`、`RetryInterval`，`DefaultRetryInterval` 为 100 毫秒）与自动续期（`RenewInterval`，小于存活时间的一半），交给 `TryAcquireAsync` / `AcquireAsync(resource, options, clock, loggerFactory, ct)` |
| `IdempotencyMiddleware`、`IdempotencyOptions` | Idempotency 阶段：按 Baggage `xihan.idempotency-key` 去重，回放结果与操作的响应；`WasReplayed(context)` 判断结果是否来自回放 |
| `CacheStoreDistributedCache`、`DistributedCacheServiceCollectionExtensions` | `IDistributedCache` 适配（构造收 `ICacheStore` 与 `TimeProvider`）；`AddXiHanDistributedCache(services, store)` 用 `TryAdd` 登记，应用已有的登记不覆盖，`TimeProvider` 取容器里的、没有时用系统时钟 |
| `ICacheStoreInspector`、`CacheKeyQuery`、`CacheKeyPage`、`CacheEntryInfo` | 可选的字节条目键管理：按前缀分页列键、读字节数与剩余存活、按前缀删除 |
| `ICacheInspector`、`CachedObjectInfo` | 可选的对象条目键管理：进程内对象缓存的条目不在字节存储里，由它列出 |
| `ICacheChangeFeed`、`CacheChange` | 可选的变更通知：本实例与其他实例对共享存储的写入与删除，用来失效本地副本 |
| `IRateLimitStore`、`RateLimit`、`RateLimitDecision` | 限流存储：`AcquireAsync(partition, limit, permits)` 在一个分区上原子地取许可；额度 `RateLimit`（`PermitLimit`、`Period`、`Burst`、`IntervalMicroseconds`，判定按 GCRA 的 `Acquire`）；判定带 `IsAllowed`、`Remaining`、`RetryAfter`、`ResetAfter`，`ToError(id)` 给出 `KERNEL_UNAVAILABLE_002` |
| `RateLimitRule`、`RateLimitDimensions`、`RateLimitingOptions` | 限流规则：名字、额度、分区维度（`Operation`、`Address`、`Tenant`、`Principal`）、`Operations` 与 `Protocols` 筛选；`PartitionFor(context)` 求出这次调用的分区；`RateLimitingOptions.FromConfiguration` 读 `XiHan:Caching:RateLimiting:Rules` |
| `RateLimitMiddleware`、`IdentityRateLimitMiddleware`、`RateLimitingFeatureExtensions` | 按配置的规则判定：前者在 Resilience 阶段末尾判不用租户与主体的规则，后者在 Authorize 阶段开头判用到它们的规则；Provider 在 `Configure` 里调用 `context.AddRateLimiting(store)` 登记存储与选项，有规则时才登记中间件 |
| `CachingCapabilities`、`CachingErrors`、`CachingMessages` | 能力 ID 与版本、错误码、消息键与消息目录 |

### 配置

幂等选项 `IdempotencyOptions` 由 Provider 在装配时用 `IdempotencyOptions.FromConfiguration` 读取：

| 键 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:Idempotency:TimeToLiveSeconds` | 正数 | 86400 | 已完成调用结果的保留时间 |
| `XiHan:Caching:Idempotency:InProgressTimeToLiveSeconds` | 正数 | 60 | 「处理中」标记的保留时间，即处理器崩溃且没能清理时同一个键被封锁的最长时间 |

```json
{ "XiHan": { "Caching": { "Idempotency": { "TimeToLiveSeconds": 3600, "InProgressTimeToLiveSeconds": 30 } } } }
```

值按不变区域性解析，不是正数时抛 `ArgumentException`。

### 限流

规则由 Provider 在装配时用 `RateLimitingOptions.FromConfiguration` 读取，一条规则一个子节 `XiHan:Caching:RateLimiting:Rules:<规则名>`：

| 键 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `PartitionBy` | 字符串数组 | 空 | 分区维度：`operation`、`address`、`tenant`、`principal`，不能重复；空即这条规则下的调用共用一个分区 |
| `Operations` | 字符串数组 | 全部操作 | 只作用于这些操作 ID |
| `Protocols` | 字符串数组 | `http`、`grpc`、`mcp` | 只作用于从这些协议进来的调用 |
| `PermitLimit` | 整数 | 必填 | 每个周期补充的许可数 |
| `PeriodSeconds` | 数字 | 必填 | 周期，1 毫秒到 24 小时 |
| `Burst` | 整数 | 等于 `PermitLimit` | 最多攒下的许可数，1 到 `PermitLimit` |

规则名以小写字母开头，由小写字母、数字与单个连字符组成，最多 64 个字符。未知的键、写成单个字符串的数组与非法值都抛 `ArgumentException`。不放行的结果是 `KERNEL_UNAVAILABLE_002`，与内核按操作的限流相同。概念、两处判定位置与在代码里限流的写法见[分区限流](/caching/rate-limiting)。

### 使用示例

在 `ICacheStore` 的原子原语上手写一个只允许一个调用方通过的门闩，适合需要按值判断的场景（锁已经封装了这一模式，优先用 `IDistributedLock`）：

```csharp
using System.Text;
using XiHan.Framework.Caching.Abstractions.Stores;

public sealed class OneShotGate(ICacheStore store)
{
    // 只有第一次写入成功的调用方拿到 true；ttl 到期后门闩重新打开
    public ValueTask<bool> TryEnterAsync(string name, string owner, TimeSpan ttl, CancellationToken cancellationToken)
        => store.TryAddAsync(new CacheKey($"gate:{name}"), Encoding.UTF8.GetBytes(owner), CacheEntryOptions.Expires(ttl), cancellationToken);

    // 只有当前持有者能提前打开门闩
    public ValueTask<bool> LeaveAsync(string name, string owner, CancellationToken cancellationToken)
        => store.TryRemoveAsync(new CacheKey($"gate:{name}"), Encoding.UTF8.GetBytes(owner), cancellationToken);
}
```

`ICacheStore` 由被选中提供 `caching.distributed` 的 Provider（内存、Redis、远程）登记在容器里，与 `ISharedCache.Store` 是同一个实例。缓存读写、批量、锁与幂等的完整示例见[缓存读写](/caching/basics)与[分布式锁与幂等](/caching/locks)。

### 行为与限制

- 基础设施失败（存储不可达、超时）抛出携带 `CACHING_UNAVAILABLE_001` 的 `FrameworkException`，不伪装成未命中。
- 批量方法一次往返、结果与入参顺序一一对应、空集合不触后端；`SetManyAsync` 任一项选项不合法时整批不写；`RemoveManyAsync` 同一个键出现多次，第二次为 `false`。
- `GetOrCreateAsync` 合并同键并发：同一个缓存实例上，同一个键、同一种结果类型的并发未命中只回源一次，先到的调用用自己的令牌执行工厂，其余调用等它的结局，过期选项也以它为准。回源期间经本实例 `SetAsync`、`SetManyAsync`、`RemoveAsync`、`RemoveManyAsync` 改这个键即脱钩；别的实例的变更与绕过缓存经 `ICache.Store` 的写入看不见、不脱钩。结果类型不同、或在途的回源就在当前调用链上时不合并。在途表只存正在进行的回源，结束或被取代即移除。完整规则见[同键并发只回源一次](/caching/basics#同键并发只回源一次)。
- `LockHandle` 是抽象类，只释放一次（并发释放也只执行一次）；锁不可重入；锁到期后被他人获取会换成新令牌，原句柄释放返回 `false`。不带选项获取的句柄续约失败不改变句柄、`Lost` 永不触发；带 `LockOptions` 获取的句柄续约返回 `false` 或抛出（调用方的取消除外）、或到本地到期没续上时失锁并触发 `Lost`，之后再续返回 `false`、不访问存储。自动续期的句柄必须释放。详见[分布式锁与幂等](/caching/locks#等待获取与自动续期)。
- 幂等记录的作用域键是 `idem:<租户>:<长度>.<主体>:<键>`（匿名与没有租户为 `-`），不满足 `CacheKey` 文法时以 `CACHING_VALIDATION_001` 结束调用、不执行处理器；处理中返回 `CACHING_CONFLICT_002`；成功与失败的结果都会回放，操作调用回放时还原首次的响应（XGI 载荷、类型化对象、HTTP 状态码与正文），记录属于另一个调用或响应无法还原时返回 `CACHING_CONFLICT_003`。响应是空载荷（插件代理交回的应答没有响应体）时记下没有响应体：插件代理回放得到同样的空载荷，类型化的描述解码不了，返回 `CACHING_CONFLICT_003`。成功的响应写不出（浮点是 NaN、字符串有孤立的代理项、超过 64 层、有重复成员）时，用写不出的错误 `KERNEL_UNEXPECTED_001`（`kernel.invocation.unhandled_exception`）替换「处理中」标记、保留 `TimeToLive`，记录只有操作 ID、不记响应；首次调用拿到这个错误，重试回放同一个错误、不再执行。这时首次调用经调用作用域里的 `ILoggerFactory` 记一条 Error 日志（类别 `XiHan.Framework.Caching.Abstractions.Idempotency.IdempotencyMiddleware`，带操作 ID、调用的 Trace ID 与错误码，异常作为日志的异常参数，不带响应的内容），重试回放时不再记；容器里没有日志工厂时不记。幂等记录用框架内部的源生成上下文编码，不经 `ICacheSerializer`。
- `CacheStoreDistributedCache`：绝对过期两种写法取较早者，已过去的时刻抛 `ArgumentOutOfRangeException`；与滑动过期同时给时绝对优先；都不给时用 Provider 的默认存活时间；键原样作为 `CacheKey`，不另加前缀；同步成员阻塞等待异步存储。
- `ICacheStoreInspector.RemoveByPrefixAsync` 与 `ICacheInspector.RemoveByPrefixAsync` 返回 `Result<long>`，空前缀（`caching.inspector.prefix_required`）或不合法的前缀返回 `CACHING_VALIDATION_004`、不访问后端；列键时不合法的前缀同样返回它；`CacheKeyQuery.PageSize` 为 1 到 `MaxPageSize`（1000），默认 100，越界不在构造时抛出，`ListKeysAsync` 以 `CACHING_VALIDATION_003` 返回、不访问后端。
- `ICacheChangeFeed` 的处理器在写入的调用里同步执行，不应阻塞或抛出；本实例的订阅者同步收到通知，其他实例经后端转发、不回送给发出者；跨实例通知尽力而为，可能丢失。
- `GenerationCache<T>`：区名是合法的缓存键文本、UTF-8 编码后不超过 128 字节（`MaxRegionBytes`），存活时间必须为正；代数的存活时间是条目的 10 倍；键最长 400 字节；缓存后端故障时读取直接查源、不写回，每个区每 10 秒最多一条警告；失效把 `CACHING_UNAVAILABLE_001` 抛给调用方。用法与原理见[按范围失效的缓存区](/caching/basics#按范围失效的缓存区)。

### 错误码

常量在 `CachingErrors`，消息键在 `CachingMessages`（目录名 `caching`）：

| 错误码 | 常量 | 含义 |
| --- | --- | --- |
| `CACHING_VALIDATION_001` | `InvalidKey` | 缓存键或幂等键不合法：幂等键拼出的存储键不满足 `CacheKey` 文法时 Idempotency 阶段以它结束调用（`caching.idempotency.invalid_key`）；远程插件报告键不合法时适配器原样传出 |
| `CACHING_VALIDATION_002` | `InvalidOptions` | 条目选项不合法（远程插件按操作集校验时返回，适配器原样传出；.NET 侧在调用插件之前抛 `ArgumentException`） |
| `CACHING_VALIDATION_003` | `ListPageSizeInvalid` | 键列表的每页条数越界（`caching.inspector.page_size_invalid`，参数 `pageSize`、`max`；HTTP 400） |
| `CACHING_VALIDATION_004` | `PrefixInvalid` | 键前缀不合法：列键时不合键的文法，或按前缀删除时为空或不合文法（`caching.inspector.prefix_invalid` / `prefix_required`，参数 `prefix`、`max`；HTTP 400） |
| `CACHING_UNAVAILABLE_001` | `StoreUnavailable` | 存储不可达或操作失败，以 `FrameworkException` 抛出；锁与幂等中间件同样抛出，不当作「没拿到锁」或「没有记录」 |
| `CACHING_UNAVAILABLE_002` | `CapacityReached` | 内存缓存已达容量上限（`caching.store.capacity_reached`）：只作为健康项 Degraded 的原因，不拒绝写入 |
| `CACHING_CONFLICT_001` | `LockHeld` | 分布式锁被占用（`caching.lock.held`，参数 `resource`；`AcquireAsync` 返回，带选项而 `WaitTime` 为 0 时也是它；`TryAcquireAsync` 只返回无值） |
| `CACHING_CONFLICT_002` | `IdempotentInProgress` | 同一幂等键的调用仍在处理中（`caching.idempotency.in_progress`；标记恰在两次存储操作之间过期时为 `caching.idempotency.recently_completed`） |
| `CACHING_CONFLICT_003` | `IdempotentMismatch` | 幂等记录不能回放给本次调用：键被另一个调用用过（`caching.idempotency.key_reused`，参数 `operation`、`recorded`），或记录里的响应无法还原（`caching.idempotency.response_unavailable`） |
| `CACHING_CONFLICT_004` | `LockWaitTimedOut` | 等待时间内没有取得分布式锁：带选项的 `AcquireAsync` 的 `WaitTime` 大于 0、截止时仍被占用（`caching.lock.wait_timed_out`，参数 `resource`、`waitTime` 毫秒数；HTTP 409） |

非法的 `CacheKey`、同时设置两种过期、非正的存活时间都是编程错误，抛 `ArgumentException`（或其派生的 `ArgumentOutOfRangeException`），不转成 `Result`。错误怎样变成 HTTP 状态码与 Problem Details 见[结果与错误处理](/web/errors)。

## 进阶与大型项目

键的设计、容量、热点键、Redis 集群与监控的建议见[缓存读写](/caching/basics#进阶与大型项目)；锁的边界与幂等记录的容量见[分布式锁与幂等](/caching/locks#进阶与大型项目)；限流规则的设计见[分区限流](/caching/rate-limiting#进阶与大型项目)。

## 扩展与二次开发

### 写一个缓存 Provider

Provider 只实现 `ICacheStore`，其余服务用本包的通用实现登记。写 Provider 的一般步骤见[写一个 Provider](/extending/provider)，缓存 Provider 的要点：

1. 实现 `ICacheStore` 的全部方法：`TryAddAsync`、`TryRemoveAsync`、`TryRefreshAsync` 必须在后端原子执行；不存在或已过期为无值；滑动过期的条目在读取时延长；批量方法一次往返、结果与入参顺序一致；基础设施失败抛 `FrameworkException(CachingErrors.StoreUnavailable, …)`，不当成未命中。键管理（`ICacheStoreInspector`）与变更通知（`ICacheChangeFeed`）能做就实现。
2. 写特性：清单 `Kind = ManifestKind.Provider`、`Role = ManifestRole.Provider`，`Provides` 写 `caching.distributed@1`，`Contributes` 写 Idempotency 阶段的中间件与配置节；在 `Configure` 里登记消息目录、选项、序列化器、`ISharedCache`、`ICacheStore`、`IDistributedLock`、`IDistributedCache` 与幂等中间件：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Distributed;
using XiHan.Framework.Caching.Abstractions.Idempotency;
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Serialization;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

// AcmeCacheStore 是你实现的 ICacheStore
public sealed class AcmeCachingFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.acme.caching",
        Package = "Acme.Caching",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(CachingCapabilities.Distributed, CachingCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions
        {
            Pipeline = [new PipelineContribution(typeof(IdempotencyMiddleware).FullName!, PipelineStage.Idempotency)],
            Config = new ConfigContribution("XiHan:Caching"),
        },
        Entry = typeof(AcmeCachingFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        // 缓存错误码的消息目录；同名目录只登记一次
        context.Services.AddMessageCatalog(CachingMessages.Catalog);
        context.Services.AddSingleton(IdempotencyOptions.FromConfiguration(context.Configuration));
        context.Services.AddSingleton<AcmeCacheStore>();

        // 序列化器：应用登记的 ICacheSerializer 或 JsonSerializerOptions 优先；都没有时要 AOT 就让装配失败
        if (!CacheSerializerRegistration.TryAddJsonSerializer(context.Services))
        {
            throw new ArgumentException("Register an 'ICacheSerializer' or 'JsonSerializerOptions' with a source-generated 'TypeInfoResolver' before 'AddXiHan'.");
        }

        context.Services.TryAddSingleton<ISharedCache>(static sp => new SerializingCache(sp.GetRequiredService<AcmeCacheStore>(), sp.GetRequiredService<ICacheSerializer>()));
        context.Services.TryAddSingleton<ICacheStore>(static sp => sp.GetRequiredService<AcmeCacheStore>());
        context.Services.TryAddSingleton<IDistributedLock>(static sp => new StoreDistributedLock(sp.GetRequiredService<AcmeCacheStore>()));
        context.Services.AddXiHanDistributedCache(static sp => sp.GetRequiredService<AcmeCacheStore>());
        context.AddMiddleware<IdempotencyMiddleware>(PipelineStage.Idempotency);
    }
}
```

   框架自己的 Redis 与 Remote 不要求 AOT，没有登记序列化器时退回 `JsonCacheSerializer.CreateReflectionBased()`；要 AOT 的 Provider 像上面这样让装配失败，提示应用登记源生成上下文。
3. 有限流存储时实现 `IRateLimitStore`，在 `Configure` 末尾调用 `context.AddRateLimiting(sp => …)`，并在清单的 `Contributes.Pipeline` 里加上 `RateLimitMiddleware`（Resilience）与 `IdentityRateLimitMiddleware`（Authorize）。没有限流存储时，配置了 `XiHan:Caching:RateLimiting:Rules` 就让装配抛 `ArgumentException`，不要悄悄不限流。
4. 跑一致性套件：测试项目照常引用 xUnit v3，再引用 `XiHan.Framework.Caching.Conformance`，派生 `CacheStoreConformance`（有限流存储时再派生 `RateLimitStoreConformance`）：

```csharp
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Caching.Conformance;

public sealed class AcmeCacheStoreConformanceTests : CacheStoreConformance
{
    // 每个用例一个新存储；后端是共用的时给键加前缀隔离并覆写 KeyPrefixBytes
    protected override ICacheStore CreateStore() => new AcmeCacheStore();

    // 网络后端的过期判定留多一点余量
    protected override TimeSpan ExpirationGrace => TimeSpan.FromMilliseconds(500);
}
```

   `CacheStoreConformance` 覆盖读写往返、`TryAddAsync` 并发只有一个赢、比较删与比较续期、绝对与滑动过期、最长键、批量的顺序与空集合、分布式锁的互斥、续期、等待与失锁通知，实现了 `ICacheStoreInspector` 的存储另跑键管理用例。可覆写的成员：`ExpirationGrace`（默认 300 毫秒）、`KeyPrefixBytes`（默认 0）、`SupportsRefresh`（默认 `true`）。`RateLimitStoreConformance` 覆盖突发、分区独立、并发只放行 `Burst` 个、多许可与补充，可覆写 `ReplenishGrace`（默认 300 毫秒）。套件的运行方式见[一致性套件与门禁](/testing/conformance)与 [Conformance](./conformance)。

### 其他扩展点

- **自定义序列化器**：实现 `ICacheSerializer`，在 `AddXiHan` 之前登记，例子见[缓存读写](/caching/basics#扩展与二次开发)。
- **组件放进缓存的类型**：在特性的 `Configure` 里 `CacheSerializerRegistration.AddTypeInfo(context.Services, MyJsonContext.Default)`。
- **自己实现 `ICache` 或 `IDistributedLock`**：前者用 `InFlightLoadTable` 跟上同键合并的契约，后者派生 `LockHandle`，见[分布式锁与幂等](/caching/locks#扩展与二次开发)。

## 常见问题

### 只用缓存要不要引用本包

不用单独引用：`Profiles.Standard` 与各 Provider 包都依赖它。写类库、只想依赖契约时才单独引用。

### Provider 装配了，解析出来的 ICacheStore 还是内存实现

确认 Provider 的清单 `Provides` 写了 `caching.distributed@1`，并在 `Configure` 里用 `TryAddSingleton` 登记。两个显式 Provider 同时提供时用 `XiHan:Providers:caching.distributed` 选一个。

### 一致性套件的过期用例偶尔失败

网络后端的过期判定有延迟，覆写 `ExpirationGrace` 放宽余量（框架的 Redis 与 Remote 测试用 500 毫秒）。

## 延伸阅读

- 本章：[缓存读写](/caching/basics)、[分布式锁与幂等](/caching/locks)、[分区限流](/caching/rate-limiting)、[两级缓存与键管理](/caching/hybrid)
- 实现：[Caching.InMemory](./caching-inmemory)、[Caching.Redis](./caching-redis)、[Caching.Hybrid](./caching-hybrid)、[Caching.Remote](./caching-remote)
- 扩展：[写一个 Provider](/extending/provider)、[Conformance](./conformance)
- 规范：RFC-0006《缓存、分布式锁、幂等与限流》
- .NET 的分布式缓存接口：[ASP.NET Core 中的分布式缓存](https://learn.microsoft.com/zh-cn/aspnet/core/performance/caching/distributed)
