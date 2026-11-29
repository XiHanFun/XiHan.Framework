# ADR-0360 限流的 HTTP 状态码改为 429，429 与 503 按错误详情写 Retry-After

## 状态

已采纳。改动范围：
- 规范：`protocol/http.md`「操作映射」，`conventions/error-codes.md` 的 `KERNEL_UNAVAILABLE_002`～`004`。
- `Hosting.AspNetCore`：`ProblemResponse.StatusCodeFor` 与写出 Problem Details 的地方。

错误码、消息键、错误详情都不变。gRPC、MCP、命令行的映射不变。

## 日期

2026-11-29

## 背景

《XiHan 三件套功能缺失方案》的 F4（分区与分布式限流）核对现状时发现：
- 内核的限流拒绝调用时，返回 `KERNEL_UNAVAILABLE_002`，详情里带 `retryAfter`（秒）。
- HTTP 宿主按 KIND 把 UNAVAILABLE 一律映射成 503，也不写 `Retry-After` 头。

后果有两个：
- 网关、负载均衡和监控把调用方自己用超的额度当成服务故障。有的会因此摘掉实例，有的对 503 自动重试，重试又进一步占用额度。
- 客户端只能解析 Problem Details 的 `details.retryAfter` 才知道等多久，标准的 HTTP 客户端与重试库都读不到。

这一条不依赖 F4 的其余部分，先单独修。

## 查明的事实

- **映射的出处**：规范 `protocol/http.md` 写明「UNAVAILABLE 503」。.NET 在 `ProblemResponse.StatusCodeFor`，经 `ApplicationBuilderExtensions.WriteProblemAsync` 写出，所有 Problem Details 都经这一处。
- **带 `retryAfter` 的错误**：内核只有两个，限流 `KERNEL_UNAVAILABLE_002` 与熔断 `KERNEL_UNAVAILABLE_004`。值是整秒，至少 1，由 `ResilienceMiddleware.Seconds` 向上取整。
- **并发上限 `KERNEL_UNAVAILABLE_003`**：不带 `retryAfter`。
- **先例**：DENIED 类也是按错误码细分状态码的。`SECURITY_DENIED_001` 与 `003` 是 401，其余是 403（ADR-0042）。
- **SDK**：六个 SDK 都不按 HTTP 状态码做重试判断。PHP 的传输层把 429 与 503 一样归为 `UNAVAILABLE`。
- **复现**：三个新用例在改动前都失败，返回 503、没有 `Retry-After`：
  - `HttpProtocolTests.RateLimitedOperation_Answers429_WithRetryAfterFromTheDetails`
  - `WebHostTests.ProblemResponse_MapsKindsToStatusCodes` 新加的断言
  - `WebHostTests.RetryAfter_IsWrittenFromTheDetails_OnlyOn429And503`

## 备选

1. **限流 429；429 与 503 按 `details.retryAfter` 写 `Retry-After`**：采纳。
   - 429 是 RFC 6585 为「调用方在一段时间里请求太多」定的状态码。
   - 并发上限和熔断是服务端暂时接不住，仍是 503。
   - `Retry-After` 按详情写，不按错误码写：插件与应用返回的 UNAVAILABLE 错误带了 `retryAfter`，同样能写出这个头。
2. **状态码不变，只加 `Retry-After`**：否决。头写得出来，但调用方用超额度仍被当成服务故障，网关摘实例的问题还在。
3. **整个 UNAVAILABLE 类改成 429**：否决。存储不可达、应用未就绪这些是服务端的问题，429 会让客户端以为是自己调用太多。
4. **gRPC 的限流改成 `ResourceExhausted`**：暂不改。gRPC 客户端的重试策略通常只重试 `Unavailable`，改了会改变已有客户端的重试行为。另起一条再议。

## 决策

1. `KERNEL_UNAVAILABLE_002` 映射成 HTTP 429。其余 UNAVAILABLE 照旧是 503。
2. 写出 Problem Details 时，同时满足下面两条就写 `Retry-After: <秒>`：
   - 状态码是 429 或 503。
   - `Error.Details` 的 `retryAfter` 是非负数值。整数原样写；带小数的向上取整，不让客户端提前重试；超出 `int` 范围的不写。
   没有、为负或不是数值的，不写这个头。其余状态码即使带了 `retryAfter` 也不写。
3. 规范 `protocol/http.md` 与 `conventions/error-codes.md` 同步修订，规范的变更记录按 MAJOR 登记（`v1.0.0` 之前允许）。

## 影响

- **HTTP 调用方**：被限流时拿到 429 与 `Retry-After`，以前是 503。按 503 判断限流、或把 503 一律当服务故障的网关与客户端，要改成看 429。熔断照旧是 503，现在多了 `Retry-After`。
- **规范**：改的是已写明的行为。规范还在 `v1.0.0` 之前，按 RFC-0024 允许。HTTP 映射原来就没有一致性向量，这次也不加：状态码由宿主决定，向量的运行器不驱动 HTTP 宿主。
- **验证**（本机 Windows，Release）：
  - 三个新用例在改动前失败、改动后通过。
  - 整个解决方案零警告构建，整套 MTP 测试通过（门控用例照常跳过）。
  - 规范仓库的 `tools/speccheck` 通过。

## 没有解决的

- gRPC 的限流仍是 `Unavailable`，也没有 `grpc-retry-pushback-ms`。
- F4 的分区限流（按调用方、IP、凭证）沿用这次定的映射，新的限流错误码登记时一并映射成 429。
