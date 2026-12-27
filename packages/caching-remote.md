来源：https://framework.docs.xihanfun.com/packages/caching-remote

# XiHan.Framework.Caching.Remote

`caching.distributed@1` 的远程 Provider 适配器：存储由任意语言写的进程外插件承担，插件实现固定的操作集 `cache-entries.*`，本包把它接成共享缓存、字节存储、分布式锁、`IDistributedCache` 与幂等去重，适合缓存后端要用 .NET 以外的语言实现、或要复用别的语言已有存储客户端的场景。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Caching.Remote` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `caching.distributed@1`（`role: provider`）；依赖 `kernel.hosting@1` |
| 特性入口 | `RemoteCachingFeature`（清单 ID `xihan.caching.remote`） |
| 配置节 | `XiHan:Caching:Remote`、`XiHan:Caching:Idempotency`（清单登记的配置贡献是 `XiHan:Caching`） |
| 依赖 | `XiHan.Framework.Caching.Abstractions`；无第三方依赖；运行时需要插件宿主（如 `Plugins.OutOfProcess`）登记的代理操作 |
| AOT | 不兼容（`IsAotCompatible=false`：没有登记源生成序列化器时退回反射版 `ICacheSerializer`） |
| 稳定性 | Experimental（清单与全部公开类型） |

## 概念

缓存与分布式锁的一般概念见[缓存](/concepts/caching)与[分布式锁](/concepts/distributed-lock)，插件机制见[进程外插件](/plugins/out-of-process)。

远程 Provider 的模式（RFC-0019《远程 Provider》）把能力的选择、依赖与注册都留在宿主：插件清单不写 `provides`，只在 `contributes.operations` 列出操作集；本包在清单里声明 `caching.distributed@1`，像 Caching.Redis 一样参与能力求解，顶替内存实现的这一项。

`RemoteCacheStore` 实现 `ICacheStore`，九个方法各对应一个操作。每次调用按操作 ID 从宿主的操作登记表取代理操作，经 `IOperationInvoker.ExecuteAsync` 直接执行，不经过管道：幂等中间件本身就在管道里使用存储，走管道会递归，这些内部调用也不需要授权与幂等。键与过期选项先在 .NET 侧按 `CacheKey` / `CacheEntryOptions` 核对，再编码成操作集的 JSON：

> 图：一次 TryAddAsync 经远程 Provider 的往返：键与选项先在 .NET 侧核对，再编成操作集的 JSON；插件的缓存域错误原样传出，其余失败都是 CACHING_UNAVAILABLE_001

在存储之上，特性登记 `ICacheStore`（就是 `RemoteCacheStore`）、`ISharedCache`（`SerializingCache` + `RemoteCacheStore`）、`IDistributedLock`（`StoreDistributedLock`）、`IDistributedCache` 与 Idempotency 阶段的 `IdempotencyMiddleware`。从容器按接口取 `ICacheStore` 与取 `ISharedCache.Store` 得到同一个实例。

同领域的包怎样选：

| 情况 | 选择 |
| --- | --- |
| 后端就是 Redis | [Caching.Redis](/packages/caching-redis)：多了键管理、变更通知与限流存储，少一次进程间往返 |
| 后端要用 Go 等语言实现，或要复用别的语言的存储客户端 | 本包加一个实现 `cache-entries.*` 的插件 |
| 单实例、开发、测试 | [Caching.InMemory](/packages/caching-inmemory) |

## 快速开始

```bash
dotnet add package XiHan.Framework.Caching.Remote
dotnet add package XiHan.Framework.Plugins.OutOfProcess
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包只提供能力，不启动插件进程，插件由 [Plugins.OutOfProcess](/packages/plugins-outofprocess) 按目录发现。接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上：

```csharp
using XiHan.Framework.Caching.Remote;
using XiHan.Framework.Plugins.OutOfProcess;
using XiHan.Framework.Profiles.Standard;

// 插件宿主发现并登记 cache-entries.* 代理操作；Remote 顶替内存实现的 caching.distributed
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OutOfProcessPluginsFeature>()
    .UseFeature<RemoteCachingFeature>());
```

以仓库里的 Go 示例插件 `framework/samples/CacheGoPlugin` 为例，在该目录执行 `./build.ps1`，把产物目录 `bin/` 的内容（可执行文件 `cache-go` 与 `xihan.manifest.json`）放到宿主的插件目录，再在配置里登记目录并授予它要读的配置节：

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

示例插件的清单 `contributes.config.section` 是 `XiHan:Cache`，宿主要授予 `config:XiHan:Cache` 才把这个配置节下发给插件；不授予时插件以 `PLUGINS_DENIED_001` 被拒绝加载，不启动进程，之后的缓存调用都是 `CACHING_UNAVAILABLE_001`。宿主启动时加载插件，`ISharedCache`、`IDistributedLock` 的调用都转到插件进程。

## 详细用法

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:Remote:TimeoutMilliseconds` | 正整数 | 5000 | 每次操作的截止时间，超时按存储不可用处理；不是正整数时装配抛 `ArgumentException` |

插件目录与授予属于 [Plugins.OutOfProcess](/packages/plugins-outofprocess#配置)：`Directories` 列出插件目录，`Grants:<清单 ID>` 授予清单声明的权限与清单要读的配置节、绑定。插件自己的配置由插件读取，例如 `CacheGoPlugin` 读 `XiHan:Cache:DefaultTimeToLiveSeconds`（默认 300）与 `XiHan:Cache:MaxEntries`（默认 100000）。幂等选项见 [Caching.Abstractions](/packages/caching-abstractions#配置)。

本包没有限流存储，配置了 `XiHan:Caching:RateLimiting:Rules` 时装配即抛 `ArgumentException`，不会悄悄不限流。

### 插件协议

插件通过协议 `xihan.plugin.v1` 与宿主通信，按下表实现操作集（规范 `provider/caching-distributed.md`），请求与响应的 JSON 记录在 `RemoteCacheOperations` 里：

| `ICacheStore` 方法 | 操作 ID | 请求 → 响应 |
| --- | --- | --- |
| `GetAsync` | `cache-entries.get` | `KeyRequest { key }` → `GetResponse { value }`（base64 或 `null`） |
| `SetAsync` | `cache-entries.set` | `SetRequest { key, value, ttlMs?, slidingMs? }` → `EmptyResponse {}` |
| `TryAddAsync` | `cache-entries.try-add` | `SetRequest` → `AddedResponse { added }` |
| `RemoveAsync` | `cache-entries.remove` | `KeyRequest` → `RemovedResponse { removed }` |
| `TryRemoveAsync` | `cache-entries.try-remove` | `TryRemoveRequest { key, expected }` → `RemovedResponse` |
| `TryRefreshAsync` | `cache-entries.try-refresh` | `TryRefreshRequest { key, expected, ttlMs }` → `RefreshedResponse { refreshed }` |
| `GetManyAsync` | `cache-entries.get-many` | `KeysRequest { keys }` → `GetManyResponse { values }`，与 `keys` 等长 |
| `SetManyAsync` | `cache-entries.set-many` | `SetManyRequest { entries }` → `EmptyResponse` |
| `RemoveManyAsync` | `cache-entries.remove-many` | `KeysRequest` → `RemovedManyResponse { removed }`，与 `keys` 等长 |

- 值与期望值是标准 base64（带填充）；`ttlMs` 与 `slidingMs` 二选一，都不给时用插件的默认存活时间。
- 写进请求的键严格编码成 UTF-8。`CacheKey` 已拒收孤立的代理项，编不成只会出在绕过核对的键上，适配器按编程错误抛 `ArgumentException`（内层是 `EncoderFallbackException`），不发请求。这样两个不同的键到了插件不会因为替换字符变成同一个条目。
- 「不存在才写」「比较删」「比较后重设到期」由插件在自己的串行化范围内保证原子性，锁与幂等就建在这三个操作上。
- 操作在握手里声明为 `stability: internal`、`expose` 为空，协议适配器不会把它们发布到 HTTP、gRPC 或 MCP。

插件清单的关键部分（`CacheGoPlugin` 的清单）：

```json
{
  "id": "xihan.samples.cache-go",
  "kind": "plugin",
  "isolation": "out-of-process",
  "requires": [ { "id": "kernel.plugins", "version": "1" } ],
  "contributes": {
    "operations": [ "cache-entries.get", "cache-entries.set", "cache-entries.try-add", "cache-entries.remove", "cache-entries.try-remove", "cache-entries.try-refresh", "cache-entries.get-many", "cache-entries.set-many", "cache-entries.remove-many" ],
    "config": { "section": "XiHan:Cache" },
    "health": [ "cache" ]
  },
  "activation": [ "onStartup" ],
  "entry": "cache-go"
}
```

协议层可以用命令 [`xihan plugin verify`](/packages/cli#plugin-verify) 单独核对插件，不需要启动宿主：

```bash
xihan plugin verify --dir bin --sample 'cache-entries.set={"key":"k","value":"aGk="}'
```

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `RemoteCachingFeature` | 特性入口 |
| `RemoteCachingOptions` | `Timeout`；`FromConfiguration` 读 `TimeoutMilliseconds` |
| `RemoteCacheStore` | 经操作集实现的 `ICacheStore` |
| `RemoteCacheOperations` | 九个操作 ID 常量与 `All`，以及请求、响应记录：`KeyRequest`、`GetResponse`、`SetRequest`、`EmptyResponse`、`AddedResponse`、`RemovedResponse`、`TryRemoveRequest`、`TryRefreshRequest`、`RefreshedResponse`、`KeysRequest`、`GetManyResponse`、`SetManyRequest`、`RemovedManyResponse` |
| `RemoteCachingMessages` | 插件侧错误的消息键 `caching.remote.*` 与消息目录 `caching.remote`；宿主按本包的目录翻译插件的失败，不依赖插件自带的目录 |

### 使用示例

Go 插件用 [framework-sdk-go](https://github.com/XiHanFun/framework-sdk-go) 的 `caching` 包实现：`Store` 接口是后端，`MemoryStore`（`NewMemoryStore`）是有界的内存实现，`RegisterOperations(registry, store)` 把九个操作登记到插件上，完整示例在 SDK 的 `examples/cache`。仓库里的 `framework/samples/CacheGoPlugin` 是同一个示例的可执行入口：

```bash
cd framework/samples/CacheGoPlugin
./build.ps1          # 产物在 bin/：cache-go(.exe) + xihan.manifest.json
```

换成真实后端时实现自己的 `Store`（例如接 Memcached 或公司内部的 KV 服务），清单与授予照上面写。Go 的环境要求见 [Go SDK](/sdks/go#安装)。

### 行为与限制

- 插件返回的缓存域错误码（`CACHING_*`）原样成为 `FrameworkException`；其他错误（插件未加载、操作未登记、进程不可达、超时）映射为 `CACHING_UNAVAILABLE_001`，消息里带原错误码，不伪装成未命中。
- 批量响应的数组与请求长度不符、值不是合法 base64、载荷不是合法 JSON 或为空，都视为插件违反协议，抛 `CACHING_UNAVAILABLE_001`。
- 插件发现失败（清单不合法、授予不全、可执行文件不存在）不阻止应用启动，插件以 `Failed` 留在宿主里，缓存在第一次使用时报 `CACHING_UNAVAILABLE_001`。
- 不实现键管理（`ICacheStoreInspector`）与变更通知（`ICacheChangeFeed`）：配合 [Caching.Hybrid](/packages/caching-hybrid) 时 L1 的旧值窗口是 `LocalTimeToLive`。
- 不提供限流存储 `IRateLimitStore`，见上面的配置。
- 多个宿主共用一个后端时的一致性由插件的后端保证。
- 适配器加插件的组合通过 `CacheStoreConformance` 全部用例；`Caching.Remote.Tests` 用本机的 `go` 构建 `CacheGoPlugin` 跑完整套件，没有 `go` 时跳过。

### 错误码

插件侧报告的失败用 `RemoteCachingMessages` 的四个消息键，错误码的含义见 [Caching.Abstractions](/packages/caching-abstractions#错误码)：

| 消息键 | 错误码 | 触发条件 |
| --- | --- | --- |
| `caching.remote.key_invalid` | `CACHING_VALIDATION_001` | 插件判定键不合法：为空、含空白、控制字符或孤立的代理项，或按 UTF-8 编码后超过 512 字节 |
| `caching.remote.options_invalid` | `CACHING_VALIDATION_002` | `ttlMs` / `slidingMs` 不是正整数或同时给出 |
| `caching.remote.store_unavailable` | `CACHING_UNAVAILABLE_001` | 插件的后端不可用或失败 |
| `caching.remote.capacity_reached` | `CACHING_UNAVAILABLE_001` | 插件的存储已满（`CacheGoPlugin` 满了先清过期条目，仍满才返回） |

本包的目录 `caching.remote` 带十种区域的译文。插件握手带来的同名目录以插件的清单 ID 为归属登记，与本包的目录互为补充；同一个键同一个区域的模板必须与本包的逐字一致，不一致即 `LOCALIZATION_CONFLICT_001`，启动阶段装载的插件让应用启动失败。`caching.remote.key_invalid` 的 `en-US` 模板是 `The cache key '{key}' is invalid: it must be non-empty, contain no whitespace, control characters or lone surrogates, and be at most 512 bytes long in UTF-8.`，`zh-CN` 是 `缓存键“{key}”不合法：必须非空、不含空白、控制字符与孤立的代理项、按 UTF-8 编码后不超过 512 字节。`。插件不必自带这些键，带了就照抄本包的模板。

## 进阶与大型项目

- **先问后端是不是 Redis**：是就用 Caching.Redis。本包每次操作多一次进程间往返，没有键管理、变更通知与限流存储，适合后端确实不是 Redis 或只能用别的语言访问的情况。
- **超时预算**：`TimeoutMilliseconds` 是每次操作的上限，也是一次缓存未命中最坏多花的时间。插件后端是远程服务时，把它设得比后端自己的超时略大，让后端的错误先以 `CACHING_*` 返回。
- **插件的重启**：插件崩溃后宿主按退避重启，退避期间缓存调用都是 `CACHING_UNAVAILABLE_001`；锁拿不到就不执行，幂等中间件让请求失败，不会重复执行。插件的健康条目 `plugins.<清单 ID>` 进入宿主的健康检查，见 [Plugins.OutOfProcess](/packages/plugins-outofprocess)。
- **最小授予**：`Grants` 只列插件需要的配置节，给插件一个专用节（如示例的 `XiHan:Cache`），不要把含密钥的宿主配置节交给它。
- **多实例**：每个宿主实例各起一个插件进程。共享缓存要在实例之间共享，插件的后端就必须是共享的；示例插件的 `MemoryStore` 只在本进程内，仅适合演示与测试。
- **验证**：插件的 CI 跑 `xihan plugin verify`；宿主侧用继承 `CacheStoreConformance` 的测试把适配器与插件一起验证，网络后端覆写 `ExpirationGrace` 留出余量（框架自己的测试用 500 毫秒）。

## 扩展与二次开发

- **用 Go 写插件**：实现 SDK `caching` 包的 `Store` 接口，`RegisterOperations` 登记操作集，清单照上面写，见 [Go SDK](/sdks/go#写一个插件)。
- **用别的语言写插件**：按规范 `provider/caching-distributed.md` 与本页的表实现九个操作，插件运行时用对应语言的 SDK，见[进程外插件](/plugins/out-of-process)。
- **一致性测试**：宿主侧的写法见[写一个缓存 Provider](/packages/caching-abstractions#写一个缓存-provider)，插件协议的黑盒套件见[一致性套件与门禁](/testing/conformance)。
- **别的远程能力**：远程 Provider 的模式不限于缓存，写法见[写一个 Provider](/extending/provider)。

## 常见问题

### 插件在健康详情里是 Failed，日志说权限未授予

清单要读配置节 `XiHan:Cache`，宿主没有授予。在 `XiHan:Plugins:OutOfProcess:Grants:<清单 ID>` 里加 `config:XiHan:Cache`。

### 启动报 The remote 'caching.distributed' provider has no rate limit store

配置里有限流规则，而本包没有限流存储。删掉 `XiHan:Caching:RateLimiting:Rules`，或者换 Caching.Redis 提供 `caching.distributed`。

### 每次缓存调用都是 CACHING_UNAVAILABLE_001

插件没有加载或已崩溃。看健康条目 `plugins.<清单 ID>` 与宿主日志；插件目录要包含可执行文件与 `xihan.manifest.json`，入口名与清单的 `entry` 一致。

### 启动报 LOCALIZATION_CONFLICT_001

插件握手带来的 `caching.remote.*` 模板与本包的不一致。删掉插件目录里的这些键，或者照本包的模板逐字改。

## 延伸阅读

- 本章：[两级缓存与键管理](/caching/hybrid#远程-provider)、[缓存读写](/caching/basics)
- 插件：[进程外插件](/plugins/out-of-process)、[Plugins.OutOfProcess](/packages/plugins-outofprocess)、[Go SDK](/sdks/go)
- 同领域：[Caching.Abstractions](/packages/caching-abstractions)、[Caching.Redis](/packages/caching-redis)、[Caching.Hybrid](/packages/caching-hybrid)
- 规范：RFC-0019《远程 Provider》、RFC-0017《进程外插件协议》、RFC-0006《缓存、分布式锁、幂等与限流》；ADR-0011、ADR-0012、ADR-0316、ADR-0321、ADR-0361
