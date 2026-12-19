来源：https://framework.docs.xihanfun.com/common/observability

# 日志与可观测性

这一章讲内核为每次调用发出的追踪与指标、框架与应用怎样写日志、怎样用 `Observability.OpenTelemetry` 把三类信号导出到后端并控制采样、怎样给业务打点，以及用 `Observability.Host` 读取进程与主机的运行信息做服务监控页。读完后，我们能把应用接进 OTLP 后端，知道生产环境的采样率与指标维度怎么定，并在管理界面上看到 CPU、内存与磁盘。前置知识是[执行管道](/startup/pipeline)与[生命周期与健康](/startup/lifecycle)；日志、指标、追踪这三类信号本身是什么，见[可观测性](/concepts/observability)。

## 为什么需要

线上一个请求慢了，要知道慢在哪个阶段、调了哪些下游、同一链路里的日志是哪几条；容量规划要知道每秒多少次调用、失败率多少、机器还剩多少内存。这些信号如果靠各处手写，格式不统一、trace-id 对不上、换监控系统要改代码。

框架不包装自己的追踪、指标或日志接口，直接用 .NET 的 `ActivitySource`、`Meter` 与 `ILogger`：

- 内核在 Observe 阶段为每次调用产生一个 Span、一次计数与一次耗时，名字与标签固定。
- `Observability.OpenTelemetry` 按配置把内核、ASP.NET Core、`HttpClient`、运行时与应用自己的信号连同日志导出，采样与导出器都由配置决定。
- `Observability.Host` 不启动外部命令就能读到进程与主机的状态，供服务监控页使用。

> 图：内核只经 .NET 自带的 ActivitySource、Meter 与 ILogger 发出信号，OpenTelemetry 包订阅同名的源与仪表、采样后交给导出器

| 想要 | 用什么 |
| --- | --- |
| 每次调用的链路、计数与耗时 | 内核自带，无需装包；要导出就装 `Observability.OpenTelemetry` |
| 送进 Collector、Jaeger、Prometheus（经 Collector）等后端 | `Observability.OpenTelemetry`，`Profiles.Full` 已带 |
| 管理界面显示 CPU、内存、磁盘、网卡 | `Observability.Host`，`Profiles.Full` 已带 |
| 谁在什么时候对什么做了什么 | 不是可观测性，见[审计](/common/auditing) |

内核不关心谁在监听：没有任何监听者时 `StartActivity` 返回 `null`，计数与直方图也不记录，几乎没有开销；接收这些信号的可以是 OpenTelemetry，也可以是 `dotnet-counters`、`dotnet-trace` 或测试里的捕获器。

## 快速开始

装配 OpenTelemetry 导出，把追踪、指标与日志发到本机的 OTLP 收集器：

```bash
dotnet add package XiHan.Framework.Observability.OpenTelemetry
```

```csharp
// 接在第一个应用的 Program.cs 上，只多一行 UseFeature
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OpenTelemetryObservabilityFeature>());   // using XiHan.Framework.Observability.OpenTelemetry;
```

```json
{
  "XiHan": {
    "Observability": {
      "OpenTelemetry": {
        "ServiceName": "orders",
        "SamplingRatio": 0.2,
        "Otlp": { "Endpoint": "http://localhost:4317", "Protocol": "Grpc" },
        "Console": false,
        "Sources": "MyApp.Orders",
        "Meters": "MyApp.Orders,MyApp.Auditing"
      }
    }
  }
}
```

`Program.cs` 的其余部分见[第一个应用](/getting-started/first-app)。运行后：

- 每次经管道的调用在收集器里出现一个名为 `xihan.invoke` 的 Span，HTTP 请求下挂在 ASP.NET Core 的请求 Span 之下。
- 指标里有 `xihan.invocations` 与 `xihan.invocation.duration`，以及 ASP.NET Core、Kestrel、`HttpClient` 与运行时的内置指标。
- 日志以资源属性 `service.name = orders` 导出，与 Span 共享 trace-id。

本机没有收集器时，先把 `Console` 设为 `true`，在控制台看到同样的内容。`Profiles.Full` 已包含这个特性，只需补配置。

## 内核发出什么

内核只依赖 `System.Diagnostics` 与 `Microsoft.Extensions.Logging.Abstractions`。`FrameworkDiagnostics` 持有一个 `ActivitySource` 与一个 `Meter`，名字都是 `XiHan.Framework`（常量 `FrameworkDiagnostics.SourceName`），版本是框架版本。Observe 阶段的内置中间件 `ObserveMiddleware` 为每次调用产生前三个信号，插件宿主调用插件时另记一个 Span：

| 信号 | 名字 | 类型与单位 | 标签 | 说明 |
| --- | --- | --- | --- | --- |
| Span | `xihan.invoke` | `ActivityKind.Internal` | `xihan.outcome`；操作调用另带 `xihan.operation` | 覆盖 Observe 之内的全部阶段；失败时状态为 Error，描述是错误码 |
| 计数器 | `xihan.invocations` | `Counter<long>`，`{invocation}` | 同上 | 每次调用加一，描述 `Number of pipeline invocations.` |
| 直方图 | `xihan.invocation.duration` | `Histogram<double>`，`ms` | 同上 | 调用耗时，描述 `Duration of pipeline invocations.` |
| Span | `xihan.plugin.invoke` | `ActivityKind.Client` | `xihan.plugin.id`；调用插件的操作时另带 `xihan.operation` | 宿主调用进程外或 Wasm 插件的操作、向插件投递事件各一个；失败时状态为 Error，描述是错误码，抛出异常时是异常类型的全名 |

标签的取值：

| 标签 | 取值 |
| --- | --- |
| `xihan.outcome` | `success`、`failure` 或 `unset`；`unset` 表示管道走完也没有写入结果，用来发现漏写结果的处理器 |
| `xihan.operation` | 登记表里操作描述的 ID，进入 Observe 时取一次；创建 Span 时就给出，采样器看得到 |
| `xihan.plugin.id` | 插件的清单 ID |

几条规则：

- **成功、失败与取消都会记指标。** 调用期间的未处理异常由 `ObserveMiddleware` 以 Error 级记一条日志（`Unhandled exception during invocation '{TraceId}'.`），并转成 `KERNEL_UNEXPECTED_001` 结果；取消不在这里吞掉，由 Resilience 阶段区分超时与外部取消。
- **结果以调用方拿到的为准。** 经完整管道的 XGI 入口（gRPC、MCP、命令行 `invoke`、AI 工具、插件回调）在 Observe 阶段定结果之前把响应编码成载荷；写不出（NaN、孤立的代理项、超过 64 层、重复成员）时调用方拿到 `KERNEL_UNEXPECTED_001`，Span 与两个指标也记失败，Span 与耗时包括编码响应。排在 Observe 内置中间件之后的审计与熔断看到的仍是编码之前的结果，见 [Kernel](/packages/kernel#行为与限制)。
- **操作维度只取登记过的 ID。** 未知的操作 ID 不进管道，也就没有 Span 与指标，维度的取值数不超过登记的操作数。不是操作调用时（消息处理器、作业、直接交给 `App.InvokeAsync` 的处理器、没有匹配到操作端点的请求）不带这个标签，不写占位值；主题、作业名与请求路径也不进标签。
- **插件 Span 的位置。** `xihan.plugin.invoke` 覆盖从进入插件载体到它返回的时间，含等插件可用的时间；管道里有 `xihan.invoke` 时是它的子 Span。宿主写给插件的 `traceparent` 以它为父级，插件一侧的 Span 与插件带回来的回调都挂在它下面。

框架里再没有别的 `ActivitySource` 或 `Meter`：消息、作业、持久化等子系统的耗时都落在各自调用的 `xihan.invoke` 里，要更细的拆分由应用打点（见下文「业务打点」）。

## 日志

框架内部全部用 `Microsoft.Extensions.Logging`，日志点以 `[LoggerMessage]` 源生成，模板是英文；类别名是类型全名，按命名空间前缀调级别即可：

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "XiHan.Framework": "Warning",
      "XiHan.Framework.Auditing": "Information"
    }
  }
}
```

上例把框架日志调到 Warning，同时保留审计事件的 Information 日志。

框架不包装 Serilog 或其他日志库：应用照常注入 `ILogger<T>`，需要第三方日志库时按该库的文档接到 `Microsoft.Extensions.Logging`，框架日志照常进去。装配 `Observability.OpenTelemetry` 且 `Logging` 开启时，日志经 OpenTelemetry 的日志提供者与追踪、指标一起导出；在调用里写的日志带着当前 Span 的 trace-id 与 span-id，后端能从日志跳到链路。

应用自己的日志也建议用 `[LoggerMessage]`：模板在编译期解析，不装箱，Native AOT 下可用，见[编译时日志记录源生成](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/logger-message-generator)。

## 导出到 OpenTelemetry

`Observability.OpenTelemetry` 提供 `observability.export@1`（`role: default`），把内核与 .NET、ASP.NET Core 内置的源与仪表接到 OpenTelemetry，再按配置装配导出器。导出器的启用规则：

> 图：OTLP 导出器按显式开关、配置端点、标准环境变量的顺序决定是否启用；什么都没配就不导出，也不向本机空端口重试

1. `Otlp:Enabled` 显式为 `true` / `false` 时按它。
2. 没写 `Otlp:Enabled` 时，配置了 `Otlp:Endpoint` 或设置了环境变量 `OTEL_EXPORTER_OTLP_ENDPOINT` 就启用 OTLP 导出器，否则不导出，也不会向本机的空端口反复重试。
3. 有 `Otlp:Endpoint` 时按它与 `Otlp:Protocol`（`Grpc` 或 `HttpProtobuf`）建一个跨三类信号的导出器；只靠环境变量时，端点与协议都按 OpenTelemetry 的标准环境变量与默认端口（gRPC 4317、HTTP 4318）决定；写了 `Otlp:Protocol` 却没写 `Otlp:Endpoint` 时装配失败（`ArgumentException`），不会被静默忽略。
4. `Console` 为 `true` 时三类信号同时写到控制台导出器，只用于开发。

容器与 Kubernetes 里通常只给环境变量：

```bash
OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317 dotnet run
```

标准环境变量的完整列表见 OpenTelemetry 的 [OTLP 导出器配置](https://opentelemetry.io/docs/languages/sdk-configuration/otlp-exporter/)。

### 订阅的源与仪表

缺省订阅框架自己的 `XiHan.Framework`，以及 ASP.NET Core、`HttpClient` 与运行时的 Activity 源和 Meter（名单见 [Observability.OpenTelemetry](/packages/observability-opentelemetry#主要类型)）；应用自己的名字用 `Sources` 与 `Meters` 追加，逗号分隔。ASP.NET Core 与 `HttpClient` 不装检测包，按名字订阅它们原生发出的 Activity 与 Meter，各自发出哪些指标见 [ASP.NET Core 与 .NET 的内置指标](https://learn.microsoft.com/zh-cn/dotnet/core/diagnostics/built-in-metrics)。

资源属性 `service.name` 缺省取入口程序集名（取不到时为 `xihan`），`service.version` 取入口程序集版本，`service.instance.id` 取机器名。`ServiceName` 只有空白或有孤立的代理项时装配失败（`ArgumentException`）。

### 采样

采样器是 `ParentBasedSampler(TraceIdRatioBasedSampler(SamplingRatio))`：没有父级的根 Span 按 `SamplingRatio`（0 到 1，缺省 1）的比例采样，有父级的沿用父级的决定。`xihan.invoke` 的父级按规范 RFC-0003《调用上下文》决定：

> 图：xihan.invoke 按三条规则依次选父级：同一 trace 的当前 Activity、上游 traceparent，都没有时自己做链路的根

- 当前 Activity（ASP.NET Core 的请求 Span、外层调用）与调用上下文是同一个 trace 时，`xihan.invoke` 是它的子 Span，采样随它。没有 `traceparent` 的 HTTP 请求也走这一条：调用上下文的 trace-id 就取自请求 Span，两者同一 trace-id。
- 否则调用上下文带着上游 `traceparent` 的标志时，以上游为远端父级，上游「不采样」就不采样。
- 没有上游时是链路的根 Span，trace-id 用调用上下文的（与 Problem Details、审计、日志一致），按 `SamplingRatio` 采样。

消息沿用同一套规则：发布时信封的 `traceparent` 带发布方的采样标志（父级是发布时的 `xihan.invoke`），处理器的调用从它还原，上游「不采样」的链路在消费端也不采样。

采样只影响追踪：没被采样的调用照样记两个指标，日志照样输出。采样的概念见 OpenTelemetry 的[采样](https://opentelemetry.io/zh/docs/concepts/sampling/)。

### 去掉操作维度

`xihan.operation` 让两个指标的序列数从「结果数」变成「操作数 × 结果数」，直方图再乘桶数。不需要按操作看指标时，用 OpenTelemetry 的视图只留 `xihan.outcome`，Span 上的标签不受影响：

```csharp
using OpenTelemetry.Metrics;

builder.Services.ConfigureOpenTelemetryMeterProvider(static (_, metrics) => metrics
    .AddView("xihan.invocations", new MetricStreamConfiguration { TagKeys = ["xihan.outcome"] })
    .AddView("xihan.invocation.duration", new MetricStreamConfiguration { TagKeys = ["xihan.outcome"] }));
```

按操作分开的序列，先聚合再比较的查询（求和后按结果分组）结果不变；直接取 `xihan.outcome = failure` 单条序列的查询要先求和。

### 调整直方图的桶

`xihan.invocation.duration` 用 OpenTelemetry 的缺省桶。延迟分布集中、或者想再少一些序列时，给它换一组边界（单位是毫秒）。同一个仪表只配一个视图：两个视图都匹配同一个仪表时会导出两条同名的流，所以去掉操作维度与改桶写在同一个配置里：

```csharp
builder.Services.ConfigureOpenTelemetryMeterProvider(static (_, metrics) => metrics
    .AddView("xihan.invocations", new MetricStreamConfiguration { TagKeys = ["xihan.outcome"] })
    .AddView("xihan.invocation.duration", new ExplicitBucketHistogramConfiguration
    {
        TagKeys = ["xihan.outcome"],
        Boundaries = [10, 50, 100, 250, 500, 1000, 5000],
    }));
```

## 业务打点

应用的追踪与指标直接用 BCL 的 `ActivitySource` 与 `Meter`，把名字加进 `Sources` 与 `Meters` 才会被导出：

```csharp
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MyApp.Diagnostics;

public static class OrderDiagnostics
{
    // 名字要与 XiHan:Observability:OpenTelemetry 的 Sources / Meters 一致才会被导出
    public const string Name = "MyApp.Orders";

    public static ActivitySource ActivitySource { get; } = new(Name);

    public static Meter Meter { get; } = new(Name);

    public static Counter<long> Exported { get; } = Meter.CreateCounter<long>("myapp.orders.exported", "{order}", "Orders written to export files.");
}
```

```csharp
using Microsoft.Extensions.Logging;

namespace MyApp.Diagnostics;

public sealed partial class OrderExporter(ILogger<OrderExporter> logger)
{
    public async Task ExportAsync(string month, CancellationToken cancellationToken)
    {
        // 没有监听者时 StartActivity 返回 null，打点没有额外开销
        using var activity = OrderDiagnostics.ActivitySource.StartActivity("orders.export");
        activity?.SetTag("myapp.month", month);

        await Task.Delay(10, cancellationToken);
        var rows = 1200;

        OrderDiagnostics.Exported.Add(rows);
        LogExported(logger, month, rows);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported {Rows} orders for {Month}.")]
    private static partial void LogExported(ILogger logger, string month, int rows);
}
```

有监听者时，操作处理器里的 `Activity.Current` 就是 `xihan.invoke`，业务 Span 自动成为它的子 Span。命名沿用 OpenTelemetry 的[语义约定](https://opentelemetry.io/docs/specs/semconv/)：小写、点分、以应用前缀开头，单位写成 UCUM 形式（`ms`、`By`、`{order}`）。指标的写法见 .NET 的[创建指标](https://learn.microsoft.com/zh-cn/dotnet/core/diagnostics/metrics-instrumentation)。

## 运行信息

`Observability.Host` 提供 `observability.host@1`（`role: default`，规范 RFC-0023《可观测性：导出与运行信息》）：单例 `IHostMonitor` 读进程与所在主机的 CPU、内存、磁盘、网卡、GPU、主板与运行时长，供管理界面的服务监控使用。契约在 `Observability.Abstractions`，只依赖原语层。

`IHostMonitor` 有七个读取方法：`ReadRuntimeAsync`（进程与运行时）、`ReadProcessorAsync`、`ReadMemoryAsync`、`ReadDisksAsync`、`ReadNetworkInterfacesAsync`、`ReadGpusAsync` 与 `ReadBoardAsync`，各返回一份不可变记录，字段见 [Observability.Abstractions](/packages/observability-abstractions#主要类型)。读取的约定：

- 不启动外部命令：只读 BCL、`/proc` 与 `/sys`、注册表与 kernel32，不用 WMI、PowerShell、`dmidecode`、`lspci`、`nvidia-smi`。读取不会挂起，也没有命令注入面。
- 读不到的项为 `null`，列表读不到为空列表，不以 0 或空串顶替，界面据此区分「没有」与「为零」。单项失败只让该项为空，读取不抛出（取消令牌触发时抛出 `OperationCanceledException`）。
- CPU 型号与核心、GPU、主板首次读取后缓存；内存、磁盘、网卡与运行时每次当场读。
- 使用率与速率是两次采样之差，由后台采样器负责：启动时同步采一次，之后每 `SampleIntervalSeconds`（缺省 5，取值 (0, 3600]）采一次；读取只返回最近算出的值，不睡眠、不等待，启动后第一个间隔内为 `null`。一次采样失败记一条警告，保留上一次的值。
- 不暴露命令行参数、环境变量与当前目录。

Linux 与 Windows 读全部项；macOS 等其他平台只有 BCL 读得到的部分，CPU 型号与使用率、内存、主板的各项为 `null`，GPU 是空列表。容器里的内存与 CPU 使用率是宿主机的数值，不是 cgroup 限额；限额用 .NET 自带的 `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes` 与 `Environment.ProcessorCount`（它们已按 cgroup 调整）。各平台的读取来源与读不到的项见 [Observability.Host](/packages/observability-host#行为与限制)。

把运行信息暴露给服务监控页：

```bash
dotnet add package XiHan.Framework.Observability.Host
```

```csharp
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Observability.Abstractions;
using XiHan.Framework.Observability.Host;

// builder.Build() 之前：装配特性，并把下面的序列化上下文插进 HTTP JSON 选项
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, MonitorJsonContext.Default));
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HostObservabilityFeature>());

// app.UseXiHan() 之后。读取只返回后台采样的最近值，不阻塞请求线程；机器信息只给认证过的调用方
var monitor = app.MapGroup("/monitor").RequireXiHanAuthentication();
monitor.MapGet("/runtime", (IHostMonitor host, CancellationToken ct) => host.ReadRuntimeAsync(ct));
monitor.MapGet("/cpu", (IHostMonitor host, CancellationToken ct) => host.ReadProcessorAsync(ct));
monitor.MapGet("/memory", (IHostMonitor host, CancellationToken ct) => host.ReadMemoryAsync(ct));
monitor.MapGet("/disks", (IHostMonitor host, CancellationToken ct) => host.ReadDisksAsync(ct));
```

```csharp
using System.Text.Json.Serialization;
using XiHan.Framework.Observability.Abstractions;

namespace MyApp.Diagnostics;

// 源生成的序列化上下文，端点返回运行信息时不走反射
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RuntimeInfo))]
[JsonSerializable(typeof(ProcessorInfo))]
[JsonSerializable(typeof(MemoryInfo))]
[JsonSerializable(typeof(IReadOnlyList<DiskInfo>))]
internal sealed partial class MonitorJsonContext : JsonSerializerContext;
```

`Profiles.Full` 已装配 `HostObservabilityFeature`，后台采样循环缺省每 5 秒读一次 CPU 时间与网卡计数。`RequireXiHanAuthentication` 的用法见[端点里使用框架](/web/endpoints)。

运行信息是给人看的当前快照，不是时间序列：要画趋势、做告警，用 OpenTelemetry 导出的 `System.Runtime` 指标与 Collector 的主机指标采集。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Observability:OpenTelemetry:ServiceName` | string | 入口程序集名，取不到时 `xihan` | 资源属性 `service.name` |
| `XiHan:Observability:OpenTelemetry:ServiceVersion` | string | 入口程序集版本 | 资源属性 `service.version` |
| `XiHan:Observability:OpenTelemetry:Tracing` / `Metrics` / `Logging` | bool | `true` | 是否注册对应的提供者 |
| `XiHan:Observability:OpenTelemetry:SamplingRatio` | 0 到 1 | 1 | 根 Span 的采样比例 |
| `XiHan:Observability:OpenTelemetry:Otlp:Enabled` | bool | 自动 | 不写时按端点与环境变量决定 |
| `XiHan:Observability:OpenTelemetry:Otlp:Endpoint` | 绝对 URI | 无 | OTLP 端点 |
| `XiHan:Observability:OpenTelemetry:Otlp:Protocol` | `Grpc` / `HttpProtobuf` | `Grpc` | 只能与 `Otlp:Endpoint` 一起写 |
| `XiHan:Observability:OpenTelemetry:Console` | bool | `false` | 三类信号同时写控制台 |
| `XiHan:Observability:OpenTelemetry:Sources` / `Meters` | 逗号分隔的字符串 | 空 | 追加订阅的 Activity 源与 Meter |
| `XiHan:Observability:Host:SampleIntervalSeconds` | 秒，(0, 3600] | 5 | 运行信息的采样间隔 |

逐项说明见 [Observability.OpenTelemetry](/packages/observability-opentelemetry#配置) 与 [Observability.Host](/packages/observability-host#配置)。取值不合法时（比例越界、端点不是绝对 URI、布尔不是 `true` / `false`、采样间隔越界）装配阶段抛出 `ArgumentException`，应用启动失败。

## 进阶与大型项目

**采样率。** 开发与测试环境用 1；生产环境按流量定：每秒几十次调用以内保持 1，几百到几千次时取 0.1 到 0.01，让后端每秒收到的 Span 数稳定在可承受的量级。框架做的是头部采样（根 Span 开始时就决定），慢请求与失败请求也按比例丢；要「失败全留、成功抽样」，把 `SamplingRatio` 保持为 1，在 [OpenTelemetry Collector](https://opentelemetry.io/zh/docs/collector/) 里做尾部采样。多个服务之间只在入口服务设比例，下游沿用上游的决定，整条链路要么全留要么全丢。

**控制指标基数。** 一个指标的序列数是各标签取值数的乘积。内核的两个指标只有两个标签，`xihan.operation` 的取值不超过登记的操作数；序列仍然太多时去掉这个维度（见上文「去掉操作维度」）。业务打点时，用户 ID、订单号、请求路径、租户 ID 这类无界或大基数的值放进 Span 的属性或日志，不要放进指标的标签；租户数量有限、确实要按租户看时，单独建一个只带租户标签的指标。

**日志量。** 生产环境把 `Default` 调到 Warning，再对关心的类别单独放开；高频路径的 Information 日志要么去掉，要么改成指标。只想减少导出到后端的日志、本地控制台照旧时，对 OpenTelemetry 的日志提供者单独设级别（`Logging:OpenTelemetry:LogLevel`，这是 `Microsoft.Extensions.Logging` 按提供者别名过滤的通用写法）。

**部署 Collector。** 应用只把 OTLP 发给同节点或同集群的 Collector，由它批处理、重试、尾部采样，再转给各个后端（Jaeger、Prometheus、日志平台）；换后端只改 Collector 配置，不改应用。多实例时 `service.instance.id` 取机器名，在 Kubernetes 里就是 Pod 名，各实例的信号能分开看。

**告警。** 基于两个内核指标就能覆盖大部分接口告警：

| 告警 | 依据 |
| --- | --- |
| 失败率升高 | `xihan.invocations` 中 `xihan.outcome = failure` 的速率 ÷ 全部速率，超过基线 |
| 延迟变差 | `xihan.invocation.duration` 的 p95 或 p99 超过目标值 |
| 漏写结果 | `xihan.outcome = unset` 的计数大于 0，说明有处理器没写结果 |
| 被限流或熔断 | 失败按错误码分组需要应用自己的指标，见[弹性与限流](/common/resilience#扩展与二次开发) |
| 资源吃紧 | `System.Runtime` 的内存与 GC 指标、Collector 采集的主机指标 |

**敏感数据。** Span 属性、日志参数与资源属性都会离开进程。不要把令牌、口令、身份证号写进标签或日志参数；内核自己的标签只有操作 ID、结果与插件 ID。

## 扩展与二次开发

**在导出链上加处理器。** 本包注册的是标准的 OpenTelemetry 提供者，应用可以用 `ConfigureOpenTelemetryTracerProvider` 等方法追加处理器、导出器与视图。下面的导出器不发往任何后端，只把超过 1 秒的调用记成一条警告日志：

```csharp
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenTelemetry;

namespace MyApp.Diagnostics;

public sealed partial class SlowInvocationExporter(ILogger<SlowInvocationExporter> logger) : BaseExporter<Activity>
{
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(1);

    // 导出在 SDK 的后台线程上成批调用，不在请求路径上
    public override ExportResult Export(in Batch<Activity> batch)
    {
        foreach (var activity in batch)
        {
            if (activity.OperationName == "xihan.invoke" && activity.Duration > Threshold)
            {
                LogSlow(logger, activity.GetTagItem("xihan.operation") as string ?? "-", activity.Duration.TotalMilliseconds, activity.TraceId.ToHexString());
            }
        }

        return ExportResult.Success;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Slow invocation of {Operation}: {Elapsed} ms ({TraceId}).")]
    private static partial void LogSlow(ILogger logger, string operation, double elapsed, string traceId);
}
```

```csharp
using OpenTelemetry;
using OpenTelemetry.Trace;

builder.Services.ConfigureOpenTelemetryTracerProvider(static (services, tracing) => tracing
    .AddProcessor(new BatchActivityExportProcessor(new SlowInvocationExporter(services.GetRequiredService<ILogger<SlowInvocationExporter>>()))));
```

它只看得到被采样的 Span，`SamplingRatio` 小于 1 时慢调用也会漏掉一部分。

**换掉整套导出。** 写一个提供 `observability.export@1` 的 Provider（比如接厂商自己的 SDK），清单声明 `role: provider`。它被选中后，`Observability.OpenTelemetry` 只登记选项，不注册任何 OpenTelemetry 提供者。Provider 的写法见[写一个 Provider](/extending/provider)。

**把运行信息变成健康条目。** `IHostMonitor` 的读取可能碰到挂起的网络盘，不能放进 `IHealthContributor.Check()`；在后台定时读取，`Check()` 只交出算好的状态：

```csharp
using Microsoft.Extensions.Hosting;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Observability.Abstractions;
using XiHan.Framework.Primitives;

namespace MyApp.Diagnostics;

public sealed class DiskSpaceHealth(IHostMonitor monitor) : BackgroundService, IHealthContributor
{
    private volatile ContributorStatus _status = new("myapp.host.disks", LifecycleState.Ready);

    // Check 必须快速返回、不抛出：只交出后台算好的状态
    public IReadOnlyList<ContributorStatus> Check() => [_status];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            var full = (await monitor.ReadDisksAsync(stoppingToken)).Where(static d => d.UsagePercent is > 90).Select(static d => d.Name).ToArray();
            _status = new ContributorStatus("myapp.host.disks", full.Length == 0 ? LifecycleState.Ready : LifecycleState.Degraded)
            {
                Description = "Disks above 90% usage.",
                Data = new Dictionary<string, object?> { ["full"] = string.Join(',', full) },
                CheckedAt = DateTimeOffset.UtcNow,
            };
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
```

```csharp
builder.Services.AddSingleton<DiskSpaceHealth>();
builder.Services.AddHostedService(static sp => sp.GetRequiredService<DiskSpaceHealth>());
builder.Services.AddSingleton<IHealthContributor>(static sp => sp.GetRequiredService<DiskSpaceHealth>());
```

健康条目的约定与内核的 `PeriodicHealthContributor` 见[生命周期与健康](/startup/lifecycle#健康贡献者)。

**在测试里断言信号。** `XiHan.Framework.Testing` 的 `SpanCapture` 与 `MetricCapture` 订阅指定的源与仪表，不需要装配 OpenTelemetry：

```csharp
[Fact]
public async Task Invocation_RecordsSpanAndMetrics()
{
    using var spans = new SpanCapture([FrameworkDiagnostics.SourceName]);
    using var metrics = new MetricCapture([FrameworkDiagnostics.SourceName]);
    metrics.RestrictToCurrentFlow();
    await using var host = await TestHost.StartAsync(static _ => { });

    var result = await host.InvokeAsync(static context =>
    {
        context.SetOutcome(Error.NotFound("ORDERS_NOTFOUND_001", "orders.not_found"));
        return ValueTask.CompletedTask;
    });

    var span = Assert.Single(spans.Stopped, static a => a.OperationName == "xihan.invoke");
    Assert.Equal("failure", span.GetTagItem("xihan.outcome"));
    Assert.Equal(ActivityStatusCode.Error, span.Status);
    Assert.Equal("ORDERS_NOTFOUND_001", span.StatusDescription);
    Assert.Contains(metrics.Entries, static e => e.Instrument == "xihan.invocations" && Equals(e.Tags["xihan.outcome"], "failure"));
}
```

`RestrictToCurrentFlow()` 丢掉此前收到的，之后只收当前异步流里记录的测量，并行运行的其他测试不会混进来。更多用法见[单元与集成测试](/testing/basics)。

## 常见问题

### 收集器里看不到 Span

依次检查：有没有配置端点或环境变量（都没有时不导出）；`Tracing` 是否为 `false`；`SamplingRatio` 是否为 0，或上游传来的 `traceparent` 标志是「不采样」；应用自己的源有没有加进 `Sources`。先把 `Console` 设为 `true`，能在控制台看到就是导出端的问题。

### 为什么 HTTP 请求的 trace-id 和 `xihan.invoke` 的一样

调用上下文的 trace-id 取自 ASP.NET Core 的请求 Span，`xihan.invoke` 是它的子 Span。Problem Details 里的 `traceId`、审计事件与日志用的都是这个值，拿它能在链路后端直接查到整条链路。

### `xihan.outcome` 为什么是 `unset`

管道走完也没有写入结果：通常是直接交给 `App.InvokeAsync` 的处理器或自写的中间件没有调用 `SetOutcome`。操作处理器的返回值由内核写入结果，不会出现这种情况。

### 怎样接 Prometheus

框架不带 Prometheus 导出器。把 OTLP 发给 Collector，由 Collector 的 Prometheus 导出器暴露抓取端点，或用 Prometheus 自己的 OTLP 接收。指标名与单位在转换时按后端的规则加后缀。

### 容器里的内存使用率为什么比限额高

`IHostMonitor` 读的是宿主机的数值。容器的限额看 `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`，或在 Collector 里采集 cgroup 指标。

## 与其他能力的关系

- 健康与探针：特性的健康条目、`/health/startup`、`/health/ready`、`/health/live` 三个探针在[生命周期与健康](/startup/lifecycle)，本章不重复。
- 审计：日志、追踪与指标面向运维；谁在什么时候做了什么，是业务记录，见[审计](/common/auditing)。两者共享同一个 trace-id，可以从审计事件跳到链路。
- 执行管道：Observe 是管道的第二个阶段，见[执行管道](/startup/pipeline)。
- 弹性：取消与超时的区分由 Resilience 阶段完成，见[弹性与限流](/common/resilience)。

## 相关包与下一步

- [Observability.Abstractions](/packages/observability-abstractions)：`IHostMonitor` 与运行信息类型
- [Observability.OpenTelemetry](/packages/observability-opentelemetry)：导出器、采样与配置
- [Observability.Host](/packages/observability-host)：运行信息的采样与平台支持
- [Kernel](/packages/kernel)：`FrameworkDiagnostics` 与 `ObserveMiddleware`
- 概念：[可观测性](/concepts/observability)
- 外部参考：[OpenTelemetry 概念](https://opentelemetry.io/zh/docs/concepts/)、[.NET 的可观测性与 OpenTelemetry](https://learn.microsoft.com/zh-cn/dotnet/core/diagnostics/observability-with-otel)、[.NET 分布式跟踪](https://learn.microsoft.com/zh-cn/dotnet/core/diagnostics/distributed-tracing)
- 下一页：[弹性与限流](/common/resilience)
