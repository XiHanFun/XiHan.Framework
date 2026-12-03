来源：https://framework.docs.xihanfun.com/packages/caching-inmemory

# XiHan.Framework.Caching.InMemory

缓存的默认实现：进程内的有界 LRU 字节存储与对象缓存，同时提供 `caching.local@1` 与 `caching.distributed@1`，没有显式 Provider 时进程内缓存、共享缓存、分布式锁、幂等去重与限流都由它承担，适合单实例部署、开发与测试。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Caching.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `caching.local@1`、`caching.distributed@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemoryCachingFeature`（清单 ID `xihan.caching.inmemory`） |
| 配置节 | `XiHan:Caching:InMemory`；被选中提供 `caching.distributed` 时另读 `XiHan:Caching:Idempotency` 与 `XiHan:Caching:RateLimiting` |
| 依赖 | `XiHan.Framework.Caching.Abstractions`；无第三方依赖 |
| AOT | 兼容 |
| 稳定性 | 清单 Preview；`InMemoryCachingFeature`、`InMemoryCachingOptions` 为 Stable，`InMemoryCacheStore`、`InMemoryObjectCache`、`InMemoryRateLimitStore`、`InMemoryCacheHealthContributor` 为 Preview |

## 概念

缓存的一般概念见[缓存](/concepts/caching)，本框架怎样分进程内缓存与共享缓存见[缓存读写](/caching/basics#概念)。

本包有三张互相独立的有界表，各自计数、各自淘汰：

- `InMemoryCacheStore`：字节存储，实现 `ICacheStore` 与 `ICacheStoreInspector`。写入时复制字节，读取返回不可修改的视图。分布式锁、幂等记录与 `IDistributedCache` 都落在这张表里。
- `InMemoryObjectCache`：类型化缓存，实现 `ISharedCache`（因而也是 `ICache`）与 `ICacheInspector`。直接保存对象引用、不序列化，所以不需要序列化器；它的 `Store` 指向同一进程的 `InMemoryCacheStore`。
- `InMemoryRateLimitStore`：限流存储，实现 `IRateLimitStore`，每个分区记一个理论到达时刻。

前两张表上限都是 `MaxEntries`，限流表上限是 `RateLimitPartitions`。每张表的全部操作在一把锁内完成，所以「不存在才写」「比较删」「比较后重设到期」的检查与写入是原子的；批量方法一次加锁逐项处理。

特性只为能力求解选中的能力绑定契约接口，具体类型与健康项总是登记：

> 图：内存实现有三张互相独立的有界表；能力求解选中哪个能力，特性才把对应的契约接口指向它们

| 被选中的能力 | 登记 |
| --- | --- |
| `caching.local` | `ICache` → `InMemoryObjectCache` |
| `caching.distributed` | `ISharedCache` → 同一个 `InMemoryObjectCache`；`ICacheStore` → `InMemoryCacheStore`；`IDistributedLock`（`StoreDistributedLock`）；`IDistributedCache`；Idempotency 阶段的 `IdempotencyMiddleware`；`IRateLimitStore` → `InMemoryRateLimitStore`，配置了限流规则时另有限流中间件 |

两个能力都由本包提供时，`ICache` 与 `ISharedCache` 是同一个实例，经一个写入的值从另一个读得到。另有 Provider 赢得 `caching.distributed`（例如 Redis）时，本包只登记 `ICache`，锁、幂等与限流全部交给那个 Provider。

同领域的包怎样选：

| 部署 | `caching.local` | `caching.distributed` |
| --- | --- | --- |
| 单实例、开发、测试 | 本包 | 本包 |
| 多实例 | 本包 | [Caching.Redis](/packages/caching-redis) 或 [Caching.Remote](/packages/caching-remote) |
| 多实例、读多写少、想少一次网络往返 | [Caching.Hybrid](/packages/caching-hybrid) | Redis 或 Remote |

## 快速开始

```bash
dotnet add package XiHan.Framework.Caching.InMemory
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。[Profiles.Standard](/packages/profiles-standard) 已经装配本包，用组合包时什么都不用加。不用组合包时，在[第一个应用](/getting-started/first-app)的 `Program.cs` 里单独装配：

```csharp
using XiHan.Framework.Caching.InMemory;

builder.AddXiHan(xihan => xihan.UseFeature<InMemoryCachingFeature>());
```

之后从容器取 `ICache`、`ISharedCache`、`ICacheStore` 或 `IDistributedLock` 即可，完整的读写例子见[缓存读写](/caching/basics#快速开始)。

## 详细用法

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:InMemory:MaxEntries` | 正整数 | 10000 | 每张缓存表（字节存储、对象缓存各一张）的条目上限 |
| `XiHan:Caching:InMemory:DefaultTimeToLiveSeconds` | 正数 | 300 | 条目没有指定过期时的存活时间 |
| `XiHan:Caching:InMemory:RateLimitPartitions` | 正整数 | 100000 | 限流存储的分区数上限；分区表与缓存条目分开，不占 `MaxEntries` |

```json
{ "XiHan": { "Caching": { "InMemory": { "MaxEntries": 50000, "DefaultTimeToLiveSeconds": 120 } } } }
```

幂等选项见 [Caching.Abstractions](/packages/caching-abstractions#配置)，限流规则见 [Caching.Abstractions](/packages/caching-abstractions#限流)。配置值不是正数或不是数字时在装配时抛 `ArgumentException`。

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemoryCachingFeature` | 特性入口；常量 `HealthName` 为 `caching.inmemory.capacity` |
| `InMemoryCachingOptions` | `MaxEntries`、`DefaultTimeToLive`、`RateLimitPartitions`，初始化为非正数时抛 `ArgumentOutOfRangeException`；`ConfigurationSection` 是配置节名，`FromConfiguration(configuration)` 从它读取 |
| `InMemoryCacheStore` | 有界 LRU 字节存储，构造收选项与 `TimeProvider`；`Count`（含尚未清理的过期条目）、`Clear()` |
| `InMemoryObjectCache` | 有界 LRU 对象缓存，构造收字节存储、选项与 `TimeProvider`；`Store` 是那个字节存储，`Count` 是对象条目数 |
| `InMemoryRateLimitStore` | 进程内的限流存储：判定在一把锁内完成，按 `TimeProvider.GetTimestamp` 计时，不受系统时钟回拨影响；`Count` 是当前的分区数 |
| `InMemoryCacheHealthContributor` | 健康项：两张缓存表任一张满即 Degraded |

三张表都从容器里的 `TimeProvider` 取时间，宿主没有登记别的时用系统时钟；测试里换成假时钟就能推进过期与限流的补充。

### 使用示例

管理界面列出对象条目，看类型与剩余存活。对象条目不在字节存储里，`ICacheStoreInspector` 看不到，要经 `ICacheInspector`：

```csharp
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Stores;

public sealed class ObjectEntries(ICache cache)
{
    public async ValueTask<List<CachedObjectInfo>> ListAsync(string prefix, CancellationToken cancellationToken)
    {
        var result = new List<CachedObjectInfo>();
        if (cache is not ICacheInspector inspector)
        {
            return result;
        }

        var page = (await inspector.ListKeysAsync(new CacheKeyQuery { Prefix = prefix }, cancellationToken)).ValueOrThrow();
        foreach (var key in page.Items)
        {
            // 查看不读出值、不延长滑动过期；两次调用之间条目可能已过期
            var info = await inspector.InspectAsync(key, cancellationToken);
            if (info.TryGetValue(out var entry))
            {
                result.Add(entry);
            }
        }

        return result;
    }
}
```

单元测试里不经容器直接构造存储，把上限设小来观察淘汰：

```csharp
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Caching.InMemory;

public static class InMemoryStoreChecks
{
    public static async Task<bool> EvictsLeastRecentlyUsedAsync(CancellationToken cancellationToken)
    {
        var store = new InMemoryCacheStore(new InMemoryCachingOptions { MaxEntries = 2 }, TimeProvider.System);
        var a = (CacheKey)"a";
        var b = (CacheKey)"b";
        var c = (CacheKey)"c";

        await store.SetAsync(a, "1"u8.ToArray(), CacheEntryOptions.Default, cancellationToken);
        await store.SetAsync(b, "2"u8.ToArray(), CacheEntryOptions.Default, cancellationToken);
        // 读一次 a，让 b 成为最久未访问的条目
        _ = await store.GetAsync(a, cancellationToken);
        await store.SetAsync(c, "3"u8.ToArray(), CacheEntryOptions.Default, cancellationToken);

        var evicted = !(await store.GetAsync(b, cancellationToken)).HasValue;
        var kept = (await store.GetAsync(a, cancellationToken)).HasValue;
        return evicted && kept && store.Count == 2;
    }
}
```

### 行为与限制

- 共享缓存、锁、幂等与限流只在本进程内有效：多实例部署下锁不互斥、幂等键互不可见、限流各算各的。
- `MaxEntries` 对两张缓存表分别计数；表满时写入不被拒绝，而是先淘汰最久未访问的条目。命中会刷新访问顺序，滑动过期的条目同时延长到期时刻。
- 过期条目只在访问时清理，`Count` 包含尚未清理的过期条目；列键与查看会跳过它们，且不更新访问顺序。
- 对象缓存返回写入时的同一个对象，调用方不得修改取回的对象。同一个键被写成别的类型时，按 `T` 读取当作未命中，不抛异常。
- `GetOrCreateAsync` 合并本实例内同一个键的并发未命中，只执行一次工厂；回源期间这个键被写入或删除过时，结果交给等待的调用但不写回。
- 键管理按键的序数顺序分页，续页标记是上一页最后一个键；`RemoveByPrefixAsync` 返回删除的条目中仍存活的条数。
- 限流的分区数达到 `RateLimitPartitions` 时淘汰最久没有取过许可的分区，被淘汰的分区重新从满额开始；不放行也算一次使用，正在被限流的分区不会被新分区挤掉。
- 两张缓存表都没有变更通知（不实现 `ICacheChangeFeed`），作为两级缓存的 L2 时，直接写 L2 不会失效 L1。

| 健康项 | 状态 |
| --- | --- |
| `caching.inmemory.capacity` | 两张缓存表任一张条目数达到 `MaxEntries` 时 Degraded（`CACHING_UNAVAILABLE_002`，数据 `storeEntries`、`cacheEntries`、`capacity`），否则 Ready；检查时同步计算，不起后台循环 |

## 进阶与大型项目

- **按内存预算定上限**：条目数上限不约束单条大小。估一下典型值的字节数乘以 `MaxEntries`，两张表各算一份，再留出幂等记录（完成的记录默认存一天）的空间。健康项持续 Degraded 说明上限偏小，或者有代码在按无界的键（用户输入、时间戳）写缓存。
- **多实例之前先换掉共享能力**：横向扩容的同时引入 [Caching.Redis](/packages/caching-redis)，本包继续提供 `caching.local`。只扩容不换会让锁、幂等与限流在实例之间各管各的，问题只在并发时出现。
- **本地缓存的时效**：多实例下各实例的 `ICache` 互不通知，写入后其他实例要等存活时间到期才看到新值。要实例间失效又想保留进程内读取，换 [Caching.Hybrid](/packages/caching-hybrid)。
- **测试**：集成测试直接用本包，不必起 Redis；在容器里换一个假的 `TimeProvider` 就能控制过期、锁租约与限流补充，避免按墙钟等待。

## 扩展与二次开发

- **换掉其中一个能力**：写一个提供 `caching.local` 或 `caching.distributed` 的 Provider，本包是 `role: default`，显式 Provider 会顶替它，见[写一个缓存 Provider](/packages/caching-abstractions#写一个缓存-provider)。
- **一致性套件的参照**：`InMemoryCacheStore` 与 `InMemoryRateLimitStore` 都通过 [Conformance](/packages/conformance) 里的缓存与限流一致性套件，自己的实现跑同一套用例时可以拿它们对照。
- **直接取具体类型**：`InMemoryCacheStore`、`InMemoryObjectCache` 总是按具体类型登记，即使本包没有被选中提供任何契约接口，也能在测试或诊断代码里按类型取到。

## 常见问题

### 部署了两个实例，锁没有互斥

两个实例各有一份 `InMemoryCacheStore`，锁只在进程内有效。装配 [Caching.Redis](/packages/caching-redis) 让它赢得 `caching.distributed`。

### 缓存里的对象被改了，别的请求读到了改动

对象缓存保存的是引用。把放进缓存的类型做成不可变的（`record` 加 `init` 属性、只读集合），或者写入前复制一份。

### 健康检查一直报 caching.inmemory.capacity 降级

某张表的条目数到了 `MaxEntries`，此时每次写入都在淘汰旧条目。调大 `MaxEntries`，或用[键管理](/caching/hybrid#键管理)列出键找出无界增长的前缀。

### 改了 DefaultTimeToLiveSeconds，已有的条目没变

存活时间在写入时算定，只影响之后没有指定过期的写入。

## 延伸阅读

- 本章：[缓存读写](/caching/basics)、[分布式锁与幂等](/caching/locks)、[分区限流](/caching/rate-limiting)、[两级缓存与键管理](/caching/hybrid)
- 同领域：[Caching.Abstractions](/packages/caching-abstractions)、[Caching.Redis](/packages/caching-redis)、[Caching.Hybrid](/packages/caching-hybrid)、[Caching.Remote](/packages/caching-remote)
- 组合包：[Profiles.Standard](/packages/profiles-standard)
- 规范：RFC-0006《缓存、分布式锁、幂等与限流》；ADR-0055、ADR-0058、ADR-0361
