来源：https://framework.docs.xihanfun.com/concepts/aop

# 面向切面编程

这一页讲横切关注点与面向切面编程（AOP）是什么、把横切代码「织」进程序的几种方式各有什么取舍，以及本框架为什么用固定阶段的管道中间件和编译期源生成器处理横切关注点，而不用运行时代理拦截。读完你能为一项横切逻辑选对位置：中间件、显式装饰器还是契约上的声明。

## 是什么

**横切关注点**是那些几乎每个业务功能都要、却又不属于任何一个业务功能的逻辑：日志与追踪、认证与授权、请求校验、事务、缓存、重试、审计。它们如果直接写进业务代码，会出现两个问题：同样的代码**分散**在几十个地方，一个业务方法里又**混杂**着好几种基础设施代码，读的人分不清哪一行是业务。

**面向切面编程**把每一项横切关注点收拢成一个独立的单元，叫**切面**，再由某种机制把它自动放到该去的地方。几个常见术语：

| 术语 | 含义 |
| --- | --- |
| 连接点 | 程序里可以插入横切代码的位置，比如一次方法调用、一次请求处理 |
| 切入点 | 选出连接点的规则，比如「所有标了某个特性的方法」「所有经过管道的调用」 |
| 通知 | 在连接点执行的横切代码，分前置、后置与环绕 |
| 切面 | 切入点加通知：在哪里、做什么 |
| 织入 | 把切面放进程序的过程，可以发生在运行时、编译时或调用入口处 |

## 织入方式

> 图：三种织入方式把横切代码放在不同的地方：运行时生成的代理里、编译产物里、统一调用入口的管道里

- **运行时代理与拦截器**：运行时为目标类型生成一个代理，调用先经过代理里的拦截器，再到达真正的实现。.NET 自带的 `DispatchProxy` 能为接口生成代理，第三方动态代理库还能代理虚方法。粒度可以细到每个方法，但代理只能拦截接口或虚方法，类内部的自调用拦截不到；生成代理要用反射或在运行时生成类型，与 Native AOT 和裁剪相冲突；哪个方法上挂了哪些拦截器、按什么顺序执行，读代码看不出来。
- **编译期织入**：在编译阶段把横切代码写进产物。一种是编译后改写 IL；另一种是 Roslyn 源生成器，它不改你写的代码，只在编译时添加新代码，比如按标注生成登记代码或元数据。运行时没有额外机制，对 Native AOT 友好，代价是要能查看生成的结果。
- **管道中间件**：当所有调用都经过同一个入口时，横切代码直接写成入口处的中间件。粒度是「每一次调用」而不是「每一个方法」，顺序在一处排定，见[管道与中间件](/concepts/middleware)。
- **显式装饰器**：手写一个实现同一接口的包装类，在注册时把它套在原实现外面。没有任何魔法，只对被包的那个服务生效。

| 方式 | 粒度 | 运行时机制 | Native AOT | 顺序是否看得见 |
| --- | --- | --- | --- | --- |
| 运行时代理与拦截器 | 方法 | 反射或动态生成类型 | 不友好 | 分散在标注与注册里 |
| 编译期织入 | 方法或类型 | 无 | 友好 | 要看生成的代码 |
| 管道中间件 | 一次调用 | 委托链 | 友好 | 集中在一处，可以打印 |
| 显式装饰器 | 一个服务 | 无 | 友好 | 写在注册代码里 |

## 优点与代价

| 优点 | 代价 |
| --- | --- |
| 横切逻辑只写一次，改策略只改一处 | 有些行为在业务代码里看不见，要知道切面存在才找得到 |
| 业务代码只剩业务 | 多个切面作用于同一处时，先后顺序容易出错 |
| 策略统一：所有调用都按同一规则认证、记录 | 调用栈变深，调试要穿过切面 |
| 切面可以单独测试 | 运行时代理有性能开销，也妨碍 AOT 与裁剪 |

## 适用与不适用

适合做成切面的：在很多地方以同一策略出现的逻辑，比如每次调用都要记录追踪、校验权限、开启事务。

不适合的：

- 只在一两个地方出现的逻辑，直接写在那里更清楚。
- 因操作而异的业务规则，比如「金额超过一万要二次审批」，它属于业务，藏进切面只会让人找不到。
- 你无法从代码或工具里看到「它到底作用在哪里」的织入方式，出了问题很难排查。

## 怎么取舍

按以下顺序考虑：

1. **有统一的调用入口，就用管道中间件**。HTTP 管道、消息总线、操作调用器都是这样的入口。
2. **只针对某一个服务**，比如给一个外部汇率接口加缓存或重试，用**显式装饰器**，在注册时写出来。
3. **需要按类型或成员上的标注产出代码或元数据**，用**源生成器**，在编译期完成。
4. **运行时代理放在最后**：只有前三种都做不到、又能接受它对 AOT 与可读性的影响时才用。

## 本框架怎么落地

### 没有运行时代理与拦截器

框架不为你的服务生成代理，也没有登记拦截器的入口：服务都在特性的 `Configure` 里显式注册，容器就是原生的 `Microsoft.Extensions.DependencyInjection`。原语层与内核里调用反射 API 会被分析器 XH0005 报成编译错误；框架包默认按 Native AOT 兼容构建，例外只在接外部设施的 Provider、插件相关的包与开发期工具上。

如实地说，框架源码里有两处用到了「拦截器」，都是第三方库自己管道上的钩子，作用在 Provider 内部，不作用于你的代码：进程外插件宿主用 gRPC 的拦截器在插件通道上附加与核对会话令牌；EF Core Provider 用 EF Core 的查询表达式拦截器在 SQLite 上统一字符串匹配的翻译。

### 横切关注点落在哪个阶段

每一项横切关注点在固定的阶段里有一个中间件，阶段的顺序由规范规定：

| 横切关注点 | 阶段 | 提供中间件的包 |
| --- | --- | --- |
| 追踪、指标、日志 | `Observe` | 内核 `ObserveMiddleware` |
| 审计 | `Observe`（阶段末尾） | `Auditing.*` |
| 截止时间、熔断、限流、并发上限 | `Resilience` | 内核 `DeadlineMiddleware`、`ResilienceMiddleware`；配置了分区限流规则时另有缓存 Provider 的限流中间件 |
| 认证 | `Authenticate` | `Security.*` |
| 租户解析 | `Tenant` | `MultiTenancy.*` |
| 授权 | `Authorize` | `Security.*` |
| 请求校验 | `Validate` | 内核 `ValidationMiddleware` |
| 幂等去重 | `Idempotency` | `Caching.*` |
| 事务与提交前派发领域事件 | `Transaction` | `Persistence.*` |

你自己的切面也写成中间件。比如对所有调用记录慢调用，不论它来自 HTTP、gRPC、MCP 还是消息：

```csharp
public sealed partial class SlowCallLogMiddleware(TimeProvider clock, ILogger<SlowCallLogMiddleware> logger) : IPipelineMiddleware
{
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        var started = clock.GetTimestamp();
        await nextStep(context);

        var elapsed = clock.GetElapsedTime(started);
        if (elapsed > TimeSpan.FromSeconds(1) && context.FindOperation().TryGetValue(out var operation))
        {
            LogSlowCall(logger, operation.Id, elapsed.TotalMilliseconds);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Operation {OperationId} took {ElapsedMilliseconds} ms")]
    private static partial void LogSlowCall(ILogger logger, string operationId, double elapsedMilliseconds);
}

// 在特性的 Configure 里：放在 Observe 阶段末尾，内核的观测中间件之后、认证之前
context.AddMiddleware<SlowCallLogMiddleware>(PipelineStage.Observe, Placement.End);
```

### 声明式的部分在编译期处理

很多框架用「方法上加一个特性，代理在运行时读它」来实现声明式的切面。本框架把这类声明放在操作契约上，由源生成器在编译期读出来：

- `[Operation(Id, Permission = "orders.write")]` 写在操作类上。`Kernel.Generators` 在编译期生成登记代码，以及请求、响应的 JSON Schema（`[Required]`、`[Range]`、`[StringLength]` 折进 Schema）；运行时 `Authorize` 阶段按契约里的权限码判定，`Validate` 阶段按 Schema 校验请求。没有代理，也没有运行期反射。
- `Persistence.Generators` 从实体类生成仓储登记、EF Core 实体登记，以及软删除与多租户的过滤规约。

操作成功之后要统一改写响应（比如按字段脱敏），实现 `IOperationResponseFilter` 并注册进容器：成功响应写进上下文之前按登记顺序经过它，各协议编码拿到的都是过滤后的结果，见 [Kernel 包参考](/packages/kernel)。

### 只针对一个服务时，写显式装饰器

原生容器没有装饰器 API，用工厂委托把包装写出来：

```csharp
public sealed class MemoizedExchangeRates(HttpExchangeRates inner) : IExchangeRates
{
    private readonly ConcurrentDictionary<string, decimal> _rates = new(StringComparer.Ordinal);

    public async ValueTask<decimal> GetAsync(string currency, CancellationToken cancellationToken)
    {
        if (_rates.TryGetValue(currency, out var rate))
        {
            return rate;
        }

        rate = await inner.GetAsync(currency, cancellationToken);
        _rates[currency] = rate;
        return rate;
    }
}

// 在特性的 Configure 里：包在哪里、包几层，都写在注册代码上
context.Services.AddSingleton<HttpExchangeRates>();
context.Services.AddSingleton<IExchangeRates>(static services => new MemoizedExchangeRates(services.GetRequiredService<HttpExchangeRates>()));
```

示例里的字典没有上限，只为说明装饰器的写法；真实的缓存要有容量与过期，用缓存子系统，见[缓存读写](/caching/basics)。

### 为什么这样选

- **顺序确定、可以打印**。管道阶段的名字与顺序由规范规定，同阶段的排序规则写死，启动日志与 `pipeline` 命令打印最终顺序；运行时代理的执行顺序散落在标注与注册里。
- **与协议无关**。同一个中间件对 HTTP、gRPC、MCP、命令行、消息与作业都生效；运行时代理只作用于从容器里解析出来的对象。
- **Native AOT 与裁剪**。中间件是普通类，源生成器的产物是普通代码，运行时不生成类型。
- **跨语言一致**。规范定义的是阶段与排序规则，各语言 SDK 的管道用同样的阶段名；「运行时为类生成代理」没法写成语言中立的规范。
- **代价**：粒度是「一次调用」，不能对任意方法织入。只对部分操作生效的逻辑要在中间件里读操作描述自己判断；服务内部的横切逻辑要写显式装饰器。

## 何时该用，何时不该用

- **对所有调用成立的横切逻辑**：写成管道中间件，按要看到什么选阶段。
- **跟某个操作的契约相关**：用契约上已有的声明（权限码、暴露的协议、稳定性），或在中间件里读 `context.FindOperation()`。
- **只针对一个服务**：显式装饰器，用工厂委托注册。
- **不要把业务规则藏进切面**：因操作而异的规则写在操作的处理器里。
- **不建议在应用里引入动态代理库来织入**：它绕开了管道的排序与打印，妨碍 Native AOT，框架也不测试它与调用作用域的配合。

## 延伸阅读

- 站内：[执行管道](/startup/pipeline)、[操作契约](/web/operations)、[数据校验](/web/validation)、[Kernel.Generators](/packages/kernel-generators)、[Persistence.Generators](/packages/persistence-generators)、[管道与中间件](/concepts/middleware)、[依赖注入与控制反转](/concepts/dependency-injection)
- [源生成器](https://learn.microsoft.com/zh-cn/dotnet/csharp/roslyn-sdk/source-generators-overview)、[Native AOT 部署](https://learn.microsoft.com/zh-cn/dotnet/core/deploying/native-aot/)、[DispatchProxy 类](https://learn.microsoft.com/zh-cn/dotnet/api/system.reflection.dispatchproxy)（Microsoft Learn）
- [gRPC 拦截器](https://learn.microsoft.com/zh-cn/aspnet/core/grpc/interceptors)、[EF Core 拦截器](https://learn.microsoft.com/zh-cn/ef/core/logging-events-diagnostics/interceptors)（Microsoft Learn）
- [面向切面的程序设计](https://zh.wikipedia.org/wiki/面向切面的程序设计)、[横切关注点](https://zh.wikipedia.org/wiki/横切关注点)、[修饰模式](https://zh.wikipedia.org/wiki/修饰模式)（维基百科）
