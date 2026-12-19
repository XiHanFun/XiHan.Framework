来源：https://framework.docs.xihanfun.com/common/resilience

# 弹性与限流

这一章讲 Resilience 阶段的四件事：截止时间、熔断、固定窗口限流与并发上限，以及怎样按操作配置它们、它们与[分区限流](/caching/rate-limiting)有什么不同。读完你能给一个昂贵的操作限制并发与频率、给不稳定的下游加熔断，分得清 504 与 408 各代表什么，并知道多实例部署时这些上限怎么算。前置知识是[执行管道](/startup/pipeline)与[结果与错误处理](/web/errors)。

## 为什么需要

一个操作调用慢了、下游挂了、流量突然翻倍，如果不加任何限制，线程与连接会被耗尽，一个坏操作拖垮整个进程。调用方等不到回应就重试，雪崩随之而来。解决这些问题的手段是成熟的：

| 手段 | 防什么 | 框架里的实现 |
| --- | --- | --- |
| 截止时间 | 调用方早已放弃，服务端还在白干 | `DeadlineMiddleware`，按调用上下文的绝对截止时间取消下游 |
| 熔断 | 下游已经坏了，还不停地打过去 | `ResilienceMiddleware` 里每个操作一台三态熔断器，见[熔断器模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/circuit-breaker) |
| 限流 | 某个操作被调用得太频繁，压垮本实例 | `ResilienceMiddleware` 里每个操作一个固定窗口限流器，见[速率限制模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/rate-limiting-pattern) |
| 并发上限 | 昂贵的操作同时跑太多，占满连接与内存 | `ResilienceMiddleware` 里每个操作一个并发限制器 |

难点在于把它们放在正确的位置，并且在每种协议入口上行为一致。框架把它们放进内核管道的 Resilience 阶段：在认证之前，被拒绝的调用不会消耗认证、授权与处理器的资源；在 Observe 之内，拒绝与超时照样有 Span、指标与审计。拒绝都以 `UNAVAILABLE` 种类的结果返回，带 `retryAfter` 提示；配置写在 `XiHan:Kernel:Resilience`，不改代码。

> 图：Resilience 阶段里先截止时间、再按操作的熔断、限流与并发，分区限流排在阶段末尾和 Authorize 开头；任一拒绝都不进入后续阶段

框架不提供网关与流量治理模块：反向代理与 API 网关交给 YARP、Nginx 等专门的组件；HTTP 层面的连接数、请求体大小仍用 ASP.NET Core 与网关自身的设置。

### 与分区限流的区别

内核的限流防的是本实例过载，[分区限流](/caching/rate-limiting)防的是单个调用方用超配额。两者可以同时用：

| | 内核按操作限流（本页） | 分区限流 |
| --- | --- | --- |
| 额度单位 | 每个操作一份，不区分调用方 | 每个分区一份：来源地址、租户、主体、操作的组合 |
| 多实例 | 各实例各算各的 | 配了 Redis 时所有实例共用一份 |
| 算法 | 固定窗口，可排队 | GCRA，不排队，用超即拒 |
| 管道位置 | Resilience 阶段开头 | Resilience 阶段末尾（操作、地址维度）与 Authorize 阶段开头（租户、主体维度） |
| 由谁提供 | 内核，始终可用 | 缓存子系统，配置了规则才生效 |
| 拒绝 | `KERNEL_UNAVAILABLE_002`、HTTP 429 | 同一个错误码与状态码 |

一个调用方刷爆了某个操作时，内核的限流会让所有调用方一起被拒，分区限流只拒它自己。所以面向外部的接口用分区限流管住每个调用方，再用内核的限流兜住本实例的总量。分区限流挡下的调用不计入内核熔断器的失败。

## 快速开始

我们给[操作契约](/web/operations)里的 `orders.create` 加限制：每 60 秒最多 2 次、同时只执行 1 个，其他操作每秒最多 1000 次。不改代码，只写配置：

```json
{
  "XiHan": {
    "Kernel": {
      "Resilience": {
        "PermitLimit": 1000,
        "WindowSeconds": 1,
        "Operations": {
          "orders.create": { "PermitLimit": 2, "WindowSeconds": 60, "ConcurrencyLimit": 1 }
        }
      }
    }
  }
}
```

运行应用后连续下三次单：

```bash
for i in 1 2 3; do
  curl -s -o /dev/null -w "%{http_code}\n" -X POST localhost:5000/orders \
    -H "Content-Type: application/json" -d '{"name":"widget","amount":1}'
done
```

前两次 201，第三次 429，带 `Retry-After: 60`，响应体是 Problem Details：

```json
{
  "type": "urn:xihan:error:KERNEL_UNAVAILABLE_002",
  "title": "UNAVAILABLE",
  "status": 429,
  "detail": "Operation 'orders.create' is rate limited; retry after 60 seconds.",
  "instance": "/orders",
  "code": "KERNEL_UNAVAILABLE_002",
  "traceId": "5978653a746fa20f0dce9f4a2f954bac",
  "details": { "id": "orders.create", "retryAfter": 60 }
}
```

再给请求头加 `xihan-deadline`，值是一个已经过去的时刻（如 `2020-01-01T00:00:00Z`），响应变成 504、`code` 为 `KERNEL_TIMEOUT_001`：截止时间在进入下游之前就到了。

## 截止时间

调用上下文带一个绝对截止时间 `InvocationContext.Deadline`（UTC，基于 `TimeProvider`）。内核的 `DeadlineMiddleware` 位于 Resilience 阶段开头：

- 进入时已经过了截止时间，直接以 `KERNEL_TIMEOUT_001` 结束，不执行后续阶段。
- 没有截止时间，或截止时间远到定时器表示不了（约 49.7 天以后），原样透传，不创建定时器。
- 否则把剩余时间变成一个定时取消，与调用方的取消令牌链接，下游拿到的 `context.CancellationToken` 到点即取消。

| 结果 | 错误码 | HTTP | gRPC | 命令行退出码 |
| --- | --- | --- | --- | --- |
| 到达截止时间 | `KERNEL_TIMEOUT_001` | 504 | `DeadlineExceeded` | 7 |
| 截止时间到达之前调用方取消（连接断开等） | `KERNEL_CANCELLED_001` | 408 | `Cancelled` | 8 |

截止时间随调用传播：HTTP 用请求头 `xihan-deadline`，gRPC 用 `grpc-timeout`（没有 `xihan-deadline` 或它读不出时生效），命令行用 `--timeout <秒>`；下游调用的截止时间不晚于上游。

`xihan-deadline` 的值是带 `T`、秒与偏移的时刻，如 `2026-11-18T03:25:00Z` 或 `2026-11-18T11:25:00+08:00`，.NET 用 `DeadlineText.Format` 写出。其余写法（空格代替 `T`、没有偏移、没有秒、只有日期）读不出，读不出当作没有这个头、不报错，调用照常执行，只是没有截止时间；宿主只记一条不带原值的限频 Warning（类别 `XiHan.Framework.Kernel.Diagnostics.UnreadableDeadlineLog`，1 分钟最多一条），按 Warning 告警的监控据此发现发错写法的调用方。完整规则见 [ASP.NET Core 宿主](/web/hosting#请求如何变成调用上下文)。

操作与仓储只需要把 `context.CancellationToken` 传下去，不必自己计时；`context.RemainingTime(now)` 与 `context.IsExpired(now)` 可读剩余时间，比如剩余时间不够就不发起一次慢查询。

### 超时与取消的归因

截止时间到了一律报超时，调用方同时取消也一样。`DeadlineMiddleware` 只看令牌归因：截止令牌已触发即 `KERNEL_TIMEOUT_001`，截止令牌没有触发、调用方已取消才是 `KERNEL_CANCELLED_001`。下游抛出的取消，与下游接住取消、自己写下 `KERNEL_CANCELLED_001` 结果正常返回的，按同一规则归因。

不要在下游用 `context.IsExpired(now)` 区分超时与取消：定时器按系统节拍触发，可能早于时钟读数到达截止时间，几毫秒的差就会把超时判成取消；写下取消结果，交给 `DeadlineMiddleware` 归因。`DeadlineMiddleware` 自己也不看时钟：截止令牌还没触发时，即使时钟读数已过截止时间，调用方的取消仍是 `KERNEL_CANCELLED_001`。换来的是归因只有令牌一个来源，在注入的 `TimeProvider` 下可以确定地复现。

::: warning 按超时处理重试
按状态码或错误码决定重试的调用方要把 504 / `KERNEL_TIMEOUT_001` 按超时处理：截止时间已经用尽，被调方可能已经完成了副作用，非幂等操作重试前带上幂等键（Baggage `xihan.idempotency-key`，见[分布式锁与幂等](/caching/locks)）。408 / `KERNEL_CANCELLED_001` 只表示调用方自己取消了。熔断按原结果计数：`ResilienceMiddleware` 在 `DeadlineMiddleware` 之内，看到的是下游写下的原结果；审计、追踪与访问日志看到的是归因后的超时。
:::

## 按操作的限制

内核的 `ResilienceMiddleware` 紧随 `DeadlineMiddleware`，只作用于带操作描述的调用；宿主自定义端点、消息派发与作业派发不受它约束（给自定义端点限流用 ASP.NET Core 自己的[速率限制中间件](https://learn.microsoft.com/zh-cn/aspnet/core/performance/rate-limit)）。每个操作 ID 第一次被调用时按合并后的策略建一份限制实例，之后一直复用；一个限制都没配置的操作直接透传。判定顺序固定为熔断、限流、并发，任一拒绝都不进入后续阶段：

| 限制 | 语义 | 拒绝码 | `details` |
| --- | --- | --- | --- |
| 熔断 | 连续 `FailureThreshold` 次失败即打开 `BreakSeconds` 秒；到期半开，只放一次试探，成功关闭、失败重新打开 | `KERNEL_UNAVAILABLE_004` | `id`、`retryAfter` |
| 限流 | 固定窗口：每 `WindowSeconds` 秒最多 `PermitLimit` 次，超出的最多 `QueueLimit` 个按先来先到排队到下一窗口，其余拒绝 | `KERNEL_UNAVAILABLE_002` | `id`、`retryAfter` |
| 并发 | 同时执行最多 `ConcurrencyLimit` 次，超出的最多 `ConcurrencyQueueLimit` 个按先来先到排队，其余拒绝 | `KERNEL_UNAVAILABLE_003` | `id` |

`retryAfter` 是秒，向上取整、至少 1：熔断取打开的剩余时间，限流取限流器给出的等待时间，给不出时取一个窗口。排队等待受调用的取消令牌约束，截止时间到了按 `KERNEL_TIMEOUT_001` 结束，不会无限等待。限流与并发使用 BCL 的 [`System.Threading.RateLimiting`](https://learn.microsoft.com/zh-cn/dotnet/api/system.threading.ratelimiting)（`FixedWindowRateLimiter`、`ConcurrencyLimiter`），熔断是内核自己的三态状态机。

### 什么算失败

熔断只统计下游的基础设施故障：

- 结果的错误种类是 `UNAVAILABLE`、`TIMEOUT` 或 `UNEXPECTED` 时算一次失败。
- 下游抛出异常算一次失败，取消除外，见下一条。
- 取消按是谁触发的来算：截止时间到了算一次失败，调用方同时取消也一样；只有调用方取消（客户端断开）时既不算失败也不算成功。下游抛出 `OperationCanceledException` 与写下 `KERNEL_CANCELLED_001` 结果（插件运行时的写法）同一规则。两者都没触发而下游自己抛出取消，如驱动的超时，算一次失败。
- 校验不通过、找不到、无权限、冲突这类调用方错误算成功：下游如实回答了，它是健康的。
- 下游写下的限流结果 `KERNEL_UNAVAILABLE_002`（[分区限流](/caching/rate-limiting)就排在本中间件之后）既不算失败也不算成功：调用方用超了额度，与下游是否健康无关。

成功会把连续失败数清零，所以 `FailureThreshold` 数的是**连续**失败，偶发的失败夹在成功之间不会打开熔断器。

### 熔断器的状态

> 图：每个操作一台三态熔断器：连续失败打开，到期放一次试探，试探的结论决定关闭还是重新打开

- **Closed**：放行，统计连续失败；达到 `FailureThreshold` 即转 Open。
- **Open**：拒绝，`retryAfter` 是剩余的打开时间；打开期间仍在执行的调用结束时不改变状态。
- **HalfOpen**：`BreakSeconds` 到期后的第一个调用作为试探放行，其余调用照样拒绝（`retryAfter` 取 `BreakSeconds`）。试探成功转 Closed，失败转回 Open 重新计时。试探被后面的限流或并发挡下、排队时或执行途中被调用方取消，或下游返回分区限流的 `KERNEL_UNAVAILABLE_002` 时，让出试探名额，由下一个调用接着试探。

熔断器在每个实例、每个操作上各一台，状态不跨实例共享，也不持久化，重启后都从 Closed 开始。

## 配置

配置节 `XiHan:Kernel:Resilience`：节本身的键是所有操作的默认策略，`Operations:<操作 ID>` 下的同名键覆盖该操作，没写的键沿用默认策略。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `PermitLimit` | int，大于 0 | 不限流 | 每个窗口允许的调用数 |
| `WindowSeconds` | 秒，大于 0，可带小数 | 1 | 限流窗口 |
| `QueueLimit` | int，不小于 0 | 0 | 窗口用尽时排队等下一窗口的调用数 |
| `ConcurrencyLimit` | int，大于 0 | 不限并发 | 同时执行的调用数上限 |
| `ConcurrencyQueueLimit` | int，不小于 0 | 0 | 并发用尽时排队的调用数 |
| `FailureThreshold` | int，大于 0 | 不熔断 | 连续失败多少次后打开熔断器 |
| `BreakSeconds` | 秒，大于 0，可带小数 | 30 | 熔断打开的时长 |

一份带熔断的完整配置：

```json
{
  "XiHan": {
    "Kernel": {
      "Resilience": {
        "PermitLimit": 1000,
        "WindowSeconds": 1,
        "ConcurrencyLimit": 64,
        "FailureThreshold": 5,
        "BreakSeconds": 30,
        "Operations": {
          "reports.export": { "ConcurrencyLimit": 2, "PermitLimit": 10, "WindowSeconds": 60 }
        }
      }
    }
  }
}
```

上例里 `reports.export` 每分钟最多 10 次、同时最多 2 个，熔断沿用默认的 5 次与 30 秒；其他操作每秒最多 1000 次、同时最多 64 个。

对应的类型在 `XiHan.Framework.Kernel.Resilience` 命名空间：`ResilienceOptions`（`Defaults`、`Operations`、`PolicyFor(operationId)` 取合并后的策略，`ConfigurationSection` 为 `XiHan:Kernel:Resilience`）与 `ResiliencePolicy`（`PermitLimit`、`Window`、`QueueLimit`、`ConcurrencyLimit`、`ConcurrencyQueueLimit`、`FailureThreshold`、`BreakDuration`，配置键里的两个时长写成秒）。

- 配置在构建应用时读取一次，运行期间改配置文件不会生效，要重启。
- 非法值（非正数、负的排队数、`Operations` 下不合文法的操作 ID）在构建应用时抛出 `ArgumentException`，应用启动失败；不核对操作是否已登记。
- `Operations` 下只能改写数值，不能取消默认策略里的某项限制：默认配了 `PermitLimit`，就没有办法让某个操作不限流，只能给它一个很大的值。
- `XiHan:Kernel:UseBuiltInMiddleware = false` 时 Observe、截止时间、Resilience、Validate 四个内置中间件都不登记，这一节也不起作用。

## 错误码与协议映射

| 错误码 | 消息键 | 英文模板 | HTTP | gRPC | 命令行 |
| --- | --- | --- | --- | --- | --- |
| `KERNEL_UNAVAILABLE_002` | `kernel.resilience.rate_limited` | `Operation '{id}' is rate limited; retry after {retryAfter} seconds.` | 429，带 `Retry-After` | `Unavailable` | 6 |
| `KERNEL_UNAVAILABLE_003` | `kernel.resilience.concurrency_exceeded` | `Operation '{id}' has reached its concurrency limit.` | 503 | `Unavailable` | 6 |
| `KERNEL_UNAVAILABLE_004` | `kernel.resilience.circuit_open` | `Operation '{id}' is temporarily unavailable because its circuit is open; retry after {retryAfter} seconds.` | 503，带 `Retry-After` | `Unavailable` | 6 |
| `KERNEL_TIMEOUT_001` | `kernel.invocation.deadline_exceeded`；进入时已过期为 `kernel.invocation.deadline_before_start` | `The invocation exceeded its deadline.` | 504 | `DeadlineExceeded` | 7 |
| `KERNEL_CANCELLED_001` | `kernel.invocation.cancelled` | `The invocation was canceled.` | 408 | `Cancelled` | 8 |

限流给 429 而不是 503：限流是调用方在一段时间里用超了额度（[RFC 6585](https://www.rfc-editor.org/rfc/rfc6585)），并发上限与熔断是服务端暂时接不住。网关按 503 摘实例、监控按 503 记故障，限流混在里面会把调用方自己的问题当成服务故障。429 与 503 带 `retryAfter` 时同时写 [`Retry-After`](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Reference/Headers/Retry-After) 头，值与 `details.retryAfter` 相同；标准的 HTTP 客户端与重试库只认这个头。

## 按调用方的配额

内核的限流每个操作一份额度、不区分调用方，每个实例各算各的。按调用方、来源地址或租户分区，多实例共用一份额度的限流由缓存子系统提供：在 `XiHan:Caching:RateLimiting:Rules` 下配置规则，配了 Redis 时额度跨实例共享。规则、分区维度、判定的两处位置与在代码里按数据库额度限流的写法见[分区限流](/caching/rate-limiting)。两者的区别见上文「与分区限流的区别」。

## 进阶与大型项目

**多实例下的上限。** 内核的限流、并发与熔断都在每个实例里各一份：部署 N 个副本时，某个操作的实际总上限是单实例上限乘以 N，扩缩容会改变总量。按「单个实例能承受的量」来配内核限制，把它当作过载保护；对外承诺的配额用分区限流加 Redis 实现。

**怎样定数值。** 并发上限按操作占用的最稀缺资源定：一个导出要一个数据库连接、连接池 100 个，`ConcurrencyLimit` 就远小于 100，给其他操作留余量。限流按压测得到的单实例吞吐乘以安全系数。排队（`QueueLimit`、`ConcurrencyQueueLimit`）只适合短暂的突发，队列越长，排在后面的调用越可能等到超时，宁可快速拒绝让调用方退避。

**熔断阈值。** 熔断只看连续失败：`FailureThreshold` 太小，偶发的连续两三次超时就会打开；太大，下游已经全挂了还要失败很多次。一般取 5 到 20，`BreakSeconds` 取下游通常的恢复时间。熔断器按操作而不是按下游分：一个操作调多个下游时，任何一个出故障都会打开整个操作的熔断器；要按下游熔断，在操作内部调用下游的客户端上配。

**截止时间预算。** 入口（网关、前端）设一个总的截止时间，经 `xihan-deadline` 与 `grpc-timeout` 一路传下去；服务内部不再自己设超时，只把 `context.CancellationToken` 传给数据库、HTTP 客户端与消息发布。这样一次调用在任何一层超时都会立刻释放下游的资源。

**重试。** 内核不做重试：重试要由了解幂等性的一方决定。客户端按 `Retry-After` 退避，对 504 只在带幂等键时重试；服务内部调下游时用下游客户端自己的重试策略（.NET 的 [`Microsoft.Extensions.Http.Resilience`](https://learn.microsoft.com/zh-cn/dotnet/core/resilience/http-resilience) 一类），并把 `context.CancellationToken` 传下去，让截止时间约束整个重试过程。重试的一般原则见[重试模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/retry)。

**监控与告警。** 被拒绝的调用照样有 `xihan.invoke` Span 与 `xihan.invocations` 指标（`xihan.outcome = failure`），但内核指标不带错误码。按错误码区分限流、并发、熔断与超时，写一个记录拒绝的中间件（见下文「扩展与二次开发」）：熔断打开即告警；限流或并发拒绝持续增长说明容量不够或有调用方异常；`KERNEL_TIMEOUT_001` 增多说明下游变慢。日志里的 `UnreadableDeadlineLog` Warning 说明有调用方发错了截止时间的写法。

## 扩展与二次开发

**记录拒绝的指标。** 中间件登记在 Observe 阶段，包住 Resilience，看得到归因后的结果。标签只用操作 ID 与错误码，取值都有上限：

```csharp
using System.Diagnostics.Metrics;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace MyApp.Diagnostics;

public sealed class RejectionMetricsMiddleware : IPipelineMiddleware
{
    private static readonly Meter Meter = new("MyApp.Resilience");

    // 标签只用错误码与操作 ID：取值都有上限，不会撑爆序列
    private static readonly Counter<long> Rejections = Meter.CreateCounter<long>("myapp.resilience.rejections", "{invocation}", "Invocations rejected or timed out in the Resilience stage.");

    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        var operation = context.FindOperation().TryGetValue(out var descriptor) ? descriptor.Id : null;
        await nextStep(context);
        if (operation is not null
            && context.FindOutcome().TryGetValue(out var outcome)
            && outcome.Error?.Code is KernelErrors.RateLimited or KernelErrors.ConcurrencyExceeded or KernelErrors.CircuitOpen or KernelErrors.DeadlineExceeded)
        {
            Rejections.Add(1, new KeyValuePair<string, object?>("xihan.operation", operation), new KeyValuePair<string, object?>("error.code", outcome.Error.Code));
        }
    }
}
```

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .ConfigurePipeline(static pipeline => pipeline.UseAt<RejectionMetricsMiddleware>(PipelineStage.Observe)));
```

把 `MyApp.Resilience` 加进 `XiHan:Observability:OpenTelemetry:Meters` 才会被导出，见[日志与可观测性](/common/observability#业务打点)。

**自己的弹性策略。** 内核只做上面四件事。需要自适应并发、按下游的熔断这类策略时，写一个管道中间件登记在 Resilience 阶段（`UseAt<T>(PipelineStage.Resilience)` 缺省排在阶段末尾，在内置的两个中间件之后），写法见[能力包与中间件](/extending/feature#写一个管道中间件)。拒绝时写 `UNAVAILABLE` 种类的错误，并在 `details` 里带 `retryAfter`（秒），HTTP 宿主就会给出 503 与 `Retry-After`。

**完全替换。** `XiHan:Kernel:UseBuiltInMiddleware = false` 关掉四个内置中间件后，应用要自己登记可观测、截止时间与校验，一般不需要这样做。

**测试。** `TestHost.InvokeAsync` 可以传截止时间，确定地验证超时行为：

```csharp
[Fact]
public async Task SlowHandler_TimesOut()
{
    await using var host = await TestHost.StartAsync(static _ => { });

    // 处理器只要把 context.CancellationToken 传下去，截止时间到了就按超时结束
    var result = await host.InvokeAsync(static async context => await Task.Delay(TimeSpan.FromSeconds(10), context.CancellationToken), deadline: DateTimeOffset.UtcNow.AddMilliseconds(200));

    Assert.Equal(KernelErrors.DeadlineExceeded, result.Error?.Code);
}
```

测试的写法见[单元与集成测试](/testing/basics)。

## 常见问题

### 限流是按实例还是按集群

内核按操作的限流按进程实例：每个操作 ID 在每个实例里各持一份限制器，多副本部署时实际上限是单实例上限乘以副本数。需要集群级的配额用[分区限流](/caching/rate-limiting)并装配 `Caching.Redis`，所有实例共用一份额度。

### 怎样给操作加重试

内核不做重试：重试要由了解幂等性的一方决定。调用方按 429 与 503 的 `Retry-After`（与 `details.retryAfter` 相同）和 504 的幂等键重试；操作内部调用下游时用下游客户端自己的重试策略，并把 `context.CancellationToken` 传下去，让截止时间约束整个重试过程。

### 校验失败很多，为什么熔断器不打开

熔断只统计 `UNAVAILABLE`、`TIMEOUT`、`UNEXPECTED` 与异常。校验失败、找不到、无权限是调用方的问题，下游是健康的，打开熔断器反而会拒绝正常的调用方。

### 熔断器半开时，为什么其他请求还是被拒绝

半开只放一次试探，在试探给出结论之前其余调用照样拒绝，`retryAfter` 是 `BreakSeconds`。这样下游刚恢复时不会被积压的请求一下子打垮。

### gRPC 客户端怎样区分限流和熔断

gRPC 上三种拒绝都映射成 `Unavailable`，按尾部元数据 `xihan-error-code`（`KERNEL_UNAVAILABLE_002`、`_003`、`_004`）区分，不解析 `grpc-message` 的文案。见 [gRPC](/protocols/grpc)。

### 自定义端点不受限制吗

不受。`ResilienceMiddleware` 只管带操作描述的调用，经 `UseXiHan()` 的普通端点只有截止时间生效。给这类端点限流，用 ASP.NET Core 的速率限制中间件，或把它们改写成操作。

## 相关包与下一步

- [Kernel](/packages/kernel)：`DeadlineMiddleware`、`ResilienceMiddleware`、`ResilienceOptions`
- [Primitives](/packages/primitives)：`InvocationContext.Deadline` 与 `BaggageKeys`
- [Hosting.AspNetCore](/packages/hosting-aspnetcore)：`xihan-deadline` 请求头与状态映射
- 规范：RFC-0004《管道阶段与排序》的「Resilience 阶段」一节
- 按调用方的配额：[分区限流](/caching/rate-limiting)
- 外部参考：[.NET 中的速率限制](https://learn.microsoft.com/zh-cn/dotnet/api/system.threading.ratelimiting)、[熔断器模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/circuit-breaker)、[HTTP 429](https://developer.mozilla.org/zh-CN/docs/Web/HTTP/Reference/Status/429)
- 下一页：[JSON 序列化与 Native AOT](/common/serialization)
