来源：https://framework.docs.xihanfun.com/caching/basics

# 缓存读写

这一页讲怎样在特性里读写缓存：缓存子系统提供的两个能力、字节存储与类型化缓存的分工、四种装配怎么选，以及过期、批量、同键并发、按范围失效与序列化器的规则；读完你能给自己的服务加一层缓存，并在单实例与多实例部署之间切换实现而不改业务代码。

## 概念

缓存是什么、命中率与一致性怎样取舍，见[缓存](/concepts/caching)。这里只讲本框架怎样组织缓存。

缓存子系统按 RFC-0006《缓存、分布式锁、幂等与限流》提供两个能力，特性在清单里按能力 ID 依赖它们，由能力求解挑选实现（[能力图谱与 Provider](/startup/capabilities)）：

| 能力 | 服务 | 默认实现 | 显式 Provider |
| --- | --- | --- | --- |
| `caching.local@1` | `ICache`：本进程用的缓存 | `Caching.InMemory` | `Caching.Hybrid`（两级缓存） |
| `caching.distributed@1` | `ISharedCache`、字节存储 `ICacheStore`、`IDistributedLock`、`IDistributedCache`、Idempotency 阶段中间件；可选的限流存储 `IRateLimitStore` | `Caching.InMemory`（只在单实例下正确） | `Caching.Redis`、`Caching.Remote` |

> 图：业务代码只面对 ICache 与 ISharedCache；Provider 只实现字节存储 ICacheStore，锁、幂等与 IDistributedCache 都建在同一个存储的原子原语上

子系统只有一个存储契约 `ICacheStore`，按字节读写，Provider 只实现它；类型化缓存、[分布式锁与幂等](/caching/locks)与 .NET 的 `IDistributedCache` 适配都由抽象包建在它之上。业务代码只面对两个接口：

- `ICache`：读写对象的缓存。`GetAsync<T>`、`SetAsync<T>`、`RemoveAsync`、`GetOrCreateAsync<T>` 与批量方法，`Store` 暴露底层字节存储。
- `ISharedCache`：继承 `ICache`，语义是跨进程共享：装了 Redis 这类 Provider 时所有实例读写同一份数据；只有内存实现时它仍在本进程内。

两类实现的存法不同：

- 进程内实现 `InMemoryObjectCache` 直接存对象引用、不序列化，取回的对象与写入的是同一个实例。
- 跨进程实现 `SerializingCache` 把 `ICacheStore` 与 `ICacheSerializer` 组合起来，写入时序列化，读取时反序列化。

### 怎样选择实现

`Caching.InMemory` 同时提供两个能力，[Profiles.Standard](/packages/profiles-standard) 已经装配它，不加任何 Provider 两种缓存都能用。再 `UseFeature` 一个显式 Provider 就顶替对应的能力，被顶替的能力内存实现不再登记服务：

| 装配 | `ICache` | `ISharedCache` 与锁、幂等 |
| --- | --- | --- |
| `UseStandardProfile()` | `InMemoryObjectCache` | 同一个 `InMemoryObjectCache` |
| 再加 `RedisCachingFeature` | `InMemoryObjectCache` | `SerializingCache` + `RedisCacheStore` |
| 再加 `HybridCachingFeature` | `HybridObjectCache`（L1 + 内存 L2） | `InMemoryObjectCache` |
| 再加 `RedisCachingFeature` 与 `HybridCachingFeature` | `HybridObjectCache`（L1 + Redis L2） | `SerializingCache` + `RedisCacheStore` |
| 再加 `OutOfProcessPluginsFeature` 与 `RemoteCachingFeature` | `InMemoryObjectCache` | `SerializingCache` + `RemoteCacheStore` |

> 图：四种装配的取舍：单实例用内存实现，多实例用 Redis，读多写少再叠两级缓存，后端要用别的语言实现时用远程 Provider

选择建议：

- **单实例、开发、测试**：什么都不加，用 Standard 自带的内存实现。
- **多实例部署**：加 `Caching.Redis`。不加时锁不互斥、幂等键在实例之间互不可见、限流各算各的。
- **多实例且读多写少**：再加 `Caching.Hybrid`，`ICache` 的命中留在本进程，Redis 的变更通知让别的实例立即失效。框架自己的授予缓存、租户目录缓存与翻译版本戳都走 `ICache`，多实例部署装了 `Security.Database`、`MultiTenancy.Database` 或 `Localization.Database` 时，不加它这些缓存跨实例只靠存活时间收敛。
- **缓存后端要用 .NET 以外的语言实现**：用 `Caching.Remote`（Experimental），见[两级缓存与键管理](/caching/hybrid#远程-provider)。

两个显式 Provider 同时提供 `caching.distributed`（如 Redis 与 Remote）时能力求解报 `KERNEL_CAPABILITY_004`，用配置键 `XiHan:Providers:caching.distributed` 写清单 ID（`xihan.caching.redis` 或 `xihan.caching.remote`）指定一个。

::: warning 内存实现的共享缓存只在单实例下正确
没有显式 Provider 时，`ISharedCache`、分布式锁、幂等去重与分区限流都只在本进程内有效。部署多个实例前必须装配 `Caching.Redis` 或 `Caching.Remote`。
:::

## 快速开始

从一个空的 Web 项目开始，给商品查询加一层读穿透缓存：

```bash
dotnet new web -n CacheDemo
cd CacheDemo
dotnet add package XiHan.Framework.Profiles.Standard
```

新建 `Catalog.cs`。`CatalogFeature` 在清单里声明依赖 `caching.local`，把 `ProductCache` 登记进容器；`ProductCache` 用 `GetOrCreateAsync` 读穿透：命中直接返回，未命中执行工厂并写入，十分钟后过期。

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace Acme.Catalog;

public sealed record ProductView(Guid Id, string Name, int Price);

public sealed class ProductCache(ICache cache)
{
    public ValueTask<ProductView> GetAsync(Guid id, Func<CancellationToken, ValueTask<ProductView>> load, CancellationToken cancellationToken)
        => cache.GetOrCreateAsync(Key(id), load, CacheEntryOptions.Expires(TimeSpan.FromMinutes(10)), cancellationToken);

    // 商品变更后删掉缓存，下一次读取重新加载
    public ValueTask<bool> InvalidateAsync(Guid id, CancellationToken cancellationToken)
        => cache.RemoveAsync(Key(id), cancellationToken);

    private static CacheKey Key(Guid id) => new($"catalog:product:{id:N}");
}

public sealed class CatalogFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.acme.catalog",
        Package = "Acme.Catalog",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(CachingCapabilities.Local, CachingCapabilities.Version),
        ],
        Entry = typeof(CatalogFeature).FullName,
    };

    public void Configure(FeatureContext context) => context.Services.AddSingleton<ProductCache>();
}
```

把 `Program.cs` 换成：

```csharp
using Acme.Catalog;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Profiles.Standard;

var builder = WebApplication.CreateBuilder(args);

// Standard 组合里的 Caching.InMemory 同时提供 caching.local 与 caching.distributed
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<CatalogFeature>());

var app = builder.Build();
app.UseXiHan();

// 演示用的计数器：工厂被执行了几次
var loads = 0;
app.MapGet("/products/{id:guid}", async (Guid id, ProductCache products, CancellationToken cancellationToken) =>
{
    var product = await products.GetAsync(id, _ =>
    {
        Interlocked.Increment(ref loads);
        return ValueTask.FromResult(new ProductView(id, "Keyboard", 199));
    }, cancellationToken);

    return Results.Ok(new { product.Name, product.Price, loads });
});

app.Run();
```

`dotnet run` 之后对同一个 ID 请求两次（端口以 `dotnet run` 的输出为准）：

```bash
curl http://localhost:5000/products/3f2504e0-4f89-11d3-9a0c-0305e82c3301
# {"name":"Keyboard","price":199,"loads":1}
curl http://localhost:5000/products/3f2504e0-4f89-11d3-9a0c-0305e82c3301
# {"name":"Keyboard","price":199,"loads":1}
```

第二次 `loads` 仍是 1：值来自缓存，工厂没有再执行。

### 换成 Redis

多实例部署时把共享缓存换成 Redis，业务代码不动：

```bash
dotnet add package XiHan.Framework.Caching.Redis
```

```csharp
using XiHan.Framework.Caching.Redis;

// Standard 里的内存实现继续提供 caching.local；Redis 顶替 caching.distributed
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<RedisCachingFeature>()
    .UseFeature<CatalogFeature>());
```

```json
{
  "XiHan": {
    "Caching": {
      "Redis": {
        "Configuration": "localhost:6379",
        "KeyPrefix": "acme:"
      }
    }
  }
}
```

`ProductCache` 注入的是 `ICache`，仍是每个实例各自的内存缓存。要让它在实例之间共享，把清单里的 `CachingCapabilities.Local` 换成 `CachingCapabilities.Distributed`、把 `ICache` 换成 `ISharedCache`；要保留进程内命中又跨实例失效，再加 [Caching.Hybrid](/caching/hybrid)。

连接取宿主注入的 `cache` 绑定，没有绑定时取 `XiHan:Caching:Redis:Configuration`（两者都给时绑定优先，见[资源绑定](/configuration/bindings)）；两者都没有时装配失败，启动时连不上 Redis 同样让启动失败（`CACHING_UNAVAILABLE_001`），不降级为内存缓存。

## 详细用法

### 缓存键

键是 `CacheKey`，规则在所有实现上相同：

- 非空，不含空白与控制字符，不含孤立的代理项（不成对的 U+D800–U+DFFF 码元），区分大小写。
- UTF-8 编码后不超过 512 字节（`CacheKey.MaxBytes`）：纯 ASCII 的键最多 512 个字符，全是汉字的键最多 170 个字。成对的代理项（表情等平面以外的字符）照常合法。
- 从字符串创建用构造或显式转换（`new CacheKey(text)`、`(CacheKey)text`），没有隐式转换；不合法时抛 `ArgumentException`。拼进用户输入的键先用 `CacheKey.IsValid` 判断。
- `default(CacheKey)` 不是合法的键，读 `Value` 抛 `InvalidOperationException`。

孤立的代理项在 Redis 与远程缓存上会被宽松编码成 U+FFFD，与另一个键撞成同一个条目，所以键的文法直接不收它。缓存不按租户自动隔离键，多租户应用要把租户 ID 写进键里（幂等中间件是例外，它自己按租户与主体分区）。

### 读、写与读穿透

| 方法 | 语义 |
| --- | --- |
| `GetAsync<T>(key, ct)` | 返回 `Maybe<T>`：不存在、已过期为无值；滑动过期的条目在读取时延长 |
| `SetAsync<T>(key, value, options, ct)` | 写入或覆盖；值不能是 `null`（抛 `ArgumentNullException`） |
| `RemoveAsync(key, ct)` | 删除，返回删除前是否存在 |
| `GetOrCreateAsync<T>(key, factory, options, ct)` | 命中返回；未命中执行工厂、写入并返回，同键并发只执行一次工厂 |

```csharp
var cached = await cache.GetAsync<ProductView>(new CacheKey("catalog:product:42"), cancellationToken);
if (cached.TryGetValue(out var product))
{
    // 命中
}
```

同一个键存的类型与 `T` 不符时：内存实现当作未命中；序列化实现在 JSON 与 `T` 对不上时抛 `JsonException`，反序列化结果为 `null` 时抛 `InvalidOperationException`。

内存实现返回写入时的同一个对象。调用方改了取回的对象，等于改了缓存里的值，其他调用方会读到：要修改先复制，或者把缓存值设计成不可变的 `record`。两级缓存的 L1 也存对象引用，约定相同。

存储不可达时所有方法抛出携带 `CACHING_UNAVAILABLE_001` 的 `FrameworkException`，不会把故障当成未命中返回。

### 同键并发只回源一次

`GetOrCreateAsync` 合并同键的并发未命中：同一个缓存实例上，同一个键、同一种结果类型同时未命中时，只有先到的调用执行工厂，其余调用等它的结果。热点键过期的那一刻不会让所有请求一起打到数据库。

> 图：同一个缓存实例上同键并发未命中只回源一次：先到的调用执行工厂，其余调用等它的结果；回源期间本实例改了这个键，结果就不再写回

- 工厂在先到的那次调用里执行，收到它的取消令牌。等待的调用取消只结束自己的等待；先到的调用取消时工厂随它取消，由等待者里先到的一个接手，执行它自己的工厂。令牌已取消且未命中的调用不回源。
- 工厂抛出而先到的调用没有取消时，当时在等的调用收到同一个异常。失败不缓存，下一次调用重新回源。
- 回源期间经同一个缓存 `SetAsync`、`SetManyAsync`、`RemoveAsync` 或 `RemoveManyAsync` 改了这个键，这次回源就脱钩：结果不写回，之后的调用重新读缓存。别的实例的写入、绕过缓存直接写 `ICache.Store` 都看不见，不脱钩。
- 被合并的调用不执行自己的工厂，过期选项也以先到的那次为准，所以同一个键必须对应同一份数据：键里要带上租户这类区分数据的维度。过期选项在未命中时、回源之前校验。
- 结果类型不同，或在途的回源就在当前调用链上（一条调用链内部绕回自己的键）时不合并，各自回源。两条执行流的工厂互相读对方的键会互相等待而死锁，工厂里不要读别的缓存键。

合并只在一个进程的一个缓存实例内，多实例各自回源。要跨实例只算一次，先用[分布式锁](/caching/locks)串行化；要「失效之后开始的读取一定看到新数据」并且跨实例成立，用下文的[按范围失效的缓存区](#按范围失效的缓存区)。

### 过期

每次写入带一个 `CacheEntryOptions`：

| 写法 | 含义 |
| --- | --- |
| `CacheEntryOptions.Expires(ttl)` | 绝对过期：写入后固定存活 `ttl` |
| `CacheEntryOptions.Sliding(window)` | 滑动过期：每次读取把到期时刻推到「现在 + `window`」 |
| `CacheEntryOptions.Default` | 两者都不设，用 Provider 的默认存活时间 |

- 时长必须为正，否则抛 `ArgumentOutOfRangeException`；两种过期同时设置时写入抛 `ArgumentException`。
- Provider 的默认存活时间：内存与 Redis 实现都是 300 秒，分别由 `XiHan:Caching:InMemory:DefaultTimeToLiveSeconds` 与 `XiHan:Caching:Redis:DefaultTimeToLiveSeconds` 调整；远程插件自行决定。
- 经框架写入的条目总有过期时间，没有「永不过期」。

### 批量方法

存储与类型化缓存都提供批量方法，一次调用、一次往返，结果与入参顺序一一对应：

| 方法 | 语义 |
| --- | --- |
| `GetManyAsync<T>(keys)` | 每项是 `Maybe<T>`；命中的滑动过期条目逐个延长 |
| `SetManyAsync<T>(entries, options)` | 全部条目用同一过期选项；同一个键出现多次后者覆盖 |
| `RemoveManyAsync(keys)` | 每项报告是否删到；同一个键出现多次，第二次为 `false` |

- 空集合不触后端，直接返回空结果；存储不可达时整批抛出 `CACHING_UNAVAILABLE_001`。
- 存储层的 `ICacheStore.SetManyAsync` 接受 `CacheEntry` 列表，每项可以带自己的过期选项，任一项选项不合法时整批不写。
- `TryAddAsync`、`TryRemoveAsync`、`TryRefreshAsync` 是锁与幂等用的原子原语，只有单键版本。
- Redis 用一次 `MGET` 读、把 `SET` 与 `DEL` 放进一个批次写删；内存实现一次加锁逐项处理；远程 Provider 调用 `cache-entries.get-many`、`set-many`、`remove-many` 操作。

先批量读、再只为未命中的键查一次源并批量回填：

```csharp
var keys = ids.Select(static id => new CacheKey($"catalog:product:{id:N}")).ToList();
var hits = await cache.GetManyAsync<ProductView>(keys, cancellationToken);

var result = new List<ProductView>(ids.Count);
var misses = new List<Guid>();
for (var index = 0; index < keys.Count; index++)
{
    if (hits[index].TryGetValue(out var product))
    {
        result.Add(product);
    }
    else
    {
        misses.Add(ids[index]);
    }
}

if (misses.Count > 0)
{
    // loadMany 是应用自己的批量查询：一次查出全部未命中的商品
    var loaded = await loadMany(misses, cancellationToken);
    await cache.SetManyAsync(
        loaded.Select(static p => new KeyValuePair<CacheKey, ProductView>(new CacheKey($"catalog:product:{p.Id:N}"), p)).ToList(),
        CacheEntryOptions.Expires(TimeSpan.FromMinutes(10)),
        cancellationToken);
    result.AddRange(loaded);
}
```

### 按范围失效的缓存区

上面的读穿透有两个缺口：一次写入要失效一批条目时，必须知道缓存里有哪些键（`ICache` 没有按前缀删除）；一次读取在写入之前查了源、在失效之后才写回，旧值就留到过期。`GenerationCache<T>`（Preview）架在 `ICache` 上补这两处，框架的授予缓存（[RBAC 授予与条件](/security/grants)）与租户目录缓存（[数据库租户目录](/multi-tenancy/database)）就用它。

条目按两段定位：范围（如租户、主体）与范围下的条目（如商品类别），写成 `GenerationCacheKey(scope, entry)`；只有范围时用 `GenerationCacheKey.ForScope(scope)`，条目为空字符串。

| 成员 | 语义 |
| --- | --- |
| `GenerationCache(cache, region, timeToLive, logger)` | `region` 是所有键的前缀，须是合法的缓存键文本、UTF-8 编码后不超过 128 字节（`MaxRegionBytes`）；`timeToLive` 必须为正 |
| `GetOrLoadManyAsync(keys, load, ct)` | 批量读，返回 `Result<IReadOnlyList<T>>`，与 `keys` 顺序一一对应；重复的位置只读一次、只查一次源，空集合不触缓存。未命中的位置去重后一次交给 `load`，它按同样的顺序返回同样多的值（条数不符抛 `InvalidOperationException`）；`load` 失败原样返回、不写缓存 |
| `InvalidateAsync(scopes, ct)` | 让这些范围下的全部条目失效，一次批量写入；空集合什么也不做 |
| `InvalidateAllAsync(ct)` | 让整个区失效 |
| `TimeToLive` | 条目的存活时间 |

```csharp
using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Primitives;

public sealed record PriceList(string TenantId, string Category, IReadOnlyDictionary<string, decimal> Prices);

// 应用自己的批量查询：按入参顺序返回，查不到的给空价目表；读库失败返回失败
public interface IPriceSource
{
    ValueTask<Result<IReadOnlyList<PriceList>>> LoadManyAsync(IReadOnlyList<GenerationCacheKey> keys, CancellationToken cancellationToken);
}

// 单例：缓存区记着故障日志的节流状态
public sealed class TenantPriceCache(ICache cache, IPriceSource source, ILogger<TenantPriceCache> logger)
{
    // 范围是租户，条目是商品类别
    private readonly GenerationCache<PriceList> _prices = new(cache, "acme:prices", TimeSpan.FromMinutes(5), logger);

    public ValueTask<Result<IReadOnlyList<PriceList>>> GetAsync(string tenantId, IReadOnlyList<string> categories, CancellationToken cancellationToken)
        => _prices.GetOrLoadManyAsync([.. categories.Select(category => new GenerationCacheKey(tenantId, category))], source.LoadManyAsync, cancellationToken);

    // 租户调价：它下面所有类别的条目一起作废，所有共用这个缓存的实例都看得到
    public ValueTask InvalidateAsync(string tenantId, CancellationToken cancellationToken)
        => _prices.InvalidateAsync([tenantId], cancellationToken);
}
```

> 图：GenerationCache 按代数判定命中：读取在查源之前记下代数，失效换一个新代数；失效之前开始的读取写回的条目带着旧代数，之后的读取不把它当作命中

它怎样做到：

- 区与每个范围各有一个代数（随机令牌），也存在 `ICache` 里。条目写回时带上读取开始时的区代数与范围代数，读取时两个代数都还是当前值才算命中。失效就是换一个新代数，不需要知道范围下有哪些条目。
- 读取在查源之前取代数，缺代数（从未写过、已过期或被淘汰）时先写下新代数再查源。失效之前开始的读取写回的条目带着旧代数，之后不会被当作命中。
- 代数的存活时间是条目的 10 倍；代数丢了只会让旧条目作废、多查一次源，不会把旧条目当作命中。
- 键是 `<区>:gen`、`<区>:gen:<范围>`、`<区>:entry:<范围>:<条目>`。范围与条目写成 `<长度>.<文本>`；含空白、控制字符、孤立的代理项或 UTF-8 编码后超过 128 字节的段换成 `#<SHA-256 十六进制>`，拼出的键最长 400 字节。散列的输入是文本的 WTF-8（孤立的代理项按三字节写法编出、不换成 U+FFFD），只差在孤立代理项上的两个范围散列出不同的键。
- 跨进程缓存里存的是 `GenerationCacheEntry<T>`（区代数、范围代数、值）与 `string`（代数），序列化器要认识这两种类型，见[序列化器](#序列化器)。

缓存后端故障（`CACHING_UNAVAILABLE_001`）时，`GetOrLoadManyAsync` 绕过缓存直接查源、不写回，结果仍然正确，每个区每 10 秒最多记一条警告；`InvalidateAsync` 与 `InvalidateAllAsync` 把异常抛给调用方，由它决定拒绝写入还是记日志。写入方的常见做法与框架相同：在写入的事务里失效一次，失败就让调用失败、事务回滚；提交之后再失效一次，挡住在提交之前读到旧数据的读取，这次失败只记错误日志，靠存活时间收敛。

多实例一致的前提是 `ICache` 跨实例失效：装 `Caching.Redis` 与 `Caching.Hybrid` 后，代数与条目都在本机 L1 命中、读取不出进程，一个实例换了代数，Redis 的变更通知让其他实例的 L1 丢掉旧代数（[两级缓存与键管理](/caching/hybrid)）。只装 Redis 时 `ICache` 仍是进程内的，其他实例只能等存活时间。

### 序列化器

跨进程缓存（Redis、Remote）把值序列化后存进字节存储。序列化器在特性装配时（`AddXiHan` 内部）按服务集合里已有的登记决定：

1. 已登记的 `ICacheSerializer`。
2. 已登记的 `JsonSerializerOptions`：用它构造 `JsonCacheSerializer`，组件登记的类型元数据并在应用的解析器之后。
3. 两者都没有：Redis 与 Remote 退回 `JsonCacheSerializer.CreateReflectionBased()`（Web 默认的 camelCase、大小写不敏感、按反射解析类型，标了 `RequiresUnreferencedCode` / `RequiresDynamicCode`，Native AOT 下不可用）。

所以登记必须写在 `AddXiHan` 之前。`JsonCacheSerializer` 要求选项带 `TypeInfoResolver`（源生成上下文），没有时构造即抛 `ArgumentException`；上下文里没有登记的类型抛 `NotSupportedException`，不悄悄退回反射。在[换成 Redis](#换成-redis) 的 `Program.cs` 上多一行登记与一个上下文类：

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using XiHan.Framework.Caching.Abstractions.Serialization;

// 必须在 AddXiHan 之前：Provider 装配时按已有登记选序列化器
builder.Services.AddSingleton<ICacheSerializer>(new JsonCacheSerializer(new JsonSerializerOptions { TypeInfoResolver = CacheJsonContext.Default }));

[JsonSerializable(typeof(ProductView))]
internal sealed partial class CacheJsonContext : JsonSerializerContext;
```

内存实现不序列化，所以只在内存缓存下跑过的代码换成 Redis 后，值的类型第一次需要能被序列化；不在上下文里的类型会在那时抛出。源生成上下文的写法见[JSON 序列化与 Native AOT](/common/serialization)。

组件放进缓存的类型不必写进应用的上下文：组件在特性的 `Configure` 里用 `CacheSerializerRegistration.AddTypeInfo(services, resolver)` 登记自己的源生成上下文（容器里是 `CacheTypeInfoSource`，同一个解析器只登记一次）。三种情况的处理不同：

- 应用登记了 `JsonSerializerOptions`：组件登记的上下文并在应用的解析器之后，同一类型两边都有时按应用的。
- 退回反射：本来就认识全部类型，不需要处理。
- 应用自己登记 `ICacheSerializer`：要自己并进来。`Security.Database`、`MultiTenancy.Database`、`Localization.Database` 会往 `ICache` 里放 `GenerationCacheEntry<GrantSetEntry>`、`GenerationCacheEntry<TenantCacheValue>` 与 `string`，前两个值类型是包内部的，用工厂登记、从容器取出组件的上下文：

```csharp
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using XiHan.Framework.Caching.Abstractions.Serialization;

// 工厂在容器建好后才执行，那时各特性的 AddTypeInfo 都已登记
builder.Services.AddSingleton<ICacheSerializer>(static sp => new JsonCacheSerializer(new JsonSerializerOptions
{
    TypeInfoResolver = JsonTypeInfoResolver.Combine([CacheJsonContext.Default, .. sp.GetServices<CacheTypeInfoSource>().Select(static source => source.Resolver)]),
}));
```

自己的组件把 `GenerationCache<T>` 放进跨进程缓存时，上下文里写 `[JsonSerializable(typeof(GenerationCacheEntry<T>))]` 与 `[JsonSerializable(typeof(string))]`，再用 `AddTypeInfo` 登记。幂等记录用框架自己的源生成上下文写，不经 `ICacheSerializer`。

### 配置

缓存子系统的全部配置键（类型、非法值的处理与详细说明见各包页）：

| 键 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:InMemory:MaxEntries` | 正整数 | 10000 | 内存实现每张表的条目上限（[Caching.InMemory](/packages/caching-inmemory#配置)） |
| `XiHan:Caching:InMemory:DefaultTimeToLiveSeconds` | 正数 | 300 | 内存实现的默认存活时间 |
| `XiHan:Caching:InMemory:RateLimitPartitions` | 正整数 | 100000 | 内存限流存储的分区上限 |
| `XiHan:Caching:Redis:Configuration` | 字符串 | — | StackExchange.Redis 连接字符串；有 `cache` 绑定时被绑定覆盖（[Caching.Redis](/packages/caching-redis#配置)） |
| `XiHan:Caching:Redis:KeyPrefix` | 字符串 | `xihan:` | Redis 键与变更频道的前缀 |
| `XiHan:Caching:Redis:DefaultTimeToLiveSeconds` | 正数 | 300 | Redis 实现的默认存活时间 |
| `XiHan:Caching:Redis:PublishChanges` | 布尔 | `true` | 写入与删除后是否向变更频道发布 |
| `XiHan:Caching:Redis:HealthProbeIntervalSeconds` | 正数 | 15 | 健康项的重探间隔与单次超时 |
| `XiHan:Caching:Hybrid:LocalCapacity` | 正整数 | 10000 | 两级缓存 L1 的条目上限（[Caching.Hybrid](/packages/caching-hybrid#配置)） |
| `XiHan:Caching:Hybrid:LocalTimeToLiveSeconds` | 正数 | 30 | L1 的存活上限 |
| `XiHan:Caching:Remote:TimeoutMilliseconds` | 正整数 | 5000 | 远程 Provider 每次操作的截止时间（[Caching.Remote](/packages/caching-remote#配置)） |
| `XiHan:Caching:Idempotency:TimeToLiveSeconds` | 正数 | 86400 | 幂等结果的保留时间（[分布式锁与幂等](/caching/locks#配置)） |
| `XiHan:Caching:Idempotency:InProgressTimeToLiveSeconds` | 正数 | 60 | 幂等「处理中」标记的保留时间 |
| `XiHan:Caching:RateLimiting:Rules:<规则名>:*` | 节 | 无规则 | 分区限流规则（[分区限流](/caching/rate-limiting#配置规则)） |
| `XiHan:Providers:caching.distributed` | 清单 ID | — | 两个显式 Provider 都提供共享缓存时指定一个 |

非法值（数值不是正数、布尔不是 `true` / `false`、未知的限流键）在装配时抛 `ArgumentException`，应用起不来，不会带着错误配置运行。

### 健康项与错误码

| 健康项 | 来源 | Degraded 的条件 |
| --- | --- | --- |
| `caching.inmemory.capacity` | `Caching.InMemory` | 对象表或字节表任一条目数达到 `MaxEntries`（`CACHING_UNAVAILABLE_002`）；缓存仍可用，但每次写入都在淘汰 |
| `caching.redis.connection` | `Caching.Redis` | 后台 PING 失败或超时（`KERNEL_UNAVAILABLE_005`） |

健康项怎样汇总到就绪探针见[生命周期与健康](/startup/lifecycle)。读写时存储不可达或操作失败，以携带 `CACHING_UNAVAILABLE_001` 的 `FrameworkException` 抛出；`CACHING_UNAVAILABLE_002` 只作为健康项的原因，不拒绝写入。子系统的全部错误码见 [Caching.Abstractions](/packages/caching-abstractions#错误码)。

## 进阶与大型项目

### 键的设计

- **按模块分命名空间**：键以模块名开头（`catalog:product:<id>`），按前缀删除与键管理才有抓手；同一个应用里不同模块的前缀不重叠。
- **避开框架占用的前缀**：分布式锁用 `lock:<资源>`，幂等用 `idem:…`，分区限流用 `ratelimit:…`，`GenerationCache<T>` 用 `<区>:gen` 与 `<区>:entry:…`。`IDistributedCache` 的键原样进同一个存储、不另加前缀，ASP.NET Core 会话这类组件写入的键与你的键在同一个键空间里。
- **多个应用共用一个 Redis**：每个应用配不同的 `KeyPrefix`，键与变更频道就互不干扰；否则同名的键、同名的 `GenerationCache` 区会互相覆盖。
- **键要带上区分数据的维度**：租户、语言、版本号这类影响值的维度都写进键。被合并的 `GetOrCreateAsync` 调用拿的是先到那次的结果，键不区分时会把 A 租户的数据给 B 租户。
- **长键先散列**：键上限 512 字节，拼进不受控的长文本（如完整的查询条件）时先算散列再拼。

### 容量与过期

- 内存实现每张表上限 `MaxEntries`，满时淘汰最久未访问的条目，不拒绝写入；健康项 `caching.inmemory.capacity` 变成 Degraded 时说明工作集比上限大，命中率在下降。L1 的上限是 `LocalCapacity`。
- Redis 的容量由 Redis 自己管。框架写入的条目都带过期时间，所以 `volatile-*` 与 `allkeys-*` 两类淘汰策略都作用得到；但锁、幂等记录与限流状态和普通缓存在同一个实例里，内存满时被淘汰的可能是它们，互斥、去重与限额随之失效。给 Redis 留足内存、监控淘汰数（`INFO` 的 `evicted_keys`），不要让它常态地靠淘汰腾空间。
- 大量键同时写入、同时过期会在过期那一刻一起回源。批量预热时给存活时间加一点随机抖动，把过期时刻错开。

### 热点键

- 单实例内，`GetOrCreateAsync` 已经把同键并发合并成一次回源。
- 多实例下每个实例各回源一次。实例多、回源贵时：加 `Caching.Hybrid` 让命中留在本机；或者在工厂外面用[分布式锁](/caching/locks)串行化，只让一个实例回源、其余等它写入后再读。
- 极热的只读数据（配置、字典）用 `GenerationCache<T>` 或两级缓存，失效靠换代数或变更通知，不靠短存活时间硬刷。

### 多实例与 Redis 集群

`Caching.Redis` 没有为 Redis Cluster 做专门处理：批量读是一条 `MGET`，按前缀删除对 `SCAN` 出的每页键执行一条多键 `DEL`，`SCAN` 只发给一个节点。集群模式要求一条多键命令的键落在同一个哈希槽，所以在集群上 `GetManyAsync` 的键分散在不同槽位时会失败，键管理也只看得到一个节点上的键。缓存需要高可用时优先用主从加哨兵的单分片部署；确实要用集群时，把一起批量读的键用哈希标签（如 `catalog:{tenant-a}:product:1`）放进同一个槽，并且不依赖键管理。锁、幂等与限流每次只操作一个键，不受影响。

### 监控

- **健康项**：`caching.redis.connection` 反映 Redis 是否可达，`caching.inmemory.capacity` 反映内存缓存是否满了；就绪探针的接法见[生命周期与健康](/startup/lifecycle)。
- **日志**：`GenerationCache<T>` 在后端故障时每个区每 10 秒最多一条警告；分布式锁失锁、续约失败与本地到期各记一条 Warning（见[分布式锁与幂等](/caching/locks)）。
- **调用指标**：存储不可达的异常会让调用失败，内核的调用指标 `xihan.invocations` 按结果与操作打标签，告警可以按缓存所在操作的失败率设；指标的完整清单见[日志与可观测性](/common/observability)。
- **Redis 自身**：内存、淘汰数、命中率与连接数看 Redis 的 `INFO`。

## 扩展与二次开发

- **自定义序列化器**：实现 `ICacheSerializer`（`Serialize<T>` 与 `Deserialize<T>`，数据不能还原时抛 `InvalidOperationException`），在 `AddXiHan` 之前登记。下面的例子包在任何序列化器外面，用 Brotli 压缩大值：

  ```csharp
  using System.IO.Compression;
  using XiHan.Framework.Caching.Abstractions.Serialization;

  public sealed class CompressingCacheSerializer(ICacheSerializer inner) : ICacheSerializer
  {
      public ReadOnlyMemory<byte> Serialize<T>(T value)
      {
          var raw = inner.Serialize(value);
          using var output = new MemoryStream();
          using (var brotli = new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true))
          {
              brotli.Write(raw.Span);
          }

          return output.ToArray();
      }

      public T Deserialize<T>(ReadOnlyMemory<byte> data)
      {
          try
          {
              using var input = new MemoryStream(data.ToArray(), writable: false);
              using var brotli = new BrotliStream(input, CompressionMode.Decompress);
              using var output = new MemoryStream();
              brotli.CopyTo(output);
              return inner.Deserialize<T>(output.ToArray());
          }
          catch (InvalidDataException exception)
          {
              // 契约：数据不能还原时抛 InvalidOperationException
              throw new InvalidOperationException("The cached value is not valid Brotli data.", exception);
          }
      }
  }
  ```

  ```csharp
  builder.Services.AddSingleton<ICacheSerializer>(new CompressingCacheSerializer(
      new JsonCacheSerializer(new JsonSerializerOptions { TypeInfoResolver = CacheJsonContext.Default })));
  ```

  序列化格式一变，Redis 里已有的条目就读不回来了。上线新格式时同时换一个 `KeyPrefix`，旧条目自然过期。
- **写自己的缓存 Provider**：实现 `ICacheStore`，用抽象包的 `SerializingCache`、`StoreDistributedLock`、`IdempotencyMiddleware` 与 `AddXiHanDistributedCache` 完成其余登记，再跑 `Caching.Conformance` 的一致性套件，完整步骤见 [Caching.Abstractions](/packages/caching-abstractions#写一个缓存-provider)。
- **用别的语言写缓存后端**：实现 `cache-entries.*` 操作集的进程外插件，见 [Caching.Remote](/packages/caching-remote#插件协议)。
- **自己实现 `ICache`**：用 `InFlightLoadTable`（Preview）得到与框架实现相同的同键合并语义：`RunAsync(key, load, ct)` 登记或加入在途的回源，写入与删除时调 `Supersede(key)` / `Supersede(keys)` / `SupersedePrefix(prefix)` 让在途的回源脱钩。

## 常见问题

### 换成 Redis 之后读写抛 NotSupportedException

应用登记的源生成上下文里没有这个类型。内存实现不序列化，所以这个问题只在换成 Redis 或 Remote 之后出现。把类型加进上下文的 `[JsonSerializable]`；放进缓存的是 `GenerationCache<T>` 时还要加 `GenerationCacheEntry<T>` 与 `string`。

### 更新了数据，别的实例还读到旧值

`ICache` 默认是每个实例各自的内存缓存，`RemoveAsync` 只删了本实例的。多实例部署要么改用 `ISharedCache`（所有实例读同一份），要么装 `Caching.Redis` 加 `Caching.Hybrid`（`ICache` 经变更通知跨实例失效）。L2 没有变更通知（远程 Provider）时，旧值最长留 `LocalTimeToLive`。

### GetOrCreateAsync 的工厂还是执行了好几次

合并只在一个进程的一个缓存实例内，而且要求同一个键、同一种结果类型。多实例部署每个实例各执行一次；同一个键先后用两种 `T` 读也不合并。要跨实例只执行一次，用分布式锁把工厂包起来。

### 能不能让条目永不过期

不能。经框架写入的条目总有过期时间，不给就用 Provider 的默认存活时间（300 秒）。要长期有效的数据，给一个足够长的 `Expires`，或者用滑动过期让常读的条目一直续上。

### 多租户应用要不要自己把租户写进键

要。缓存不按租户自动隔离键，`ProductCache` 这类缓存在多租户应用里要写成 `catalog:<租户>:product:<id>`。幂等中间件与按租户分区的限流规则是例外，它们自己带上租户。

## 延伸阅读

- 概念：[缓存](/concepts/caching)
- 本章：[分布式锁与幂等](/caching/locks)、[分区限流](/caching/rate-limiting)、[两级缓存与键管理](/caching/hybrid)
- 包参考：[Caching.Abstractions](/packages/caching-abstractions)、[Caching.InMemory](/packages/caching-inmemory)、[Caching.Redis](/packages/caching-redis)、[Caching.Hybrid](/packages/caching-hybrid)、[Caching.Remote](/packages/caching-remote)
- Provider 要通过的一致性套件：[一致性套件与门禁](/testing/conformance)
- ASP.NET Core 的缓存概述：[ASP.NET Core 中的缓存概述](https://learn.microsoft.com/zh-cn/aspnet/core/performance/caching/overview)
- System.Text.Json 源生成：[如何在 System.Text.Json 中使用源生成](https://learn.microsoft.com/zh-cn/dotnet/standard/serialization/system-text-json/source-generation)
- Redis 的淘汰策略：[Key eviction](https://redis.io/docs/latest/develop/reference/eviction/)；集群与哈希槽：[Redis cluster specification](https://redis.io/docs/latest/operate/oss_and_stack/reference/cluster-spec/)
