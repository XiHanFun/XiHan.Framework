来源：https://framework.docs.xihanfun.com/caching/hybrid

# 两级缓存与键管理

这一页讲缓存子系统的三件进阶的事：`Caching.Hybrid` 把进程内缓存与共享缓存叠成两级、读路径少一次网络往返；键管理与变更订阅接口给运维界面列键、看元数据、按前缀删除；`Caching.Remote` 让任意语言写的进程外插件承担共享缓存；读完你能在多实例部署下压低缓存读延迟、写出缓存管理页面，并知道远程 Provider 的边界。

## 概念

多级缓存与一致性的一般讨论见[缓存](/concepts/caching)。装配了 Redis 之后，每次 `ISharedCache` 读取都是一次网络往返，读多写少的热点数据（配置、字典、权限）为此付出的延迟远高于它真正变化的频率。两级缓存在本进程放一层有界的 L1，命中就不出进程，未命中再读 L2 并回填；代价是 L1 可能短时间落后于 L2，所以框架用 L2 的变更通知跨实例失效 L1，并给 L1 一个存活上限兜底。

`Caching.Hybrid` 提供 `caching.local@1` 并依赖 `caching.distributed@1`：装配后 `ICache` 变成 `HybridObjectCache`，`ISharedCache` 仍是 L2 本身。

| 术语 | 说明 |
| --- | --- |
| L1 | 进程内的对象表，有界 LRU，直接存对象引用 |
| L2 | 被选中提供 `caching.distributed` 的 `ISharedCache`（Redis、远程或内存实现） |
| `LocalCapacity` | L1 条目上限，默认 10000，满时淘汰最久未访问的条目 |
| `LocalTimeToLive` | L1 存活上限，默认 30 秒；条目在 L1 里的寿命是自身过期与它的较小者 |
| `ICacheChangeFeed` | L2 存储的变更通知；Redis 存储实现它，别的实例写入或删除后本实例 L1 立即失效 |
| `HybridObjectCache.InvalidatesAcrossInstances` | 是否订阅到了 L2 的变更通知 |

> 图：Hybrid 只顶替 caching.local：ICache 换成 HybridObjectCache，L2 取被选中提供 caching.distributed 的 ISharedCache；L2 的存储有变更通知时订阅它

取舍：

| | 只装 Redis | Redis + Hybrid |
| --- | --- | --- |
| `ICache` 命中 | 进程内，但各实例各存一份、互不失效 | L1 进程内，变更通知跨实例失效 |
| `ISharedCache` 命中 | 一次 Redis 往返 | 同左（`ISharedCache` 不经 L1） |
| 旧值窗口 | `ICache` 上直到条目过期 | 通常没有；通知丢失时最长 `LocalTimeToLive` |
| 内存占用 | 每实例一份内存缓存 | 每实例一份 L1，上限 `LocalCapacity` |

选择建议：多实例部署且有读多写少的数据时加 Hybrid；需要强一致的键直接用 `ISharedCache`，不经 L1；单实例不需要 Hybrid，内存实现本来就不出进程。

## 快速开始

接在[缓存读写](/caching/basics#换成-redis)装配的 Redis 上再多一个包与一行：

```bash
dotnet add package XiHan.Framework.Caching.Hybrid
```

```csharp
using XiHan.Framework.Caching.Hybrid;
using XiHan.Framework.Caching.Redis;

// Hybrid 顶替内存实现的 caching.local，L2 取 Redis 提供的 caching.distributed
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<RedisCachingFeature>()
    .UseFeature<HybridCachingFeature>());
```

```json
{
  "XiHan": {
    "Caching": {
      "Redis": { "Configuration": "localhost:6379" },
      "Hybrid": { "LocalCapacity": 10000, "LocalTimeToLiveSeconds": 30 }
    }
  }
}
```

业务代码不变：[缓存读写](/caching/basics#快速开始)里的 `ProductCache` 注入的还是 `ICache`。现在第一次 `GetOrCreateAsync` 两级都未命中才执行工厂，写入先到 Redis 再进 L1；同一实例 30 秒内的再次读取不出进程，别的实例第一次读取从 Redis 取到后回填自己的 L1。在别的实例上调用 `InvalidateAsync` 删掉这个键，Redis 发出变更通知，本实例的 L1 随之删掉，下一次读取回到 Redis。

单实例开发不装 Redis 时，L2 是内存实现的共享缓存，读写规则一样，只是没有跨实例失效可谈。

## 详细用法

### 读写规则

> 图：两级缓存的读写路径：读先查 L1，未命中读 L2 并在失效轮次没变时回填；写与删先 L2 后 L1

- **读**：L1 命中直接返回；未命中读 L2，命中后回填 L1。批量读只把 L1 未命中的键一次交给 L2。
- **回填**：读 L2 之前记下这个键的失效轮次，回填前核对。读的途中这个键失效过（本实例写了、删了，或收到别的实例的变更通知），读回的值可能早于那次写入，于是照常返回但不回填，下一次读取再去 L2。`GetAsync`、`GetManyAsync`、`GetOrCreateAsync` 都按这条规则。
- **写与删**：先 L2 再 L1。L2 失败时异常抛给调用方，L1 不留下别的实例看不到的值。删除时两级任一存在过即报告删到。
- **`GetOrCreateAsync`**：同键的并发由两级缓存自己合并：L1 同时未命中的调用只读一次 L2（`GetAsync`），两级都未命中只执行一次工厂，结果写 L2（`SetAsync`）再回填 L1，不调用 L2 的 `GetOrCreateAsync`。本实例的写入、删除与 L2 的变更通知让在途的回源脱钩，结果不写回、不回填。工厂交出 `null` 抛 `ArgumentNullException`。合并的其余规则见[同键并发只回源一次](/caching/basics#同键并发只回源一次)。
- **存活时间**：经本实例写入的条目在 L1 里存活「条目自己的过期时长」与 `LocalTimeToLive` 的较小者，滑动过期在 L1 里按绝对时间处理；从 L2 回填的条目存活 `LocalTimeToLive`。
- **引用**：L1 存对象引用，取回的对象不得修改，与内存实现的约定一致。`ICache.Store` 是 L2 的字节存储。

### 跨实例失效

跨实例失效依赖 L2 存储的变更通知 `ICacheChangeFeed`。Redis 存储实现了它：每次写入与删除后同步通知本实例的订阅者，并以发后不等的方式向频道 `<KeyPrefix>__changes` 发布；其他实例收到后删掉 L1 里的这些键或前缀（`CacheChange.Keys` / `CacheChange.Prefix`）。消息带来源标识，不回送给发出者。

> 图：跨实例失效与回填赛跑：实例 A 写入后经 Redis 频道通知实例 B 删掉 L1；B 在途读回的旧值晚于通知到达，失效轮次已变，所以不回填

通知是尽力而为的，断线期间可能丢失；`XiHan:Caching:Redis:PublishChanges` 设为 `false` 可以关掉发布（本实例的同步通知不受影响）。L2 的存储没有变更通知时（远程 Provider、内存实现），绕过本实例 `HybridObjectCache` 的写入（别的实例的写入，本实例直接经 `ISharedCache` 或键管理的写入）不会失效 L1，读到旧值的时间最长为 `LocalTimeToLive`。

通知和读取会赛跑：L1 未命中时去读 L2，读的途中另一个实例写了这个键，变更通知先到（L1 里本来没有，删了个空），读回的旧值后到。「读的途中失效过就不回填」挡的就是这种情况。失效轮次按键的散列分 64 个条带记录：删除一个键让它所在条带的轮次加一，按前缀删除让全部条带加一。条带数固定、内存有界；同条带的无关失效也会挡掉一次回填，只是多读一次 L2。

框架自己的授予缓存、租户目录缓存与翻译版本戳都走 `ICache`（[按范围失效的缓存区](/caching/basics#按范围失效的缓存区)）。多实例部署装上 Redis 与两级缓存后，它们的命中都在 L1、判定与租户解析不出进程，一个实例写入后其他实例经变更通知立即失效。只装 Redis 时 `ICache` 仍是每个实例各自的内存实现，授予撤销、租户停用与新翻译在其他实例上要等存活时间（授予与租户目录默认 30 秒，翻译等周期刷新，默认 5 分钟）。

### 键管理

管理界面需要按前缀列键、看条目元数据、按前缀删除。这些放在两个可选接口里（Preview），业务代码不依赖它们，管理界面显式转型使用：

| 接口 | 从哪里转 | 实现者 | 内容 |
| --- | --- | --- | --- |
| `ICacheStoreInspector` | `ICache.Store` / `ISharedCache.Store` | `InMemoryCacheStore`、`RedisCacheStore` | 字节条目 `CacheEntryInfo`：键、载荷字节数、剩余存活、滑动窗口 |
| `ICacheInspector` | `ICache` / `ISharedCache` 本身 | `InMemoryObjectCache` | 对象条目 `CachedObjectInfo`：键、类型全名、剩余存活、滑动窗口 |

内存实现的对象条目存在对象缓存自己的表里，不在字节存储里，所以要两份合起来才是一个缓存的全部条目；Redis 的条目都序列化进存储，只有 `ICacheStoreInspector`。远程插件两个都不实现，两级缓存的 L1 也不实现。

```csharp
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

public sealed class CacheAdmin(ISharedCache cache)
{
    public async ValueTask<List<string>> ListAsync(string prefix, CancellationToken cancellationToken)
    {
        var keys = new List<string>();
        // 对象条目（内存实现）与字节条目各列一遍
        if (cache is ICacheInspector objects)
        {
            await CollectAsync(query => objects.ListKeysAsync(query, cancellationToken), prefix, keys);
        }

        if (cache.Store is ICacheStoreInspector bytes)
        {
            await CollectAsync(query => bytes.ListKeysAsync(query, cancellationToken), prefix, keys);
        }

        // Redis 的 SCAN 可能让同一个键出现在两页
        return [.. keys.Distinct(StringComparer.Ordinal)];
    }

    public async ValueTask<Result<long>> RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken)
    {
        if (cache.Store is not ICacheStoreInspector bytes)
        {
            return 0L;
        }

        // 空前缀或不合文法：CACHING_VALIDATION_004，不访问后端
        return await bytes.RemoveByPrefixAsync(prefix, cancellationToken);
    }

    private static async ValueTask CollectAsync(Func<CacheKeyQuery, ValueTask<Result<CacheKeyPage>>> list, string prefix, List<string> keys)
    {
        string? continuation = null;
        do
        {
            // 每页条数来自请求时越界是 CACHING_VALIDATION_003（400）；这里是常量，直接取值
            var page = (await list(new CacheKeyQuery { Prefix = prefix, PageSize = 200, ContinuationToken = continuation })).ValueOrThrow();
            keys.AddRange(page.Items.Select(static k => k.Value));
            continuation = page.ContinuationToken;
        }
        while (continuation is not null);
    }
}
```

| 方法 | 语义 |
| --- | --- |
| `ListKeysAsync(query, ct)` | 返回 `Result<CacheKeyPage>`，本页的键在 `Items`，没有更多时 `ContinuationToken` 为 `null`；已过期的键不列出 |
| `InspectAsync(key, ct)` | 返回 `Maybe<…>`：不存在或已过期为无值；读元数据不延长滑动过期，对象条目也不读出值 |
| `RemoveByPrefixAsync(prefix, ct)` | 返回 `Result<long>`（删除数）；前缀为空或不合法返回 `CACHING_VALIDATION_004`、不访问后端，没有「清空全部」 |

`CacheKeyQuery` 的成员：

| 成员 | 默认值 | 说明 |
| --- | --- | --- |
| `Prefix` | 空字符串（全部） | 与键同文法；不合法不在构造时抛出，列键时返回 `CACHING_VALIDATION_004`（参数 `prefix`、`max`） |
| `PageSize` | 100（`CacheKeyQuery.DefaultPageSize`） | 1 到 1000（`CacheKeyQuery.MaxPageSize`）；越界不在构造时抛出，存储先经 `CacheKeyQuery.Validate(CacheKeyQuery.Revision)` 核对、返回 `CACHING_VALIDATION_003`（HTTP 400，参数 `pageSize`、`max`），不访问后端 |
| `ContinuationToken` | `null` | 上一页返回的续页标记 |

内存实现按键的序数顺序分页，续页标记是上一页最后一个键，`RemoveByPrefixAsync` 返回删除的条目中仍存活的条数。Redis 用单个端点的 `SCAN`：续页标记是游标，`PageSize` 只是提示值，同一个键可能出现在两页（管理界面自己去重），传入不是游标的续页标记抛 `ArgumentException`；前缀里的 glob 字符会被转义，按前缀匹配而不是按模式。读值、改值、删单个键仍走 `ICache` / `ICacheStore`。经 Redis 存储删除的键同样触发变更通知，各实例两级缓存的 L1 随之失效。

要整体失效一批数据，就给应用的键统一加一个前缀（如 `catalog:`）、按它删除；Redis 上还可以换一个 `KeyPrefix` 让旧条目自然过期。

### 变更订阅

`ICacheChangeFeed`（Preview）不只给两级缓存用，应用自己维护的本地副本也可以订阅它：

```csharp
using System.Collections.Concurrent;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Stores;

public sealed class LocalMirror : IDisposable
{
    private readonly ConcurrentDictionary<string, string> _copies = new(StringComparer.Ordinal);
    private readonly IDisposable? _subscription;

    public LocalMirror(ISharedCache cache)
    {
        // 只有实现了变更通知的存储（Redis）才订阅得到
        _subscription = cache.Store is ICacheChangeFeed feed ? feed.Subscribe(OnChanged) : null;
    }

    public bool InvalidatesAcrossInstances => _subscription is not null;

    // 处理器在写入的调用里同步执行，只做内存操作
    private void OnChanged(CacheChange change)
    {
        if (change.Prefix is { } prefix)
        {
            foreach (var key in _copies.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)))
            {
                _copies.TryRemove(key, out _);
            }

            return;
        }

        foreach (var key in change.Keys)
        {
            _copies.TryRemove(key.Value, out _);
        }
    }

    public void Dispose() => _subscription?.Dispose();
}
```

`Subscribe(handler)` 返回的 `IDisposable` 释放即退订。处理器在写入的调用里同步执行，不应阻塞或抛出；本实例的订阅者同步收到通知，其他实例经后端转发、不回送给发出者；跨实例通知尽力而为，可能丢失。`CacheChange` 要么是一组键（`Keys`，`CacheChange.ForKeys`），要么是一个前缀（`Prefix`，`CacheChange.ForPrefix`）。

### 远程 Provider

`Caching.Remote`（Experimental）让任意语言写的进程外插件承担 `caching.distributed`（规范 RFC-0019《远程 Provider》）。插件实现固定的操作集 `cache-entries.*`（常量在 `RemoteCacheOperations`），由 `Plugins.OutOfProcess` 按目录发现并登记代理操作；`Caching.Remote` 按操作 ID 直接执行这些代理操作，把它接成 `ISharedCache`、`IDistributedLock`、`IDistributedCache` 与幂等中间件。

> 图：远程 Provider 把字节存储的每个方法映射成一个代理操作，按操作 ID 直接执行、不经管道；插件用任意语言实现 cache-entries.* 并管理自己的后端

装配时在 `AddXiHan` 里加插件宿主与本 Provider 两个特性：

```csharp
using XiHan.Framework.Caching.Remote;
using XiHan.Framework.Plugins.OutOfProcess;

// 插件宿主发现并登记 cache-entries.* 代理操作；Remote 顶替内存实现的 caching.distributed
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OutOfProcessPluginsFeature>()
    .UseFeature<RemoteCachingFeature>());
```

```json
{
  "XiHan": {
    "Plugins": {
      "OutOfProcess": {
        "Directories": [ "plugins/cache-go" ],
        "Grants": { "xihan.samples.cache-go": [ "config:XiHan:Cache" ] }
      }
    },
    "Caching": { "Remote": { "TimeoutMilliseconds": 5000 } }
  }
}
```

示例插件的清单要读宿主配置节 `XiHan:Cache`，宿主要在 `Grants:<清单 ID>` 里授予 `config:XiHan:Cache`，没授予时插件以 `PLUGINS_DENIED_001` 被拒绝加载。每次操作带 `TimeoutMilliseconds`（默认 5000）的截止时间。插件返回的缓存域错误（`CACHING_VALIDATION_001` 键不合法、`CACHING_VALIDATION_002` 过期选项不合法）原样成为 `FrameworkException`；插件未加载、操作未登记、进程不可达、超时都映射为 `CACHING_UNAVAILABLE_001`。远程 Provider 没有键管理、变更通知与限流存储，适合已有别的语言实现的缓存服务；生产上多实例共享缓存优先用 `Caching.Redis`。插件的写法、示例与协议见 [Caching.Remote](/packages/caching-remote)，插件机制见[进程外插件](/plugins/out-of-process)。

### 配置

| 键 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:Hybrid:LocalCapacity` | 正整数 | 10000 | L1 条目上限，满时淘汰最久未访问的条目 |
| `XiHan:Caching:Hybrid:LocalTimeToLiveSeconds` | 正数 | 30 | L1 存活上限，也是变更通知缺失时最长的旧值窗口 |
| `XiHan:Caching:Redis:PublishChanges` | 布尔 | `true` | 写入与删除后是否向变更频道发布 |
| `XiHan:Caching:Remote:TimeoutMilliseconds` | 正整数 | 5000 | 远程 Provider 每次操作的截止时间 |

非法值在装配时抛 `ArgumentException`。其余键见 [Caching.Hybrid](/packages/caching-hybrid#配置)、[Caching.Redis](/packages/caching-redis#配置)、[Caching.Remote](/packages/caching-remote#配置)。

## 进阶与大型项目

- **`LocalTimeToLive` 怎么定**：它是通知丢失时的最长旧值窗口，也决定 L1 的命中率。权限、租户状态这类安全相关的数据保持默认的 30 秒或更短；纯展示的字典可以放长。
- **`LocalCapacity` 怎么定**：按热点数据的条目数给，每个实例各占一份；L1 存的是对象引用，大对象（整张价目表）比条目数更占内存，大对象不要放进 L1 太多。
- **滑动过期经 L1 读取按绝对时间到期**：L1 命中不触达 L2，不会延长 L2 里的滑动过期。依赖滑动续期的数据（如会话）直接用 `ISharedCache`。
- **断线与重连**：Redis 断线期间的变更通知会丢，重连后 L1 里可能有最长 `LocalTimeToLive` 的旧值。对一致性敏感的写入方，写完后可以在关键读取处改用 `ISharedCache`。
- **键管理的权限**：按前缀删除对缓存是破坏性的，管理界面的操作要有自己的权限码，并且只开放应用自己的前缀，不让人删掉 `lock:`、`idem:`、`ratelimit:` 这些框架占用的键。
- **监控**：启动后检查 `HybridObjectCache.InvalidatesAcrossInstances`，为 `false` 时记一条警告（见 [Caching.Hybrid](/packages/caching-hybrid#使用示例)）；`HybridObjectCache.LocalCount` 是 L1 当前的条目数。

## 扩展与二次开发

- **让自己的存储支持两级缓存的跨实例失效**：存储实现 `ICacheChangeFeed`，在每次写入、删除与按前缀删除后通知订阅者，并经后端把通知转发给其他实例。`HybridObjectCache` 在构造时检查 L2 的 `Store` 是否实现了它。
- **让自己的存储支持键管理**：实现 `ICacheStoreInspector`，在 `ListKeysAsync` 开头调用 `query.Validate(CacheKeyQuery.Revision)`，在 `RemoveByPrefixAsync` 开头调用 `CacheKeyQuery.ValidateRemovalPrefix(prefix)`，失败直接返回、不访问后端；`Caching.Conformance` 的 `CacheStoreConformance` 对实现了它的存储会多跑键管理的用例。
- **远程后端**：用任意语言实现 `cache-entries.*` 操作集，见 [Caching.Remote](/packages/caching-remote#插件协议)。

## 常见问题

### 装了 Hybrid，别的实例写入后本实例还是读到旧值

先看 `HybridObjectCache.InvalidatesAcrossInstances`：为 `false` 说明 L2 没有变更通知（远程 Provider、内存实现），旧值要等 `LocalTimeToLive`。为 `true` 时检查 `XiHan:Caching:Redis:PublishChanges` 是否被关掉、几个实例的 `KeyPrefix` 是否相同（变更频道是 `<KeyPrefix>__changes`）。

### 键管理列出来的键有重复

Redis 的 `SCAN` 不保证每个键只出现一次，管理界面自己去重。

### 为什么不能清空全部缓存

`RemoveByPrefixAsync` 要求非空前缀，避免一次误操作删掉锁、幂等记录与限流状态。给应用的键统一加前缀后按前缀删除，或者换一个 `KeyPrefix` 让旧条目自然过期。

### 两级缓存要不要也给 ISharedCache 用

不需要，也做不到：`ISharedCache` 始终指向 L2，语义是所有实例读同一份数据。要两级缓存的读延迟，就注入 `ICache`。

## 延伸阅读

- 概念：[缓存](/concepts/caching)
- 本章：[缓存读写](/caching/basics)、[分布式锁与幂等](/caching/locks)、[分区限流](/caching/rate-limiting)
- 包参考：[Caching.Hybrid](/packages/caching-hybrid)、[Caching.Remote](/packages/caching-remote)、[Caching.Redis](/packages/caching-redis)、[Caching.InMemory](/packages/caching-inmemory)、[Caching.Abstractions](/packages/caching-abstractions)
- 进程外插件的发现、握手与操作代理：[进程外插件](/plugins/out-of-process)
- Redis 的发布订阅与游标遍历：[Redis Pub/Sub](https://redis.io/docs/latest/develop/interact/pubsub/)、[SCAN](https://redis.io/docs/latest/commands/scan/)
