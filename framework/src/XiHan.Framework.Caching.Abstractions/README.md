# XiHan.Framework.Caching.Abstractions

## 关于

`XiHan.Framework.Caching.Abstractions` 定义缓存的契约：字节存储 `ICacheStore`、类型化缓存 `ICache` / `ISharedCache`、序列化器、分布式锁，以及按幂等键去重的 Idempotency 中间件。不包含存储实现。

## 主要特性

* 进程内缓存与跨进程共享缓存两套门面，支持批量读写与 `GetOrCreateAsync`
* `GetOrCreateAsync` 合并同键并发：同一个缓存实例上同一个键同时未命中只回源一次，其余调用等它的结果
* 绝对或滑动过期
* 基于存储的分布式租约锁：等待获取、自动续期与失锁通知
* `IDistributedCache` 适配与操作调用的幂等去重
* 分区限流：按操作、来源地址、租户或主体分区的 GCRA 配额，规则写在 `XiHan:Caching:RateLimiting:Rules`，提供限流存储的 Provider 登记两个限流中间件
* `GenerationCache<T>`：按范围失效、丢弃失效之前开始的读取的读穿缓存区，装了两级缓存时失效作用于所有实例
* 组件经 `CacheSerializerRegistration.AddTypeInfo` 登记自己放进缓存的类型，应用的序列化上下文不必认识它们

## 如何使用

### 安装

```bash
dotnet add package XiHan.Framework.Caching.Abstractions --prerelease
```

### 使用

通常由实现包带入；写业务代码或自定义缓存提供程序时才直接引用。实现包有 `Caching.InMemory`、`Caching.Redis`、`Caching.Remote`、`Caching.Hybrid`。业务代码里这样用：

```csharp
var cache = context.Services.GetRequiredService<ISharedCache>();
var profile = await cache.GetOrCreateAsync(
    new CacheKey($"profile:{id}"),
    ct => LoadAsync(id, ct),
    CacheEntryOptions.Expires(TimeSpan.FromMinutes(5)),
    ct);
```

存储不可达时抛出携带 `CACHING_UNAVAILABLE_001` 的 `FrameworkException`，不会伪装成未命中。

同一个键同时未命中时只有先到的调用执行工厂，其余的等它的结果：

* 工厂在先到的那次调用里执行，收到的是它的取消令牌；等待的调用取消只结束自己的等待，先到的调用取消时由等待的调用里的一个接手、执行它自己的工厂。
* 工厂抛出时当时在等的调用都收到同一个异常，失败不缓存。
* 回源期间经同一个缓存写入或删除这个键，这次回源的结果不再写回，之后的调用重新读缓存。
* 合并只在一个进程的一个缓存实例内；多实例各自回源，要跨实例只算一次用 `IDistributedLock`。
* 同一个键必须对应同一份数据：被合并的调用不执行自己的工厂，拿到的是先到那次的结果，过期选项也以它为准。

数据会被写入改变、写入后要让一批条目一起失效时，用 `GenerationCache<T>`：

```csharp
var prices = new GenerationCache<PriceList>(cache, "acme:prices", TimeSpan.FromMinutes(5), logger);
// 范围是租户、条目是类别；未命中的位置一次交给 loadMany 查源，查源失败不写缓存
var read = await prices.GetOrLoadManyAsync([new GenerationCacheKey(tenantId, "books")], loadMany, ct);
// 租户调价：这个租户下的条目一起作废，失效之前开始的读取写回的旧值不会被当作命中
await prices.InvalidateAsync([tenantId], ct);
```

缓存后端故障时读取直接查源、不写回；失效把异常抛给调用方，由它决定拒绝写入还是记日志。

## 主要类型

此库提供的主要类型：

* `ICache`、`ISharedCache`：类型化缓存门面
* `ICacheStore`：字节级存储，提供程序实现它
* `CacheKey`、`CacheEntryOptions`：键（非空、无空白与控制字符、不含孤立的代理项、UTF-8 编码后不超过 `CacheKey.MaxBytes` 即 512 字节）与过期选项
* `IDistributedLock`、`LockHandle`：分布式锁；`LockOptions` 与 `DistributedLockExtensions` 的带选项获取提供等待、自动续期与失锁通知 `LockHandle.Lost`
* `ICacheSerializer`、`JsonCacheSerializer`、`CacheSerializerRegistration`、`CacheTypeInfoSource`：共享缓存的值序列化与组件类型的登记
* `GenerationCache<T>`、`GenerationCacheKey`、`GenerationCacheEntry<T>`：按范围失效的缓存区
* `InFlightLoadTable`、`InFlightLoad`：同键并发回源的在途表，自己实现 `ICache` 时用它得到同样的合并语义
* `IRateLimitStore`、`RateLimit`、`RateLimitDecision`、`RateLimitRule`、`RateLimitingOptions`：限流存储、额度、判定、规则与配置；`RateLimitMiddleware` 在 Resilience 阶段末尾、`IdentityRateLimitMiddleware` 在 Authorize 阶段开头判定，拒绝是 `KERNEL_UNAVAILABLE_002`（ADR-0361）
* `IdempotencyMiddleware`：按幂等键去重；操作调用成功时记下响应，响应是空载荷（插件代理的应答没有响应体）时记下没有响应体，回放出同样的空载荷；响应写不出（NaN、孤立的代理项、超过 64 层、重复成员）时记下写不出的错误 `KERNEL_UNEXPECTED_001` 并返回给首次调用，重试回放同一个错误、不再执行（ADR-0324）；这时经调用作用域里的 `ILoggerFactory` 记一条 Error 日志（类别是 `IdempotencyMiddleware`，带操作 ID、调用的 Trace ID 与错误码，不带响应的内容；容器里没有日志工厂时不记，ADR-0329）

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/caching-abstractions)


## 相关包

* 内存实现：[XiHan.Framework.Caching.InMemory](https://www.nuget.org/packages/XiHan.Framework.Caching.InMemory)
* Redis 实现：[XiHan.Framework.Caching.Redis](https://www.nuget.org/packages/XiHan.Framework.Caching.Redis)
* 两级缓存：[XiHan.Framework.Caching.Hybrid](https://www.nuget.org/packages/XiHan.Framework.Caching.Hybrid)
* 一致性套件：[XiHan.Framework.Caching.Conformance](https://www.nuget.org/packages/XiHan.Framework.Caching.Conformance)

## 反馈与贡献

`XiHan.Framework.Caching.Abstractions` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
