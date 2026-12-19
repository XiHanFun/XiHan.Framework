来源：https://framework.docs.xihanfun.com/caching/locks

# 分布式锁与幂等

这一页讲建在共享缓存存储上的两样东西：让多个实例中只有一个执行某项工作的租约锁 `IDistributedLock`，以及按幂等键给调用去重、回放首次结果的 Idempotency 阶段；读完你能写出跨实例互斥的后台任务，让客户端重试同一个请求时拿回第一次的响应，并让沿用 .NET `IDistributedCache` 的代码接到同一个存储上。

## 概念

分布式锁的一般原理、租约与围栏令牌这些泛化概念见[分布式锁](/concepts/distributed-lock)；幂等的含义见维基百科的[幂等](https://zh.wikipedia.org/wiki/冪等)。两者解决的问题不同：

| | 分布式锁 | 幂等 |
| --- | --- | --- |
| 解决什么 | 同一时刻只让一个执行者做某件事 | 同一个业务意图被提交多次，只执行一次 |
| 典型场景 | 定时报表、补偿任务、重建索引、雪花 ID 的机器位租约 | 客户端超时后重试「下单」「付款」 |
| 怎样使用 | 代码里调用 `IDistributedLock` | 调用方带上幂等键，Idempotency 阶段自动处理，处理器不用改 |
| 在哪里判定 | 存储的「不存在才写」 | 存储的「不存在才写」 |

两者都只依赖 `caching.distributed` 能力里的字节存储 `ICacheStore`，不另起基础设施：装配了 Redis 后自然跨实例，只用 Standard 组合包时在单进程内同样可用，便于开发与测试。存储不可达时锁与幂等都抛出携带 `CACHING_UNAVAILABLE_001` 的 `FrameworkException`，不会当作「没拿到锁」或「没有记录」。

### 租约锁

`StoreDistributedLock` 是 `IDistributedLock` 在存储上的实现，被选中提供 `caching.distributed` 的 Provider（内存、Redis、远程）都用它：

- 获取：用 `TryAddAsync` 写入键 `lock:<资源>`，值是本次获取生成的唯一令牌，带存活时间。键已存在就是被别人持有。
- 续约：用 `TryRefreshAsync` 按令牌比较，仍是自己的令牌才把到期时刻重设为现在加存活时间。
- 释放：用 `TryRemoveAsync` 按令牌比较删除。锁到期后被别人拿走会换成新令牌，原持有者再释放返回 `false`，删不掉别人的锁。

> 图：租约锁的一生：不存在才写取得锁，按令牌比较后重设到期续约，按令牌比较删释放；等待方隔 RetryInterval 重试，到截止时刻为止

租约到期后锁会自动让出，持有者崩溃也不会永久卡住；代价是工作超过存活时间时锁已经到期，别的实例可能已经进来。所以存活时间要大于工作的最长耗时，估不准时用[自动续期](#等待获取与自动续期)，并在失锁时停止工作。锁不可重入：同一个实例第二次获取同一个资源，在第一把释放或到期之前同样拿不到，需要嵌套时把句柄沿调用链传下去。

### 幂等键

| 术语 | 说明 |
| --- | --- |
| 幂等键 | 客户端为「一次业务意图」生成的唯一字符串，经 Baggage `xihan.idempotency-key`（`BaggageKeys.IdempotencyKey`）随调用传入 |
| Idempotency 阶段 | 管道里 Authenticate、Tenant、Authorize、Validate 之后、Transaction 之前的阶段；装配了 `caching.distributed` 的 Provider 时这里有 `IdempotencyMiddleware` |
| 作用域 | 按（租户、主体、幂等键）去重，存储键 `idem:<租户>:<长度>.<主体>:<幂等键>`；没有租户或匿名时对应段为 `-`，主体带长度前缀，含冒号的主体 ID 不会与键拼出同一个存储键 |
| 记录 | 中间件内部的存储格式：「处理中」标记，或已完成调用的结果；操作调用另记操作 ID 与响应 |
| 回放 | 重复调用遇到已完成的记录时不再执行处理器，直接还原首次结果；`IdempotencyMiddleware.WasReplayed(context)` 为 `true` |

> 图：Idempotency 阶段按（租户、主体、幂等键）去重：先用不存在才写登记处理中标记，执行完换成调用结果；重复调用看到处理中返回冲突，看到结果直接回放

调用不带幂等键时中间件直接放行。匿名调用共用一个命名空间，键是唯一的保护，要用猜不到的随机键。消息派发不写幂等键，处理器的调用不会被去重（原因见[发布与订阅](/messaging/pubsub)）。

## 快速开始

### 让多个实例只有一个在跑日报

```csharp
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Stores;

public sealed class DailyReport(IDistributedLock locks)
{
    private static readonly CacheKey Resource = new("reports:daily");

    public async ValueTask<bool> TryRunAsync(Func<CancellationToken, ValueTask> work, CancellationToken cancellationToken)
    {
        var acquired = await locks.TryAcquireAsync(Resource, TimeSpan.FromMinutes(5), cancellationToken);
        if (!acquired.TryGetValue(out var handle))
        {
            // 别的实例正持有锁
            return false;
        }

        // 释放即按令牌比较删除；工作超过五分钟时锁已到期，别的实例可能已经进来
        await using (handle)
        {
            await work(cancellationToken);
        }

        return true;
    }
}
```

把它登记成单例（`context.Services.AddSingleton<DailyReport>()`），所在特性的清单声明依赖 `caching.distributed`（`CachingCapabilities.Distributed`），写法同[缓存读写](/caching/basics#快速开始)的 `CatalogFeature`。装配了 Redis 时在两个实例上同时调用 `TryRunAsync`，只有一个返回 `true`；另一个在前者释放或五分钟到期之后才可能拿到锁。

资源名是 `CacheKey`，从字符串创建要写 `new CacheKey(...)`，没有隐式转换。

### 让重试拿回第一次的结果

幂等不用写代码：只要装配了 `caching.distributed`（Standard 组合包已经有），调用方带上幂等键即可。HTTP 上幂等键走 W3C `baggage` 头，gRPC 是同名的 `baggage` 元数据。在仓库的示例应用 `framework/samples/SimpleApp` 上重复提交同一个下单请求：

```bash
curl -X POST http://localhost:5000/orders \
  -H "Authorization: ApiKey dev-alice-key" \
  -H "baggage: xihan.idempotency-key=order-20261031-0001" \
  -H "Content-Type: application/json" \
  -d '{"name":"Keyboard","amount":2}'
```

第一次返回 201 与新订单；原样再发一次，拿回同一个 201 与同一份正文，`orders.create` 的处理器没有再执行，订单也没有多出一个。换成 `dev-bob-key` 提交同一个键会新建一个订单：不同主体、不同租户的同名键互不回放。

## 详细用法

### 获取、续约与释放

| 成员 | 说明 |
| --- | --- |
| `IDistributedLock.TryAcquireAsync(resource, timeToLive, ct)` | 返回 `Maybe<LockHandle>`；被占用时无值，不产生错误码；`timeToLive` 必须为正 |
| `DistributedLockExtensions.AcquireAsync(resource, timeToLive, ct)` | 结果式版本，返回 `Result<LockHandle>`；被占用返回 `CACHING_CONFLICT_001` |
| `TryAcquireAsync` / `AcquireAsync(resource, options, clock, loggerFactory, ct)` | 带 `LockOptions` 的获取（Preview）：可等待、自动续期，句柄带本地到期与失锁通知，见[等待获取与自动续期](#等待获取与自动续期) |
| `LockHandle.Resource` / `LockHandle.Token` | 锁定的资源与本次获取的令牌 |
| `LockHandle.TryExtendAsync(ttl, ct)` | 续约：仍持有时把到期时刻重设为现在加 `ttl` 并返回 `true`；已到期、被他人持有或已释放时返回 `false` |
| `LockHandle.Lost` / `LockHandle.ExpiresAt` | 失锁通知（`CancellationToken`）与本地到期时刻（Preview），只用于带选项获取的句柄；不带选项获取的句柄 `Lost` 是永不触发的 `CancellationToken.None`，`ExpiresAt` 为 `null` |
| `LockHandle.ReleaseAsync(ct)` / `DisposeAsync()` | 按令牌比较删除；只执行一次（并发释放也只执行一次），重复释放返回 `false`；自动续期的句柄先停续期再删除 |

不带选项获取的句柄续约返回 `false` 或存储抛出时，句柄状态不变，之后可以再续，每次都访问存储；只有释放过的句柄直接返回 `false`。存活时间要大于工作的最长耗时；不要用「释放再获取」续约：释放的那一刻别人就能拿走。

要把占用当作调用失败返回给调用方，用结果式的 `AcquireAsync`，被占用返回 `CACHING_CONFLICT_001`（HTTP 409，消息键 `caching.lock.held`，参数 `resource`，按调用方区域翻译）：

```csharp
var acquired = await locks.AcquireAsync(new CacheKey($"orders:settle:{orderId:N}"), TimeSpan.FromSeconds(30), cancellationToken);
if (!acquired.TryGetValue(out var handle))
{
    // CACHING_CONFLICT_001：HTTP 409，消息键 caching.lock.held
    return acquired.Error!;
}

await using (handle)
{
    await work(cancellationToken);
}

return Result.Success();
```

### 等待获取与自动续期

带 `LockOptions` 的 `TryAcquireAsync` / `AcquireAsync`（Preview）在上面的获取与续约之上加了等待、本地到期、自动续期与失锁通知，任何 `IDistributedLock` 实现都能用：

| 选项 | 默认值 | 说明 |
| --- | --- | --- |
| `TimeToLive`（构造参数） | — | 存活时间，必须为正 |
| `WaitTime` | 0（只试一次） | 被占用时最多等多久，不能为负 |
| `RetryInterval` | 100 毫秒（`LockOptions.DefaultRetryInterval`） | 等待期间相邻两次尝试的间隔，1 毫秒到 4294967294 毫秒 |
| `RenewInterval` | 不续期 | 自动续期的间隔，必须小于存活时间的一半，常用存活时间的三分之一 |

- **等待**：先试一次，被占用就隔 `RetryInterval` 再试，最后一次在截止时刻（开始时刻加 `WaitTime`）。截止时仍被占用：`TryAcquireAsync` 无值；`AcquireAsync` 在 `WaitTime` 为 0 时返回 `CACHING_CONFLICT_001`，大于 0 时返回 `CACHING_CONFLICT_004`（HTTP 409，消息键 `caching.lock.wait_timed_out`，参数 `resource` 与 `waitTime` 毫秒数）。等待不排队，不保证先到先得；存储不可达照样抛出、不重试；取消令牌中止等待。
- **本地到期**：句柄的 `ExpiresAt` 是取得锁的那次请求发出之前的时刻加存活时间，每次成功续约往后挪，不晚于存储侧的到期。到点还没续上，句柄失锁。
- **自动续期**：给了 `RenewInterval`，句柄按间隔以存活时间续约。续约返回 `false` 或存储抛出时不重试，直接失锁并停止续期。释放时先停续期、等进行中的一次结束，再删除。
- **失锁通知**：`LockHandle.Lost` 在句柄失锁时取消，至多一次。续约（自动或手动 `TryExtendAsync`）返回 `false` 或抛出（调用方的取消除外），或到了本地到期还没续上，都算失锁。释放不触发；失锁之后 `TryExtendAsync` 返回 `false`、不再访问存储，释放照常按令牌比较删。回调在线程池上执行，回调里可以直接释放句柄。

把 `Lost` 和调用方自己的取消令牌连起来，锁一丢工作就停：

```csharp
using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

public sealed class Rebuilder(IDistributedLock locks, TimeProvider clock, ILoggerFactory loggerFactory)
{
    public async ValueTask<Result> RebuildAsync(Func<CancellationToken, ValueTask> work, CancellationToken cancellationToken)
    {
        var ttl = TimeSpan.FromSeconds(30);
        var options = new LockOptions(ttl) { WaitTime = TimeSpan.FromSeconds(5), RenewInterval = ttl / 3 };
        var acquired = await locks.AcquireAsync(new CacheKey("search:index:rebuild"), options, clock, loggerFactory, cancellationToken);
        if (!acquired.TryGetValue(out var handle))
        {
            // 等了 5 秒仍被占用：CACHING_CONFLICT_004
            return acquired.Error!;
        }

        await using (handle)
        {
            // 锁一丢（续约失败、本地到期），工作随之取消
            using var guarded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, handle.Lost);
            await work(guarded.Token);
        }

        return Result.Success();
    }
}
```

句柄必须释放：自动续期的句柄不释放会一直续期到进程退出。`TimeProvider` 与 `ILoggerFactory` 从容器取。失锁、续约失败与本地到期各记一条 Warning（类别 `XiHan.Framework.Caching.Abstractions.Locking.LockKeeper`，带资源名），失锁回调抛出记一条 Error。雪花 ID 的机器位租约就是这样一把自动续期的锁，失锁后重新分配，见[标识生成](/persistence/identifiers)。

### 幂等键的处理流程

调用的 Baggage 带 `xihan.idempotency-key` 时，`IdempotencyMiddleware` 按（租户、主体、键）去重：

- 拼出的存储键不满足 `CacheKey` 文法（含空白、孤立的代理项，UTF-8 编码后超过 512 字节）时，调用以 `CACHING_VALIDATION_001` 结束（消息键 `caching.idempotency.invalid_key`），不执行处理器。
- 首次调用用 `TryAddAsync` 写入「处理中」标记，存活 `InProgressTimeToLive`（默认 60 秒），然后执行后续阶段。
- 执行完用调用结果替换标记，保留 `TimeToLive`（默认 24 小时）。成功与失败的结果都记录；操作调用另记操作 ID，成功时连同响应一起记。写回不受调用取消的影响：副作用已经发生，调用方这时断开，重试仍会拿到回放。
- 处理器抛出异常时按值比较删掉自己的标记（不受调用取消的影响），异常照常抛出，允许重试。
- 重复调用遇到「处理中」返回 `CACHING_CONFLICT_002`；标记恰好在两次存储操作之间过期时同样返回它，让调用方稍后重试。遇到已完成的记录直接回放，不再执行处理器。

成功的响应写不出（浮点是 NaN、字符串有孤立的代理项、超过 64 层、有重复成员）时，记下写不出的错误 `KERNEL_UNEXPECTED_001` 作为这次调用的结果，重试回放同一个错误、不再执行。首次调用同时记一条 Error 日志，带操作 ID、调用的 Trace ID 与错误码，不带响应的内容。

宿主把调用交给进程外与 Wasm 插件之前也核对 Baggage：幂等键里有孤立的代理项时以 `PLUGINS_UNEXPECTED_001` 结束、不交给插件，见[进程外插件](/plugins/out-of-process)。

::: warning 失败的结果同样会被回放
处理器返回的失败（如业务冲突）与成功一样被记录 24 小时，同一幂等键重试只会拿回同一个错误。客户端修正请求后要换一个新键；只有处理器抛出异常时标记会被清除。
:::

### 响应回放

回放还原首次调用的结果，操作调用还原响应：

| 入口 | 回放得到 |
| --- | --- |
| HTTP 端点 | 与首次一样的状态码（`create` 为 201）与正文；端点不执行，由 `UseXiHan()` 写出 |
| XGI（`IOperationInvoker.InvokeAsync(context, request)`，gRPC、MCP 走它） | 与首次逐字节一致的载荷；插件操作交回的空载荷记下没有响应体，回放出同样的空载荷 |
| 类型化（`InvokeAsync<TRequest, TResponse>`） | 按同一份序列化元数据解码出的等值响应对象 |
| 非操作调用（消息以外的 `App.InvokeAsync`） | 只有调用结果 |

回放不比对请求内容，同一个键配不同的请求体照样拿回首次的响应；键要按「一次业务意图一个键」生成。记录不能回放给本次调用时返回 `CACHING_CONFLICT_003`（HTTP 409）：

- 同一个键被另一个操作用过，或在操作与非操作调用之间复用（消息键 `caching.idempotency.key_reused`，参数 `operation`、`recorded`）。幂等键在（租户、主体）作用域内要对操作唯一，可以把操作名拼进键里，例如 `orders.create:<客户端请求号>`。
- 记录里没有响应，或响应按当前的响应类型解码不了（消息键 `caching.idempotency.response_unavailable`）。换一个键即可。

被 Authenticate、Tenant、Authorize、Validate 阶段拒绝的调用不会写入记录；Idempotency 在 Transaction 之前，所以记录的是提交之后的最终结果。

### 配置

| 键 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Caching:Idempotency:TimeToLiveSeconds` | 正数 | 86400 | 已完成调用结果的保留时间 |
| `XiHan:Caching:Idempotency:InProgressTimeToLiveSeconds` | 正数 | 60 | 「处理中」标记的保留时间，即处理器崩溃且没能清理时同一个键被封锁的最长时间 |

```json
{ "XiHan": { "Caching": { "Idempotency": { "TimeToLiveSeconds": 3600, "InProgressTimeToLiveSeconds": 30 } } } }
```

值按不变区域性解析，不是正数时装配抛 `ArgumentException`。由被选中提供 `caching.distributed` 的 Provider 在装配时读取。锁没有自己的配置，存活时间、等待与续期由每次获取的参数或 `LockOptions` 决定。

### IDistributedCache 适配

沿用 .NET `IDistributedCache` 的代码（ASP.NET Core 会话、第三方库）不需要改调用点：被选中提供 `caching.distributed` 的 Provider 用 `AddXiHanDistributedCache` 把 `CacheStoreDistributedCache`（Preview）登记为 `IDistributedCache`，架在同一个字节存储上。应用自己登记的 `IDistributedCache` 优先。

| `DistributedCacheEntryOptions` | 换算 |
| --- | --- |
| `AbsoluteExpiration` / `AbsoluteExpirationRelativeToNow` | 取较早者换算成存活时间；已经过去的时刻抛 `ArgumentOutOfRangeException` |
| `SlidingExpiration` | 没有绝对过期时对应滑动过期；与绝对过期同时给时绝对优先 |
| 都不给 | `CacheEntryOptions.Default`，即存储的默认存活时间：内存与 Redis 实现默认 300 秒，远程插件用自己的默认；不是不过期 |

键原样作为 `CacheKey`，必须满足键的文法，否则抛 `ArgumentException`；不另加前缀，与应用直接写存储的键在同一个键空间。`Refresh` 是一次读取（读取即续期滑动过期）；同步成员在适配器边界阻塞等待异步存储，调用方应优先用异步成员。用法见 [ASP.NET Core 中的分布式缓存](https://learn.microsoft.com/zh-cn/aspnet/core/performance/caching/distributed)。

### 错误码

| 错误码 | 什么时候出现 |
| --- | --- |
| `CACHING_CONFLICT_001` | 结果式 `AcquireAsync` 时锁被占用（带选项而 `WaitTime` 为 0 时也是它） |
| `CACHING_CONFLICT_004` | 带选项的 `AcquireAsync` 等到截止时刻仍被占用 |
| `CACHING_CONFLICT_002` | 同一幂等键的调用仍在处理中 |
| `CACHING_CONFLICT_003` | 幂等记录不能回放给本次调用 |
| `CACHING_VALIDATION_001` | 幂等键拼出的存储键不合法 |
| `CACHING_UNAVAILABLE_001` | 存储不可达或操作失败，以 `FrameworkException` 抛出 |

错误怎样变成 HTTP 状态码与 Problem Details 见[结果与错误处理](/web/errors)，全部缓存错误码见 [Caching.Abstractions](/packages/caching-abstractions#错误码)。

## 进阶与大型项目

### 租约锁的边界

租约锁不能在所有故障下都保证互斥：持有者长时间停顿（GC、虚拟机挂起）超过存活时间、Redis 主从切换时锁键还没复制到新主节点，都可能让两个实例同时认为自己持有锁。所以：

- 用自动续期加 `Lost`，失锁就停止工作。
- 锁保护的写入本身仍要防重：数据库的唯一约束、乐观并发的并发戳（[仓储](/persistence/repositories#并发戳)）或幂等的写法，让第二个执行者写不进去。
- 锁适合「避免重复劳动」，正确性的最后一道防线放在数据层。

### 锁的粒度与资源名

- 资源名按被保护的对象取，粒度尽量细：`orders:settle:<订单号>` 而不是 `orders`，互不相关的工作不互相等待。
- 多租户应用把租户写进资源名，否则不同租户的同名工作互相阻塞。
- 存储键是 `lock:` 加资源名，资源名要给这 5 个字节留出余量，整个键不能超过 512 字节。
- 等待获取适合短临界区；长任务用 `TryAcquireAsync` 拿不到就跳过（另一个实例已经在做），不要让几十个实例排队等一把锁。

### 幂等键的生成与容量

- 客户端在发起一次业务意图时生成键（如 UUID），超时重试沿用同一个键，用户修改了请求就换新键。
- 匿名调用共用一个作用域，键必须随机得猜不到；有登录态时作用域自带主体，别人的键回放不到你的结果。
- 幂等记录连同响应一起保存 `TimeToLive`，容量大约是「每秒带键的调用数 × 平均响应大小 × 保留秒数」：每秒 100 个带键的下单、响应 1 KB、保留 24 小时，就是 8 GB 左右。响应大或调用多时缩短 `TimeToLive`，只在需要的入口（下单、付款）要求客户端带键。
- `InProgressTimeToLive` 要大于处理器的正常耗时，否则长调用还没结束标记就过期，重试会再执行一次。

### 多实例部署与监控

- 多实例部署必须装配 `Caching.Redis` 或 `Caching.Remote`，内存实现的锁与幂等只在本进程有效。
- 锁与幂等记录和普通缓存在同一个 Redis 里，内存满时可能被淘汰，见[缓存读写](/caching/basics#容量与过期)。
- 盯住 `LockKeeper` 的 Warning（失锁、续约失败、本地到期）：频繁出现说明存活时间相对工作太短，或存储不稳定。
- `CACHING_CONFLICT_002` 多说明客户端重试过于激进，`CACHING_CONFLICT_003` 多说明客户端在复用幂等键。

## 扩展与二次开发

- **自己实现 `IDistributedLock`**：派生抽象类 `LockHandle`（受保护构造收资源与令牌），实现 `ReleaseCoreAsync` 与 `ExtendCoreAsync`。基类保证释放只调用一次，等待、自动续期与失锁通知由带 `LockOptions` 的扩展方法提供，不用另外实现：

  ```csharp
  using XiHan.Framework.Caching.Abstractions.Locking;
  using XiHan.Framework.Caching.Abstractions.Stores;
  using XiHan.Framework.Primitives;

  // 应用自己的租约表：插入、按令牌删除、按令牌延长，都要求原子
  public interface ILeaseTable
  {
      ValueTask<bool> TryInsertAsync(string resource, string token, TimeSpan timeToLive, CancellationToken cancellationToken);

      ValueTask<bool> TryDeleteAsync(string resource, string token, CancellationToken cancellationToken);

      ValueTask<bool> TryExtendAsync(string resource, string token, TimeSpan timeToLive, CancellationToken cancellationToken);
  }

  public sealed class LeaseTableLock(ILeaseTable table) : IDistributedLock
  {
      public async ValueTask<Maybe<LockHandle>> TryAcquireAsync(CacheKey resource, TimeSpan timeToLive, CancellationToken cancellationToken)
      {
          var token = Guid.NewGuid().ToString("N");
          return await table.TryInsertAsync(resource.Value, token, timeToLive, cancellationToken)
              ? Maybe.Some<LockHandle>(new Handle(table, resource, token))
              : Maybe.None<LockHandle>();
      }

      private sealed class Handle(ILeaseTable table, CacheKey resource, string token) : LockHandle(resource, token)
      {
          protected override ValueTask<bool> ReleaseCoreAsync(CancellationToken cancellationToken)
              => table.TryDeleteAsync(Resource.Value, Token, cancellationToken);

          protected override ValueTask<bool> ExtendCoreAsync(TimeSpan timeToLive, CancellationToken cancellationToken)
              => table.TryExtendAsync(Resource.Value, Token, timeToLive, cancellationToken);
      }
  }
  ```

  在 `AddXiHan` 之前把它登记成 `IDistributedLock` 单例，Provider 的 `TryAddSingleton` 就不会覆盖它。
- **在存储原语上搭别的协调机制**：`ICacheStore` 的 `TryAddAsync`、`TryRemoveAsync`、`TryRefreshAsync` 都是原子的，可以从容器按接口取 `ICacheStore` 直接用，例子见 [Caching.Abstractions](/packages/caching-abstractions#使用示例)。
- **判断本次是否是回放**：回放时 Idempotency 之后的阶段不执行。排在它之前的中间件在 `await nextStep(context)` 返回后用 `IdempotencyMiddleware.WasReplayed(context)` 区分首次执行与回放，例如只给首次执行记审计、打不同的日志。中间件的登记方式见[执行管道](/startup/pipeline)。

## 常见问题

### 锁的存活时间设多长

大于工作的最长耗时，再留一些余量。估不准时给一个较短的存活时间（如 30 秒）加 `RenewInterval = ttl / 3` 自动续期：进程崩溃后锁最多 30 秒就让出，正常运行时一直续着。

### 拿锁时传字符串编译不过

`TryAcquireAsync` 的资源参数是 `CacheKey`，只有显式转换，写成 `new CacheKey("reports:daily")`。

### 重试拿到 CACHING_CONFLICT_002

第一次调用还在处理中（或刚好处理完、记录还没写回）。客户端隔一会儿用同一个键再试，处理完之后就会拿到回放的结果。处理器崩溃没能清理时，最长要等 `InProgressTimeToLive`。

### 修正了请求再提交，拿回的还是上次的错误

失败的结果同样被记录与回放。客户端改了请求就要换一个新的幂等键。

### 单实例开发时锁和幂等能用吗

能。Standard 组合包里的内存实现同时提供 `caching.distributed`，锁在单进程内照样互斥、幂等照样去重，部署到多实例前再换成 Redis。

## 延伸阅读

- 概念：[分布式锁](/concepts/distributed-lock)；维基百科：[幂等](https://zh.wikipedia.org/wiki/冪等)
- 本章：[缓存读写](/caching/basics)、[分区限流](/caching/rate-limiting)、[两级缓存与键管理](/caching/hybrid)
- Idempotency 阶段在管道里的位置：[执行管道](/startup/pipeline)；Baggage 的传递：[调用上下文](/startup/invocation-context)
- 包参考：[Caching.Abstractions](/packages/caching-abstractions)、[Caching.InMemory](/packages/caching-inmemory)、[Caching.Redis](/packages/caching-redis)
- Baggage 的概念：[OpenTelemetry Baggage](https://opentelemetry.io/docs/concepts/signals/baggage/)
- Redis 的 `SET NX PX` 语义：[SET](https://redis.io/docs/latest/commands/set/)
