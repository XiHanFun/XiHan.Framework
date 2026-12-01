来源：https://framework.docs.xihanfun.com/packages/caching-abstractions

# XiHan.Framework.Caching.Abstractions

缓存子系统的抽象包：字节存储 `ICacheStore`、类型化缓存 `ICache` / `ISharedCache`、序列化器、分布式锁、Idempotency 阶段中间件、限流存储与限流中间件、`IDistributedCache` 适配都在这里，能力 `caching.local@1` 与 `caching.distributed@1` 由 Provider 提供。写缓存 Provider、在特性里用缓存或锁时引用它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Caching.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `caching.local@1`、`caching.distributed@1`（`CachingCapabilities`），本包不提供 |
| 特性入口 | — |
| 配置节 | `XiHan:Caching:Idempotency`、`XiHan:Caching:RateLimiting`（由提供 `caching.distributed` 的 Provider 读取） |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`；`Microsoft.Extensions.Caching.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions` |
| AOT | 兼容；`JsonCacheSerializer.CreateReflectionBased()` 标了 `RequiresUnreferencedCode` / `RequiresDynamicCode`，AOT 下不可用 |
| 稳定性 | Stable；`CacheStoreDistributedCache`、`DistributedCacheServiceCollectionExtensions`、键管理与变更通知类型、`GenerationCache<T>` 系列、`CacheSerializerRegistration.AddTypeInfo` 与 `CacheTypeInfoSource`、限流的类型（`XiHan.Framework.Caching.Abstractions.RateLimiting`）为 Preview |

## 概述

子系统只有一个存储契约 `ICacheStore`：读、写、不存在才写（`TryAddAsync`）、删、比较删（`TryRemoveAsync`）、比较后重设到期（`TryRefreshAsync`）六个原子操作，加上批量的 `GetManyAsync` / `SetManyAsync` / `RemoveManyAsync`。Provider 只实现这一个接口，类型化缓存、分布式锁与幂等去重都由本包建立在它之上：

- `SerializingCache` 把存储与 `ICacheSerializer` 组合成 `ISharedCache`，跨进程的 Provider（Redis、Remote）直接用它。
- `StoreDistributedLock` 用 `TryAddAsync` 写入 `lock:<resource>` 与唯一令牌、用 `TryRemoveAsync` 按令牌释放、用 `TryRefreshAsync` 按令牌续约，任何存储都能复用；带 `LockOptions` 的获取在其上加了等待、本地到期、自动续期与失锁通知（ADR-0369）。
- `IdempotencyMiddleware` 用 `TryAddAsync` 写「处理中」标记，用 `SetAsync` 写完成记录，用 `TryRemoveAsync` 清理。
- `CacheStoreDistributedCache` 把 .NET 的 `IDistributedCache` 架在存储上。
- `GenerationCache<T>` 架在 `ICache` 上：按范围失效、丢弃失效之前开始的读取的读穿缓存区，框架的授予缓存与租户目录缓存用它（ADR-0229）。

限流要原子地读改写一个分区的状态，存储契约做不到，所以另有一个可选的契约 `IRateLimitStore`：提供它的 Provider（内存、Redis）用 `AddRateLimiting` 登记存储与按配置规则判定的两个限流中间件（ADR-0361）。

本包另有两个可选接口给管理界面（`ICacheStoreInspector`、`ICacheInspector`）和一个给两级缓存的变更通知接口（`ICacheChangeFeed`），存储或缓存能做就实现，业务代码不依赖它们。

## 何时使用

- 特性要用缓存或锁：引用本包，按需在清单里声明 `caching.local@1` 或 `caching.distributed@1`，从容器取 `ICache`、`ISharedCache` 或 `IDistributedLock`。
- 写新的缓存 Provider：实现 `ICacheStore`（可选再实现 `ICacheStoreInspector`、`ICacheChangeFeed`），用本包的 `SerializingCache`、`StoreDistributedLock`、`IdempotencyMiddleware`、`AddXiHanDistributedCache` 完成其余注册，并通过 [Caching.Conformance](./conformance) 的 `CacheStoreConformance`。
- 只需要一个能跑的缓存：直接用 [Caching.InMemory](./caching-inmemory)（随 `Profiles.Standard` 装配），不必单独引用本包。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Caching.Abstractions --prerelease
```

当前是预览版，安装要带 `--prerelease`；从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包没有特性入口，服务由 Provider 的特性注册。

## 配置

幂等选项 `IdempotencyOptions` 由 Provider 在装配时用 `IdempotencyOptions.FromConfiguration` 读取：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:Idempotency:TimeToLiveSeconds` | 数字 | 86400 | 已完成调用结果的保留时间 |
| `XiHan:Caching:Idempotency:InProgressTimeToLiveSeconds` | 数字 | 60 | 「处理中」标记的保留时间，即处理器崩溃且未能清理时同一个键被封锁的最长时间 |

```json
{ "XiHan": { "Caching": { "Idempotency": { "TimeToLiveSeconds": 3600, "InProgressTimeToLiveSeconds": 30 } } } }
```

值按不变区域性解析，不是正数时抛 `ArgumentException`。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `ICacheStore` | 字节级存储，Provider 实现；返回的字节不可修改 |
| `ICache` | 类型化缓存：`GetAsync<T>`、`SetAsync<T>`、`RemoveAsync`、`GetOrCreateAsync<T>` 与批量方法；`Store` 暴露底层存储 |
| `ISharedCache` | 跨进程共享的 `ICache`（`caching.distributed`） |
| `SerializingCache` | `ICacheStore` + `ICacheSerializer` 组成的 `ISharedCache` |
| `InFlightLoadTable`、`InFlightLoad` | 同键并发回源的在途表（Preview），自己实现 `ICache` 时用它得到 `GetOrCreateAsync` 的合并语义：`RunAsync(key, load, ct)` 键上没有在途的回源就登记并执行 `load`、有就等它，`Supersede(key)` / `Supersede(keys)` / `SupersedePrefix(prefix)` 让在途的回源脱钩，`Count` 是在途的条数；`load` 收到的句柄 `InFlightLoad` 用 `IsSuperseded` 给异步的写回核对、`TryWrite(state, write)` 给同步的写回 |
| `CacheKey` | 键：非空、无空白与控制字符、不含孤立的代理项（成对的代理项即平面以外的字符照常合法）、UTF-8 编码后不超过 `MaxBytes`（512 字节）、区分大小写；从字符串显式转换；`IsValid`、`IsValidPrefix`、`Validate` |
| `CacheEntryOptions` | 过期：`Expires(ttl)`、`Sliding(window)`、`Default`（Provider 默认存活时间），二选一，`Validated()` 校验组合 |
| `CacheEntry` | `ICacheStore.SetManyAsync` 的一项：键、值、该项自己的过期选项 |
| `ICacheSerializer`、`JsonCacheSerializer`、`CacheSerializerRegistration` | 值序列化；`JsonCacheSerializer` 要求选项带 `TypeInfoResolver`；`TryAddJsonSerializer` 供 Provider 按已有登记选序列化器，用应用登记的 `JsonSerializerOptions` 时把组件登记的类型元数据并在应用解析器之后；`AddTypeInfo(services, resolver)` 供组件登记自己放进缓存的类型的源生成上下文，同一个解析器只登记一次 |
| `CacheTypeInfoSource` | `AddTypeInfo` 在容器里的登记（`Resolver`）；应用自己登记 `ICacheSerializer` 时从容器取出并进自己的解析器 |
| `GenerationCache<T>`、`GenerationCacheKey`、`GenerationCacheEntry<T>` | 按范围失效的读穿缓存区：`GetOrLoadManyAsync(keys, load)` 批量读、未命中一次查源，`InvalidateAsync(scopes)` / `InvalidateAllAsync()` 换代数让范围或整个区失效；键是（范围，条目），`ForScope(scope)` 只有范围；`GenerationCacheEntry<T>`（区代数、范围代数、值）是跨进程缓存里的存储形状 |
| `IDistributedLock`、`LockHandle`、`StoreDistributedLock`、`DistributedLockExtensions` | 租约锁：`TryAcquireAsync(resource, ttl)` 返回 `Maybe<LockHandle>`，结果式的 `AcquireAsync` 被占用时返回 `CACHING_CONFLICT_001`；句柄 `ReleaseAsync` / `DisposeAsync` 释放，`TryExtendAsync` 续约，`Lost` 是失锁通知、`ExpiresAt` 是本地到期（Preview） |
| `LockOptions` | 带选项获取的存活时间、等待（`WaitTime`、`RetryInterval`）与自动续期（`RenewInterval`，小于存活时间的一半），交给 `TryAcquireAsync` / `AcquireAsync(resource, options, clock, loggerFactory, ct)`（Preview，ADR-0369） |
| `IdempotencyMiddleware`、`IdempotencyOptions` | Idempotency 阶段：按 Baggage `xihan.idempotency-key` 去重，回放结果与操作的响应（存储格式是内部的，记录带操作 ID 与响应；响应是空载荷时记下没有响应体）；`WasReplayed(context)` 判断结果是否来自回放 |
| `CacheStoreDistributedCache`、`DistributedCacheServiceCollectionExtensions` | `IDistributedCache` 适配；`AddXiHanDistributedCache(services, store)` 幂等登记，已有登记不覆盖；`Translate` 换算过期选项 |
| `ICacheStoreInspector`、`CacheKeyQuery`、`CacheKeyPage`、`CacheEntryInfo` | 可选的字节条目键管理：按前缀分页列键、读字节数与剩余存活、按前缀删除 |
| `ICacheInspector`、`CachedObjectInfo` | 可选的对象条目键管理：进程内对象缓存的条目不在字节存储里，由它列出 |
| `ICacheChangeFeed`、`CacheChange` | 可选的变更通知：本实例与其他实例对共享存储的写入与删除，用来失效本地副本 |
| `IRateLimitStore`、`RateLimit`、`RateLimitDecision` | 限流存储：`AcquireAsync(partition, limit, permits)` 在一个分区上原子地取许可；额度 `RateLimit`（`PermitLimit`、`Period`、`Burst`，判定按 GCRA 的 `Acquire`）；判定带 `IsAllowed`、`Remaining`、`RetryAfter`、`ResetAfter`，`ToError(id)` 给出 `KERNEL_UNAVAILABLE_002` |
| `RateLimitRule`、`RateLimitDimensions`、`RateLimitingOptions` | 限流规则：名字、额度、分区维度（`Operation`、`Address`、`Tenant`、`Principal`）、`Operations` 与 `Protocols` 筛选；`PartitionFor(context)` 求出这次调用的分区；`RateLimitingOptions.FromConfiguration` 读 `XiHan:Caching:RateLimiting:Rules` |
| `RateLimitMiddleware`、`IdentityRateLimitMiddleware`、`RateLimitingFeatureExtensions` | 按配置的规则判定：前者在 Resilience 阶段末尾判不用租户与主体的规则，后者在 Authorize 阶段开头判用到它们的规则；Provider 在 `Configure` 里调用 `AddRateLimiting(context, store)` 登记存储，有规则时才登记中间件 |
| `CachingCapabilities`、`CachingErrors`、`CachingMessages` | 能力 ID 与版本、错误码、消息键与消息目录 |

## 限流

规则由 Provider 在装配时用 `RateLimitingOptions.FromConfiguration` 读取，一条规则一个子节 `XiHan:Caching:RateLimiting:Rules:<规则名>`：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `PartitionBy` | 字符串数组 | 空 | 分区维度：`operation`、`address`、`tenant`、`principal`，不能重复；空即这条规则下的调用共用一个分区 |
| `Operations` | 字符串数组 | 全部操作 | 只作用于这些操作 ID |
| `Protocols` | 字符串数组 | `http`、`grpc`、`mcp` | 只作用于从这些协议进来的调用 |
| `PermitLimit` | 整数 | 必填 | 每个周期补充的许可数 |
| `PeriodSeconds` | 数字 | 必填 | 周期，1 毫秒到 24 小时 |
| `Burst` | 整数 | 等于 `PermitLimit` | 最多攒下的许可数，1 到 `PermitLimit` |

规则名以小写字母开头，由小写字母、数字与单个连字符组成，最多 64 个字符。未知的键、写成单个字符串的数组与非法值都抛 `ArgumentException`。不放行的结果是 `KERNEL_UNAVAILABLE_002`，与内核按操作的限流相同。概念、两处判定位置与在代码里限流的写法见[分区限流](/caching/rate-limiting)。

## 使用示例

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

`ICacheStore` 由内存与 Redis Provider 登记在容器里；用远程 Provider 时从 `ISharedCache.Store` 取。缓存读写、批量、锁与幂等键的完整示例见[缓存与分布式锁](/caching/basics)。

## 行为与限制

- 基础设施失败（存储不可达、超时）抛出携带 `CACHING_UNAVAILABLE_001` 的 `FrameworkException`，不伪装成未命中。
- 批量方法一次往返、结果与入参顺序一一对应、空集合不触后端；`SetManyAsync` 任一项选项不合法时整批不写；`RemoveManyAsync` 同一个键出现多次第二次为 `false`。
- `GetOrCreateAsync` 合并同键并发（ADR-0271）：同一个缓存实例上，同一个键、同一种结果类型的并发未命中只回源一次，先到的调用在自己的上下文里用自己的令牌执行工厂，其余调用等它的结局，过期选项也以它为准。等待的调用取消只结束自己的等待；先到的调用取消时工厂随它取消，等待的调用里先到的一个接手、执行自己的工厂；令牌已取消且未命中的调用不回源。工厂抛出而先到的调用没有取消时，当时在等的调用收到同一个异常，不缓存。回源期间经本实例 `SetAsync`、`SetManyAsync`、`RemoveAsync`、`RemoveManyAsync` 改这个键即脱钩：结果不写回，之后的调用重新读缓存；别的实例的变更与绕过缓存经 `ICache.Store` 的写入看不见、不脱钩。结果类型不同、或在途的回源就在当前调用链上时不合并，各自回源。过期选项在未命中时、回源之前校验。合并不跨实例；在途表只存正在进行的回源，结束或被取代即移除。自写的 `ICache` 用 `InFlightLoadTable` 跟上这条契约。
- `LockHandle` 是抽象类，只释放一次（基类原子置位，并发释放也只执行一次）；锁到期后被他人获取会换成新令牌，原句柄释放返回 `false`。包外实现 `IDistributedLock` 时派生它并实现 `ReleaseCoreAsync` 与 `ExtendCoreAsync`。锁不可重入；`TryExtendAsync` 原子续约，释放之后返回 `false`；不带选项获取的句柄返回 `false` 或抛出都不改变句柄，之后照常续约、访问存储，`Lost` 永不触发（`CancellationToken.None`）。带 `LockOptions` 获取的句柄续约返回 `false` 或抛出（调用方的取消除外）时失锁、触发 `Lost`，之后再续也返回 `false`、不访问存储；它另有本地到期（到点没续上即失锁）与可选的自动续期（失败不重试，释放时先停续期）；`Lost` 的回调在线程池上执行，释放不触发它。自动续期的句柄必须释放，否则一直续期到进程退出（ADR-0369）。
- 幂等记录的作用域键是 `idem:<租户>:<长度>.<主体>:<键>`（匿名与没有租户为 `-`，主体带长度前缀，ADR-0205），不满足 `CacheKey` 文法时以 `CACHING_VALIDATION_001` 结束调用、不执行处理器（幂等键或主体 ID 含孤立的代理项时同样如此，ADR-0316）；处理中返回 `CACHING_CONFLICT_002`；成功与失败的结果都会回放，操作调用回放时还原首次的响应（XGI 载荷、类型化对象、HTTP 状态码与正文），记录属于另一个调用或响应无法还原时返回 `CACHING_CONFLICT_003`（ADR-0064）。响应编成的是空载荷（插件代理交回的应答没有响应体）时记下没有响应体，回放时按操作的描述解码空载荷：插件代理得到同样的空载荷，类型化的描述解码不了，返回 `CACHING_CONFLICT_003`；不认这一项的旧版本宿主读到这种记录时当作没有响应，同样返回 `CACHING_CONFLICT_003`（ADR-0318）。成功的响应写不出（浮点是 NaN、字符串有孤立的代理项、超过 64 层、有重复成员）时，用写不出的错误 `KERNEL_UNEXPECTED_001`（`kernel.invocation.unhandled_exception`，与 XGI 入口写不出时相同）替换「处理中」标记、保留 `TimeToLive`，记录只有操作 ID、不记响应；首次调用（XGI 与类型化入口）拿到这个错误，重试回放同一个错误、不再执行（ADR-0324）。以前 60 秒内的重试得 `CACHING_CONFLICT_002`，之后会再执行一次。这时首次调用经调用作用域里的 `ILoggerFactory` 记一条 Error 日志（类别 `XiHan.Framework.Caching.Abstractions.Idempotency.IdempotencyMiddleware`，带操作 ID、调用的 Trace ID 与错误码，异常作为日志的异常参数，不带响应的内容），重试回放时不再记；容器里没有日志工厂时不记（ADR-0329）。
- `CacheStoreDistributedCache`：绝对过期两种写法取较早者，已过去的时刻抛 `ArgumentOutOfRangeException`；与滑动过期同时给时绝对优先；都不给时用 Provider 的默认存活时间（内存与 Redis 缺省 5 分钟）；同步成员阻塞等待异步存储。
- `ICacheStoreInspector.RemoveByPrefixAsync` 与 `ICacheInspector.RemoveByPrefixAsync` 返回 `Result<long>`，空前缀或不合法的前缀返回 `CACHING_VALIDATION_004`、不访问后端；列键时不合法的前缀同样返回它；`CacheKeyQuery.PageSize` 为 1 到 `MaxPageSize`（1000），默认 100，越界不在构造时抛出，`ListKeysAsync`（返回 `Result<CacheKeyPage>`）以 `CACHING_VALIDATION_003` 返回、不访问后端（ADR-0084）。
- `ICacheChangeFeed` 的处理器在写入的调用里同步执行，不应阻塞或抛出；本实例的订阅者同步收到通知，其他实例经后端转发、不回送给发出者；跨实例通知尽力而为，可能丢失。
- `GenerationCache<T>`：区名是合法的缓存键文本、UTF-8 编码后不超过 128 字节（`MaxRegionBytes`），存活时间必须为正。区与每个范围各有一个随机代数，存在同一个 `ICache` 里，存活时间是条目的 10 倍；读取在查源之前取代数，写回的条目带着读取开始时的代数，两个代数都还是当前值才算命中，所以失效之前开始的读取写回的旧值不会被当作命中。结果与入参顺序一一对应，重复位置只查一次，空集合不触缓存；查源失败原样返回、不写缓存。键是 `<区>:gen`、`<区>:gen:<范围>`、`<区>:entry:<范围>:<条目>`，段写成 `<长度>.<文本>`，含空白、控制字符、孤立的代理项或 UTF-8 编码后超过 128 字节的换成 `#<SHA-256>`，拼出的键最长 400 字节。散列的输入是文本的 WTF-8：合法文本就是它的 UTF-8，已有的散列键不变；孤立的代理项编成 `ED A0 80`–`ED BF BF`，不换成 U+FFFD，只差在孤立代理项上的两个范围（如两个主体的授予）不再撞成一个键（ADR-0316）。缓存后端故障时读取直接查源、不写回，每个区每 10 秒最多一条警告；失效把 `CACHING_UNAVAILABLE_001` 抛给调用方。用法见[按范围失效的缓存区](/caching/basics#按范围失效的缓存区)。

## 错误码

常量在 `CachingErrors`：

| 错误码 | 含义 |
| --- | --- |
| `CACHING_VALIDATION_001` | 缓存键或幂等键不合法：幂等键拼出的存储键不满足 `CacheKey` 文法时 Idempotency 阶段以它结束调用（消息键 `caching.idempotency.invalid_key`，文案写明非空、不含空白、控制字符与孤立的代理项）；远程插件报告键不合法时适配器原样传出 |
| `CACHING_VALIDATION_002` | 条目选项不合法（远程插件按操作集校验时返回，适配器原样传出；.NET 侧在调用插件之前抛 `ArgumentException`） |
| `CACHING_VALIDATION_003` | 键列表的每页条数越界（`CacheKeyQuery.PageSize` 不在 1～1000，参数 `pageSize`、`max`；HTTP 400） |
| `CACHING_VALIDATION_004` | 键前缀不合法：列键时不合键的文法，或按前缀删除时为空或不合文法（消息键 `caching.inspector.prefix_invalid`，文案写明不含空白、控制字符与孤立的代理项、UTF-8 编码后的字节上限；参数 `prefix`、`max`；HTTP 400） |
| `CACHING_UNAVAILABLE_001` | 存储不可达或操作失败，以 `FrameworkException` 抛出；锁与幂等中间件同样抛出，不当作「没拿到锁」或「没有记录」 |
| `CACHING_UNAVAILABLE_002` | 内存缓存已达容量上限：只作为健康项 Degraded 的原因，不拒绝写入 |
| `CACHING_CONFLICT_001` | 分布式锁被占用（`AcquireAsync` 返回，带选项而 `WaitTime` 为 0 时也是它；`TryAcquireAsync` 只返回无值） |
| `CACHING_CONFLICT_004` | 等待时间内没有取得分布式锁：带选项的 `AcquireAsync` 的 `WaitTime` 大于 0、截止时仍被占用（消息键 `caching.lock.wait_timed_out`，参数 `resource`、`waitTime` 毫秒数；HTTP 409） |
| `CACHING_CONFLICT_002` | 同一幂等键的调用仍在处理中 |
| `CACHING_CONFLICT_003` | 幂等记录不能回放给本次调用：键被另一个调用用过，或记录里的响应无法还原 |

非法的 `CacheKey`、同时设置两种过期、非正的存活时间都是编程错误，抛 `ArgumentException`，不转成 `Result`。错误怎样变成 HTTP 状态码与 Problem Details 见[结果与错误处理](/web/errors)。

## 相关

- [缓存与分布式锁](/caching/basics)
- [Caching.InMemory](./caching-inmemory)、[Caching.Redis](./caching-redis)、[Caching.Hybrid](./caching-hybrid)、[Caching.Remote](./caching-remote)
- [Conformance 一致性套件](./conformance)
- 规范：RFC-0006《缓存、分布式锁、幂等与限流》；ADR-0012、ADR-0055、ADR-0058、ADR-0229、ADR-0361、ADR-0369
