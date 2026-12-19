来源：https://framework.docs.xihanfun.com/startup/lifecycle

# 生命周期与健康

这一页讲特性与应用从声明到停止经过的九个状态、启动与停止的顺序和超时、特性启动失败时的两种策略、要等容器建好才能做的启动核对、按节点角色拆分部署，以及把运行期健康上报给探针的 `IHealthContributor`。读完这页，你能写一个在启动时建立连接、停止时释放的特性，知道 `XiHan:Kernel` 每个键的含义，并把应用接进 Kubernetes 的三种探针。前置知识是[能力图谱与 Provider](/startup/capabilities)。

## 概念

一个应用启动时要连数据库、预热缓存、订阅消息，停止时要排空在途请求、释放连接。没有统一的生命周期，这些事散落在各处：有的在构造函数里连库，有的在第一次请求时才初始化，停止顺序更是没人管，依赖者还在用、被依赖者已经关了。

框架给特性与应用一套共享的状态机：按能力图谱的拓扑顺序启动、逆序停止，每一步有超时，失败有策略，状态能被探针读到。健康不再是「进程活着」，而是「每个特性与每个外部连接处于什么状态」，这是[可观测性](/concepts/observability)里健康检查一环在框架里的落点。

### 九个状态

特性、插件与应用共用同一个状态枚举 `LifecycleState`（原语层）：

> 图：LifecycleState 的九个状态与合法迁移：Ready 与 Degraded 可服务，Stopped 是唯一终态，Failed 可以回到 Resolved 重新装配

| 状态 | 值 | 含义 |
| --- | --- | --- |
| `Declared` | 0 | 清单已声明，尚未求解 |
| `Resolved` | 1 | 已进入能力图谱 |
| `Configured` | 2 | `Configure` 已执行；特性的运行时从这里开始 |
| `Started` | 3 | 正在启动（`IHostedFeature.StartAsync` 执行中） |
| `Ready` | 4 | 可服务 |
| `Degraded` | 5 | 可服务但有缺陷：缺少可选依赖，或某个健康条目报告降级 |
| `Draining` | 6 | 正在停止，不再接收新调用 |
| `Stopped` | 7 | 已停止，终态 |
| `Failed` | 8 | 失败 |

合法的迁移由 `LifecycleStateExtensions.CanTransitionTo` 判定，就是图里的箭头：主链 `Declared → Resolved → Configured → Started`；`Started` 可以进入 `Ready`、`Degraded` 或 `Draining`；`Ready ⇄ Degraded`；两者都可以进入 `Draining`；`Draining → Stopped`；除 `Stopped` 与 `Failed` 外的任何状态都可以进入 `Failed`；`Failed → Resolved`（重新装配）。同一状态到自身不算迁移。

`Ready` 与 `Degraded` 统称可服务（`IsServing()`）；终态只有 `Stopped`（`IsTerminal()`）。应用处于可服务状态时才接收调用：`App.InvokeAsync` 在其余状态下抛出 `FrameworkException`（`KERNEL_HOSTING_004`）；协议宿主在调用它之前就检查，ASP.NET Core 宿主返回 503、错误码 `KERNEL_UNAVAILABLE_001`，gRPC 宿主返回不可用。

### 应用状态怎样聚合

应用状态由各特性状态聚合而来，按下表从上到下取第一条成立的：

| 特性状态 | 应用状态 |
| --- | --- |
| 没有任何特性 | `Ready` |
| 有 `Failed`，且策略为 `TerminateStartup` | `Failed` |
| 全部 `Stopped` | `Stopped` |
| 任一特性在 `Draining` 或已 `Stopped` | `Draining` |
| 全部可服务 | 有 `Degraded` 时 `Degraded`，否则 `Ready` |
| 有 `Failed`（`IsolateFeature` 策略） | 其余都可服务时 `Degraded`，否则取最早的状态 |
| 其余（启动进行中） | 取最早的状态 |

然后看健康条目：聚合结果是 `Ready`、而任一条目报告 `Degraded` 或 `Failed` 时，应用压成 `Degraded`。条目只能把 `Ready` 压成 `Degraded`，不会让应用失败或退出。

## 快速开始

只在启动时预热、停止时释放的特性实现 `IHostedFeature`：

```csharp{20-26}
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace Shop.Reports;

public sealed class ReportsFeature : IHostedFeature
{
    private ReportWarmer? _warmer;

    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.shop.reports",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(ReportsFeature).FullName,
    };

    public void Configure(FeatureContext context) => context.Services.AddSingleton<ReportWarmer>();

    // 根容器已构建；取消令牌同时受宿主取消与启动超时约束
    public async Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _warmer = services.GetRequiredService<ReportWarmer>();
        await _warmer.WarmUpAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _warmer = null;
        return Task.CompletedTask;
    }
}

public sealed class ReportWarmer
{
    public Task WarmUpAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
```

把它加进任一宿主（`UseFeature<ReportsFeature>()`），启动日志里依次出现：

```text
Feature 'xihan.shop.reports' entered state 'Ready'.
Application state is 'Ready'.
```

健康详情端点（`MapXiHanHealthDetails()` 映射的 `/health/details`）的 `features` 里出现 `{ "id": "xihan.shop.reports", "state": "Ready" }`；`/health/ready` 只给 `status` 与 `state`。

再试两种失败：

- 让 `WarmUpAsync` 抛出异常：缺省策略下记一条 `Feature 'xihan.shop.reports' failed.`（Error），宿主启动失败、进程退出，错误码 `KERNEL_HOSTING_002`。
- 让它 `await Task.Delay(Timeout.Infinite, cancellationToken)`：在 `StartTimeoutSeconds` 后以同一错误码失败。

## 详细用法

### 启动与停止的顺序

`AddXiHan` 在容器里注册一个宿主服务（`IHostedLifecycleService`），随 .NET 通用宿主启动和停止应用：

1. 在宿主的 `StartingAsync` 阶段，先打印[启动 Banner](/startup/bootstrap#启动-banner)，再把能力图谱与管道写进启动日志。
2. 执行全部启动核对（见下文），任一失败即终止。
3. 按能力图谱的拓扑顺序逐个启动特性：进入 `Started`，对实现了 `IHostedFeature` 的特性调用 `StartAsync`，完成后进入 `Ready`；声明的可选依赖缺失时进入 `Degraded`。只实现 `IFeature` 的特性直接从 `Started` 进入 `Ready` 或 `Degraded`。每次进入新状态记一条 `Feature '<清单 ID>' entered state '<状态>'.`。
4. 每个 `StartAsync` 受启动超时约束，超时或抛出异常即特性失败（`KERNEL_HOSTING_002`），按失败策略处理。宿主自己的取消（例如启动过程中按了 Ctrl+C）不算特性失败，原样向上传播。
5. 全部特性处理完，记一条 `Application state is '<状态>'.`。
6. 停止在宿主的 `StoppedAsync` 阶段，按逆拓扑顺序进行：依赖者先停，被依赖者后停，停止期间依赖仍可用。只停止处于 `Started`、`Ready`、`Degraded` 的特性：进入 `Draining`，调用 `StopAsync`，完成后进入 `Stopped`。
7. 停止超时记为 `KERNEL_HOSTING_003`，抛出异常记为 `KERNEL_HOSTING_002`，特性进入 `Failed`；两者都不中断其余特性的停止。
8. 宿主释放容器时，内核按装配的相反顺序释放实现了 `IAsyncDisposable` 或 `IDisposable` 的特性，见[释放特性](#释放特性)。

`App.StartAsync` 是幂等的：只启动处于 `Configured` 的特性，已就绪、已失败、已停止的跳过；启动核对通过一次后不再执行。

### 与其他宿主服务的先后

内核在宿主的 `StartingAsync` 阶段启动应用，在 `StoppedAsync` 阶段停止应用。通用宿主先跑完全部 `StartingAsync`，才调用任何宿主服务的 `StartAsync`；所有 `StopAsync` 都返回之后，才调用 `StoppedAsync`。所以：

- 应用自己登记的普通宿主服务（包括 `BackgroundService`）开始时，启动核对已经通过，特性都已就绪；这和登记在 `AddXiHan` 之前、之后还是由特性登记无关，宿主并发启停时也一样。
- 停止时这些宿主服务先停，特性后停，它们停止期间仍能用框架的能力。
- 启动核对不过时，它们一个都不会开始。
- 宿主服务的 `StartAsync` 排在特性之后，特性启动时要用到的准备工作不能放在这里。改成登记在 `AddXiHan` 之前的 `IHostedLifecycleService.StartingAsync`，或者做成特性。

常驻的后台循环可以直接写成 `BackgroundService`；要随特性的拓扑顺序启停、参与特性状态与健康的，实现 `IHostedFeature`，循环交给 `BackgroundLoop`（见下文[特性里的后台循环](#特性里的后台循环)）；到点执行的工作用[作业调度](/scheduling/jobs)。

### 托管特性

`IHostedFeature` 在 `IFeature` 之上多两个方法：

| 方法 | 何时调用 | 约束 |
| --- | --- | --- |
| `StartAsync(IServiceProvider services, CancellationToken cancellationToken)` | 启动时按拓扑顺序调用一次 | `services` 是根容器；令牌在宿主取消或 `StartTimeoutSeconds` 到期时触发 |
| `StopAsync(CancellationToken cancellationToken)` | 停止时按逆拓扑顺序调用一次 | 令牌在宿主的停止期限或 `StopTimeoutSeconds` 先到者触发 |

- 在本节点上休眠的特性（见[按节点角色启动](#按节点角色启动)）两个方法都不调用，状态照常走到 `Ready` 或 `Degraded`。
- `StartAsync` 失败的特性停止时不再调用 `StopAsync`：启动到一半已经占用的资源，在 `StartAsync` 的失败路径里自己释放，或者交给下面的释放。
- 根容器里解析不了 Scoped 服务，需要时用 `IServiceScopeFactory` 自建作用域，见[依赖注入](/startup/dependency-injection#在作用域之外用服务)。

### 释放特性

应用启动失败时，没启动成功的特性不会走到 `StopAsync`。特性在 `Configure` 里就占住资源的（例如插件宿主要在装配时启动插件进程），实现 `IAsyncDisposable` 或 `IDisposable`，由内核释放：

- 装配失败（某个特性的 `Configure` 抛出、权限码没登记等）时，已经开始配置的特性当场释放，异常照常抛出。
- 装配成功之后，特性随 `App` 释放，不论有没有启动过、启动是否成功。正常停止时排在 `StopAsync` 之后。
- 每个特性只释放一次，依赖者在前；两个接口都实现时只调用 `DisposeAsync`。一个特性释放出错不影响其余的，记一条 `Releasing feature '<清单 ID>' failed.`（Error）。

`StopAsync` 里已经释放过的资源会再走到这里，释放要写成可以重复执行的。用 `UseFeature(instance)` 加入的实例同样归内核释放，不要再自己释放。

### 特性里的后台循环

特性要在运行期间一直做某件事（定期清理、轮询外部状态）时，持有一个 `BackgroundLoop`（`Kernel.Hosting`，预览级），不必自己管停止信号、循环任务和停止等待：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives.Manifests;

namespace Shop.Reports;

public sealed class ReportCleanupFeature : IHostedFeature
{
    private BackgroundLoop? _loop;

    // 清单与普通特性相同，字段见「特性与清单」
    public Manifest Manifest { get; } = new() { /* ... */ };

    public void Configure(FeatureContext context) => context.Services.AddSingleton<ReportCleaner>();

    public Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _loop = BackgroundLoop.Periodic(
            "shop.reports.cleanup",
            TimeSpan.FromMinutes(5),
            services.GetRequiredService<ReportCleaner>().CleanAsync,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>());
        _loop.Start();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_loop is not null)
        {
            await _loop.StopAsync(cancellationToken);
            _loop.Dispose();
            _loop = null;
        }
    }
}

public sealed class ReportCleaner
{
    public ValueTask CleanAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
```

- `BackgroundLoop.Periodic` 按间隔逐个周期调用，第一个周期在启动后一个间隔到来；要立即执行一次的，在 `Start()` 之前自己调用。前一个周期超过间隔时下一个周期紧接着开始，错过的刻度不补。间隔范围是 1 毫秒到 4294967294 毫秒。
- `BackgroundLoop.Continuous` 把停止信号交给执行体，由它自己循环，适合定时与唤醒谁先到、可变间隔这类等待方式特殊的循环。
- `Start()` 立即返回，循环在线程池上运行，不拖慢特性启动；已在运行时什么也不做。
- 周期抛出的异常记一条 Error 日志（`Background loop '<名字>' threw in a cycle; the next cycle continues.`）后继续下一个周期，周期里自己的超时取消也一样；`Continuous` 的执行体抛出时记日志、不重启，逐轮的意外要在执行体里自己处理。
- `StopAsync(cancellationToken)` 只在给定的期限内等进行中的周期结束，等不及就返回、不抛出，与 `BackgroundService` 一致。特性在宿主服务之后才停，用的是宿主停止期限剩下的时间，不要在周期里做不响应取消的长操作。
- 停止之后可以再启动；上一轮还没退出时，新一轮等它退出后才开始，前后两轮不重叠。

### 内核选项

启动与停止的超时和失败策略在配置节 `XiHan:Kernel`（`KernelOptions`）：

| 键 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `StartTimeoutSeconds` | 数值（秒） | `30` | 每个特性 `StartAsync` 的超时；必须为正，可带小数 |
| `StopTimeoutSeconds` | 数值（秒） | `30` | 每个特性 `StopAsync` 的超时；必须为正，可带小数 |
| `FailurePolicy` | `TerminateStartup` / `IsolateFeature` | `TerminateStartup` | 特性启动失败时的策略；不区分大小写，不接受数字 |
| `UseBuiltInMiddleware` | `bool` | `true` | 是否登记内置中间件，见[执行管道](/startup/pipeline#内置中间件) |

```json
{
  "XiHan": {
    "Kernel": {
      "StartTimeoutSeconds": 30,
      "StopTimeoutSeconds": 30,
      "FailurePolicy": "TerminateStartup"
    }
  }
}
```

非法值（非正数、拼错的枚举名、布尔写成别的）在构建应用时抛出 `ArgumentException`，消息形如 `'XiHan:Kernel:StartTimeoutSeconds' must be …, but was '<原值>'.`。代码里用 `UseOptions` 覆盖配置的写法见[装配入口](/startup/bootstrap#用代码覆盖内核选项)；运行期从容器取 `App.Options` 可读到生效的值。完整的键表见 [Kernel 包参考](/packages/kernel#配置)。

### 失败策略

| 策略 | 特性启动失败时 | 应用状态 |
| --- | --- | --- |
| `TerminateStartup` | 抛出 `FrameworkException`（`KERNEL_HOSTING_002`），宿主启动失败、进程退出 | `Failed` |
| `IsolateFeature` | 该特性记为 `Failed`，其余特性继续启动 | 其余都可服务时为 `Degraded`，探针可区分 |

选哪一个取决于编排环境：Kubernetes 下通常用缺省的 `TerminateStartup`，让 startupProbe 失败、容器重启；单机长驻进程或有降级能力的应用才用 `IsolateFeature`，并在健康端点上盯住 `Failed` 的特性。

::: warning 隔离策略下，依赖失败特性的特性照常启动
`IsolateFeature` 不会跳过依赖了失败特性的其他特性。它们照常启动，调用到失败特性登记的服务时自己会失败。只有当失败的特性确实可有可无时才用这个策略。
:::

失败策略只管特性启动时的失败（连不上外部服务这类运行条件）。装配错误不归它管，不论策略都终止启动：装配完成时的核对（如契约引用了未登记的权限码，`KERNEL_VALIDATION_005`）在 `AppBuilder.Build` 里抛出，要等容器建好才能做的核对放在启动核对里。

### 启动核对

特性在 `Configure` 里用 `FeatureContext.AddStartupCheck(check)` 登记要等容器建好才能做的装配核对。最典型的是授权能力核对操作契约引用的策略名，因为策略是容器里的 `IPolicy`，装配期还拿不到，见[授权与权限](/security/authorization)。

```csharp
public void Configure(FeatureContext context)
{
    // 核对不通过时抛出带错误码的 FrameworkException，一次列出全部问题
    context.AddStartupCheck(static services => services.GetRequiredService<ReportCatalog>().EnsureEveryReportHasATemplate());
}
```

- 时机：宿主启动应用时，容器建好之后、第一个特性启动之前，按登记顺序各执行一次；全部通过后记下，重复启动时不再执行。
- 失败：任一抛出即终止启动，异常原样抛出（不包成 `KERNEL_HOSTING_002`），后面的核对与全部特性都不再执行，记一条 Error 日志 `A startup check registered by feature '<清单 ID>' failed; startup is terminated regardless of the failure policy.`。
- 不归失败策略管：`IsolateFeature` 下同样终止。核对的是「引用了不存在的东西」这类装配错误，隔离哪个特性都修不好，只会让应用带着错误降级运行。
- 连接外部服务、预热缓存这类可能因运行条件失败的工作不要放进启动核对，放在 `IHostedFeature.StartAsync` 里，由失败策略决定是终止还是隔离。

### 健康贡献者

特性之外的健康信息由 `IHealthContributor` 提供：外部连接是否可用、内存存储是否接近容量、插件进程是否存活。内核从容器里取出全部 `IHealthContributor`，每次读健康快照时调用 `Check()`，返回的 `ContributorStatus` 进入快照的 `Contributions`：

| `ContributorStatus` 成员 | 说明 |
| --- | --- |
| `Name` | 条目名，约定 `<领域>.<机制>.<对象>`，如 `caching.redis.connection` |
| `State` | `Ready`、`Degraded` 或 `Failed` |
| `Error` | 不健康时的错误 |
| `Description` | 检查的是什么 |
| `CheckedAt`、`Duration` | 检查时刻与耗时 |
| `Data` | 名字到标量（字符串、布尔、数值或空）的字典，如已用量与上限 |

`Check()` 必须立即返回。某个贡献者的 `Check()` 抛出时，健康采集不失败：那个贡献者整体记为一条 `Failed` 条目，名字是它的类型全名，错误码 `KERNEL_UNEXPECTED_001`。

同步计算的条目直接实现接口：

```csharp
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace Shop.Reports;

public sealed class ExportQueue
{
    public const int Limit = 1000;

    public int Count { get; set; }
}

public sealed class ExportQueueHealth(ExportQueue queue) : IHealthContributor
{
    public IReadOnlyList<ContributorStatus> Check() =>
    [
        new ContributorStatus("shop.exports.queue", queue.Count < ExportQueue.Limit ? LifecycleState.Ready : LifecycleState.Degraded)
        {
            Description = "Pending report exports",
            Data = new Dictionary<string, object?> { ["count"] = queue.Count, ["limit"] = ExportQueue.Limit },
        },
    ];
}
```

在特性的 `Configure` 里登记 `context.Services.AddSingleton<IHealthContributor, ExportQueueHealth>()`，并把条目名写进清单的 `Contributes.Health`。框架包的架构测试强制两边一致；应用不受此测试约束，但建议同样声明。

连接类检查要访问网络，不能在 `Check()` 里做，用内核的 `PeriodicHealthContributor`：

| 成员 | 说明 |
| --- | --- |
| 构造 `(name, probe, interval, clock, loggerFactory[, description])` | `probe` 是 `Func<CancellationToken, ValueTask<Result>>`：成功表示可达，失败结果原样作为条目的错误；`interval` 必须为正，既是重探间隔，也是单次探测的超时 |
| `StartAsync(cancellationToken)` | 先同步探一次（宿主就绪时条目已是真实状态），再起后台循环按间隔重探；重复调用不起第二个循环 |
| `StopAsync(cancellationToken)` | 停止后台循环，缓存的最近结果保留 |
| `ProbeAsync(cancellationToken)` | 立即探一次并更新缓存 |
| `Check()` | 只读缓存，不触网 |
| `LastProbedAt`、`Interval`、`Name`、`Description` | 最近一次探测时刻与构造参数 |

探针抛出异常或超时记为 `KERNEL_UNAVAILABLE_005`；失败结果与异常都让条目报 `Degraded`，恢复后报 `Ready`；状态变化各记一条日志（变成 `Degraded` 时 Warning，恢复时 Information）。在 `StartAsync` 之前条目处于 `Started`，不影响应用聚合。

它不会自己启动：特性要在 `IHostedFeature.StartAsync` 里调它的 `StartAsync`，在 `StopAsync` 里调它的 `StopAsync`。框架的 Provider 按下面的写法登记（以名字作键，几个 Provider 的探针各自独立）：

```csharp{6-11,16,22}
public sealed class InventoryFeature : IHostedFeature
{
    public const string HealthName = "shop.inventory.connection";
    private PeriodicHealthContributor? _health;

    public void Configure(FeatureContext context)
    {
        context.Services.AddKeyedSingleton(HealthName, (sp, _) => new PeriodicHealthContributor(
            HealthName, ct => PingAsync(sp, ct), TimeSpan.FromSeconds(15),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>()));
        context.Services.AddSingleton<IHealthContributor>(static sp => sp.GetRequiredKeyedService<PeriodicHealthContributor>(HealthName));
    }

    public async Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _health = services.GetRequiredKeyedService<PeriodicHealthContributor>(HealthName);
        await _health.StartAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_health is not null) await _health.StopAsync(cancellationToken);
    }

    // 清单与 PingAsync 省略
}
```

框架里带外部连接的 Provider（Redis、RabbitMQ、Kafka、数据库持久化与调度等）都这样上报连接健康，探测间隔由各自配置节的 `HealthProbeIntervalSeconds` 决定，缺省 15 秒。

### 探针端点

`Hosting.AspNetCore` 的 `app.MapXiHanHealth()` 映射三个端点。它们不经过内核管道，应用未就绪时也能应答：

| 端点 | 通过条件（`HealthSnapshot`） | Kubernetes 探针 |
| --- | --- | --- |
| `/health/startup` | `Started`：每个特性的状态都不早于 `Started`（启动流程已走到每个特性，含失败的） | startupProbe |
| `/health/ready` | `Ready`：应用处于 `Ready` 或 `Degraded` | readinessProbe |
| `/health/live` | `Live`：应用不是 `Failed` | livenessProbe |

通过返回 200、`status` 为 `pass`，否则 503、`status` 为 `fail`。探针只给 `status` 与 `state`；每个特性与每个健康条目的详情由经管道、能加访问要求的 `MapXiHanHealthDetails()`（`/health/details`）给出，详情会暴露装配了哪些特性与 Provider，不要匿名开放。响应体的字段与访问要求的写法见 [ASP.NET Core 宿主](/web/hosting#探针)。前缀可改：`app.MapXiHanHealth("/internal/health")`。

不经 HTTP 时，从容器取 `App` 调用 `App.Health()` 得到同样的 `HealthSnapshot`（`Started`、`Ready`、`Live` 三个布尔加 `State`、`Features`、`Contributions`）；命令行宿主没有探针端点，由进程退出码表达结果。探针的 Kubernetes 配置与停机宽限见 [Kubernetes](/deployment/kubernetes)。

### 错误码与日志

| 错误码 | 何时出现 |
| --- | --- |
| `KERNEL_HOSTING_002` | 特性启动失败（抛出或超时），或停止时抛出 |
| `KERNEL_HOSTING_003` | 特性停止超时 |
| `KERNEL_HOSTING_004` | 应用不在可服务状态时调用 `App.InvokeAsync` |
| `KERNEL_HOSTING_006` | `XiHan:Hosting:Roles` 写法不合法 |
| `KERNEL_UNAVAILABLE_001` | 协议宿主在应用未就绪或正在停止时拒绝请求（HTTP 503） |
| `KERNEL_UNAVAILABLE_005` | `PeriodicHealthContributor` 的探针抛出或超时，条目 `Degraded` |
| `KERNEL_UNEXPECTED_001` | 某个 `IHealthContributor.Check()` 抛出，记为 `Failed` 条目 |

内核在生命周期里写的日志：

| 级别 | 模板 |
| --- | --- |
| Information | `Capability graph:` / `Pipeline:` 后接文本；`Node roles: {Roles}.` |
| Information | `Feature '{FeatureId}' entered state '{State}'.`、`Application state is '{State}'.` |
| Information | `Feature '{FeatureId}' is dormant on this node: it runs on nodes with the role(s) '{NodeRoles}'.` |
| Error | `Feature '{FeatureId}' failed.`（带异常） |
| Error | `A startup check registered by feature '{FeatureId}' failed; startup is terminated regardless of the failure policy.` |

## 进阶与大型项目

### 按节点角色启动

同一个应用部署成多个实例时，可以让一部分只接请求、一部分只做后台处理，两类节点各自扩容。

> 图：同一个程序集、同一张能力图谱部署成两类节点：XiHan:Hosting:Roles 只决定本节点映射哪些端点、启动哪些特性与后台循环，消息与作业经共享的 Provider 交给 worker 节点

节点在配置里声明自己承担的角色（`XiHan:Hosting:Roles`，预览级）：

```json
{
  "XiHan": {
    "Hosting": {
      "Roles": ["worker"]
    }
  }
}
```

环境变量写成 `XiHan__Hosting__Roles__0=worker`、`XiHan__Hosting__Roles__1=http`。不写这一节就是全部角色，与不分角色时完全相同。

框架认识两个角色（常量 `NodeRoles.Http`、`NodeRoles.Worker`），没有它的节点上：

| 角色 | 没有它的节点 |
| --- | --- |
| `http` | `MapXiHanOperations`、`MapXiHanOpenApi`、`MapXiHanGrpc`、`MapXiHanProto`、`MapXiHanMcp`、`MapXiHanCloudEvents`、`MapXiHanWebhooks`、`MapXiHanBlobs` 不映射端点，返回空的路由组；`MapXiHanHealth` 与 `MapXiHanHealthDetails` 照常映射，探针照常可用 |
| `worker` | 不消费消息：消息代理照常连接，发布照常，发件箱的投递循环是发布的后半段、照常运行；调度引擎不轮询：不参与选主、不运行作业，`TriggerAsync` 返回 `SCHEDULING_UNAVAILABLE_001`，增删改作业与 `EnqueueAsync` 照常；工作流不轮询到期书签：不起轮询循环、不竞争轮询领导权，引擎的其他调用与手动的 `PollOnceAsync`、`HousekeepAsync` 照常 |

其余角色名由应用自己定义（小写字母开头，只有小写字母、数字与连字符，不超过 64 个字符），框架不认识也不报错。写成单个值（如 `"http,worker"`）、写错文法或重复，构建应用时即失败（`KERNEL_HOSTING_006`）。启动日志里多一行 `Node roles: worker.`。

特性在清单里用 `NodeRoles` 声明自己在哪些角色的节点上运行，只在至少有一个相同角色的节点上启动：

```csharp
public Manifest Manifest { get; } = new()
{
    Id = "xihan.reports.cleanup",
    // 其余字段见「特性与清单」
    NodeRoles = [NodeRoles.Worker],
};
```

角色不相交的特性在这个节点上休眠：照常装配（能力、服务、操作与权限码照常登记，依赖它的特性不受影响），只是不调用 `StartAsync` 与 `StopAsync`，状态照常走到 `Ready`，`FeatureStatus.IsDormant` 为真，启动日志记一条 `Feature '<清单 ID>' is dormant on this node …`。插件清单不能声明节点角色。

内核不管普通宿主服务的启停。`BackgroundService` 这类宿主服务要不要在本节点运行，由登记它的地方按本节点角色决定：

```csharp
public void Configure(FeatureContext context)
{
    if (context.NodeRoles.Has(NodeRoles.Worker))
    {
        context.Services.AddHostedService<ReportExporter>();
    }
}
```

不经特性登记时，在 `AddXiHan` 之前用 `NodeRoles.FromConfiguration(builder.Configuration)` 读同一份配置；运行期从容器取 `NodeRoles` 或 `App.NodeRoles`。`AppBuilder.UseNodeRoles(NodeRoles.Of("worker"))` 在代码里覆盖配置。没有配置时 `Has` 对任何角色都为真。

::: warning 分角色部署要用共享的实现
内存实现只在本进程里投递、调度与推进工作流：没有 `worker` 的进程里，发布到有订阅的主题的消息只排队不投递，到容量后发布返回队列已满，工作流的到期书签也不推进。分角色部署要用 Redis、RabbitMQ、Kafka、数据库调度与数据库工作流这类共享的实现。
:::

### 停机与编排器

- **对齐宽限期**：每个特性的 `StopAsync` 受 `StopTimeoutSeconds` 约束，整个停止过程还受宿主自己的停止期限（`HostOptions.ShutdownTimeout`）约束。部署到 Kubernetes 时，让 `terminationGracePeriodSeconds` 大于这两者，避免进程在特性停完之前被强杀。
- **先摘流量再停**：Pod 收到终止信号后，从服务端点摘除与进程停止同时开始，负载均衡可能还会转发少量请求。需要零丢请求时在编排侧加 preStop 等待，见 Kubernetes 文档的[容器生命周期回调](https://kubernetes.io/zh-cn/docs/concepts/containers/container-lifecycle-hooks/)。
- **启动慢的应用**：startupProbe 的总时长要覆盖全部特性的启动；单个特性慢时调大 `StartTimeoutSeconds`，或把慢的部分放进后台循环、用健康条目报告进度。

### 监控

- **状态**：`App.State` 与 `/health/details` 的 `state`、`features`、`contributions` 是一手数据；对 `Failed` 特性与非 `Ready` 条目报警。
- **日志**：生命周期日志都在 Information 级别以上，生产保留 Information 能看到每个特性的状态迁移。
- **条目数据**：`ContributorStatus.Data` 放已用量与上限这类数字，监控按它画趋势比只看状态更早发现问题。

## 扩展与二次开发

| 扩展点 | 用途 |
| --- | --- |
| `IHostedFeature` | 特性的启动与停止逻辑，见[托管特性](#托管特性) |
| `BackgroundLoop` | 特性里的常驻循环，见[特性里的后台循环](#特性里的后台循环) |
| `IHealthContributor` | 上报自己的健康条目，见[健康贡献者](#健康贡献者) |
| `PeriodicHealthContributor` | 连接类检查：后台定时探测、缓存结果 |
| `FeatureContext.AddStartupCheck` | 容器建好后、特性启动前的装配核对 |
| `IHostedLifecycleService` | 要在特性启动之前做的宿主级准备，登记在 `AddXiHan` 之前 |
| `NodeRoles` | 应用自定义角色，按 `Has` 决定登记什么 |

## 常见问题

### `StartAsync` 里能用作用域服务吗

`StartAsync` 收到的是根容器，直接解析作用域服务会出错（测试宿主开了 `ValidateScopes`）。需要时用 `IServiceScopeFactory` 自建作用域，见[依赖注入](/startup/dependency-injection)。

### 为什么应用是 `Degraded` 但 `/health/ready` 仍然返回 200

`Degraded` 是可服务状态：少了一个可选依赖，或某个外部连接暂时不可用，但核心功能还在。readinessProbe 只回答「能不能接流量」，所以通过；要区分 `Ready` 与 `Degraded`，读响应体的 `state`，或在监控里对 `contributions` 的状态报警。

### 停止时在途请求会被打断吗

特性进入 `Draining` 后应用不再接收新调用，已进入管道的调用按进入时的状态走完；每个特性的 `StopAsync` 受 `StopTimeoutSeconds` 约束。要给在途请求足够时间，把这个值与编排器的宽限期对齐，见上文[停机与编排器](#停机与编排器)。

### 探针端点需要认证吗

探针带绕过管道的元数据，不经认证与授权，设计上只暴露给编排器。公网环境把它们放到内部端口或经网络策略限制；要在应用层保护时，用 ASP.NET Core 自己的认证方案，见[端点里使用框架](/web/endpoints)。

### 健康条目一直是 `Started`

用 `PeriodicHealthContributor` 而没有在特性的 `StartAsync` 里调用它的 `StartAsync`：它在第一次探测之前一直报 `Started`。照上文[健康贡献者](#健康贡献者)的写法补上启动与停止。

## 延伸阅读

- 包参考：[Kernel](/packages/kernel)、[Primitives](/packages/primitives)、[Hosting.AspNetCore](/packages/hosting-aspnetcore)
- 下一页：[依赖注入](/startup/dependency-injection)，看服务在哪里注册、什么生命周期
- 部署：[Kubernetes](/deployment/kubernetes)（探针与停机宽限）、[插件概览](/plugins/overview)（插件进程的状态与重启）
- 概念：[可观测性](/concepts/observability)、[微内核](/concepts/microkernel)
- 官方文档：[.NET 通用主机](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/generic-host)、[配置存活、就绪和启动探针](https://kubernetes.io/zh-cn/docs/tasks/configure-pod-container/configure-liveness-readiness-startup-probes/)
