来源：https://framework.docs.xihanfun.com/concepts/middleware

# 管道与中间件

这一页讲管道与中间件这种结构是什么、它和责任链模式的关系、ASP.NET Core 的中间件怎样工作，以及本框架固定十一个阶段的调用管道与 ASP.NET Core 中间件是什么关系、有什么区别、同一阶段里的中间件怎样排序。读完你能判断一段横切逻辑该写成哪一种中间件、挂在哪个位置。

## 是什么

**管道**把一次请求的处理拆成一串步骤，请求从头到尾依次经过它们；每个步骤叫一个**中间件**。中间件的写法都一样：拿到本次请求的上下文和「下一步」，然后在三件事里选：

- 先做点事（前置逻辑），再调用下一步；
- 下一步返回之后再做点事（后置逻辑），比如记录耗时、观察结果；
- 不调用下一步，直接给出结果，叫**短路**，比如未认证就拒绝。

于是请求由外向内穿过每一层，响应由内向外原路返回，像剥洋葱。

> 图：请求由外向内穿过每层中间件，响应由内向外原路返回；任何一层不调用下一步，里面的层与处理器就都不执行

这种结构是**责任链模式**的一个变体。经典的责任链里，请求沿链传递，直到某个处理者接手为止；中间件管道里，通常每一层都会处理一部分、再交给下一层，只在需要拒绝时才截断。

## 解决什么问题

认证、授权、日志、限流、事务这些逻辑几乎每个请求都要经过，却与具体业务无关。不用管道，它们就会被复制进每个处理器，或者藏在一层层的基类里。管道让每一项横切逻辑只写一次、只在一个位置：

- **集中**：一项横切逻辑一个中间件，改它不必翻遍所有处理器。
- **可组合**：加一个步骤、去一个步骤，不影响其他步骤。
- **拒绝有统一的出口**：短路的中间件给出结果，后面的步骤与处理器都不执行。
- **好测试**：中间件只依赖上下文与下一步，可以单独测。

## 优点与代价

| 优点 | 代价 |
| --- | --- |
| 横切逻辑集中、可组合 | 顺序就是语义：认证放在授权后面，系统就是错的 |
| 处理器只写业务 | 每个中间件对每次请求都执行，有固定开销 |
| 拒绝路径统一 | 只对部分请求生效的逻辑要在中间件里自己判断 |
| 每一层可以单独测试 | 出问题时要沿着一层层委托排查 |

## 适用与不适用

适合放进管道的：对全部或大部分请求都成立的逻辑，比如追踪与日志、超时与限流、认证、租户解析、授权、请求校验、幂等去重、事务边界、审计。

不适合放进管道的：只属于某一个业务操作的规则（写在处理器里），以及需要按方法细粒度织入、又没有统一调用入口的逻辑（见[面向切面编程](/concepts/aop)）。

## ASP.NET Core 中间件

ASP.NET Core 的请求处理就是一条中间件管道。中间件是 `RequestDelegate` 的组合，在 `Program.cs` 里按书写顺序用 `app.Use…` 加入，上下文是 `HttpContext`：

```csharp
// ASP.NET Core 中间件：按 Program.cs 里的书写顺序执行，只对 HTTP 请求生效
app.Use(async (httpContext, next) =>
{
    if (httpContext.Request.Path.StartsWithSegments("/reports"))
    {
        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return;
    }

    await next(httpContext);
});
```

它的顺序完全由书写顺序决定，谁写在前面谁先执行；它只看得到 HTTP 请求，gRPC 之外的消息消费、后台作业、命令行都不经过它。

## 本框架的调用管道

本框架把横切逻辑统一到一条**与协议无关**的调用管道上。阶段的名字与顺序由规范规定（RFC-0004），定义在 `PipelineStage` 枚举里，不能增删或调换；HTTP、gRPC、MCP、命令行、消息投递、作业触发与插件回调都走这同一条管道，业务只在 `Handle` 阶段执行。

> 图：每次调用都按固定顺序穿过十一个阶段，入口不论来自哪种协议，业务都只在 Handle 阶段执行

每个子系统把自己的中间件挂到对应阶段：内核在 `Observe`、`Resilience`、`Validate` 放内置中间件，安全子系统在 `Authenticate` 与 `Authorize`，多租户在 `Tenant`，缓存在 `Idempotency`，持久化在 `Transaction`。没有装配某个子系统，对应阶段就是空的。各阶段的职责与提供中间件的包见[执行管道](/startup/pipeline#十一个阶段)。

中间件实现 `IPipelineMiddleware`，签名与 ASP.NET Core 的同构：拿到 `InvocationContext` 与下一步 `PipelineStep`。拒绝时把失败结果写进上下文再返回，宿主按调用方的协议翻译（HTTP 为 RFC 9457 Problem Details，gRPC 为状态码，命令行为退出码）：

```csharp
public sealed class ReportsFreezeMiddleware(ReportsFreezeOptions options) : IPipelineMiddleware
{
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        // 前置：决定放不放行
        if (options.Frozen
            && context.FindOperation().TryGetValue(out var operation)
            && operation.Id.StartsWith("reports.", StringComparison.Ordinal))
        {
            // 短路：写下失败结果直接返回，后续阶段与处理器都不执行
            context.SetOutcome(Error.Unavailable("SHOP_UNAVAILABLE_002", "shop.reports.frozen"));
            return;
        }

        await nextStep(context);
        // 后置：下游全部完成后执行，可以读 context.FindOutcome()
    }
}
```

在特性的 `Configure` 里登记，给出阶段与阶段内的位置：

```csharp
// 挂到 Authorize 之后的 Validate 阶段开头：只有通过授权的调用才会被它看到
context.AddMiddleware<ReportsFreezeMiddleware>(PipelineStage.Validate, Placement.Beginning);
```

同一份中间件对 HTTP 请求、gRPC 调用、MCP 的 `tools/call` 与命令行的 `reports export` 一视同仁，不需要为每种入口各写一遍。

### 同阶段的排序规则

中间件属于哪个阶段只取决于登记时给的阶段，与 `UseFeature` 的书写顺序无关。同一阶段里按以下规则排定，结果确定、可复现：

1. `Placement`：`Beginning` 在前，`End`（缺省）在后。内核的内置中间件都登记在各自阶段的开头。
2. 归属：按中间件所属清单 ID 的字典序。应用直接登记的归属缺省为 `app`。
3. 登记顺序。
4. 最后按 `Before` / `After` 约束做稳定的拓扑排序。约束成环报 `KERNEL_PIPELINE_001`；约束引用了没有登记或不在同一阶段的中间件报 `KERNEL_PIPELINE_003`。

::: warning 字典序不表达依赖
归属的字典序只为了结果可复现。同一阶段里一个中间件要用到另一个包中间件的产出时，必须用 `After` / `Before` 写明。例如应用在 Authenticate 阶段登记了自己的 `SessionGateMiddleware`（应用侧的示例类型，框架没有它），要读 `AuthenticationMiddleware` 认证出的主体，就写 `pipeline.After<SessionGateMiddleware, AuthenticationMiddleware>()`；内核不会按清单的 `Requires` 推导中间件的先后。不同阶段之间按阶段次序执行，不用也不能写约束。
:::

最终顺序可以打印：启动日志里 `Pipeline:` 之后一行一个中间件，命令行宿主的 `pipeline` 命令与 `App.DescribePipeline()` 输出同样的内容。登记方法的全集、运行期按归属成组改动管道的规则见[执行管道](/startup/pipeline#排序规则)。

### 与 ASP.NET Core 中间件的关系

两条管道不是二选一，而是嵌套的：`app.UseXiHan()` 本身就是一个 ASP.NET Core 中间件，放在路由之后。

> 图：UseXiHan() 本身是一个 ASP.NET Core 中间件：它之前的中间件在内核管道之外，它之后的中间件与端点整体成为 Handle 阶段；其他入口自己调用同一条内核管道

- 写在 `UseXiHan()` **之前**的 ASP.NET Core 中间件在内核管道之外执行，只对 HTTP 生效。比如经反向代理部署时，`UseForwardedHeaders()` 要放在它之前，调用来源里的远端地址才是客户端地址。
- 写在 `UseXiHan()` **之后**的 ASP.NET Core 中间件与端点，整体成为内核管道的 `Handle` 阶段：`MapXiHanOperations()` 映射的操作、普通的最小 API 端点，都先经过认证、租户、授权与事务，再执行。
- gRPC 操作方法、命令行与 MCP stdio、消息投递、作业触发、插件回调不经 `UseXiHan()` 包裹，它们自己构造调用上下文，经 `App.InvokeAsync` 或 `IOperationInvoker` 进入同一条内核管道。
- 探针与标记了 `PipelineBypassMetadata` 的端点直接放行，不经过内核管道，见[端点里使用框架](/web/endpoints)。

两者的区别：

| | ASP.NET Core 中间件 | 内核管道中间件 |
| --- | --- | --- |
| 作用范围 | 只有 HTTP 请求 | 所有入口的每一次调用 |
| 上下文 | `HttpContext` | `InvocationContext`：截止时间、Trace、Baggage、主体、租户 |
| 写法 | `RequestDelegate`、约定式中间件或 `IMiddleware` | `IPipelineMiddleware.InvokeAsync(context, nextStep)` |
| 顺序由谁决定 | `Program.cs` 里的书写顺序 | 固定阶段，阶段内按 `Placement`、归属、登记顺序与 `Before` / `After` |
| 失败怎样表达 | 直接写响应 | 写 `Error`，宿主按协议翻译 |
| 最终顺序能否打印 | 没有内建输出 | 启动日志、`pipeline` 命令、`App.DescribePipeline()` |

## 怎么取舍

| 要做的事 | 写在哪里 |
| --- | --- |
| 对所有入口都成立的横切逻辑：审计、限流、按条件拒绝、事务前置检查 | 内核管道中间件，按要看到什么选阶段 |
| 只和 HTTP 有关的处理：转发头、压缩、静态文件 | ASP.NET Core 中间件，按要不要在内核管道之内决定写在 `UseXiHan()` 之前还是之后 |
| 只和某一个端点有关 | 端点本身，或最小 API 的端点过滤器 |
| 只属于某一个操作的业务规则 | 操作的处理器 |

选阶段的经验：要看到所有调用（包括会被拒绝的）的逻辑放在 `Observe` 或 `Resilience`；要读主体或租户的放在 `Authorize` 之后；要在同一个工作单元里执行的挂在 `Transaction` 阶段，并用 `After` 排在 `UnitOfWorkMiddleware` 之后。阶段之间的顺序是固定的，所以挂在 `Authorize` 之后的任何阶段都保证能读到已判定的主体与租户。

## 何时该用，何时不该用

- **该写内核中间件**：同一条规则要对 HTTP、gRPC、MCP、命令行、消息、作业都生效时。
- **该写 ASP.NET Core 中间件**：只与 HTTP 协议本身有关、与业务调用无关时。
- **只对部分操作生效**：中间件对每次调用都执行，自己读 `context.FindOperation()` 或 `FindOrigin()` 判断，不相关的直接 `await nextStep(context)`；框架不提供按操作挂中间件的登记方式，这样顺序只由阶段决定。
- **不要在中间件字段里存调用级状态**：中间件是单例，调用级的数据放在 `InvocationContext` 里；要作用域服务时在 `InvokeAsync` 里从 `context.Services` 取。
- **不要用异常表达可预期的拒绝**：写 `Error`，错误码按 `<领域大写>_<KIND>_<三位序号>` 的文法，文案用消息键，见[结果与错误处理](/web/errors)。
- **跨包依赖一定写约束**：要用到别的包中间件的产出，就用 `After` / `Before` 写明，不要依赖归属的字典序。

## 延伸阅读

- 站内：[执行管道](/startup/pipeline)、[调用上下文](/startup/invocation-context)、[ASP.NET Core 宿主](/web/hosting)、[端点里使用框架](/web/endpoints)、[能力包与中间件](/extending/feature#写一个管道中间件)、[面向切面编程](/concepts/aop)、[微内核](/concepts/microkernel)
- [ASP.NET Core 中间件](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/middleware/)、[编写自定义 ASP.NET Core 中间件](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/middleware/write)（Microsoft Learn）
- [最小 API 应用中的筛选器](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/minimal-apis/min-api-filters)（Microsoft Learn）
- [责任链模式](https://zh.wikipedia.org/wiki/责任链模式)、[管道 (软件)](https://zh.wikipedia.org/wiki/管道_%28软件%29)（维基百科）
