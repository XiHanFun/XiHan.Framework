来源：https://framework.docs.xihanfun.com/packages/caching-hybrid

# XiHan.Framework.Caching.Hybrid

两级缓存 Provider：提供 `caching.local@1`，把 `ICache` 换成「L1 进程内对象缓存 + L2 被选中的共享缓存」，命中 L1 时不走网络，L2 有变更通知时其他实例的写入立即失效本地副本，适合多实例部署下读多写少的数据。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Caching.Hybrid` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `caching.local@1`（`role: provider`）；依赖 `kernel.hosting@1`、`caching.distributed@1` |
| 特性入口 | `HybridCachingFeature`（清单 ID `xihan.caching.hybrid`） |
| 配置节 | `XiHan:Caching:Hybrid` |
| 依赖 | `XiHan.Framework.Caching.Abstractions`；无第三方依赖 |
| AOT | 兼容 |
| 稳定性 | 清单与 `HybridCachingFeature`、`HybridCachingOptions`、`HybridObjectCache` 均为 Preview |

## 概念

两级缓存的一般概念见[缓存](/concepts/caching)，读写路径、失效竞争与旧值窗口的完整讲解见[两级缓存与键管理](/caching/hybrid#概念)。

本包只顶替 `caching.local`：`ICache` 换成 `HybridObjectCache`，它的 L2 是容器里被选中提供 `caching.distributed` 的 `ISharedCache`。`ISharedCache` 本身不变，仍直接指向 L2；`ICache.Store` 就是 L2 的字节存储。L2 的存储实现了 `ICacheChangeFeed`（Redis）时，`HybridObjectCache` 在构造时订阅它：

> 图：Hybrid 只顶替 caching.local：ICache 换成 HybridObjectCache，L2 取被选中提供 caching.distributed 的 ISharedCache；L2 的存储有变更通知时订阅它

| 操作 | 行为 |
| --- | --- |
| `GetAsync<T>` | L1 命中直接返回；未命中读 L2，命中后回填 L1（读的途中这个键失效过就不回填） |
| `GetManyAsync<T>` | 先在 L1 取全部，只把未命中的键一次交给 L2；读的途中失效过的键不回填 |
| `SetAsync<T>` / `SetManyAsync<T>` | 先写 L2 再写 L1；L2 失败时 L1 不留下别的实例看不到的值 |
| `RemoveAsync` / `RemoveManyAsync` | 先删 L2 再删 L1；两级任一存在过即报告删到 |
| `GetOrCreateAsync<T>` | 同键的并发由本类合并：L1 未命中的并发调用只读一次 L2，两级都未命中只执行一次工厂，结果写 L2 再回填 L1，不调用 L2 的 `GetOrCreateAsync`；本实例的写入、删除与 L2 的变更通知让在途的回源脱钩，结果不写回、不回填；工厂交出空值抛 `ArgumentNullException` |

L1 里每个条目的存活时间是它自己的过期时长与 `LocalTimeToLive` 的较小者，滑动过期在 L1 里按绝对时间处理；`GetAsync` 从 L2 回填的条目存活 `LocalTimeToLive`。

L1 按键的散列分 64 个条带记失效轮次：删除一个键让它所在条带的轮次加一，按前缀删除让全部条带加一。读 L2 之前记下轮次，回填前核对，读的途中有过失效就不回填，避免「别的实例写入的通知先到、读回的旧值后到」把旧值留在 L1 里。条带数固定，内存有界；同条带的无关失效也会挡掉一次回填，代价只是下次多读一次 L2。

用不用本包：

| 情况 | `ICache` 的提供者 |
| --- | --- |
| 单实例，或多实例但进程内缓存各管各的也可以 | [Caching.InMemory](/packages/caching-inmemory) |
| 多实例，热点数据读多写少，要求其他实例的写入尽快可见 | 本包，L2 用 [Caching.Redis](/packages/caching-redis) |
| 每次读都要看到最新值 | 不经 L1，直接用 `ISharedCache` |

多实例部署装了 `Security.Database`、`MultiTenancy.Database` 或 `Localization.Database` 时尤其值得加本包：它们的授予缓存、租户目录缓存与翻译加载都走 `ICache`，只装 Redis 时 `ICache` 仍是进程内的，授予撤销、租户停用与新翻译要等存活时间到期才传到其他实例；装上本包后命中在 L1，写入经变更通知在所有实例上立即失效。

## 快速开始

```bash
dotnet add package XiHan.Framework.Caching.Hybrid
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包需要一个 `caching.distributed` 的提供者作 L2，接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上：

```csharp
using XiHan.Framework.Caching.Hybrid;
using XiHan.Framework.Caching.Redis;
using XiHan.Framework.Profiles.Standard;

// Hybrid 顶替内存实现的 caching.local；L2 是 Redis
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<RedisCachingFeature>()
    .UseFeature<HybridCachingFeature>());
```

Redis 的连接配置见 [Caching.Redis](/packages/caching-redis#配置)。业务代码照常取 `ICache`，不用改。单实例开发环境不装配 Redis 时，L2 是 `Caching.InMemory` 的共享缓存，测试不需要外部基础设施。

## 详细用法

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:Hybrid:LocalCapacity` | 正整数 | 10000 | L1 条目上限，满时淘汰最久未访问的条目 |
| `XiHan:Caching:Hybrid:LocalTimeToLiveSeconds` | 正数 | 30 | L1 存活时间上限，也是 L2 没有变更通知或通知丢失时别的实例写入后最长的不可见窗口 |

```json
{ "XiHan": { "Caching": { "Hybrid": { "LocalCapacity": 10000, "LocalTimeToLiveSeconds": 30 } } } }
```

配置值不是正数或不是数字时在装配时抛 `ArgumentException`。

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `HybridCachingFeature` | 特性入口；总是按具体类型登记 `HybridObjectCache`，被选中提供 `caching.local` 时再把 `ICache` 指向它 |
| `HybridCachingOptions` | `LocalCapacity`、`LocalTimeToLive`，初始化为非正数时抛 `ArgumentOutOfRangeException`；`ConfigurationSection` 是配置节名，`FromConfiguration` 从它读取 |
| `HybridObjectCache` | 两级缓存，实现 `ICache` 与 `IDisposable`；构造收 L2 的 `ISharedCache`、选项与 `TimeProvider`（容器里没有时用系统时钟）。`InvalidatesAcrossInstances` 表示是否订阅到了 L2 的变更通知，`LocalCount` 是 L1 的条目数，`Store` 是 L2 的字节存储，释放即退订 |

### 使用示例

启动后检查两级缓存是否订阅到了跨实例失效，没有时记一条警告，提醒 L1 的旧值窗口是 `LocalTimeToLive`：

```csharp
using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Hybrid;

public sealed class HybridCacheCheck(ICache cache, ILogger<HybridCacheCheck> logger)
{
    public void Report()
    {
        if (cache is HybridObjectCache hybrid && !hybrid.InvalidatesAcrossInstances)
        {
            logger.LogWarning("L2 has no change feed; L1 entries may be stale for up to the local time to live.");
        }
    }
}
```

读写本身与任何 `ICache` 相同，见[缓存读写](/caching/basics)。

### 行为与限制

- L2 没有变更通知时（远程 Provider、内存实现），绕过本实例 `HybridObjectCache` 的写入不会失效 L1，读到旧值的时间最长为 `LocalTimeToLive`；Redis 的通知在断线期间丢失时同样以此为上限。
- L2 是内存实现时，经 `ICacheInspector` 删除的对象条目在 L1 里最长 `LocalTimeToLive` 后才消失。
- L1 命中不触达 L2，因此不会延长 L2 里的滑动过期；滑动过期的条目经两级缓存读取时实际按绝对时间到期。
- L1 存对象引用，调用方不得修改取回的对象。同一个键被写成别的类型时，L1 按 `T` 读取当作未命中，交给 L2 判定。
- 合并同键并发的范围是本实例；L2 是异步的，变更通知让回源脱钩时只挡得住还没发出的写回。
- L1 不实现键管理接口；管理界面列键用 L2 的 `Store`（`ICacheStoreInspector`），见[键管理](/caching/hybrid#键管理)。
- 本包没有健康项；L2 的健康由它的 Provider 报告。

## 进阶与大型项目

- **按数据分级选缓存**：权限、租户配置、字典这类读多写少、能容忍极短不一致的数据走 `ICache`（经 L1）；库存、余额、配额这类每次都要最新值的数据直接用 `ISharedCache`，或者不缓存。
- **L1 的容量**：`LocalCapacity` 是每个实例的条目数，内存占用是实例数乘以 L1 大小。热点集中时 L1 小一点命中率也够；`LocalCount` 长期等于上限说明在频繁淘汰。
- **L1 的存活时间**：L2 是 Redis 时 `LocalTimeToLiveSeconds` 只是通知丢失时的兜底上限，可以设得比条目自身的过期更短；L2 没有变更通知时，它就是业务能接受的旧值窗口，按这个来定。
- **上线检查**：把上面的 `HybridCacheCheck` 放在启动后执行。多实例部署下 `InvalidatesAcrossInstances` 为 `false` 通常说明 L2 不是 Redis，或者 Redis 没有被选中。
- **前缀与频道**：跨实例失效依赖所有实例使用同一个 Redis `KeyPrefix`；同一个 Redis 上的不同应用用不同前缀，互不失效。

## 扩展与二次开发

- **自己维护本地副本**：不想经 `ICache` 时，可以像本包一样订阅 `ICacheChangeFeed` 维护自己的副本，见 [Caching.Redis](/packages/caching-redis#使用示例)。
- **换 L2**：本包只依赖能力 `caching.distributed`，任何提供它的 Provider 都能作 L2；L2 的存储实现了 `ICacheChangeFeed` 就有跨实例失效，写法见[写一个缓存 Provider](/packages/caching-abstractions#写一个缓存-provider)。
- **自己实现 `ICache`**：用 `InFlightLoadTable` 跟上同键合并与脱钩的契约，见[分布式锁与幂等](/caching/locks#扩展与二次开发)。

## 常见问题

### 装了本包，ICache 还是内存实现

本包需要 `caching.distributed` 的提供者；确认 `UseFeature<HybridCachingFeature>()` 写在 `AddXiHan` 里，且能力求解选中了它提供 `caching.local`（显式 Provider 优先于内存实现的默认角色）。

### 别的实例改了数据，本实例过了几十秒才看到

`InvalidatesAcrossInstances` 为 `false`，或者 Redis 的变更通知没有发出（写入方 `PublishChanges` 为 `false`、前缀不同）。前者换 Redis 作 L2，后者核对两边配置。

### 读到的对象被别的请求改过

L1 存对象引用。把放进缓存的类型做成不可变的，或者写入前复制一份。

### 滑动过期的条目没有被延长

L1 命中不访问 L2。需要滑动语义的条目直接用 `ISharedCache` 读写。

## 延伸阅读

- 本章：[两级缓存与键管理](/caching/hybrid)、[缓存读写](/caching/basics)
- 同领域：[Caching.Abstractions](/packages/caching-abstractions)、[Caching.Redis](/packages/caching-redis)、[Caching.InMemory](/packages/caching-inmemory)、[Caching.Remote](/packages/caching-remote)
- 规范：RFC-0006《缓存、分布式锁、幂等与限流》「两级缓存」；ADR-0019、ADR-0055、ADR-0058、ADR-0229、ADR-0271
