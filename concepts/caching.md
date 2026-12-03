来源：https://framework.docs.xihanfun.com/concepts/caching

# 缓存

这一页讲缓存的通用知识：几种读写模式，过期与失效怎么做，击穿、雪崩、穿透分别是什么、怎样防，多级缓存的取舍；再对应到本框架的字节存储、类型化缓存、`GenerationCache<T>` 与两级缓存。读完你能决定一份数据该不该缓存、缓存在哪一层、怎样让它在写入后失效，并知道该装哪个 Provider。

## 概念

缓存是把算过、查过的结果放在更近、更快的地方，下次直接拿来用。它用空间与一致性换速度：缓存里的值是源数据的一份副本，副本与源之间总有一段时间可能不一致，设计缓存就是在决定「能容忍多旧」与「怎样让旧值尽快消失」。

### 读写模式

| 模式 | 读 | 写 | 特点 |
| --- | --- | --- | --- |
| 旁路缓存（cache-aside） | 应用先查缓存，未命中再查源并写回 | 应用改源，再删缓存 | 最常用；缓存挂了还能直接读源；第一次读必然未命中 |
| 读穿透（read-through） | 应用只问缓存，未命中时由缓存去加载 | 同旁路缓存 | 加载逻辑集中，调用方代码更短 |
| 写穿透（write-through） | 同读穿透 | 写缓存时同步写源 | 缓存总是最新，但每次写都多一次写入 |
| 写回（write-behind） | 同读穿透 | 先写缓存，稍后批量写源 | 写入快；缓存崩溃会丢数据，一致性最弱 |
| 提前刷新（refresh-ahead） | 快到期时在后台预先重新加载 | — | 热点数据几乎不出现未命中，但会加载用不到的数据 |

> 图：旁路缓存：读时未命中才回源并写回，写时先改数据库再删缓存，让下一次读取重新加载

旁路缓存的写路径有两个常见问题。其一是先删缓存还是先改源：先删缓存，在改源提交之前另一个读取未命中，把旧值又写回缓存；先改源再删缓存，问题小得多，是推荐顺序。其二是即便顺序正确，一个在改源之前开始查询、在删缓存之后才写回的慢读取，仍会把旧值留到过期。解决办法是在写回时核对「我开始读的时候，这份数据有没有被失效过」，这正是按代数失效的思路。

### 过期与失效

- **绝对过期**：写入后固定存活一段时间，到点即失效。简单可靠，是兜底手段。
- **滑动过期**：每次读取都把到期时刻往后推，适合会话这类「一直有人用就一直保留」的数据；热点数据用它可能永远不刷新。
- **主动失效**：源数据变化时删除对应的键。要求写入方知道缓存了哪些键，键的设计要能从业务标识直接算出来。
- **版本或代数**：给一组键挂一个版本号，失效时只换版本号，版本号对不上的条目读取时一律视为未命中、自然过期。适合「一个租户调价，所有类别的价目都作废」这种按范围失效。
- **事件驱动失效**：写入方发一条变更消息，各个实例收到后清本地缓存，见[事件驱动](/concepts/event-driven)。

再好的失效机制也可能失手（消息丢了、进程崩了），所以所有条目都应该带过期时间，作为最后的兜底。

### 击穿、雪崩与穿透

| 问题 | 现象 | 原因 | 常见对策 |
| --- | --- | --- | --- |
| 击穿 | 一个热点键过期的瞬间，大量请求同时回源 | 同一个键的并发未命中 | 同键只放一个请求回源，其余等它的结果；热点键提前刷新 |
| 雪崩 | 大量请求同时打到数据库，甚至拖垮它 | 一批键在同一时刻过期，或缓存服务整个不可用 | 过期时间加随机抖动；多级缓存；缓存故障时限流、降级 |
| 穿透 | 查不存在的数据，每次都未命中、每次都回源 | 查询的键在源里根本没有，可能是恶意请求 | 把「不存在」也缓存一小段时间；在入口校验参数；用布隆过滤器预判 |

### 多级缓存

进程内缓存（L1）快到只是一次内存访问，但每个实例各有一份，写入后其他实例看不见；共享缓存（L2，如 Redis）所有实例看到同一份，但每次读取都是一次网络往返。两级叠加：读先查 L1，未命中再查 L2 并回填 L1；写入经 L2 广播变更，让各实例的 L1 失效。L1 的存活时间要短，变更通知丢失时靠它兜底。

### 解决什么问题

- 降低读延迟：把一次数据库查询或远程调用缩短成一次内存或 Redis 访问。
- 保护后端：读多写少的数据不必每次都打到数据库，后端可以按写入量而不是读取量来规划容量。
- 存放计算代价高的结果：权限判定、价目表、配置合并这类需要多次查询才能得出的数据。

## 优缺点与适用场景

| 优点 | 缺点 |
| --- | --- |
| 读延迟与后端负载显著下降 | 数据可能过时，一致性要专门设计 |
| 后端短暂抖动时还能撑一会儿 | 多一层要运维、要监控的组件 |
| 实现成本低，加在读路径上即可 | 失效逻辑分散，容易漏删或删错 |
| 能叠多级，按需取舍速度与共享 | 击穿、雪崩、穿透要提前防 |

适合：

- 读远多于写的数据：配置、字典、菜单、权限授予、商品详情。
- 计算或查询代价高、短时间内结果不变的数据。
- 能容忍短暂过时的展示数据：排行榜、统计数字。

不适合：

- 每次都必须读到最新值的数据：库存扣减、余额、需要并发控制的写前读取。这类读取直接查源，并发由数据库的条件更新或并发戳保证。
- 几乎不重复读取的数据：命中率低，白白占用内存。
- 写得比读还频繁的数据：失效的开销超过收益。
- 体积很大、序列化代价高的对象：缓存了也省不了多少时间。

## 怎么取舍

| 问题 | 建议 |
| --- | --- |
| 缓存在哪一层 | 单实例用进程内缓存；多实例且数据要所有实例一致，用共享缓存；读得极多、又能容忍几十秒延迟的热点，用两级缓存 |
| 过期时间设多久 | 按「能容忍多旧」定，而不是按「越长越省」定；同一批写入的条目加随机抖动 |
| 写入后怎样失效 | 能从业务标识算出键的，提交后删键；一次写入影响一批键的，用代数失效 |
| 查不到的怎么办 | 把「没有」也缓存，过期时间比正常值短 |
| 缓存挂了怎么办 | 读路径可以直接回源时就回源，但要有限流保护后端；不能回源的，让调用失败，不要把故障当成未命中 |

建议：

- 先测出瓶颈再加缓存。缓存不是默认动作，每加一处都要想清楚它的键、过期时间与失效时机。
- 键由业务维度拼成，带上租户、语言这类会改变结果的维度，统一加应用前缀，方便按前缀管理。
- 缓存值用不可变的类型，取回的对象不要改。
- 一致性要求高的读取不走缓存，不要用「缓存时间设短一点」来对付。

## 本框架怎么落地

### 两个能力与两种缓存

缓存子系统提供两个能力：`caching.local@1` 的服务是进程内的 `ICache`，`caching.distributed@1` 的服务是跨进程共享的 `ISharedCache`，以及在同一个字节存储上实现的分布式锁、幂等与 `IDistributedCache` 适配。两种缓存都是类型化的，提供 `GetAsync<T>`、`SetAsync<T>`、`RemoveAsync`、`GetOrCreateAsync<T>` 与批量方法；底下是按字节读写的存储契约 `ICacheStore`，Provider 只实现它。缓存键是 `CacheKey`，UTF-8 编码后最多 512 字节，从字符串创建要显式构造（`new CacheKey(text)`），不合法时抛出。

框架对应上面的模式：

| 概念 | 框架里的对应 |
| --- | --- |
| 旁路缓存、读穿透 | `GetOrCreateAsync<T>(key, factory, options, ct)`：命中返回，未命中执行工厂并写回 |
| 绝对过期、滑动过期 | `CacheEntryOptions.Expires(ttl)`、`CacheEntryOptions.Sliding(window)`，二选一；不设时用 Provider 的缺省存活时间（300 秒），经框架写入的条目总会过期 |
| 主动失效 | `RemoveAsync` / `RemoveManyAsync` |
| 代数失效 | `GenerationCache<T>`（Preview）：按范围整体失效，并挡住失效前开始、失效后才写回的慢读取 |
| 击穿 | `GetOrCreateAsync` 合并同一缓存实例上同键的并发未命中，只有先到的调用执行工厂 |
| 多级缓存 | `Caching.Hybrid` 的 `HybridObjectCache` |

缓存不可达时，所有方法抛出携带 `CACHING_UNAVAILABLE_001` 的异常，不会把故障当成未命中返回。`GenerationCache<T>` 是例外：后端故障时绕过缓存直接查源、不写回，结果仍然正确。

### 一个带防护的读穿透

下面的 `ProductCache` 在框架的读穿透上补了两样框架不自动做的事：过期时间的随机抖动，以及缓存「不存在」。缓存值不能是 `null`，所以用一个包装记录承载查不到的结果：

```csharp
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Stores;

public sealed record ProductView(Guid Id, string Name, int Price);

// 缓存值不能是 null：查不到也缓存一个「没有」，挡住对不存在的键反复回源
public sealed record ProductLookup(ProductView? Product);

public sealed class ProductCache(ICache cache)
{
    public async ValueTask<ProductView?> GetAsync(string tenantId, Guid id, Func<CancellationToken, ValueTask<ProductView?>> load, CancellationToken cancellationToken)
    {
        // 存活时间加一点随机，同一批写入的条目不会在同一刻一起过期
        var ttl = TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(Random.Shared.Next(0, 60));
        var lookup = await cache.GetOrCreateAsync(
            Key(tenantId, id),
            async ct => new ProductLookup(await load(ct)),
            CacheEntryOptions.Expires(ttl),
            cancellationToken);
        return lookup.Product;
    }

    // 写库成功之后删掉缓存，下一次读取重新加载
    public ValueTask<bool> InvalidateAsync(string tenantId, Guid id, CancellationToken cancellationToken)
        => cache.RemoveAsync(Key(tenantId, id), cancellationToken);

    // 键里带上租户：缓存不会自动按租户隔离
    private static CacheKey Key(string tenantId, Guid id) => new($"product:{tenantId}:{id:N}");
}
```

这段代码在单实例上用进程内缓存；把 `ICache` 换成 `ISharedCache`、装上 Redis，就在多实例之间共享。跨进程缓存要把值序列化，`ProductLookup` 与 `ProductView` 要写进登记给缓存的源生成 JSON 上下文，见[缓存读写](/caching/basics#序列化器)。同键并发合并、工厂失败与取消的细节见[同键并发只回源一次](/caching/basics#同键并发只回源一次)。

### 按范围失效

一次写入要作废一批条目时（一个租户调价，它下面所有商品类别的价目都要作废），逐个删键要先知道缓存里有哪些键，而 `ICache` 没有按前缀删除。`GenerationCache<T>` 给每个范围记一个代数，条目写回时带上读取开始时的代数，读取时代数不符就当未命中；失效只是换一个代数。框架自己的权限授予缓存与租户目录缓存都用它。写入方的推荐做法是在写入的事务里失效一次，提交之后再失效一次，见[按范围失效的缓存区](/caching/basics#按范围失效的缓存区)。

### 选哪个 Provider

> 图：两级缓存：每个实例一层有界的进程内缓存，共享一层 Redis；一个实例写入后，Redis 的变更通知让其他实例丢掉本地副本

| 部署 | 装配 | `ICache` | `ISharedCache`、锁、幂等 |
| --- | --- | --- | --- |
| 单实例、开发与测试 | `UseStandardProfile()`，自带 `Caching.InMemory` | 进程内 | 进程内，只在单实例下正确 |
| 多实例 | 再加 `RedisCachingFeature` | 仍是每个实例各自的进程内缓存 | Redis |
| 多实例，读多写少的热点要低延迟 | 再加 `RedisCachingFeature` 与 `HybridCachingFeature` | 两级：L1 进程内 + L2 Redis，跨实例失效 | Redis |
| 已有别的语言实现的缓存服务 | 再加 `OutOfProcessPluginsFeature` 与 `RemoteCachingFeature`（Experimental） | 进程内 | 进程外插件 |

几条要点：

- 内存实现每张表最多 `MaxEntries`（缺省 10000）条，满了按最久未访问淘汰；它的共享缓存、锁与幂等只在本进程有效，部署多个实例前必须换成 Redis 或远程 Provider。
- 只装 Redis 时 `ICache` 仍在进程内，其他实例写入后，本实例要等存活时间才看到新值。要让 `ICache` 也跨实例失效，同时装 Redis 与 Hybrid：L1 缺省最多 10000 条、最多存活 30 秒，Redis 存储每次写入与删除都在频道 `<KeyPrefix>__changes` 上发出变更通知，其他实例收到后删掉 L1 里的对应条目。通知是尽力而为的，断线期间丢失的部分靠 L1 的存活上限兜底。
- 缓存专用的 Redis 可以配 `allkeys-lru` 这类淘汰策略；与消息共用一台 Redis 时，淘汰策略要按消息的要求配，见[队列与流](/messaging/streams#redis)。

装配写法、配置键与健康项见[缓存读写](/caching/basics)与[两级缓存与键管理](/caching/hybrid)。

### 框架不提供的

| 框架不提供 | 应用可以这样做 |
| --- | --- |
| 过期时间的随机抖动 | 写入时自己在存活时间上加随机量，如上例 |
| 缓存「不存在」 | 用包装类型承载可能为空的结果，如上例的 `ProductLookup` |
| 布隆过滤器 | 先在入口校验参数；确有需要时由应用自己维护 |
| 写穿透、写回 | 写入走数据库，提交后删缓存；写回会丢数据，一般不建议 |
| 提前刷新 | 用[调度作业](/scheduling/jobs)定期重新加载少数热点键 |
| 跨实例只回源一次 | 同键合并只在一个缓存实例内；确需跨实例时先用[分布式锁](/concepts/distributed-lock)串行化，或接受每个实例各回源一次 |
| 自动按租户隔离键 | 把租户写进键里；幂等中间件的键是例外，它自己带上租户 |

## 常见问题

### 更新了数据，别的实例还读到旧值

多半是只装了 Redis：`ICache` 仍是每个实例各自的进程内缓存，其他实例要等存活时间。需要跨实例一致的数据用 `ISharedCache`，或者同时装 Redis 与 Hybrid，让变更通知去失效各实例的 L1。

### 缓存挂了，为什么调用直接失败

框架不把存储故障伪装成未命中，避免缓存故障悄悄变成数据库的洪峰。读路径确实可以回源的，在调用处捕获异常后回源，并配合[限流](/caching/rate-limiting)保护后端。

### 能不能让条目永不过期

不能，经框架写入的条目总有过期时间。需要长期保留的数据放进数据库；需要长时间缓存的，设一个足够长的存活时间并在写入时主动失效。

### `GetOrCreateAsync` 的工厂还是执行了好几次

合并只发生在同一个缓存实例、同一个键、同一种结果类型的并发调用之间。多个实例会各自回源一次；回源期间有人写入或删除了这个键，这次结果不写回，后面的调用会重新回源。

## 延伸阅读

- 站内：[缓存读写](/caching/basics)、[两级缓存与键管理](/caching/hybrid)、[分布式锁与幂等](/caching/locks)、[分区限流](/caching/rate-limiting)、[Caching.Abstractions 包](/packages/caching-abstractions)
- 相关概念：[分布式锁](/concepts/distributed-lock)、[事件驱动](/concepts/event-driven)、[CQRS](/concepts/cqrs)、[多租户](/concepts/multi-tenancy)
- [ASP.NET Core 中的缓存概述](https://learn.microsoft.com/zh-cn/aspnet/core/performance/caching/overview)、[ASP.NET Core 中的分布式缓存](https://learn.microsoft.com/zh-cn/aspnet/core/performance/caching/distributed)
- [缓存端模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/cache-aside)、[缓存指南](https://learn.microsoft.com/zh-cn/azure/architecture/best-practices/caching)
- [Redis 键淘汰策略](https://redis.io/docs/latest/develop/reference/eviction/)
- 维基百科：[缓存](https://zh.wikipedia.org/wiki/缓存)、[布隆过滤器](https://zh.wikipedia.org/wiki/布隆过滤器)
