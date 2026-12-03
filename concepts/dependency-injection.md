来源：https://framework.docs.xihanfun.com/concepts/dependency-injection

# 依赖注入与控制反转

这一页讲控制反转与依赖注入是什么、三种服务生命周期怎么选、为什么服务定位是反模式，以及本框架怎样只用 .NET 原生容器、在特性的 `Configure` 里显式登记服务。读完你能判断一个类该不该交给容器、该给它什么生命周期，也知道在本框架里该把注册写在哪里。

## 是什么

**控制反转**（Inversion of Control，IoC）说的是流程由谁掌握。调用一个库时，是你的代码去调它；用一个框架时反过来，你写好处理器、中间件这些片段，什么时候创建、什么时候调用由框架决定。ASP.NET Core 调你的端点、本框架的管道调你的操作，都是控制反转。

**依赖注入**（Dependency Injection，DI）是控制反转最常见的一种落法，只管一件事：一个对象需要的协作者，不由它自己创建，也不由它自己去找，而是由外部在构造它的时候交进来。负责「交进来」的通常是 **DI 容器**：你先登记「哪个契约用哪个实现、活多久」，之后容器按构造函数的参数递归地把整棵对象树建出来，并在合适的时候释放它们。

这几个词经常混在一起，分开看各说一件事：

| 术语 | 回答的问题 |
| --- | --- |
| 控制反转 | 流程由谁掌握：框架调用你的代码 |
| 依赖反转原则 | 依赖指向哪里：高层与低层都依赖抽象，而不是高层依赖低层的具体实现 |
| 依赖注入 | 依赖怎么到手：由外部在构造时传入 |
| DI 容器 | 谁来做注入：登记、解析、管理生命周期的工具 |

> 图：左边由类自己创建依赖，换实现与写测试都要改它；右边由组合根决定实现与寿命，类只声明自己需要什么

下面是不依赖任何框架的最小例子：`OrderService` 只在构造函数里声明自己要什么，用哪个实现、活多久由入口处的「组合根」一次决定。

```csharp
public interface IOrderStore
{
    Task SaveAsync(Order order, CancellationToken cancellationToken);
}

public sealed class SqlOrderStore : IOrderStore
{
    public Task SaveAsync(Order order, CancellationToken cancellationToken) => Task.CompletedTask;
}

// 依赖写在构造函数上，由外部交进来
public sealed class OrderService(IOrderStore store, TimeProvider clock)
{
    public async Task<DateTimeOffset> PlaceAsync(Order order, CancellationToken cancellationToken)
    {
        await store.SaveAsync(order, cancellationToken);
        return clock.GetUtcNow();
    }
}

// 组合根：在一处决定用哪个实现、活多久
var services = new ServiceCollection();
services.AddSingleton(TimeProvider.System);
services.AddScoped<IOrderStore, SqlOrderStore>();
services.AddScoped<OrderService>();

// 打开作用域校验：单例误依赖作用域服务时立即报错
await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
await using var scope = provider.CreateAsyncScope();
var orders = scope.ServiceProvider.GetRequiredService<OrderService>();
```

## 解决什么问题

- **换实现不动调用方**。`SqlOrderStore` 换成别的存储，只改组合根里的一行，`OrderService` 一个字不改。
- **能测试**。测试里传一个内存版的 `IOrderStore` 和可拨动的 `TimeProvider`，不连数据库、不等真实时间。
- **生命周期有人管**。什么时候创建、什么时候调用 `Dispose`，由容器按登记的生命周期统一处理，不靠每个调用方自己记得释放。
- **依赖看得见**。构造函数就是一份依赖清单；参数多到七八个，通常说明这个类承担的事太多，该拆了。

## 三种生命周期

`Microsoft.Extensions.DependencyInjection` 有三种生命周期，区别在于「多久换一个新实例」：

| 生命周期 | 登记方法 | 实例个数 | 何时释放 | 适合 |
| --- | --- | --- | --- | --- |
| 单例 | `AddSingleton` | 整个容器一个 | 根容器释放时，也就是应用停止时 | 无状态或线程安全的共享服务：价目表、客户端、`TimeProvider` |
| 作用域 | `AddScoped` | 每个作用域一个 | 作用域结束时 | 只在一次请求或一次调用里共享的状态：工作单元、仓储、与当前调用相关的服务 |
| 瞬时 | `AddTransient` | 每次解析一个 | 由容器创建的可释放实例随所在作用域结束释放，从根容器解析的要等应用停止 | 轻量、没必要共享的服务 |

> 图：单例全程一个，作用域服务每次调用一个，瞬时服务每次解析一个；寿命长的不能持有寿命短的

规则只有一条：**寿命长的不能持有寿命短的**。单例的构造函数里注入作用域服务，那个作用域实例会被单例一直攥着，跨调用共享状态、迟迟不释放，这叫「捕获依赖」。容器打开作用域校验时会直接报错，ASP.NET Core 在开发环境里默认就打开了它。

拿不准用哪个时：无状态又线程安全就用单例；带着「这一次调用」的状态就用作用域；瞬时留给确实需要每次一个新实例的场合。

## 注入方式

| 方式 | 写法 | 何时用 |
| --- | --- | --- |
| 构造函数注入 | 依赖作为构造参数 | 默认选择；`Microsoft.Extensions.DependencyInjection` 自动注入的就是这一种 |
| 方法注入 | 依赖作为方法参数 | ASP.NET Core 的最小 API 处理器参数、约定式中间件 `InvokeAsync` 的参数 |
| 属性注入 | 容器创建对象后给可写属性赋值 | 原生容器不支持；它让依赖变成「可能没被赋值」的隐式状态，不建议 |

## 服务定位是反模式

服务定位（Service Locator）指的是类拿到容器本身（`IServiceProvider`），在方法里自己去取依赖。它看起来也「解耦」了，但把依赖藏进了方法体：

::: code-group

```csharp [服务定位：不推荐]
public sealed class ReportServiceLocated(IServiceProvider services)
{
    public string Title()
    {
        // 签名上看不出它需要 TimeProvider；容器里没有时到运行这一行才失败
        var clock = services.GetRequiredService<TimeProvider>();
        return $"日报 {clock.GetUtcNow():yyyy-MM-dd}";
    }
}
```

```csharp [构造注入：推荐]
public sealed class ReportService(TimeProvider clock)
{
    // 依赖一眼可见；测试时直接传一个替身进来
    public string Title() => $"日报 {clock.GetUtcNow():yyyy-MM-dd}";
}
```

:::

问题在于：依赖不可见，缺了要到运行那一行才报错；测试必须先搭一个容器；生命周期错误（单例里取作用域服务）也被藏住。

但「从容器里取服务」本身不是错，错在业务代码这样做。有几处是它的正当位置：组合根本身；注册时的工厂委托；以及在不同寿命之间搭桥的基础设施，比如单例中间件在每次调用时从本次调用的作用域里取作用域服务、后台循环自己创建作用域。判断标准是：**业务类不注入 `IServiceProvider`**。

## 优点与代价

| 优点 | 代价 |
| --- | --- |
| 实现可替换，调用方不动 | 多一层间接：从调用处跳到实现要多看一眼注册 |
| 测试可以注入替身 | 漏注册要到容器构建或解析时才发现（`ValidateOnBuild` 能提前） |
| 生命周期与释放集中管理 | 生命周期选错会出捕获依赖这类隐蔽问题 |
| 依赖写在签名上，类的职责一目了然 | 容易过度：为每个类都抽一个接口、登记一遍 |
| 配合框架实现控制反转 | 容器的「魔法」（扫描、属性注入、拦截）越多，注册关系越难看清 |

## 适用与不适用

适合交给容器的：

- 访问外部资源的服务：数据库、HTTP 客户端、文件、时钟、消息。
- 需要在不同环境或测试里换实现的服务。
- 应用服务、操作处理器、中间件这类由框架创建并调用的片段。

不必交给容器的：

- 实体、值对象、请求与响应这类数据类型，直接 `new`。
- 没有状态、没有外部依赖的纯函数与静态工具。
- 一次性的脚本与很小的工具，手动 `new` 更直接。

也不要为了「将来可能替换」给每个类抽接口。只在需要替换、需要隔离边界或需要测试替身的地方抽。

## 怎么取舍

| 做法 | 依赖可见 | 可替换 | 生命周期管理 | 适合 |
| --- | --- | --- | --- | --- |
| 类里自己 `new` | 否 | 否 | 调用方自己管 | 数据类型、纯函数 |
| 手动组合：入口处手工 `new` 好整棵对象树 | 是 | 是 | 手工 | 依赖不多的小工具、库的示例 |
| DI 容器 | 是 | 是 | 容器统一管 | 绝大多数应用 |
| 服务定位 | 否 | 是 | 容器管，但错误被隐藏 | 只用于组合根与基础设施的桥接 |

选择建议：.NET 应用直接用宿主自带的 `Microsoft.Extensions.DependencyInjection`，它已经内置在通用宿主与 ASP.NET Core 里；坚持构造函数注入；第三方容器的高级能力（按约定扫描、属性注入、拦截器）在确实需要时再引入，并清楚它们让什么变得不可见。

## 本框架怎么落地

框架只用 `Microsoft.Extensions.DependencyInjection`，内核只依赖它的抽象包，不包装容器：

- **注册只在两个位置**。属于某个能力包的服务写在特性 `Configure(FeatureContext context)` 的 `context.Services` 里；宿主级的设置（JSON 选项、ASP.NET Core 服务）写在应用入口的 `builder.Services` 里。两者是同一个 `IServiceCollection`，内核按能力图谱的拓扑顺序调用各特性的 `Configure`，被依赖的特性先注册。
- **不扫描、不靠约定**。没有按接口名或标记接口自动注册，没有属性注入，也没有拦截器。源生成器产出的登记代码同样要显式调用：`Kernel.Generators` 生成 `context.AddGeneratedOperations()`，`Persistence.Generators` 生成 `context.Services.AddGeneratedRepositories()`。哪些东西进了容器，读 `Configure` 就知道。
- **框架自己登记的生命周期是固定的**。操作（`IOperation<TRequest, TResponse>` 的实现）是作用域服务，每次调用一个新实例；管道中间件是单例；`IInvocationAccessor` 是作用域服务；`App` 与 `TimeProvider` 等是单例。
- **每次调用一个作用域**。ASP.NET Core 宿主沿用请求作用域，命令行宿主、消息派发、作业派发与测试基座为每次调用各建一个；`InvocationContext.Services` 就是这个作用域的服务提供器。
- **换实现不靠覆盖注册**。要换掉某个能力的实现，加入另一个 Provider 特性，由能力图谱选择，见[能力图谱与 Provider](/startup/capabilities#选择-provider)。

一个能力包里，生命周期与注入写起来是这样：

```csharp
public sealed class PricingFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.shop.pricing",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(PricingFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        // 每一条注册都写在这里，没有扫描、没有标记接口
        context.Services.AddSingleton<PriceList>();          // 全应用一份
        context.Services.AddScoped<DiscountCalculator>();    // 每次调用一份
        context.AddGeneratedOperations();                    // 生成器产出的登记代码，同样要显式调用
    }
}

// 操作是作用域服务：每次调用解析一个新实例，构造函数里直接要依赖
[Operation(Id, Stability = Stability.Preview, Expose = Expose.Http)]
public sealed class CreateQuote(DiscountCalculator calculator) : IOperation<QuoteRequest, QuoteResponse>
{
    public const string Id = "quotes.create";

    public ValueTask<Result<QuoteResponse>> HandleAsync(QuoteRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new QuoteResponse(request.Sku, calculator.Quote(request.Sku, request.Quantity))));
}
```

请求与响应类型要登记进项目的 `JsonSerializerContext`，完整可运行的写法（含 `PriceList`、`DiscountCalculator` 与运行结果）见[依赖注入](/startup/dependency-injection#快速开始)。

## 何时该用，何时不该用

在本框架里：

- **该用 `context.Services`**：仓储、领域服务、处理器、选项这类属于某个能力包的服务，跟着特性走，特性不装配它们就不进容器。
- **该用 `builder.Services`**：消息目录、JSON 选项、ASP.NET Core 自己的服务这类宿主级设置。
- **中间件构造函数只要单例**。中间件是单例，需要作用域服务时在 `InvokeAsync` 里从 `context.Services` 取，见[中间件只能依赖单例](/startup/dependency-injection#中间件只能依赖单例)。
- **调用之外自己建作用域**。`IHostedFeature.StartAsync`、后台循环拿到的是根容器，要作用域服务时用 `IServiceScopeFactory` 创建，见[调用作用域](/startup/dependency-injection#调用作用域)。
- **不要用「后注册覆盖」换框架能力**，那是 Provider 的工作；也不要在操作里注入 `HttpContext`，操作会被 gRPC、MCP、命令行与消息调用，请求信息已经在 `InvocationContext` 里。
- **第三方容器**：框架只依赖 `IServiceCollection` 与 `IServiceProvider` 抽象，不测试、不保证第三方容器的作用域与释放语义，建议保持原生容器；原生容器没有的装饰器用工厂委托显式写出，见[面向切面编程](/concepts/aop)。

## 延伸阅读

- 站内：[依赖注入](/startup/dependency-injection)、[特性与清单](/startup/features)、[能力图谱与 Provider](/startup/capabilities)、[执行管道](/startup/pipeline)、[单元与集成测试](/testing/basics)、[模块化](/concepts/modularity)、[面向切面编程](/concepts/aop)
- [.NET 依赖关系注入](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/dependency-injection)（Microsoft Learn）
- [依赖关系注入指南](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/dependency-injection-guidelines)（Microsoft Learn，含捕获依赖与释放规则）
- [在 ASP.NET Core 中依赖注入](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/dependency-injection)（Microsoft Learn）
- [依赖注入](https://zh.wikipedia.org/wiki/依赖注入)、[控制反转](https://zh.wikipedia.org/wiki/控制反转)、[依赖反转原则](https://zh.wikipedia.org/wiki/依赖反转原则)（维基百科）
- [Service locator pattern](https://en.wikipedia.org/wiki/Service_locator_pattern)（维基百科英文版）
