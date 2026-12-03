来源：https://framework.docs.xihanfun.com/caching/rate-limiting

# 分区限流

这一页讲按调用方、来源地址、租户或操作计配额的分区限流：额度与 GCRA 算法、规则怎样配置、调用怎样分到分区、在管道里的哪两处判定、配了 Redis 后多个实例怎样共用一份额度，以及怎样在代码里按数据库里的额度自己限流；读完你能给登录接口按来源地址限频、给开放接口按调用方配额。

## 概念

限流的一般算法（令牌桶、漏桶、固定窗口、滑动窗口）见维基百科的 [Token bucket](https://en.wikipedia.org/wiki/Token_bucket)与 [Generic cell rate algorithm](https://en.wikipedia.org/wiki/Generic_cell_rate_algorithm)。框架里有两种限流，防的是不同的事：

| | 内核按操作限流 | 分区限流（本页） |
| --- | --- | --- |
| 防什么 | 本实例过载 | 单个调用方用超配额 |
| 额度单位 | 每个操作一份 | 每个分区一份：分区由来源地址、租户、主体、操作组合而成 |
| 多实例 | 各实例各算各的 | 配了 Redis 时所有实例共用一份 |
| 算法 | 固定窗口，可排队 | GCRA，不排队，用超即拒 |
| 由谁提供 | 内核 `ResilienceMiddleware`（[弹性与限流](/common/resilience)） | 被选中提供 `caching.distributed` 的 Provider |
| 拒绝的错误码 | `KERNEL_UNAVAILABLE_002` | `KERNEL_UNAVAILABLE_002`（同一个） |

两者可以同时用：内核的限流兜住本实例的总量，分区限流管住每个调用方。一个调用方刷爆了某个操作时，内核的限流会让所有调用方一起被拒，分区限流只拒它自己。

分区限流需要一个所有实例可见、能原子地读改写的计数存储，所以放在缓存子系统里，以可选契约 `IRateLimitStore` 由 Provider 提供：

- 内存实现 `InMemoryRateLimitStore`：单实例下正确。
- Redis 实现 `RedisRateLimitStore`：多实例共用一份额度。
- 远程 Provider 不提供；配置了规则时装配即失败，不会悄悄不限流。

### 额度与算法

一条规则给每个分区一份额度 `RateLimit`：

| 成员 | 含义 | 取值 |
| --- | --- | --- |
| `PermitLimit` | 每个周期补充的许可数 | 至少 1 |
| `Period` | 周期 | 1 毫秒到 24 小时（`RateLimit.MinPeriod`、`MaxPeriod`） |
| `Burst` | 最多攒下的许可数，即一次突发的上限 | 1 到 `PermitLimit`，默认等于 `PermitLimit` |
| `IntervalMicroseconds` | 补一个许可的间隔 T = `Period / PermitLimit`，按微秒取整 | 至少 1 微秒，否则构造抛 `ArgumentOutOfRangeException` |

算法是 GCRA（通用信元速率算法），效果等同于容量为 `Burst`、每过间隔 T 补一个许可的令牌桶。每个分区只记一个理论到达时刻 TAT：

- 一次取 n 个许可时，从 `max(TAT, 现在)` 起往后推 n × T，推到的时刻离现在不超过容量 T × `Burst` 就放行，TAT 记为推到的时刻；否则拒绝，TAT 不变。
- 一个分区从没有记录开始，能连续取 `Burst` 个，之后每过 T 补一个。
- 以 `PermitLimit = 10`、`Period = 60 秒` 为例：先能连续调用 10 次，之后每 6 秒补 1 次。`Burst = 2` 时连续最多 2 次，同样每 6 秒 1 次，突发被摊平。

> 图：GCRA 每个分区只记一个理论到达时刻 TAT：一次取许可把它推后一个间隔 T，推后的结果离现在超过容量 T × Burst 就拒绝；图中 PermitLimit = 10、Period = 60 秒、Burst = 2

每个分区只记一个时刻，额度补满后就可以删掉，所以分区再多，占用的也只是活跃的那些。

### 分区维度

规则的 `PartitionBy` 决定一次调用落在哪个分区，可以组合：

| 维度 | 值 |
| --- | --- |
| `operation` | 操作 ID：同一个调用方的不同操作各算各的 |
| `address` | 来源地址：IPv4（含映射到 IPv6 的 IPv4）取整个地址；IPv6 取前 64 位，因为一个客户端通常拿到整个 /64，按单个地址分区挡不住它 |
| `tenant` | 租户 ID |
| `principal` | 已认证主体的认证方案与 ID：同一个 ID 在两种认证方案下是两个分区 |
| 不写 | 这条规则下的全部调用共用一个分区 |

分区键是 `ratelimit:<规则名>:<散列>`：各维度的值按固定次序带长度写成规范串，再取 SHA-256、写成不带填充的 base64url，所以主体 ID 再长、含什么字符都不会越过缓存键的文法与长度。

某个维度在这次调用里没有值时，规则不作用于这次调用：按 `principal` 的规则不管匿名调用，按 `tenant` 的规则不管没有租户的调用，按 `address` 的规则不管没有来源地址的调用。要限制匿名调用方，另配一条按 `address` 的规则。

## 快速开始

用仓库的示例应用 `framework/samples/SimpleApp` 试一条规则：每个用户每分钟最多下 5 单。不用写代码，在 `appsettings.json` 的 `XiHan` 节下加：

```json
{
  "XiHan": {
    "Caching": {
      "RateLimiting": {
        "Rules": {
          "orders-per-user": {
            "PartitionBy": ["principal"],
            "Operations": ["orders.create"],
            "PermitLimit": 5,
            "PeriodSeconds": 60
          }
        }
      }
    }
  }
}
```

启动后用同一个用户连续下 6 单：

```bash
for i in 1 2 3 4 5 6; do
  curl -s -o /dev/null -w "%{http_code}\n" -X POST http://localhost:5000/orders \
    -H "Authorization: ApiKey dev-alice-key" \
    -H "Content-Type: application/json" \
    -d '{"name":"Keyboard","amount":2}'
done
```

前 5 次是 201，第 6 次是 429，响应头带 `Retry-After: 12`（每 12 秒补 1 个许可）。换成 `dev-bob-key` 马上又能下单：每个用户各有一份额度。Standard 组合里的内存实现已经提供限流存储，不用另装包；多实例部署装上 `Caching.Redis` 后，这 5 单是所有实例合计的。

## 详细用法

### 配置规则

规则写在 `XiHan:Caching:RateLimiting:Rules:<规则名>`，由被选中提供 `caching.distributed` 的 Provider 在装配时用 `RateLimitingOptions.FromConfiguration` 读取：

| 键 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `PartitionBy` | 字符串数组 | 空 | 分区维度：`operation`、`address`、`tenant`、`principal`，不能重复；空即这条规则下的调用共用一个分区 |
| `Operations` | 字符串数组 | 全部操作 | 只作用于这些操作 ID；给了就不能是空数组 |
| `Protocols` | 字符串数组 | `http`、`grpc`、`mcp` | 只作用于从这些协议进来的调用 |
| `PermitLimit` | 整数 | 必填 | 每个周期补充的许可数，至少 1 |
| `PeriodSeconds` | 数字 | 必填 | 周期，1 毫秒到 24 小时 |
| `Burst` | 整数 | 等于 `PermitLimit` | 最多攒下的许可数，1 到 `PermitLimit` |

- 规则名以小写字母开头，由小写字母、数字与单个连字符组成，不以连字符结尾，最多 64 个字符（`RateLimitRule.MaxNameLength`）。
- 未知的键、写成单个字符串的数组与非法值都在构建应用时抛 `ArgumentException`，消息里带出错的配置路径。比如把 `PartitionBy` 写成 `PartitonBy` 会报错：要是悄悄忽略它，这条规则就成了全部调用共用一个分区。
- `XiHan:Caching:RateLimiting` 下除了 `Rules` 不能有别的键。

规则只作用于带操作描述、来源协议在 `Protocols` 里的调用。进程内的调用、命令行（`cli`）、作业（`job`）、工作流（`workflow`）与消息派发（`messaging`）不在默认的协议里，不受限；要限制它们，在 `Protocols` 里显式写上。

一个保护登录、再按用户配额的完整例子：

```json
{
  "XiHan": {
    "Caching": {
      "RateLimiting": {
        "Rules": {
          "sign-in": {
            "PartitionBy": ["address"],
            "Operations": ["identity.sign-in"],
            "PermitLimit": 10,
            "PeriodSeconds": 60
          },
          "per-user": {
            "PartitionBy": ["principal"],
            "PermitLimit": 100,
            "PeriodSeconds": 1,
            "Burst": 20
          }
        }
      }
    }
  }
}
```

`identity.sign-in` 是示意的操作 ID，换成应用自己的登录操作。

### 在管道里的位置

规则按需要的信息分两处判定，`AddRateLimiting` 只在有对应规则时才登记中间件，没有规则就不进管道：

| 规则 | 中间件 | 位置 | 为什么在这里 |
| --- | --- | --- | --- |
| 只用 `operation`、`address`，或没有维度 | `RateLimitMiddleware` | Resilience 阶段末尾 | 还没认证：对认证本身的洪泛（随机令牌、猜口令）在这里就挡住 |
| 用到 `tenant` 或 `principal` | `IdentityRateLimitMiddleware` | Authorize 阶段开头 | 主体与租户都已解析可信，授权还没开始：被限流的调用不再查权限 |

> 图：分区限流在管道里判定两处：不用身份的规则在 Resilience 阶段末尾、认证之前，用到租户或主体的规则在 Authorize 阶段开头、授权之前

同一位置的规则按名字的序数次序逐条各取 1 个许可，遇到第一条不放行的就结束调用。前面的规则已经取走的许可不退还：GCRA 的退还要再改一次状态，并发下与别的调用交错，退回的未必是自己取的那份。

### 被拒绝时的响应

不放行的结果与内核按操作的限流相同：`KERNEL_UNAVAILABLE_002`（消息键 `kernel.resilience.rate_limited`），`details` 带 `id`（操作 ID）与 `retryAfter`（秒，向上取整，至少 1）；HTTP 返回 429 并带 `Retry-After` 头。内核的熔断器不把它算作下游失败：一个调用方用超了额度，熔断器不会因此打开、连累别的调用方。

```json
{
  "type": "urn:xihan:error:KERNEL_UNAVAILABLE_002",
  "title": "UNAVAILABLE",
  "status": 429,
  "detail": "Operation 'orders.create' is rate limited; retry after 12 seconds.",
  "instance": "/orders",
  "code": "KERNEL_UNAVAILABLE_002",
  "traceId": "…",
  "details": { "id": "orders.create", "retryAfter": 12 }
}
```

`detail` 按调用方的语言翻译。Problem Details 的整体格式见[结果与错误处理](/web/errors)。

### 多实例共享

> 图：内存实现每个实例各记一份分区状态，副本数翻倍额度也翻倍；Redis 实现在服务端一次脚本完成判定，所有实例共用一份额度

不配 Redis 时是内存实现 `InMemoryRateLimitStore`：

- 按宿主的 `TimeProvider` 计时，判定在一把锁内完成。
- 分区数上限是 `XiHan:Caching:InMemory:RateLimitPartitions`（默认 100000），满时淘汰最久没有取过许可的分区，被淘汰的分区重新从满额开始。不放行也算一次使用，正在被限流的分区不会因为调用方换着分区刷而被挤掉。
- 多实例部署时各实例各算各的：副本数翻倍，调用方实际拿到的额度也翻倍。

装配了 `Caching.Redis` 时是 `RedisRateLimitStore`：

- 一次 Lua 脚本原子完成判定与写回，所有实例共用一份额度。
- 时间取 Redis 服务端的 `TIME`，各实例的时钟偏差不影响判定。脚本里先读 `TIME` 再写，要求 Redis 按效果复制脚本（Redis 5 起的默认，Redis 7 起总是）。
- 键是 Redis 的键前缀加分区键 `ratelimit:<规则名>:<散列>`，存活时间到额度补满为止。缓存管理能列出、查看、删除这些键，删掉即让这个分区重新从满额开始。

存储不可达时调用失败（`CACHING_UNAVAILABLE_001`），既不放行也不降级，与锁和幂等的处理一样。

### 在代码里限流

额度存在数据库里、按凭证配置时（开放接口的应用额度、套餐的调用量），不经配置，直接用规则与存储。存储 `IRateLimitStore` 与 `RateLimitingOptions` 总是登记在容器里，即使没有配置任何规则：

```csharp
using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace Shop.Throttling;

public sealed record CredentialQuota(int PermitLimit, TimeSpan Period);

// 应用自己的额度查询：按凭证读数据库并自己缓存；没有登记额度的凭证返回 null
public interface ICredentialQuotas
{
    ValueTask<CredentialQuota?> FindAsync(InvocationContext context, CancellationToken cancellationToken);
}

public sealed class CredentialQuotaMiddleware(IRateLimitStore store, ICredentialQuotas quotas) : IPipelineMiddleware
{
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        if (context.FindOperation().TryGetValue(out var operation)
            && await quotas.FindAsync(context, context.CancellationToken) is { } quota)
        {
            var rule = new RateLimitRule("credential", new RateLimit(quota.PermitLimit, quota.Period))
            {
                PartitionBy = RateLimitDimensions.Principal,
            };

            // 匿名调用没有主体，规则不作用
            if (rule.PartitionFor(context).TryGetValue(out var partition))
            {
                var decision = await store.AcquireAsync(partition, rule.Limit, 1, context.CancellationToken);
                if (!decision.IsAllowed)
                {
                    context.SetOutcome(decision.ToError(operation.Id));
                    return;
                }
            }
        }

        await nextStep(context);
    }
}
```

这类中间件用到主体，登记在 Authorize 阶段（中间件以单例解析，`ICredentialQuotas` 也要能以单例取到）：

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .ConfigurePipeline(pipeline => pipeline.UseAt<CredentialQuotaMiddleware>(PipelineStage.Authorize)));
```

| 成员 | 说明 |
| --- | --- |
| `RateLimitRule(name, limit)` | 规则；`PartitionBy`、`Operations`（`null` 为全部）、`Protocols`（默认 `RateLimitRule.DefaultProtocols`）可设 |
| `RateLimitRule.PartitionFor(context)` | 这次调用落在哪个分区；规则不作用时无值 |
| `RateLimitRule.UsesIdentity` | 是否用到租户或主体，决定由哪个中间件判定 |
| `IRateLimitStore.AcquireAsync(partition, limit, permits, ct)` | 在一个分区上原子地取 `permits` 个许可；`permits` 不在 1 到 `Burst` 之间抛 `ArgumentOutOfRangeException` |
| `RateLimitDecision` | `IsAllowed`、`Remaining`（之后还能立刻取的许可数）、`RetryAfter`（放行时为零）、`ResetAfter`（多久后补满） |
| `RateLimitDecision.ToError(id)` | 与配置的规则相同的错误，HTTP 一样是 429 与 `Retry-After`；判定是放行时抛 `InvalidOperationException` |

## 进阶与大型项目

### 规则设计

- **先挡匿名，再管身份**：登录、注册、找回密码这类匿名入口配按 `address` 的规则，在认证之前就挡住洪泛；已登录的调用配按 `principal` 或 `tenant` 的规则。
- **按操作收窄**：贵的操作（导出、报表、AI 调用）单独一条带 `Operations` 的规则，额度比通用规则紧；不要只靠一条覆盖全部操作的宽规则。
- **用 `Burst` 控制突发**：页面一次加载要并发好几个请求时，`Burst` 至少覆盖这几个；要严格匀速时把 `Burst` 设小。
- **规则名决定判定次序**：同一位置的规则按名字的序数次序取许可，且已取的不退还。把最便宜、最可能拒绝的规则排在前面（如 `a-burst` 在 `b-daily` 之前），被前一条拒绝的调用就不会白白消耗后一条的额度。
- **地址维度的局限**：同一个出口网关或 NAT 后面的大量用户共用一个地址，按 `address` 的额度要放宽，或者只用在匿名入口上。HTTP 的来源地址取连接上的对端地址，经反向代理时在 `UseXiHan()` 之前调用 ASP.NET Core 的 `UseForwardedHeaders()`（[配置 ASP.NET Core 以使用代理服务器和负载均衡器](https://learn.microsoft.com/zh-cn/aspnet/core/host-and-deploy/proxy-load-balancer)），否则所有调用都是代理的地址。

### 容量与性能

- 内存实现的分区表与缓存条目分开，上限 `RateLimitPartitions`；按地址分区时海量的随机地址会把表挤满，最久没用的分区被淘汰后重新从满额开始。
- Redis 实现每次判定是一次脚本往返，键在额度补满后自动过期；分区数只受 Redis 内存限制。限流键和缓存、锁在同一个 Redis 里，内存满时被淘汰的限流键等于给那个分区补满了额度。

### 监控

- 被拒绝的调用以 `KERNEL_UNAVAILABLE_002` 结束，内核的调用指标 `xihan.invocations` 按结果与操作打标签，可以按操作统计限流次数（[日志与可观测性](/common/observability)）。
- 用 Redis 时，键管理按前缀 `ratelimit:<规则名>:` 能列出某条规则当前活跃的分区，删除一个分区键即给它补满额度，见[两级缓存与键管理](/caching/hybrid#键管理)。

## 扩展与二次开发

- **自己的限流存储**：实现 `IRateLimitStore.AcquireAsync`，在一个分区上原子地执行 GCRA。进程内的实现可以直接调 `RateLimit.Acquire(theoreticalArrival, now, permits, out next)` 得到判定，跨进程的实现在存储里执行同一个公式。写好后派生 `Caching.Conformance` 的 `RateLimitStoreConformance`（覆写 `CreateStore()`，可放宽 `ReplenishGrace`）跑一致性用例，再在 Provider 特性的 `Configure` 里调 `context.AddRateLimiting(sp => …)` 登记，见 [Caching.Abstractions](/packages/caching-abstractions#写一个缓存-provider)。
- **按数据库里的额度限流**：用[在代码里限流](#在代码里限流)的写法，规则在每次调用时构造，存储与分区键的规则不变。

## 常见问题

### 配了规则却没有生效

逐项看：规则的 `Operations` 是否写对了操作 ID；调用是否从 `Protocols` 里的协议进来（进程内调用、命令行、作业默认不受限）；按 `principal` 的规则是否遇上了匿名调用；按 `address` 的规则是否拿得到来源地址。

### 和内核的按操作限流有什么区别

内核的限流是本实例的过载保护：每个操作一份固定窗口的额度，不区分调用方，可以排队。分区限流是按调用方的配额：每个分区一份 GCRA 额度，配了 Redis 时跨实例共享，不排队，用超即拒。两者的拒绝是同一个错误码，客户端不用区分。

### 一个调用落在好几条规则里

逐条取许可，全部放行才执行。被后面的规则拒绝时，前面规则取走的许可不退还。

### 用远程 Provider 时启动就失败

远程 Provider 的操作集里没有限流操作，不提供 `IRateLimitStore`。配置了 `XiHan:Caching:RateLimiting:Rules` 时装配抛 `ArgumentException`：去掉规则，或者换成有限流存储的 Provider（内存、Redis）。

### 多实例部署后额度好像变大了

只用内存实现时每个实例各算各的，调用方的请求被负载均衡打散到几个实例，实际额度是规则的几倍。装配 `Caching.Redis` 后所有实例共用一份。

## 延伸阅读

- 本章：[缓存读写](/caching/basics)、[分布式锁与幂等](/caching/locks)、[两级缓存与键管理](/caching/hybrid)
- 内核按操作的限流与熔断：[弹性与限流](/common/resilience)；中间件的阶段与登记：[执行管道](/startup/pipeline)
- 包参考：[Caching.Abstractions](/packages/caching-abstractions#限流)、[Caching.InMemory](/packages/caching-inmemory)、[Caching.Redis](/packages/caching-redis)
- 维基百科：[Token bucket](https://en.wikipedia.org/wiki/Token_bucket)、[Generic cell rate algorithm](https://en.wikipedia.org/wiki/Generic_cell_rate_algorithm)
- HTTP 429 与 `Retry-After`：[429 Too Many Requests](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Status/429)、[Retry-After](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Headers/Retry-After)、[RFC 6585](https://www.rfc-editor.org/rfc/rfc6585)
