来源：https://framework.docs.xihanfun.com/packages/caching-remote

# XiHan.Framework.Caching.Remote

`caching.distributed@1` 的远程 Provider 适配器：存储由任意语言写的进程外插件承担，插件实现固定的操作集 `cache-entries.*`，本包把它接成共享缓存、分布式锁、`IDistributedCache` 与幂等去重。适用于缓存后端要用 .NET 以外的语言实现、或要复用别的语言已有的存储客户端的场景。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Caching.Remote` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `caching.distributed@1`（`role: provider`）；依赖 `kernel.hosting@1` |
| 特性入口 | `RemoteCachingFeature`（清单 ID `xihan.caching.remote`） |
| 配置节 | `XiHan:Caching:Remote`、`XiHan:Caching:Idempotency` |
| 依赖 | `XiHan.Framework.Caching.Abstractions`；无第三方依赖；运行时需要插件宿主（如 `Plugins.OutOfProcess`）登记的代理操作 |
| AOT | 不兼容（`IsAotCompatible=false`：没有登记源生成序列化器时退回反射版 `ICacheSerializer`） |
| 稳定性 | Experimental |

## 概述

远程 Provider 的模式见 RFC-0019《远程 Provider》与 ADR-0011：能力的选择、依赖与注册都留在宿主，插件清单不写 `provides`，只在 `contributes.operations` 列出操作集；本包在清单里声明 `caching.distributed@1`，像 `Caching.Redis` 一样参与能力求解。

`RemoteCacheStore` 实现 `ICacheStore`，每个方法对应操作集里的一个操作（`provider/caching-distributed.md`）：

| `ICacheStore` 方法 | 操作 ID | 请求 → 响应 |
| --- | --- | --- |
| `GetAsync` | `cache-entries.get` | `{ key }` → `{ value }`（base64 或 `null`） |
| `SetAsync` | `cache-entries.set` | `{ key, value, ttlMs?, slidingMs? }` → `{}` |
| `TryAddAsync` | `cache-entries.try-add` | 同 `set` → `{ added }` |
| `RemoveAsync` | `cache-entries.remove` | `{ key }` → `{ removed }` |
| `TryRemoveAsync` | `cache-entries.try-remove` | `{ key, expected }` → `{ removed }` |
| `TryRefreshAsync` | `cache-entries.try-refresh` | `{ key, expected, ttlMs }` → `{ refreshed }` |
| `GetManyAsync` | `cache-entries.get-many` | `{ keys }` → `{ values }`，与 `keys` 等长 |
| `SetManyAsync` | `cache-entries.set-many` | `{ entries }` → `{}` |
| `RemoveManyAsync` | `cache-entries.remove-many` | `{ keys }` → `{ removed }`，与 `keys` 等长 |

值与期望值是标准 base64（带填充）；`ttlMs` 与 `slidingMs` 二选一，都不给时用插件的默认存活时间。

每个操作按 ID 从宿主的操作登记表取代理操作，经 `IOperationInvoker.ExecuteAsync` 直接执行，不经过管道：存储会被幂等中间件在管道里使用，走管道会递归，这些内部调用也不需要授权与幂等。键与过期选项在 .NET 侧先按 `CacheKey` / `CacheEntryOptions` 校验，再编码成操作集的 JSON。写进请求的键另外严格编码成 UTF-8：`CacheKey` 已拒收孤立的代理项，编不成只会出在绕过核对的键上，适配器按编程错误抛 `ArgumentException`（内层是 `EncoderFallbackException`），不发请求，也不当成后端不可用（`CACHING_UNAVAILABLE_001`）；九个操作都经同一处取键。不这样做，System.Text.Json 会把孤立的代理项写成转义的 U+FFFD，两个不同的键到了插件就是同一个条目（ADR-0316）。

在存储之上，特性注册 `ICacheStore`（就是 `RemoteCacheStore`，与内存、Redis 实现一样按接口登记）、`ISharedCache`（`SerializingCache` + `RemoteCacheStore`）、`IDistributedLock`、`IDistributedCache` 与 Idempotency 阶段的 `IdempotencyMiddleware`。操作集没有限流的操作，本包不提供限流存储 `IRateLimitStore`：配置了 `XiHan:Caching:RateLimiting:Rules` 时装配即抛 `ArgumentException`，不会悄悄不限流（ADR-0361）。从容器按接口取 `ICacheStore` 与取 `ISharedCache.Store` 得到的是同一个实例。

## 何时使用

- 缓存后端由别的语言实现，或团队已有 Go 等语言的存储客户端，想替换 [Caching.Redis](./caching-redis) 而不写 .NET 代码。
- 后端就是 Redis 时直接用 Caching.Redis：它多了键管理与变更通知，少一次进程间往返。
- 本包是 Experimental，契约可能在正式版前调整。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Caching.Remote --prerelease
```

当前是预览版，安装要带 `--prerelease`；从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包只提供能力，不启动插件进程，插件由 [Plugins.OutOfProcess](./plugins-outofprocess) 按目录发现。接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上：

```csharp
using XiHan.Framework.Caching.Remote;
using XiHan.Framework.Plugins.OutOfProcess;

// 插件宿主发现并登记 cache-entries.* 代理操作；Remote 顶替内存实现的 caching.distributed
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OutOfProcessPluginsFeature>()
    .UseFeature<RemoteCachingFeature>());
```

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:Remote:TimeoutMilliseconds` | 正整数 | 5000 | 每次操作的截止时间，超时按存储不可用处理；不是正整数时装配抛 `ArgumentException` |

插件目录由 [Plugins.OutOfProcess](./plugins-outofprocess) 的 `XiHan:Plugins:OutOfProcess:Directories` 给出，两者写在一起的示例见[远程 Provider](/caching/hybrid#远程-provider)。插件自己的配置由插件读取，例如 `framework/samples/CacheGoPlugin` 读 `XiHan:Cache:DefaultTimeToLiveSeconds`（默认 300）与 `XiHan:Cache:MaxEntries`（默认 100000）。幂等选项见 [Caching.Abstractions](./caching-abstractions#配置)。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `RemoteCachingFeature` | 特性入口 |
| `RemoteCachingOptions` | `Timeout`；`FromConfiguration` 读 `TimeoutMilliseconds` |
| `RemoteCacheStore` | 经操作集实现的 `ICacheStore` |
| `RemoteCacheOperations` | 八个操作 ID 常量与 `All`，以及请求、响应记录（`KeyRequest`、`GetResponse`、`SetRequest`、`AddedResponse`、`RemovedResponse`、`TryRemoveRequest`、`KeysRequest`、`GetManyResponse`、`SetManyRequest`、`RemovedManyResponse`、`EmptyResponse`） |
| `RemoteCachingMessages` | 插件侧错误的消息键 `caching.remote.*` 与消息目录（10 种区域的译文随本包嵌入；插件握手带来的同名目录以插件的清单 ID 为归属登记，与它互为补充；同一键同一区域的模板不同则启动失败，`LOCALIZATION_CONFLICT_001`） |

## 使用示例

插件可以用 [framework-sdk-go](https://github.com/XiHanFun/framework-sdk-go) 的 `caching` 包实现（`Store` 接口、`MemoryStore` 与 `RegisterOperations`，示例在 SDK 的 `examples/cache`）。仓库里的 `framework/samples/CacheGoPlugin` 是同一个示例的可执行入口，在该目录构建：

```bash
./build.ps1
```

产物在 `bin/`：可执行文件 `cache-go` 与 `xihan.manifest.json`，需要 Go 1.26 以上。把 `bin/` 的内容放到 `XiHan:Plugins:OutOfProcess:Directories` 指向的目录，宿主启动时加载插件，之后 `ISharedCache`、`IDistributedLock` 的调用都转到插件进程。插件清单的关键部分：

```json
{
  "kind": "plugin",
  "isolation": "out-of-process",
  "requires": [ { "id": "kernel.plugins", "version": "1" } ],
  "contributes": {
    "operations": [ "cache-entries.get", "cache-entries.set", "cache-entries.try-add", "cache-entries.remove", "cache-entries.try-remove", "cache-entries.try-refresh", "cache-entries.get-many", "cache-entries.set-many", "cache-entries.remove-many" ]
  }
}
```

操作在握手里声明为 `stability: internal`、`expose` 为空，协议适配器不会把它们发布出去。协议层可以用规范仓库的运行器单独验证插件：

```bash
xihan-conformance plugin --dir bin --sample 'cache-entries.set={"key":"k","value":"aGk="}'
```

## 行为与限制

- 插件返回的缓存域错误码（`CACHING_*`）原样成为 `FrameworkException`；其他错误（插件未加载、操作未登记、进程不可达、超时）映射为 `CACHING_UNAVAILABLE_001`，消息里带原错误码，不伪装成未命中。
- 批量响应数组与请求长度不符、值不是合法 base64、载荷不是合法 JSON，都视为插件违反协议，抛 `CACHING_UNAVAILABLE_001`。
- 插件发现失败不阻止应用启动（插件以 `Failed` 留在宿主里），缓存在第一次使用时报 `CACHING_UNAVAILABLE_001`。
- 不实现键管理（`ICacheStoreInspector`）与变更通知（`ICacheChangeFeed`）：配合 [Caching.Hybrid](./caching-hybrid) 时 L1 的旧值窗口是 `LocalTimeToLive`。
- 原子性由插件在自己的串行化范围内保证；多个宿主共用一个后端时的一致性由插件的后端保证。
- 适配器 + 插件的组合必须通过 `CacheStoreConformance` 全部用例；`Caching.Remote.Tests` 用本机 `go` 构建 `CacheGoPlugin` 跑完整套件，没有 `go` 时跳过。

插件侧报告的失败用 `RemoteCachingMessages` 的四个消息键，错误码的含义见 [Caching.Abstractions](./caching-abstractions#错误码)。插件握手带来的目录里有这些键时，模板要与本包的逐字一致（同一区域的模板不同即 `LOCALIZATION_CONFLICT_001`，启动阶段装载的插件让应用启动失败）；照抄本包或 Go SDK `examples/cache` 目录的插件，随宿主一起升级：

| 消息键 | 错误码 | 触发条件 |
| --- | --- | --- |
| `caching.remote.key_invalid` | `CACHING_VALIDATION_001` | 插件判定键不合法：为空、含空白、控制字符或孤立的代理项，或按 UTF-8 编码后超过 512 字节 |
| `caching.remote.options_invalid` | `CACHING_VALIDATION_002` | `ttlMs` / `slidingMs` 不是正整数或同时给出 |
| `caching.remote.store_unavailable` | `CACHING_UNAVAILABLE_001` | 插件的后端不可用或失败 |
| `caching.remote.capacity_reached` | `CACHING_UNAVAILABLE_001` | 插件的存储已满（`CacheGoPlugin` 满了先清过期条目，仍满才返回） |

`caching.remote.key_invalid` 的 `en-US` 模板是 `The cache key '{key}' is invalid: it must be non-empty, contain no whitespace, control characters or lone surrogates, and be at most 512 bytes long in UTF-8.`，`zh-CN` 是 `缓存键“{key}”不合法：必须非空、不含空白、控制字符与孤立的代理项、按 UTF-8 编码后不超过 512 字节。`（ADR-0321）；自带这个键的插件目录照它逐字改，否则与宿主的目录冲突。

## 相关

- [缓存与分布式锁](/caching/hybrid)
- [插件](/plugins/overview)、[Plugins.OutOfProcess](./plugins-outofprocess)
- [Caching.Abstractions](./caching-abstractions)、[Caching.Redis](./caching-redis)
- 规范：RFC-0019《远程 Provider》、RFC-0006《缓存、分布式锁、幂等与限流》；ADR-0011、ADR-0012
