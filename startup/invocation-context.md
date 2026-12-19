来源：https://framework.docs.xihanfun.com/startup/invocation-context

# 调用上下文

这一页讲贯穿一次调用的 `InvocationContext`：它自带哪些成员，Baggage 与五个已登记的键，内核与安全子系统附加在它上面的信息，各协议怎样从请求构造它，以及哪些信息会传到下游进程、哪些只在本进程有效。读完这页，你能在操作、中间件和调用链深处的服务里正确读写上下文，能自己发起一次走完整管道的调用，也能把追踪、截止时间与 Baggage 正确地带给下游服务。前置知识是[执行管道](/startup/pipeline)。

## 概念

一次业务调用带着很多随行信息：还剩多少时间、属于哪条链路、来自哪个租户、失败时用哪种语言回复、结果是什么。

- 把这些信息挂在 `HttpContext` 上，同一份操作到了 gRPC、消息或命令行就要另写一套。
- 把它们放进线程静态变量或 `AsyncLocal`，嵌套调用与并行分支会互相覆盖，也说不清哪些该传到下游。

框架用一个与协议无关的对象承载它们。协议适配器在 Ingress 阶段把请求翻译进来，中间件与处理器只读这个对象，宿主在 Egress 阶段再把结果翻译回协议。哪些字段跨进程传播、写在哪个载体上，由 XiHan 规范（RFC-0003）统一规定，各语言 SDK 遵守同一套规则。

| | `InvocationContext` | `HttpContext` | 静态变量 / `AsyncLocal` |
| --- | --- | --- | --- |
| 适用的入口 | <span class="xd-good">HTTP、gRPC、MCP、命令行、消息、作业、工作流</span> | <span class="xd-bad">只有 HTTP</span> | <span class="xd-mid">任意，但要自己维护</span> |
| 怎样拿到 | <span class="xd-good">操作与中间件的参数；深处用 `IInvocationAccessor`</span> | <span class="xd-mid">`IHttpContextAccessor`</span> | <span class="xd-mid">随处可读</span> |
| 跨进程传播 | <span class="xd-good">规范规定字段与载体，只传已登记的键</span> | <span class="xd-bad">自己拼请求头</span> | <span class="xd-bad">没有约定</span> |
| 嵌套调用 | <span class="xd-good">每次调用一个上下文，访问器按栈恢复</span> | <span class="xd-mid">只有一个请求</span> | <span class="xd-bad">容易互相覆盖</span> |

> 图：载体在 Ingress 翻译进调用上下文，只有追踪、截止时间与已登记的 Baggage 会写到下游；Items、Services 与令牌只在本进程、本次调用内有效

规范对上下文定下的规则：

- **取消与截止时间只经令牌通知**：到达截止时间时 `CancellationToken` 触发，框架不强行中止处理器；处理器在令牌触发后照常返回结果的，调用以那个结果结束。
- **下游的截止时间不晚于上游**：调用下游服务时把本次调用的 `Deadline` 传下去，不要放宽。
- **只传已登记的键**：每个载体入站只收已登记的 Baggage 键、出站只写已登记的键；HTTP、gRPC、MCP 的网络入站不收 `xihan.tenant` 与 `xihan.principal`。
- **安全上下文只由管道写入**：主体与租户由 Authenticate 与 Tenant 阶段写入，之后不再改；Baggage 里只传 ID，不传凭据与声明集。
- **调用来源写一次**：协议适配器建上下文时写入调用来源，之后只读，不跨进程传播。

## 快速开始

一个操作读取追踪 ID、剩余时间、主体与关联 ID 并回显；一个中间件用类型化条目把「请求进入时刻」交给处理器。

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace Shop.Diagnostics;

public static class ContextItems
{
    // 类型化条目的键：中间件写、处理器读，不出本进程
    public static readonly ContextItemKey<DateTimeOffset> EnteredAt = new("shop.diagnostics.entered_at");
}

public sealed class StampMiddleware(TimeProvider clock) : IPipelineMiddleware
{
    public ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        context.Set(ContextItems.EnteredAt, clock.GetUtcNow());
        return nextStep(context);
    }
}

[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http | Expose.CommandLine)]
public sealed class WhoAmI(TimeProvider clock) : IOperation<WhoAmIRequest, WhoAmIResponse>
{
    public const string Id = "diagnostics.whoami";

    public ValueTask<Result<WhoAmIResponse>> HandleAsync(WhoAmIRequest request, InvocationContext context)
    {
        var now = clock.GetUtcNow();
        var security = context.GetSecurity();
        var correlation = context.TryGetBaggage(BaggageKeys.Correlation, out var value) ? value : null;
        var enteredAt = context.Find(ContextItems.EnteredAt);

        return ValueTask.FromResult(Result.Success(new WhoAmIResponse(
            context.TraceId,
            security.Principal.Id,
            security.Principal.IsAuthenticated,
            security.Tenant?.Id,
            correlation,
            context.RemainingTime(now)?.TotalMilliseconds,
            enteredAt.HasValue ? (now - enteredAt.ValueOrThrow()).TotalMilliseconds : null)));
    }
}

public sealed record WhoAmIRequest();

public sealed record WhoAmIResponse(
    string TraceId,
    string? Principal,
    bool IsAuthenticated,
    string? Tenant,
    string? Correlation,
    double? RemainingMs,
    double? ElapsedMs);
```

在特性的 `Configure` 里登记中间件与操作：`context.AddMiddleware<StampMiddleware>(PipelineStage.Observe)` 与 `context.AddGeneratedOperations()`；请求与响应类型登记进项目的 `JsonSerializerContext`，写法见[特性与清单](/startup/features#快速开始)。`whoami` 不是标准动词、请求也没有 `id`，HTTP 适配器把它映射成 `POST /diagnostics:whoami`，映射规则见 [HTTP 路由与载荷](/web/routing)。运行后：

```bash
curl -s -X POST localhost:5000/diagnostics:whoami \
  -H "Content-Type: application/json" \
  -H "baggage: xihan.correlation=order-42" \
  -d '{}'
```

```json
{"traceId":"4bf92f3577b34da6a3ce929d0e0e4736","principal":null,"isAuthenticated":false,"tenant":null,"correlation":"order-42","remainingMs":null,"elapsedMs":0.4}
```

再加一个 `xihan-deadline` 请求头，值是带 `T`、秒与偏移的时刻（如 `2026-11-18T03:25:00Z`，.NET 用 `DeadlineText.Format` 写出），`remainingMs` 就是到该时刻的剩余毫秒数。别的写法读不出，当作没有这个头，`remainingMs` 为空，宿主日志里多一条类别为 `XiHan.Framework.Kernel.Diagnostics.UnreadableDeadlineLog` 的 Warning（不带原值，1 分钟最多一条）。

同一份操作在命令行宿主上是 `app diagnostics whoami --correlation order-42 --timeout 30`，输出同样的字段，`remainingMs` 接近 30000，`traceId` 每次调用新生成。

## 详细用法

### InvocationContext 的成员

`InvocationContext` 在原语层（`XiHan.Framework.Primitives`），没有任何第三方依赖：

| 成员 | 类型 | 含义 |
| --- | --- | --- |
| `CancellationToken` | `CancellationToken` | 本次调用的取消令牌，宿主取消与截止时间都并进来；异步 API 一路传递它 |
| `Deadline` | `DateTimeOffset?` | 绝对截止时间（UTC），没有则为空 |
| `IsExpired(now)`、`RemainingTime(now)` | 方法 | 按给定的「现在」判断是否已过期、还剩多久；没有截止时间时 `RemainingTime` 为空，已过期为零；`now` 取自容器里的 `TimeProvider` |
| `TraceId`、`SpanId` | `string` | W3C Trace Context 的 trace-id（32 位小写十六进制）与 parent-id（16 位），格式不对时构造抛 `ArgumentException` |
| `TraceFlags` | `ActivityTraceFlags?` | 上游给出的采样标志；为空表示没有上游，这次调用是链路的根 |
| `Baggage` | `IReadOnlyDictionary<string, string>` | 随调用传播的键值，键必须是 `xihan.<name>` 格式；构造时复制成只读副本 |
| `TryGetBaggage(key, out value)` | 方法 | 读一个 Baggage 值 |
| `WithBaggage(key, value)`、`WithCancellation(token)` | 方法 | 派生一个带新 Baggage 或新令牌的上下文，其余字段不变，`Items` 与源上下文共享 |
| `Items` | `IDictionary<object, object?>` | 本次调用内的对象袋，并发安全；派生上下文共享同一个；不跨进程 |
| `Services` | `IServiceProvider` | 本次调用的作用域服务提供器，见[依赖注入](/startup/dependency-injection#调用作用域) |

`TraceId`、`SpanId`、`TraceFlags`、`Deadline`、`Baggage` 会写到下游；`CancellationToken`、`Items` 与 `Services` 只在本进程、本次调用内有意义。

### Baggage 与已登记的键

Baggage 是 W3C 格式的键值对。框架只传播已登记的键，登记表在原语层的 `BaggageKeys`：

| 常量 | 键 | 含义 | 谁写入 |
| --- | --- | --- | --- |
| `BaggageKeys.Tenant` | `xihan.tenant` | 调用方声明的租户 ID | 命令行 `--tenant`、消息扩展 `xihantenant`、Webhook 与工作流的平台内部调用；HTTP、gRPC、MCP 入站不收 |
| `BaggageKeys.Principal` | `xihan.principal` | 发起者的主体 ID，只是标识不是凭据 | 消息扩展 `xihanprincipal`；HTTP、gRPC、MCP 入站不收 |
| `BaggageKeys.Correlation` | `xihan.correlation` | 业务关联 ID，把一次业务操作引发的多次调用串起来 | HTTP `baggage` 头、命令行 `--correlation`、消息扩展 `xihancorrelation`、作业派发（运行 ID）、入站 Webhook（报文标识） |
| `BaggageKeys.IdempotencyKey` | `xihan.idempotency-key` | 幂等键，Idempotency 阶段据此去重 | HTTP `baggage` 头；消息派发不写它 |
| `BaggageKeys.Locale` | `xihan.locale` | 调用方区域（BCP 47），失败文案与 `key.L()` 据此翻译 | HTTP `baggage` 头或 `Accept-Language`、命令行 `--locale`、消息扩展 `xihanlocale` |

`BaggageKeys` 的其余成员：

| 成员 | 用途 |
| --- | --- |
| `Registered` | 全部已登记的键 |
| `IsWellFormed(key)` | 键是否符合 `xihan.<name>`（`xihan.` 之后是小写字母开头的小写字母、数字与连字符） |
| `IsRegistered(key)` | 键是否已登记 |
| `IsAcceptableValue(value)` | 值能否进入调用上下文：非空、不超过 `MaxValueLength`（256 个 UTF-16 码元）、不含控制字符与孤立的代理项 |
| `MaxValueLength` | 值的长度上限，256 |

值的约束为什么这么严：这些值会进审计与消息信封，换行能伪造日志行；孤立的代理项在宽松编码成 UTF-8 时变成 U+FFFD，两个不同的值到了下游就成了同一个。外部输入（各载体入站、`App.CreateContext` 的选项、插件元数据、Wasm 中间件交回的 Baggage）里不合的成员在建上下文时丢弃，与 W3C Baggage 忽略不合法成员的做法一致；程序内用 `WithBaggage` 给已登记的键一个不合的值是编程错误，抛 `ArgumentException`。从外部输入拼值之前，先用 `BaggageKeys.IsAcceptableValue` 或 `UnicodeText.HasLoneSurrogate` 判断。

幂等键例外：不合法时不丢弃，由 Idempotency 阶段以校验错误拒绝，否则重复的调用会被执行两次。

HTTP 入站的两处取舍：

- 不收 `xihan.tenant` 与 `xihan.principal`。任何客户端都能写请求头，租户与主体必须由凭据与 Tenant 阶段的解析规则推出，见[租户解析与隔离](/multi-tenancy/resolution)。消息派发接受它们，是因为消息的发送方是经过授权的服务，消费端没有凭据可以重新认证，只能记录发起者。
- 显式给的 `xihan.locale` 不合 BCP 47 文法时当作没给，`Accept-Language` 照常协商。

进程内可以用 `WithBaggage` 带格式合法、但没有登记的 `xihan.*` 键，它们只在本进程可读，任何载体都不写出。没有登记新键的 API：跨进程的新键要进规范的登记表。

### 内核附加的信息

内核与安全子系统用扩展方法在上下文的 `Items` 上读写结构化数据，应用不要直接操作这些槽位：

| 扩展方法 | 命名空间 | 含义 |
| --- | --- | --- |
| `GetSecurity()` | `XiHan.Framework.Kernel.Security` | 安全上下文 `SecurityContext`：`Principal`（`Id`、`IsAuthenticated`、`AuthenticationScheme`、`Claims`、`DisplayName`）与 `Tenant`（`TenantContext`：`Id`、`DisplayName`，可空）。Authenticate 与 Tenant 阶段之前读到的是 `SecurityContext.Anonymous` |
| `SetSecurity(security)`、`SetTenant(tenant)` | 同上 | 由 Authenticate 与 Tenant 阶段写入，之后的阶段不应再改；`SetTenant` 只替换租户、保留主体 |
| `MarkPlatformCall()`、`IsPlatformCall()` | 同上 | 进程内代码在交给管道之前声明「这是有意不带租户的平台调用」，Tenant 阶段对它不补缺省租户、不要求带租户；调用方无法经 Baggage 或请求声明它 |
| `MarkTenantResolved()`、`IsTenantResolved()` | 同上 | Tenant 阶段记下「已裁定这次调用的租户」，此后审计等观察者不再回退到调用方自报的 Baggage |
| `SetOutcome(result)`、`SetOutcomeIfMissing(result)`、`FindOutcome()` | `XiHan.Framework.Kernel.Pipeline` | 本次调用的结果：中间件短路或处理器完成时写入，宿主在 Egress 读出翻译成协议；`FindOutcome()` 返回 `Maybe<Result>`，没写过时无值，`App.InvokeAsync` 把无值当成功 |
| `FindOrigin()`、`SetOrigin(origin)` | 同上 | 调用来源 `InvocationOrigin`，见下文 |
| `Find<T>(key)`、`Set<T>(key, value)` | 同上 | 用 `ContextItemKey<T>` 在 `Items` 里存取类型化的值；`Find` 返回 `Maybe<T>`，键存在但类型不符也是无值 |
| `OutgoingTraceParent()` | 同上 | 这次调用写往下游的 `traceparent`，见[写给下游的追踪](#写给下游的追踪) |

`ContextItemKey<T>` 按引用比较：两个同名的键是两个不同的槽位，名字只用于诊断。键要定义成静态只读字段，在写入方与读取方之间共享同一个实例。

### 各协议怎样构造上下文

Ingress 由协议适配器或派发器完成，各自把载体上的信息翻译进上下文，并为每次调用准备一个服务作用域：

| 来源 | 入口 | 追踪与截止时间 | Baggage | 调用来源 |
| --- | --- | --- | --- | --- |
| HTTP | `HttpInvocation.CreateContext(httpContext)`，`UseXiHan()` 内部调用；端点里用 `httpContext.FindXiHanContext()` 取已建好的 | `traceparent` 头；`xihan-deadline`（读不出当作没有），没有时取 `grpc-timeout` | `baggage` 头，只收 `xihan.correlation`、`xihan.idempotency-key`、`xihan.locale`；`Accept-Language` 补 `xihan.locale` | `http`：方法加路径，带远端地址、`User-Agent`、`Referer`、路由模板与端点名 |
| gRPC | gRPC 适配器，复用同一请求的 HTTP 上下文 | 同 HTTP | 同名元数据，取舍同 HTTP | `grpc`：方法全名 |
| MCP | 每个 `tools/call` 用 `HttpInvocation.CreateContext(httpContext, services)` 在新作用域里另建一个；stdio 传输另建 | 同 HTTP | 同 HTTP | `mcp`：tool 名 |
| 命令行 | `CommandLineInvocation.Create(commandContext, operationId)`，`invoke` 命令内部调用；自定义命令发起多次调用时用 `Create(context, services, operationId)` 各建一个作用域 | 没有追踪载体；`--timeout <秒>` | `--tenant`、`--correlation`、`--locale` | `cli`：操作 ID |
| 消息 | `MessageDispatcher` 为每次投递开新作用域 | 信封的 `traceparent` 扩展 | `xihantenant`、`xihanprincipal`、`xihancorrelation`、`xihanlocale` 进对应的键；不写幂等键 | `messaging`：主题 |
| 作业 | `JobDispatcher` 为每次运行开新作用域 | 没有追踪载体 | `xihan.correlation` 是运行 ID | `job`：作业名 |
| 工作流 | 引擎为每次操作开新作用域 | 没有追踪载体 | 有租户时 `xihan.tenant`，没有时声明为平台调用 | `workflow`：引擎操作名，如 `workflow.start`、`workflow.resume` |
| 入站 Webhook | 接收方处理时开新作用域，主体是 Webhook 服务身份 | 没有追踪载体 | `xihan.correlation` 是报文标识，给了租户时 `xihan.tenant` | `webhooks`：接收方类型 |
| 测试 | `TestHost.InvokeAsync(handler, deadline, baggage)`；不需要宿主时 `TestInvocationContext.Create(...)` | 按参数 | 按参数 | 无 |

「没有追踪载体」时并入宿主当前的 Activity（请求内是请求的 Span），也没有时生成新的 trace-id，这次调用是链路的根。

### 自己发起调用

后台服务、定时任务这类调用之外的代码，要让一段逻辑经过认证、租户、事务等完整管道，就自己建上下文再交给内核。两种写法：

::: code-group

```csharp [经管道执行一段逻辑]
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace Shop.Diagnostics;

public sealed class NightlyReconciler(App app, IServiceScopeFactory scopes)
{
    public async Task<Result> RunAsync(string runId, CancellationToken cancellationToken)
    {
        // 一次调用一个作用域：上下文的 Services 就是它
        await using var scope = scopes.CreateAsyncScope();
        var context = App.CreateContext(
            scope.ServiceProvider,
            new InvocationContextOptions
            {
                Deadline = DateTimeOffset.UtcNow.AddMinutes(10),
                Baggage = new Dictionary<string, string> { [BaggageKeys.Correlation] = runId },
            },
            cancellationToken);

        // 处理器在所有中间件之内执行；不写结果时视为成功
        return await app.InvokeAsync(context, static ctx =>
        {
            ctx.SetOutcome(Result.Success());
            return ValueTask.CompletedTask;
        });
    }
}
```

```csharp [按操作 ID 调用]
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace Shop.Diagnostics;

public sealed class WhoAmIProbe(IServiceScopeFactory scopes)
{
    public async Task<Result<WhoAmIResponse>> RunAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, cancellationToken);
        var invoker = scope.ServiceProvider.GetRequiredService<IOperationInvoker>();

        // 按操作 ID 经完整管道调用：解码、校验、授权、事务与 HTTP 来的调用相同
        return await invoker.InvokeAsync<WhoAmIRequest, WhoAmIResponse>(context, WhoAmI.Id, new WhoAmIRequest());
    }
}
```

:::

`App.CreateContext` 是静态方法：

- `CreateContext(services, cancellationToken)` 建一个不带载体信息的上下文。
- `CreateContext(services, options, cancellationToken)` 带上 `InvocationContextOptions`：`TraceId`、`SpanId`、`TraceFlags`、`Deadline`、`Baggage`，都可省略，`InvocationContextOptions.None` 是全空的一份。只在给了 `TraceId` 时才用 `SpanId` 与 `TraceFlags`；只给 `TraceId` 不给标志时按上游已采样处理。不给 `TraceId` 时并入当前的 W3C Activity，也没有时生成新的 trace-id 与 parent-id、标志为空。
- 令牌总在最后，不设默认值。

`App.InvokeAsync(context, handler)` 只在应用处于服务状态（`Ready` 或 `Degraded`）时接受调用，否则抛 `FrameworkException`（`KERNEL_HOSTING_004`）。它在进入管道前设置 `IInvocationAccessor.Current`，按 Baggage 里的区域安装消息作用域，返回上下文里的结果。`IOperationInvoker` 另有 `ExecuteAsync`，供已经在管道里的代码在当前调用内执行另一个操作，不再经过中间件。执行期间上下文里是这个操作的描述、载荷、请求与响应，执行完放回外层操作的；它失败时整次调用的结果也是失败。

::: warning 嵌套调用必须新建作用域
在一次调用里经管道再发起调用时，一定先 `CreateAsyncScope()`，再用新作用域建上下文。用外层的上下文、它派生的上下文，或以外层 `context.Services` 新建的上下文再进管道，工作单元已经开始过，内层调用以 `PERSISTENCE_VALIDATION_002` 结束、处理器不执行。新作用域里的内层调用有自己的工作单元，成功即自行提交，不随外层回滚，见[工作单元与事务](/persistence/unit-of-work)。
:::

调度子系统的作业已经由 `JobDispatcher` 这样做了，周期任务优先用[作业与计划](/scheduling/jobs)，而不是自己写循环。

### 调用来源

协议适配器与派发器在建上下文时写入一次调用来源 `InvocationOrigin`，之后只读、不跨进程传播：

| `InvocationOrigin` 成员 | 含义 |
| --- | --- |
| `Protocol` | `InvocationProtocols` 的常量：`Http`（`http`）、`Grpc`（`grpc`）、`Mcp`（`mcp`）、`CommandLine`（`cli`）、`Messaging`（`messaging`）、`Job`（`job`）、`Workflow`（`workflow`）、`Webhooks`（`webhooks`） |
| `Target` | HTTP 为方法与路径（含 PathBase，不含查询串），gRPC 为方法全名，MCP 为 tool 名，命令行为操作 ID，消息为主题，作业为作业名，工作流为引擎操作名，Webhook 为接收方类型 |
| `RemoteAddress` | 客户端 IP，不含端口，IPv4 映射的 IPv6 还原为 IPv4；经反向代理时取 `UseForwardedHeaders()` 改写后的值；没有网络对端时为空 |
| `UserAgent`、`Referer` | 对应的请求头，没有时为空 |
| `Route`、`EndpointName` | 匹配到的端点的路由模板与 `WithName` 名字，没有匹配到端点或协议没有端点时为空 |

缓存回源、存储维护这类内部调用没有来源，`FindOrigin()` 返回无值。派生上下文共享同一个来源。

审计事件本身不带来源字段，需要远端地址或 User-Agent 时由应用写进细节：

```csharp
using XiHan.Framework.Auditing.Abstractions.Pipeline;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace Shop.Diagnostics;

public sealed class AuditOriginMiddleware : IPipelineMiddleware
{
    public ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        if (context.FindOrigin().TryGetValue(out var origin))
        {
            context.AddAuditDetail("protocol", origin.Protocol);
            context.AddAuditDetail("target", origin.Target);
            context.AddAuditDetail("remoteAddress", origin.RemoteAddress);
            context.AddAuditDetail("userAgent", origin.UserAgent);
        }

        return nextStep(context);
    }
}
```

在特性里以 `context.AddMiddleware<AuditOriginMiddleware>(PipelineStage.Ingress, Placement.Beginning)` 登记：Ingress 在 Observe 之外，被认证或授权拒绝的调用也带上来源。`AddAuditDetail` 来自审计抽象包，见[审计](/common/auditing#记录调用来源)。

### 调用链深处取上下文

操作与中间件从参数拿上下文；端点里用 `httpContext.FindXiHanContext()`（返回 `Maybe<InvocationContext>`，请求没有经过 `UseXiHan()` 时无值）。调用链深处拿不到参数的服务（领域服务、仓储装饰器、当前用户的包装）注入作用域服务 `IInvocationAccessor`，它的 `Current` 是 `Maybe<InvocationContext>`；注入它的服务自己也要注册为作用域服务（`AddScoped`）：

```csharp
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;

namespace Shop.Diagnostics;

public sealed class CurrentShopper(IInvocationAccessor accessor)
{
    public string? Id => accessor.Current.TryGetValue(out var context)
        ? context.GetSecurity().Principal.Id
        : null;

    public string? TenantId => accessor.Current.TryGetValue(out var context)
        ? context.GetSecurity().Tenant?.Id
        : null;
}
```

- 内核在调用进入管道前设置 `Current`，离开时恢复上一层；同一作用域内的嵌套调用各自看到自己的上下文。
- `Current` 是交给 `App.InvokeAsync` 的那个上下文。中间件派生出的上下文（`WithBaggage`、`WithCancellation`）只沿 `nextStep` 往下传，访问器看不到派生时换掉的 Baggage 与令牌；`Items` 是共享的，安全上下文与结果都读得到。
- 不在调用内（后台任务、作用域刚创建、调用已结束）时为无值，调用方要处理这种情况，不要 `ValueOrThrow()`。
- 访问器不是传播载体：跨进程传递租户、主体等信息由 Baggage 负责。

### Baggage 的传播载体

| 载体 | 入站 | 出站 |
| --- | --- | --- |
| HTTP | `baggage` 头，W3C 格式，值按 URL 解码 | 调用下游 HTTP 服务时用 `HttpInvocation.FormatBaggage(context.Baggage)` 生成头值：只写已登记的键，值按 UTF-8 百分号编码，有孤立的代理项（上下文里只有幂等键可能这样）时抛 `ArgumentException`，不写成 `%EF%BF%BD` |
| gRPC | 同名元数据，取舍同 HTTP | 同 HTTP |
| CloudEvents 消息 | 扩展 `xihantenant`、`xihanprincipal`、`xihancorrelation`、`xihanlocale` | 在调用内发布时发布者自动补齐：租户与主体优先取安全上下文，其次取 Baggage；幂等键不进消息；`traceparent` 见下文。详见[发布与订阅](/messaging/pubsub) |
| 插件协议 | 元数据映射，键名原样，只收已登记的键 | 宿主写给插件的元数据同样只写已登记的键 |
| 命令行 | `--tenant`、`--correlation`、`--locale` 选项 | 进程是链路起点，没有出站 |
| 作业 | 运行 ID 写进 `xihan.correlation` | 作业里发布的消息按消息载体传播 |

调用下游 HTTP 服务时，一并把截止时间传下去：

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Primitives;

namespace Shop.Diagnostics;

public sealed class InventoryClient(HttpClient http)
{
    public async Task<HttpResponseMessage> ReserveAsync(InvocationContext context, string sku, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/inventory/{sku}:reserve");

        // 只写已登记的键；traceparent 由 HttpClient 按当前 Activity 自动写
        var baggage = HttpInvocation.FormatBaggage(context.Baggage);
        if (baggage.Length > 0)
        {
            request.Headers.Add("baggage", baggage);
        }

        // 下游的截止时间不晚于本次调用
        if (context.Deadline is { } deadline)
        {
            request.Headers.Add(HttpInvocation.DeadlineHeader, DeadlineText.Format(deadline));
        }

        return await http.SendAsync(request, cancellationToken);
    }
}
```

`DeadlineText.Format` 写成 UTC、七位小数、`+00:00` 偏移（如 `2026-11-18T03:25:00.0000000+00:00`）；读时 `DeadlineText.TryParse` 按整串匹配，必须带 `T`、秒与偏移。

不传播的东西：`Items`、`Services`、调用来源、安全上下文都只在本进程有效。认证中间件不把主体回写到 Baggage：Baggage 是跨进程传播的载体，不是进程内状态的副本。

### 写给下游的追踪

`context.OutgoingTraceParent()` 返回这次调用写往下游的 `TraceParent`（原语类型，`ToString()` 得到 `00-<trace-id>-<parent-id>-<标志>`）：

- 当前 Activity 就是这次调用的 Span（Observe 阶段的 `xihan.invoke` 或它的子 Span）时，取它的 span-id 与采样位。
- 否则取上下文的 parent-id 与标志：上游「不采样」原样传下去，没有上游时按已采样传下去，交给下游的采样器决定。

消息信封的 `traceparent` 扩展与插件调用的元数据都用这个取法。经 `HttpClient` 调用时不必手写，它按当前 Activity 写 `traceparent`；自己实现的载体（专有的消息通道、RPC）写追踪时用它：

```csharp
var traceparent = context.OutgoingTraceParent().ToString();
```

入站读 `traceparent` 用 `TraceParent.TryParse`：只认 `00-` 开头、小写十六进制、trace-id 与 parent-id 不全为零的写法，不合文法的当作没有给出。

## 进阶与大型项目

- **关联 ID 从入口带到底**：前端或网关在第一次请求时就带上 `baggage: xihan.correlation=<业务单号>`，之后的消息、作业里发布的消息都沿用它，排查一笔订单时按关联 ID 就能找全。网关拿不到业务单号时，可以在 Ingress 阶段用中间件把 trace-id 补成关联 ID（见下文常见问题）。
- **截止时间按预算往下分**：入口设一个总截止时间，调用下游时原样传 `Deadline`，不要每一跳都重新给一个更长的超时。下游先超时、上游还能回复一个有意义的错误。
- **Baggage 只放标识**：键值有 256 个字符的上限，也会进审计与消息信封。不放业务数据、凭据与个人信息；需要更多上下文时放进 `Items`（本进程）或作为请求的一部分传给下游。
- **进程内的自定义键**：模块之间在进程内传值优先用 `ContextItemKey<T>`；只有确实需要「像 Baggage 一样跟着派生上下文走」的字符串才用未登记的 `xihan.*` 键，并记住它不出进程。
- **并行分支**：在一次调用里并行执行几个分支时，各分支用 `WithCancellation` 派生自己的上下文；`Items` 是并发字典，分支可以同时写入，但写同一个键时后写的覆盖先写的。
- **跨服务的多租户**：服务之间调用时租户不靠 HTTP `baggage` 传（入站不收），下游用服务凭据认证后由 Tenant 阶段解析；需要「以某租户身份」调用下游时，按下游的租户解析规则（如请求头、子域名）显式给出，见[租户解析与隔离](/multi-tenancy/resolution)。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `App.CreateContext` + `SetOrigin` + `App.InvokeAsync` | 写自己的协议适配器或派发器：为每次调用新建作用域、建上下文、写入调用来源，再交给管道 |
| `TraceParent.TryParse`、`DeadlineText.TryParse` | 自写载体解析追踪与截止时间，与框架各载体同一条文法 |
| `BaggageKeys.IsRegistered`、`IsAcceptableValue` | 自写载体入站只收已登记的键（`App.CreateContext` 还会丢掉不合的值），出站只写已登记的键 |
| `UnreadableDeadlineLog` | 自写载体读不出调用方给的截止时间时经它限频报告（Preview） |
| `ContextItemKey<T>` + `Find` / `Set` | 能力包在上下文上挂自己的类型化数据 |
| `IInvocationAccessor` | 调用链深处的服务取当前上下文 |
| `IOperationInvoker` | 按操作 ID 发起调用，或在当前调用内执行另一个操作 |

能力包与中间件的完整写法见[能力包与中间件](/extending/feature)；框架自带的适配器怎样映射上下文，见[命令行宿主](/protocols/command-line)、[gRPC](/protocols/grpc) 与 [MCP](/protocols/mcp)。

## 常见问题

### `Deadline` 与 `CancellationToken` 是什么关系

`Deadline` 是绝对时刻，Resilience 阶段的 `DeadlineMiddleware` 据此派生一个在截止时刻触发的令牌并并入 `CancellationToken`。处理器只需要传递 `CancellationToken`；要知道「还剩多久」才读 `Deadline` 或 `RemainingTime(now)`。超时得到 `KERNEL_TIMEOUT_001`，截止时间之前的外部取消得到 `KERNEL_CANCELLED_001`；截止令牌已触发时，下游抛出的取消也一律报超时。

### 我能在中间件里改 Baggage 吗

能，但改的是交给下游的那一份。上下文不可变，`WithBaggage` 派生一个新上下文，把它传给 `nextStep`，之后的中间件与处理器看到新值；上游、宿主与 `IInvocationAccessor.Current` 仍持有原来的上下文。`Items` 两者共享，所以结果、安全上下文照常可见。

```csharp
public sealed class CorrelationDefaultMiddleware : IPipelineMiddleware
{
    public ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        if (context.TryGetBaggage(BaggageKeys.Correlation, out _))
        {
            return nextStep(context);
        }

        // 派生一个带关联 ID 的上下文交给下一步：下游的中间件与处理器看到它，Items 与源上下文共享
        return nextStep(context.WithBaggage(BaggageKeys.Correlation, context.TraceId));
    }
}
```

中间件之间只在本进程传值时，用 `Items`（配合 `ContextItemKey<T>`）更直接。

### `SetOutcome` 写了两次会怎样

后写的覆盖先写的，所以规则是「谁短路谁写，处理器之后不要改写别的阶段写的结果」。只想在没有结果时补一个，用 `SetOutcomeIfMissing`。操作的处理器由内核把返回的 `Result<TResponse>` 写进去，不需要手动调用。

### 请求里带了 `baggage: xihan.tenant=…`，为什么租户没变

HTTP、gRPC、MCP 的网络入站不收 `xihan.tenant` 与 `xihan.principal`，任何客户端都能写这个头，信它就等于让调用方自选租户。租户由认证得到的声明与 Tenant 阶段的解析规则决定，见[租户解析与隔离](/multi-tenancy/resolution)。

### 后台任务里 `IInvocationAccessor.Current` 为什么是无值

后台任务不在任何调用内。要在后台任务里用依赖调用上下文的服务（当前用户、租户隔离的仓储），按[自己发起调用](#自己发起调用)建上下文并经 `App.InvokeAsync` 执行，访问器在调用内就有值了。

### 自定义的 Baggage 键能传到下游服务吗

不能。格式合法的 `xihan.*` 键可以用 `WithBaggage` 加进上下文，但任何载体出站都只写已登记的五个键。要跨服务传的信息放进请求本身，或在规范里登记新键。

## 延伸阅读

- 包参考：[Primitives](/packages/primitives)（`InvocationContext`、`BaggageKeys`、`TraceParent`、`DeadlineText`）、[Kernel](/packages/kernel)（扩展方法、`InvocationOrigin`、`IInvocationAccessor`）、[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Hosting.CommandLine](/packages/hosting-commandline)
- 下一章：[配置模型与选项](/configuration/options)，看 `XiHan:*` 配置节怎样绑定到选项
- 相关：[执行管道](/startup/pipeline)、[审计](/common/auditing)、[日志与可观测性](/common/observability)、[全球化和本地化](/common/localization)
- 概念：[管道与中间件](/concepts/middleware)、[可观测性](/concepts/observability)、[微内核](/concepts/microkernel)
- 官方文档：[.NET 分布式跟踪](https://learn.microsoft.com/zh-cn/dotnet/core/diagnostics/distributed-tracing)
