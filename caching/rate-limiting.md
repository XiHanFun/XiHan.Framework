来源：https://framework.docs.xihanfun.com/caching/rate-limiting

# 分区限流

这一页讲按调用方、来源地址或租户计配额的限流：规则怎样配置、调用怎样分到分区、在管道里的哪两处判定，以及配了 Redis 后多个实例怎样共用一份额度。读完你能给登录接口按来源地址限频、给开放接口按调用方配额，并在应用代码里按数据库里的额度自己限流。前置知识是[弹性与限流](/common/resilience)（内核按操作的限流）与[缓存读写](/caching/basics)（`caching.distributed` 能力）。

## 为什么需要

内核的 `ResilienceMiddleware` 按操作 ID 限流，每个操作一份额度、不区分调用方，而且每个实例各算各的。它防的是本实例过载：一个调用方刷爆了某个操作，所有调用方一起被拒。

配额要的是另一件事：每个调用方各有一份额度，一个调用方用超了只拒它自己；部署了多个实例时，额度在实例之间共享，不会因为副本数翻倍而翻倍。这需要一个所有实例可见、能原子地读改写的计数存储，所以它放在缓存子系统里，由被选中提供 `caching.distributed` 的 Provider 提供：
- 内存实现单实例下正确。
- Redis 实现多实例共用一份额度。
- 远程 Provider 不提供，配置了规则时启动即失败，不会悄悄不限流。

两者可以同时用：内核的限流兜住本实例的总量，分区限流管住每个调用方。

## 额度与算法

一条规则给每个分区一份额度 `RateLimit`：

| 成员 | 含义 | 取值 |
| --- | --- | --- |
| `PermitLimit` | 每个周期补充的许可数 | 至少 1 |
| `Period` | 周期 | 1 毫秒到 24 小时 |
| `Burst` | 最多攒下的许可数，即一次突发的上限 | 1 到 `PermitLimit`，缺省等于 `PermitLimit` |

算法是 GCRA，效果等同于令牌桶：桶的容量是 `Burst`，每过补充间隔 `Period / PermitLimit` 补一个许可。

- 一个分区从空开始，能连续取 `Burst` 个，之后每过一个间隔补一个。
- 以 `PermitLimit = 10`、`Period = 60 秒` 为例：先能连续调用 10 次，之后每 6 秒补 1 次。
- `Burst` 设小一些可以把突发摊平：`Burst = 2` 时连续最多 2 次，之后同样每 6 秒 1 次。

每个分区只记一个时刻，用完补满就可以删掉，所以分区再多，占用的也只是活跃的那些。

## 配置规则

规则写在 `XiHan:Caching:RateLimiting:Rules:<规则名>`。规则名以小写字母开头，由小写字母、数字与单个连字符组成：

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

| 键 | 含义 | 缺省 |
| --- | --- | --- |
| `PartitionBy` | 分区维度的数组，见下表 | 空：这条规则下的调用共用一个分区 |
| `Operations` | 只作用于这些操作 ID | 全部操作 |
| `Protocols` | 只作用于从这些协议进来的调用 | `http`、`grpc`、`mcp` |
| `PermitLimit`、`PeriodSeconds` | 额度，必填 | |
| `Burst` | 额度 | 等于 `PermitLimit` |

| 维度 | 值 |
| --- | --- |
| `operation` | 操作 ID：同一个调用方的不同操作各算各的 |
| `address` | 来源地址：IPv4 取整个地址；IPv6 取前 64 位，因为一个客户端通常拿到整个 /64，按单个地址分区挡不住它 |
| `tenant` | 租户 ID |
| `principal` | 已认证主体的认证方案与 ID：同一个 ID 在两种认证方案下是两个分区 |

未知的键与非法值在构建应用时抛出 `ArgumentException`，消息里带出错的配置路径。比如把 `PartitionBy` 写成 `PartitonBy` 会报错：要是悄悄忽略它，这条规则就成了全部调用共用一个分区。

规则只作用于带操作描述、来源协议在 `Protocols` 里的调用。进程内的调用、命令行、作业、工作流与消息派发不在缺省的协议里，不受限。某个维度在这次调用里没有值时，规则不作用于这次调用：
- 按 `principal` 的规则不管匿名调用。
- 按 `tenant` 的规则不管没有租户的调用。

要限制匿名调用方，另配一条按 `address` 的规则。

## 在管道里的位置

规则按需要的信息分两处判定，配置了规则时缓存 Provider 才登记对应的中间件：

| 规则 | 中间件 | 位置 | 为什么在这里 |
| --- | --- | --- | --- |
| 只用 `operation`、`address`，或没有维度 | `RateLimitMiddleware` | Resilience 阶段末尾 | 还没认证：对认证本身的洪泛（随机令牌、猜口令）在这里就挡住 |
| 用到 `tenant` 或 `principal` | `IdentityRateLimitMiddleware` | Authorize 阶段开头 | 主体与租户都已解析可信，授权还没开始：被限流的调用不再查权限 |

同一位置的规则按名字的序数次序逐条各取 1 个许可，遇到第一条不放行的就结束调用。前面的规则已经取走的许可不退还。

不放行的结果与内核按操作的限流相同：`KERNEL_UNAVAILABLE_002`，`details` 带 `id` 与 `retryAfter`（秒）；HTTP 返回 429 并带 `Retry-After`。内核的熔断器不把它算作下游失败：一个调用方用超了额度，熔断器不会因此打开、连累别的调用方。

```json
{
  "type": "urn:xihan:error:KERNEL_UNAVAILABLE_002",
  "title": "UNAVAILABLE",
  "status": 429,
  "detail": "Operation 'identity.sign-in' is rate limited; retry after 6 seconds.",
  "code": "KERNEL_UNAVAILABLE_002",
  "details": { "id": "identity.sign-in", "retryAfter": 6 }
}
```

## 多实例共享

不配 Redis 时是内存实现 `InMemoryRateLimitStore`：
- 按宿主的 `TimeProvider` 计时。
- 分区数上限是 `XiHan:Caching:InMemory:RateLimitPartitions`（默认 100000），满时淘汰最久没有取过许可的分区，被淘汰的分区重新从满额开始。
- 正在被限流的分区也算在用，不会因为调用方换着分区刷而被挤掉。
- 多实例部署时各实例各算各的。

装配了 `Caching.Redis` 时是 `RedisRateLimitStore`：
- 一次 Lua 脚本原子完成判定与写回，所有实例共用一份额度。
- 时间取 Redis 服务端的 `TIME`，各实例的时钟偏差不影响判定。
- 键是 Redis 的键前缀加分区键 `ratelimit:<规则名>:<散列>`，存活时间到额度补满为止。缓存管理能列出、查看、删除这些键，删掉即让这个分区重新从满额开始。

存储不可达时调用失败（`CACHING_UNAVAILABLE_001`），既不放行也不降级，与锁和幂等的处理一样。

## 在代码里限流

额度存在数据库里、按凭证配置时（开放接口的应用额度、套餐的调用量），不经配置，直接用规则与存储：

```csharp
using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace Shop.Throttling;

public sealed class CredentialQuotaMiddleware(IRateLimitStore store, ICredentialQuotas quotas) : IPipelineMiddleware
{
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        // 额度按凭证从数据库读（应用自己缓存）；没有登记额度的凭证不限
        if (context.FindOperation().TryGetValue(out var operation)
            && await quotas.FindAsync(context, context.CancellationToken) is { } quota)
        {
            var rule = new RateLimitRule("credential", new RateLimit(quota.PermitLimit, quota.Period))
            {
                PartitionBy = RateLimitDimensions.Principal,
            };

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

`RateLimitRule.PartitionFor(context)` 按规则求出这次调用的分区，规则不作用时无值。`IRateLimitStore.AcquireAsync` 原子地取许可。`RateLimitDecision.ToError(id)` 给出与配置的规则相同的错误，HTTP 一样是 429 与 `Retry-After`。这类中间件用到主体，登记在 Authorize 阶段：

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .ConfigurePipeline(pipeline => pipeline.UseAt<CredentialQuotaMiddleware>(PipelineStage.Authorize)));
```

## 常见问题

### 和内核的按操作限流有什么区别

内核的限流是本实例的过载保护：每个操作一份固定窗口的额度，不区分调用方，可以排队。分区限流是按调用方的配额：每个分区一份 GCRA 额度，配了 Redis 时跨实例共享，不排队，用超即拒。两者的拒绝是同一个错误码，客户端不用区分。

### 一个调用落在好几条规则里

逐条取许可，全部放行才执行。被后面的规则拒绝时，前面规则取走的许可不退还：GCRA 的退还要再改一次状态，并发下与别的调用交错，退回的未必是自己取的那份。

## 相关包与下一步

- 包参考：[Caching.Abstractions](/packages/caching-abstractions#限流)、[Caching.InMemory](/packages/caching-inmemory)、[Caching.Redis](/packages/caching-redis)
- 规范：RFC-0006《缓存、分布式锁、幂等与限流》的「限流」一节，RFC-0004《管道阶段与排序》的「Resilience 阶段」
- 下一步：[两级缓存与键管理](/caching/hybrid)
