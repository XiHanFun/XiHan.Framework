来源：https://framework.docs.xihanfun.com/packages/caching-redis

# XiHan.Framework.Caching.Redis

`caching.distributed@1` 的 Redis Provider，基于 StackExchange.Redis：装配后共享缓存、字节存储、分布式锁、`IDistributedCache`、幂等去重与限流都由 Redis 承担，所有实例看到同一份数据，适合多实例部署。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Caching.Redis` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `caching.distributed@1`（`role: provider`）；依赖 `kernel.hosting@1` |
| 特性入口 | `RedisCachingFeature`（`IHostedFeature`，清单 ID `xihan.caching.redis`） |
| 配置节 | `XiHan:Caching:Redis`、`XiHan:Caching:Idempotency`、`XiHan:Caching:RateLimiting`；可选绑定 `cache`（类型 `cache:distributed`） |
| 依赖 | `XiHan.Framework.Caching.Abstractions`；`StackExchange.Redis` |
| AOT | 不兼容（`IsAotCompatible=false`，StackExchange.Redis 未声明 AOT 兼容） |
| 稳定性 | 清单 Preview；`RedisCachingFeature`、`RedisCachingOptions` 为 Stable，`RedisCacheStore`、`RedisRateLimitStore` 为 Preview |

## 概念

缓存与分布式锁的一般概念见[缓存](/concepts/caching)与[分布式锁](/concepts/distributed-lock)，框架怎样分两个缓存能力见[缓存读写](/caching/basics#概念)。

本包只提供 `caching.distributed`。装配后能力求解让它顶替内存实现的这一项，登记的服务都建在一个 `RedisCacheStore` 上：

| 契约 | 实现 |
| --- | --- |
| `ISharedCache` | `SerializingCache` + `RedisCacheStore`，值经 `ICacheSerializer` 序列化 |
| `ICacheStore` | `RedisCacheStore`，另实现 `ICacheStoreInspector`（键管理）与 `ICacheChangeFeed`（变更通知） |
| `IDistributedLock` | `StoreDistributedLock`，锁键 `lock:<资源>` |
| `IDistributedCache` | `CacheStoreDistributedCache` |
| Idempotency 阶段 | `IdempotencyMiddleware` |
| `IRateLimitStore` | `RedisRateLimitStore`，所有实例共用一份额度；配置了限流规则时另有限流中间件，见[分区限流](/caching/rate-limiting) |

进程内的 `ICache` 不由本包提供，仍是 [Caching.InMemory](/packages/caching-inmemory)，或者换成 [Caching.Hybrid](/packages/caching-hybrid) 在它前面加一层进程内副本。

一个应用写进 Redis 的全部键都在 `KeyPrefix` 之下，框架自己的锁、幂等与限流各占一个子前缀，变更通知走 `<KeyPrefix>__changes` 频道：

> 图：一个应用在 Redis 里的全部键都在 KeyPrefix 之下，框架自己的锁、幂等与限流占用固定的子前缀；值前有 1 字节头标明过期方式

存储的编码与命令：

- 值前有 1 字节头：`0` 表示绝对过期；`1` 表示滑动过期，后跟 8 字节小端的窗口毫秒数。滑动条目每次读到时用 `EXPIRE` 重设存活。
- 每次写入都带 `PX` 到期时间：没有指定过期时用 `DefaultTimeToLiveSeconds`，所以本包写入的键不会永不过期。
- 不存在才写用 `SET NX PX`；比较删与比较后重设到期各是一段 Lua 脚本，跳过头部比较载荷后 `DEL` 或 `PEXPIRE`，在服务端原子执行。锁的释放与续约就靠这两段脚本。
- 批量读用一次 `MGET`，命中的滑动条目再用一个批次统一延长；批量写与批量删把全部命令放进一个批次，一次往返。

同领域的包怎样选：

| 情况 | 选择 |
| --- | --- |
| 单实例、开发、测试 | [Caching.InMemory](/packages/caching-inmemory)，不需要本包 |
| 多实例，后端是 Redis | 本包 |
| 多实例、读多写少，想少一次网络往返 | 本包加 [Caching.Hybrid](/packages/caching-hybrid)；Redis 有变更通知，L1 在别的实例写入后立即失效 |
| 后端不是 Redis，或存储要用 .NET 以外的语言实现 | [Caching.Remote](/packages/caching-remote) |

## 快速开始

```bash
dotnet add package XiHan.Framework.Caching.Redis
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上，`AddXiHan` 里多一行：

```csharp
using XiHan.Framework.Caching.Redis;
using XiHan.Framework.Profiles.Standard;

// Standard 里的内存实现继续提供 caching.local；Redis 顶替 caching.distributed
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<RedisCachingFeature>());
```

再给出连接，用资源绑定 `cache` 或配置节都行：

```json
{
  "XiHan": {
    "Bindings": { "cache": "localhost:6379" },
    "Caching": { "Redis": { "KeyPrefix": "orders:" } }
  }
}
```

启动时连上 Redis 并 PING 一次，连不上则启动失败。业务代码不用改：取 `ISharedCache`、`IDistributedLock` 的代码照常工作，数据落在 Redis 上，例子见[缓存读写](/caching/basics#换成-redis)。

## 详细用法

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:Redis:Configuration` | 字符串 | — | StackExchange.Redis 连接字符串；有绑定 `cache` 且主值非空时以绑定为准，两者都没有时装配失败 |
| `XiHan:Caching:Redis:KeyPrefix` | 字符串 | `xihan:` | 加在每个键与变更频道名之前；可以为空，有孤立的代理项时装配失败 |
| `XiHan:Caching:Redis:DefaultTimeToLiveSeconds` | 正数 | 300 | 条目没有指定过期时的存活时间 |
| `XiHan:Caching:Redis:PublishChanges` | 布尔 | `true` | 写入与删除后是否向变更频道发布；关掉后本实例的同步通知不受影响 |
| `XiHan:Caching:Redis:HealthProbeIntervalSeconds` | 正数 | 15 | 健康项的重探间隔，也是单次探测的超时 |

绑定 `cache` 的属性 `username` / `password` 覆盖连接字符串里的用户名与密码。它们在连接时按客户端选项设置，不拼进字符串，密码里有逗号也不会拆错。绑定怎么写、从哪里来见[资源绑定](/configuration/bindings#可选绑定与属性)：

```json
{
  "XiHan": {
    "Bindings": {
      "cache": { "type": "cache:distributed", "value": "redis-0:6379,ssl=true", "password": "<密码>" }
    }
  }
}
```

值的序列化器在 `AddXiHan` 装配时决定，按「已登记的 `ICacheSerializer` → 已登记的 `JsonSerializerOptions`（须带 `TypeInfoResolver`）→ 反射版 `JsonCacheSerializer`」的顺序选，所以要在 `AddXiHan` 之前登记，见[序列化器](/caching/basics#序列化器)。幂等选项见 [Caching.Abstractions](/packages/caching-abstractions#配置)，限流规则见 [Caching.Abstractions](/packages/caching-abstractions#限流)。数值不是正数、布尔不是 `true` / `false` 时在装配时抛 `ArgumentException`。

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `RedisCachingFeature` | 特性入口；常量 `ConnectionBinding`（`cache`）、`HealthName`（`caching.redis.connection`）。`StartAsync` 建立并核对连接、起健康探针，`StopAsync` 停探针、关连接 |
| `RedisCachingOptions` | `Configuration`（必填）、`UserName`、`Password`、`KeyPrefix`、`DefaultTimeToLive`、`PublishChanges`、`HealthProbeInterval`；`ConfigurationSection` 是配置节名，`FromConfiguration(configuration, binding)` 合并配置节与绑定 |
| `RedisCacheStore` | 字节存储，实现 `ICacheStore`、`ICacheStoreInspector`、`ICacheChangeFeed`、`IDisposable`；构造收 `IConnectionMultiplexer` 与选项 |
| `RedisRateLimitStore` | 限流存储：一段 Lua 脚本原子完成 GCRA 的判定与写回，时间取服务端的 `TIME` |

### 使用示例

订阅存储的变更，在别的实例写入或删除时清掉自己维护的本地副本（[两级缓存](/caching/hybrid)就是这样失效 L1 的）：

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

### 行为与限制

- **连接**：`IConnectionMultiplexer` 在第一次解析时建立，由 `StartAsync` 触发并核对，装配阶段不触网。连不上（连接或超时异常，或连接字符串关了 `abortConnect` 而连接未就绪）时启动失败，错误码 `CACHING_UNAVAILABLE_001`，不降级运行。停止时关闭连接。
- **运行中的故障**：每个操作遇到连接或超时异常都抛出携带 `CACHING_UNAVAILABLE_001` 的 `FrameworkException`，不当成未命中，也不退回数据源。
- **键管理**：`ICacheStoreInspector` 用单个端点的 `SCAN` 分页，续页标记是游标，`CacheKeyQuery.PageSize` 只是提示值，同一个键可能出现在两页；前缀里的 glob 字符被转义，只按前缀匹配。查看把 `PTTL`、`STRLEN`、`GETRANGE` 放进一个批次，不延长滑动过期；按前缀删除逐页 `SCAN` 后当场 `DEL`。
- **变更通知**：每次写入与删除（真的删到了才算；按前缀删除总是算，中途失败或取消时删过键也算）后，先同步通知本实例的订阅者，再发后不等地向 `<KeyPrefix>__changes` 发布。消息带来源标识，发出者收到自己的消息时跳过；第一次有人订阅时才订阅频道，释放存储即退订。发布失败不让写入失败，断线期间的通知会丢失。
- **限流**：键是 `<KeyPrefix>ratelimit:<规则名>:<散列>`（应用自己求的分区照原样），值与字节存储同一种编码（头部 `0` 加十进制的理论到达时刻），存活时间到额度补满为止，键管理能列出、查看、删除它们，删除即让这个分区重新从满额开始。时间取服务端的 `TIME`，各实例的时钟偏差不影响判定；脚本先读 `TIME` 再写，要求 Redis 按效果复制脚本（Redis 5 起的缺省，Redis 7 起总是）。
- **Redis Cluster**：本包没有针对集群做处理。集群要求一条命令里的多个键落在同一个槽位，`MGET` 与批量删除遇到跨槽位的键会被服务端拒绝；`SCAN` 也只遍历一个节点。
- **测试**：一致性套件需要真实 Redis，设置环境变量 `XIHAN_TEST_REDIS`（如 `localhost:6379`）后运行，未设置时跳过。

| 健康项 | 状态 |
| --- | --- |
| `caching.redis.connection` | 启动时同步 PING 一次，之后按 `HealthProbeIntervalSeconds` 在后台重探并缓存结果；PING 失败或超时时 Degraded（`KERNEL_UNAVAILABLE_005`，`reason` 只写异常类型，完整异常进日志），应用仍在服务 |

## 进阶与大型项目

- **一个应用一个前缀**：几个应用或几个环境共用一个 Redis 时，给每个配不同的 `KeyPrefix`。前缀同时隔开了键、锁、幂等记录、限流额度与变更频道；前缀相同的两个应用会互相失效对方的 L1，锁与幂等键也会撞在一起。
- **内存与淘汰**：缓存条目、锁与幂等记录在同一个键空间里，本包写的键都带到期时间。Redis 达到 `maxmemory` 时按淘汰策略删键，锁键被淘汰等于提前释放，幂等记录被淘汰等于允许重复执行。给 Redis 留足内存并监控淘汰计数，把业务缓存的存活时间设得比默认更短，比让 Redis 在满载时替你淘汰更可控。
- **拓扑**：主从、哨兵等拓扑用连接字符串表达，原样交给 StackExchange.Redis。集群部署见上面的限制，上线前用真实集群跑一遍一致性套件。
- **故障时的取舍**：Redis 不可用时缓存调用抛出异常，请求随之失败。要在缓存故障时直接查源，在调用处捕获 `FrameworkException`、按错误码 `CACHING_UNAVAILABLE_001` 判断后自己回源；锁与幂等不要这样降级，拿不到锁就不该执行。
- **序列化**：反射版序列化器能用，但 Native AOT 与裁剪不可用、启动也慢。大项目在 `AddXiHan` 之前登记带源生成 `TypeInfoResolver` 的 `JsonSerializerOptions`，见[序列化器](/caching/basics#序列化器)。
- **变更频道的流量**：每次写入与删除都会发布一条消息。没有任何实例用两级缓存或订阅变更时，把 `PublishChanges` 设为 `false`。

## 扩展与二次开发

- **自定义序列化器**：在 `AddXiHan` 之前登记自己的 `ICacheSerializer`（例如加压缩），本包按它序列化 `ISharedCache` 的值，写法见 [Caching.Abstractions](/packages/caching-abstractions#其他扩展点)。
- **订阅变更**：`cache.Store is ICacheChangeFeed` 时订阅，维护自己的本地副本或派生索引，见上面的示例。处理器在写入的调用里同步执行，只做内存操作。
- **在字节存储上搭原语**：从容器取 `ICacheStore`，用「不存在才写」「比较删」「比较后重设到期」搭自己的租约或计数，它们在 Redis 里都是原子的。
- **换一个后端**：Redis 兼容的服务（只要支持本包用到的命令与 Lua 脚本）可以直接用本包；完全不同的后端写一个 Provider，见[写一个缓存 Provider](/packages/caching-abstractions#写一个缓存-provider)。

## 常见问题

### 启动报 No Redis connection is configured

没有绑定 `cache`，也没有 `XiHan:Caching:Redis:Configuration`。给出其中一个；绑定的主值是空白时不算给出。

### 启动失败，错误码 CACHING_UNAVAILABLE_001

启动时连不上 Redis。检查地址、端口、TLS 与凭据；密码放在绑定属性 `password` 里，不要拼进连接字符串。

### 别的实例的两级缓存没有失效

确认写入方的 `PublishChanges` 没有关掉，且两边的 `KeyPrefix` 相同（频道名随前缀变化）。断线期间的通知会丢失，L1 最迟在 `LocalTimeToLiveSeconds` 后过期。

### 键管理列出的键有重复

`SCAN` 的语义允许同一个键出现在两页，调用方按键去重，见[键管理](/caching/hybrid#键管理)。

### 本地跑测试时 Redis 用例全部跳过

设置环境变量 `XIHAN_TEST_REDIS` 指向一个可用的 Redis 再运行。

## 延伸阅读

- 本章：[缓存读写](/caching/basics)、[分布式锁与幂等](/caching/locks)、[分区限流](/caching/rate-limiting)、[两级缓存与键管理](/caching/hybrid)
- 同领域：[Caching.Abstractions](/packages/caching-abstractions)、[Caching.InMemory](/packages/caching-inmemory)、[Caching.Hybrid](/packages/caching-hybrid)、[Caching.Remote](/packages/caching-remote)
- 部署：[资源绑定](/configuration/bindings)、[应用清单与 xihan pack](/deployment/pack)
- 规范：RFC-0006《缓存、分布式锁、幂等与限流》；ADR-0055、ADR-0321、ADR-0361
- Redis 官方文档：[SCAN](https://redis.io/docs/latest/commands/scan/)、[键淘汰](https://redis.io/docs/latest/develop/reference/eviction/)
