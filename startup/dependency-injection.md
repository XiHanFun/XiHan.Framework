来源：https://framework.docs.xihanfun.com/startup/dependency-injection

# 依赖注入

这一页讲框架怎样使用 .NET 原生的依赖注入：服务在哪两个位置注册、框架自己登记的类型是什么生命周期、每次调用对应的服务作用域从哪里来，以及在调用之外运行的代码怎样取得作用域服务。读完这页，你能为一个能力包正确地注册单例、作用域服务与中间件，不再在根容器里误解析作用域服务。前置知识是[特性与清单](/startup/features)，依赖注入本身的概念见[依赖注入](/concepts/dependency-injection)。

## 概念

很多框架为了「省事」包装容器：按接口名自动注册、按特性标记扫描、靠属性注入与拦截器实现横切逻辑。代价是注册关系不可见、启动慢、Native AOT 下难以裁剪，排查「这个实现是谁注册的」要翻约定文档。

框架只用 `Microsoft.Extensions.DependencyInjection`，所有注册都是显式写出的一行代码；换实现靠能力图谱选 Provider，横切逻辑走管道中间件。容器只做容器该做的事：

| 需求 | 包装容器的框架常见做法 | 本框架的做法 |
| --- | --- | --- |
| 注册服务 | 按约定扫描程序集、按接口名自动注册 | 在特性的 `Configure` 或 `builder.Services` 里显式写；重复的登记代码由源生成器产出 |
| 换实现 | 后注册覆盖、替换服务 | 加入 Provider 特性，由[能力图谱](/startup/capabilities)选择 |
| 横切逻辑（事务、审计、授权） | 拦截器、动态代理 | [管道中间件](/startup/pipeline)，按阶段排序 |
| 属性注入 | 支持 | 不支持，只用构造函数注入 |
| Native AOT | 反射扫描与动态代理难以裁剪 | 无反射，可裁剪 |

> 图：根容器里是单例；每次调用一个服务作用域，InvocationContext.Services 指向它；调用之外的代码只拿到根容器，要作用域服务就自建作用域

图里的三块就是这一页的主线：根容器里的单例、每次调用一个的服务作用域，以及调用之外只有根容器的代码。

## 快速开始

一个定价能力包：单例的价目表、作用域的折扣计算器，以及一个在构造函数里注入计算器的操作。

::: code-group

```csharp{7-9} [PricingFeature.cs（节选）]
public sealed class PricingFeature : IFeature
{
    // 清单只依赖 kernel.hosting，字段见「特性与清单」

    public void Configure(FeatureContext context)
    {
        // 价目表全局一份；折扣计算器每次调用一份，可以安全地依赖其他作用域服务
        context.Services.AddSingleton<PriceList>();
        context.Services.AddScoped<DiscountCalculator>();
        context.AddGeneratedOperations();
    }
}
```

```csharp [Pricing.cs]
namespace Shop.Pricing;

public sealed class PriceList
{
    public decimal UnitPrice(string sku) => 10m;
}

public sealed class DiscountCalculator(PriceList prices, TimeProvider clock)
{
    // 周末九折：时间来自容器里的 TimeProvider，测试可替换
    public decimal Quote(string sku, int quantity)
    {
        var total = prices.UnitPrice(sku) * quantity;
        var day = clock.GetUtcNow().DayOfWeek;
        return day is DayOfWeek.Saturday or DayOfWeek.Sunday ? total * 0.9m : total;
    }
}
```

```csharp [CreateQuote.cs]
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace Shop.Pricing;

[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http)]
public sealed class CreateQuote(DiscountCalculator calculator) : IOperation<QuoteRequest, QuoteResponse>
{
    public const string Id = "quotes.create";

    public ValueTask<Result<QuoteResponse>> HandleAsync(QuoteRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new QuoteResponse(request.Sku, calculator.Quote(request.Sku, request.Quantity))));
}

public sealed record QuoteRequest(string Sku, int Quantity);

public sealed record QuoteResponse(string Sku, decimal Total);
```

:::

请求与响应类型登记进项目的 `JsonSerializerContext`（写法与[特性与清单](/startup/features#快速开始)的示例相同），`Program.cs` 里 `UseFeature<PricingFeature>()` 并 `MapXiHanOperations()`。运行后：

```bash
curl -s -X POST localhost:5000/quotes -H "Content-Type: application/json" -d '{"sku":"widget","quantity":3}'
```

```json
{"sku":"widget","total":30}
```

每次请求解析一个新的 `CreateQuote` 与 `DiscountCalculator`，`PriceList` 全程只有一个实例。

## 详细用法

### 原生容器，显式注册

框架不包装容器，不扫描程序集，没有按接口或特性自动注册的约定，也没有属性注入与拦截器。服务在两个位置注册：

| 位置 | 适用 |
| --- | --- |
| 特性的 `Configure(FeatureContext context)` 里的 `context.Services` | 属于某个能力包的服务：仓储、处理器、领域服务、选项 |
| 应用入口的 `builder.Services` | 应用级的宿主设置：消息目录、JSON 选项、ASP.NET Core 服务 |

两者是同一个 `IServiceCollection`。`AddXiHan` 的回调结束时内核立即按能力图谱的拓扑顺序调用各特性的 `Configure`，因此被依赖的特性先完成注册；`builder.Services` 上的注册在 `AddXiHan` 之前或之后写都可以，容器在宿主 `Build()` 时才构建。

源生成器产出的登记代码同样要显式调用：`Kernel.Generators` 生成 `context.AddGeneratedOperations()`，`Persistence.Generators` 生成 `context.Services.AddGeneratedRepositories()`。生成器只省去手写登记，不改变「显式调用才生效」的规则。

替换某个能力的实现不靠覆盖容器注册，而是加入另一个 Provider 特性，由能力图谱选择，见[能力图谱与 Provider](/startup/capabilities)。

### 框架登记的生命周期

| 类型 | 生命周期 | 登记方 |
| --- | --- | --- |
| 操作（`IOperation<TRequest, TResponse>` 的实现） | 作用域 | `FeatureContext.AddOperation`（`TryAddScoped`），每次调用解析一个新实例 |
| 按类型登记的管道中间件 | 单例 | `FeatureContext.AddMiddleware<T>` 以 `TryAddSingleton` 登记；应用经 `ConfigurePipeline` 登记的，由 `AppBuilder.Build()` 同样补登记 |
| `IInvocationAccessor` | 作用域 | 内核 |
| `IOperationInvoker` | 单例 | 内核（`TryAdd`），按操作 ID 调用操作 |
| `App`、`ResolvedGraph`、`KernelOptions`、`NodeRoles`、`OperationRegistry`、`PermissionRegistry` | 单例 | 内核 |
| `TimeProvider` | 单例 | 内核在宿主没有注册时补 `TimeProvider.System` |
| `ILoggerFactory`、`IAuditSink` | 单例 | 内核在宿主没有注册时补空实现 |
| `OutboundAddressOptions`、`OutboundAddressPolicy`、`UnreadableDeadlineLog` | 单例 | 内核（`TryAdd`），预览级 |
| `StartupBannerOptions` | 单例 | 宿主包与内核（`TryAdd`），见[启动 Banner](/startup/bootstrap#启动-banner) |

操作是作用域服务，构造函数可以直接注入仓储、工作单元、`IMessagePublisher` 这类作用域服务；中间件是单例，构造函数只能依赖单例服务，作用域服务要在 `InvokeAsync` 里取，见下文。框架的补登记都用 `TryAdd*`，应用先注册的实现不被覆盖。

### 中间件只能依赖单例

中间件以单例登记，构造函数只能依赖单例服务；需要作用域服务时，在 `InvokeAsync` 里从 `context.Services`（本次调用的作用域服务提供器）取得：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace Shop.Pricing;

public sealed class PriceAuditMiddleware(TimeProvider clock) : IPipelineMiddleware
{
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        // 作用域服务按调用解析，不进构造函数
        var calculator = context.Services.GetRequiredService<DiscountCalculator>();
        var startedAt = clock.GetUtcNow();
        await nextStep(context);
    }
}
```

中间件每次调用都从 `context.Services` 解析：应用已经按别的生命周期注册过（比如按作用域注册）就沿用它的注册，那时构造函数也能注入作用域服务，代价是每次调用都新建实例。按实例登记（`UseInstance`）的中间件不进容器。登记方式、写法与阶段见[执行管道](/startup/pipeline#登记中间件)。

### 调用作用域

每次调用对应一个服务作用域：

| 入口 | 作用域 |
| --- | --- |
| ASP.NET Core 宿主经 `UseXiHan()` 接入的请求 | 沿用请求作用域 `HttpContext.RequestServices` |
| MCP 的每个 `tools/call` | 每次调用一个（HTTP 端点在请求作用域里再建一个，不与外层共享工作单元） |
| 命令行宿主 | 每条命令一个 |
| 消息派发 | 每条消息一个 |
| 作业派发 | 每次运行一个 |
| 测试基座 `TestHost` | 每次调用一个 |

`InvocationContext.Services` 就是这个作用域的服务提供器，同一次调用里的操作、仓储、工作单元共享它。

### 在作用域之外用服务

在调用之外运行的代码（`IHostedFeature.StartAsync`、后台循环、单例服务里的定时任务）没有调用作用域，拿到的是根容器。需要作用域服务时自己创建：

```csharp
using Microsoft.Extensions.DependencyInjection;

namespace Shop.Pricing;

public sealed class PriceListRefresher(IServiceScopeFactory scopes)
{
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var calculator = scope.ServiceProvider.GetRequiredService<DiscountCalculator>();
        await Task.CompletedTask;
    }
}
```

这样的作用域只是容器作用域，不经管道：认证、租户、事务都不生效。在里面使用仓储还要自己开启工作单元，写法见[工作单元与事务](/persistence/unit-of-work)。要让这段代码经过完整管道，改为建调用上下文并调用 `App.InvokeAsync`，见[调用上下文](/startup/invocation-context#自己发起调用)。

### 取得当前调用的上下文

操作与中间件通过参数拿到 `InvocationContext`。调用链深处不方便传参的服务注入作用域服务 `IInvocationAccessor`，自己也注册为作用域服务（`AddScoped`）；写法与不在调用内时的无值处理见[调用上下文](/startup/invocation-context#调用链深处取上下文)。

### 时间与测试替身

需要当前时间的代码注入 `TimeProvider`，不直接读 `DateTimeOffset.UtcNow`。截止时间、缓存过期、调度与租约都基于容器里的 `TimeProvider`，测试里注册 `Microsoft.Extensions.TimeProvider.Testing` 的 `FakeTimeProvider` 就能控制时间推进；上面的 `DiscountCalculator` 因此可以在测试里把时间拨到周末验证折扣。测试宿主与特性桩见[单元与集成测试](/testing/basics)。

## 进阶与大型项目

- **服务归属跟着特性走**：属于某个模块的服务都在这个模块的特性里注册，`Program.cs` 只留宿主级设置。拆部署、裁剪模块时删一行 `UseFeature` 就够，不会留下孤儿注册。
- **跨模块只依赖契约**：模块 A 用模块 B 的服务时，A 注入 B 契约程序集里的接口，实现由 B 的特性注册；A 的清单 `Requires` B 提供的能力，确保 B 在图谱里且先完成注册。
- **选项类**：模块的选项用 `record` + `FromConfiguration(IConfiguration)` 读配置、以单例登记，与内核 `KernelOptions` 的做法一致，非法值在装配期就抛出。写法见[配置模型与选项](/configuration/options)。
- **作用域校验**：开发环境打开 `ValidateScopes`（ASP.NET Core 开发环境默认打开，`TestHost` 也打开），在根容器里误解析作用域服务立即报错，而不是悄悄变成单例。
- **容量有界**：单例里的缓存、队列、注册表都要有上限，长期运行的服务不能无界增长。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `FeatureContext.Services` | 能力包注册自己的服务 |
| `TryAdd*` 先注册 | 应用在 `AddXiHan` 之前注册 `TimeProvider`、`ILoggerFactory`、`IAuditSink`、`StartupBannerOptions` 等，内核不覆盖 |
| `IPipelineMiddleware` | 横切逻辑的唯一位置；需要作用域服务时从 `context.Services` 取 |
| `IInvocationAccessor` | 调用链深处取当前上下文 |
| 源生成器 | `Kernel.Generators` 与 `Persistence.Generators` 产出登记代码，见 [Kernel.Generators](/packages/kernel-generators) |

## 常见问题

### 我习惯用 Autofac 或别的容器，能换吗

框架只依赖 `IServiceCollection` 与 `IServiceProvider` 抽象，宿主换容器工厂在理论上可行，但框架不测试、不保证第三方容器的作用域与释放语义。建议保持原生容器；原生容器缺少的能力（如装饰器）用显式的工厂委托或管道中间件实现。

### 为什么我的服务在 `StartAsync` 里解析失败

`StartAsync` 收到的是根容器。作用域服务在根容器里解析，开了作用域校验时直接抛出，没开时会变成事实上的单例并在应用停止前不释放。按[在作用域之外用服务](#在作用域之外用服务)自建作用域，或把该服务改成单例。

### 同一个接口注册了两次，哪一个生效

与 .NET 容器一致：解析单个服务取最后注册的，解析 `IEnumerable<T>` 得到全部。框架自己的补登记用 `TryAdd*`，不会覆盖应用先注册的实现；但框架不建议用「后注册覆盖」替换能力实现，那是 Provider 的工作。

### 操作里能注入 `HttpContext` 吗

不建议。操作是协议无关的契约，同一份代码也会从 gRPC、MCP、命令行、消息被调用。请求信息已经翻译进 `InvocationContext`（追踪、截止时间、Baggage、调用来源、安全上下文），从参数里读即可；确实只在 HTTP 下才有的信息放在端点里处理，见[端点里使用框架](/web/endpoints)。

### 怎样在单元测试里拿到一个独立的 `InvocationContext`

`XiHan.Framework.Testing` 的 `TestInvocationContext.Create(...)` 给不需要宿主的单元测试一个独立的调用上下文；要走完整管道则用 `TestHost.StartAsync(...)` 装配并调用，见[单元与集成测试](/testing/basics)。

## 延伸阅读

- 包参考：[Kernel](/packages/kernel)、[Primitives](/packages/primitives)、[Testing](/packages/testing)
- 下一页：[执行管道](/startup/pipeline)，看中间件怎样按阶段排序并取用作用域服务
- 扩展：[工作单元与事务](/persistence/unit-of-work)、[单元与集成测试](/testing/basics)
- 概念：[依赖注入](/concepts/dependency-injection)、[中间件](/concepts/middleware)
- 官方文档：[.NET 依赖注入](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/dependency-injection)、[服务生存期](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/dependency-injection#service-lifetimes)
