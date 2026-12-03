来源：https://framework.docs.xihanfun.com/packages/observability-opentelemetry

# XiHan.Framework.Observability.OpenTelemetry

可观测性导出的默认实现：把内核与 .NET、ASP.NET Core 内置的 Activity、Meter 与日志接到 OpenTelemetry，按配置启用 OTLP 与控制台导出器、采样与资源属性。这页讲它注册了什么、导出器怎样启用、配置项全集，以及怎样在它注册的提供者上追加视图、处理器与导出器。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Observability.OpenTelemetry` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `observability.export@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `OpenTelemetryObservabilityFeature`（清单 `xihan.observability.opentelemetry`） |
| 配置节 | `XiHan:Observability:OpenTelemetry` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Observability.Abstractions`、`OpenTelemetry.Extensions.Hosting`、`OpenTelemetry.Exporter.OpenTelemetryProtocol`、`OpenTelemetry.Exporter.Console` |
| AOT | 兼容 |
| 稳定性 | 公开类型 `[ApiLevel(Stable, "5.0")]`；清单声明 `Stability.Preview` |

## 概述

内核只依赖 `System.Diagnostics`：`FrameworkDiagnostics.ActivitySource` 发出 `xihan.invoke` 与宿主调用插件的 `xihan.plugin.invoke`，`FrameworkDiagnostics.Meter` 发出 `xihan.invocations` 计数与 `xihan.invocation.duration` 直方图，名字都是 `XiHan.Framework`；信号与标签的完整说明见[日志与可观测性](/common/observability#内核发出什么)。本包在被能力图谱选中时调用 `AddOpenTelemetry()`：

| 部分 | 注册的内容 |
| --- | --- |
| 资源 | `service.name`、`service.version` 取配置或入口程序集，`service.instance.id` 取机器名 |
| 追踪（`Tracing`） | 订阅缺省源与 `Sources`；采样器 `ParentBasedSampler(TraceIdRatioBasedSampler(SamplingRatio))` |
| 指标（`Metrics`） | 订阅缺省 Meter 与 `Meters` |
| 日志（`Logging`） | 把 `Microsoft.Extensions.Logging` 的日志接到 OpenTelemetry 的日志提供者 |
| 导出 | 按下图的规则启用一个跨三类信号的 OTLP 导出器；`Console` 为真时三类信号再各接一个控制台导出器 |

> 图：OTLP 导出器按显式开关、配置端点、标准环境变量的顺序决定是否启用；什么都没配就不导出，也不向本机空端口重试

ASP.NET Core 与 `HttpClient` 不装检测包，按名字订阅它们原生发出的源与仪表。提供者在内核的启动核对里建出，早于任何特性启动。

## 何时使用

要把链路、指标与日志送进 OpenTelemetry Collector、Jaeger、Prometheus（经 Collector）、云厂商的可观测性服务等后端时。`Profiles.Full` 已包含本包；不装配时内核照样发出 Activity 与 Meter，只是没有导出，`dotnet-counters`、`dotnet-trace` 仍然能看到。只要进程与主机的运行信息时用 [Observability.Host](/packages/observability-host)。

要接 OpenTelemetry 之外的 SDK 时，写一个提供 `observability.export@1` 的 Provider 顶替本包，见下文「扩展与二次开发」。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Observability.OpenTelemetry
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OpenTelemetryObservabilityFeature>());
```

## 配置

键都在 `XiHan:Observability:OpenTelemetry` 下：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `ServiceName` | string | 入口程序集名，取不到时 `xihan` | 资源属性 `service.name`；只有空白或有孤立的代理项时装配失败 |
| `ServiceVersion` | string | 入口程序集版本 | 资源属性 `service.version` |
| `Tracing` | bool | `true` | 是否注册追踪提供者 |
| `Metrics` | bool | `true` | 是否注册指标提供者 |
| `Logging` | bool | `true` | 是否把日志经 OpenTelemetry 导出 |
| `SamplingRatio` | 0 到 1 | 1 | 根 Span 的采样比例 |
| `Otlp:Enabled` | bool | 自动 | 不写时：有 `Otlp:Endpoint` 或环境变量 `OTEL_EXPORTER_OTLP_ENDPOINT` 即启用 |
| `Otlp:Endpoint` | 绝对 URI | 无 | OTLP 端点；空白视为没写 |
| `Otlp:Protocol` | `Grpc` / `HttpProtobuf`（不区分大小写） | `Grpc` | 只能与 `Otlp:Endpoint` 一起写，只写协议时装配失败 |
| `Console` | bool | `false` | 三类信号同时写控制台导出器 |
| `Sources` | 逗号分隔的字符串 | 空 | 追加订阅的 Activity 源 |
| `Meters` | 逗号分隔的字符串 | 空 | 追加订阅的 Meter |

```json
{
  "XiHan": {
    "Observability": {
      "OpenTelemetry": {
        "ServiceName": "orders",
        "SamplingRatio": 0.2,
        "Otlp": { "Endpoint": "http://localhost:4318", "Protocol": "HttpProtobuf" },
        "Console": false,
        "Sources": "MyApp.Orders",
        "Meters": "MyApp.Orders"
      }
    }
  }
}
```

`Sources` 与 `Meters` 是一个逗号分隔的字符串，不是 JSON 数组：写成数组时读不到，应用的源不会被订阅。环境变量写 `XiHan__Observability__OpenTelemetry__Sources=MyApp.Orders,MyApp.Billing`。

比例越界、端点不是绝对 URI、协议名或布尔值不合法时，`OpenTelemetryOptions.FromConfiguration` 抛出 `ArgumentException`，消息带配置键，应用在装配阶段失败。

只靠环境变量启用 OTLP 时，端点与协议都按 OpenTelemetry 的标准环境变量（`OTEL_EXPORTER_OTLP_ENDPOINT`、`OTEL_EXPORTER_OTLP_PROTOCOL`）与默认端口决定，见 [OTLP 导出器配置](https://opentelemetry.io/docs/languages/sdk-configuration/otlp-exporter/)。`Otlp:Enabled = true` 而端点与环境变量都没给时，导出器发往标准的默认端点。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `OpenTelemetryObservabilityFeature` | 能力包入口 |
| `OpenTelemetryOptions` | `ServiceName`、`ServiceVersion`、`Tracing`、`Metrics`、`Logging`、`SamplingRatio`、`Otlp`（`bool?`，对应 `Otlp:Enabled`）、`OtlpEndpoint`、`OtlpProtocol`、`Console`、`Sources`、`Meters`；`ExportsOtlp` 是按规则算出的「是否启用 OTLP」；`ConfigurationSection` 为 `XiHan:Observability:OpenTelemetry` |
| `OtlpProtocol` | `Grpc`（默认端口 4317）、`HttpProtobuf`（默认端口 4318） |
| `OpenTelemetryDefaults` | 缺省订阅的 `Sources` 与 `Meters`，以及 `OtlpEndpointVariable`（`OTEL_EXPORTER_OTLP_ENDPOINT`） |

缺省订阅：

| 类别 | 名字 |
| --- | --- |
| Activity 源 | `XiHan.Framework`、`Microsoft.AspNetCore`、`System.Net.Http` |
| Meter | `XiHan.Framework`、`Microsoft.AspNetCore.Hosting`、`Microsoft.AspNetCore.Server.Kestrel`、`System.Net.Http`、`System.Runtime` |

各 Meter 发出的指标见 [.NET 的内置指标](https://learn.microsoft.com/zh-cn/dotnet/core/diagnostics/built-in-metrics)。

## 使用示例

本包注册的是标准的 OpenTelemetry 提供者，应用可以用 `ConfigureOpenTelemetryTracerProvider`、`ConfigureOpenTelemetryMeterProvider` 在其上追加处理器、导出器与视图。测试里收集内核 Span：

```csharp
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using XiHan.Framework.Observability.OpenTelemetry;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace MyApp.Tests;

public sealed class TracingTests
{
    [Fact]
    public async Task Invocation_ProducesKernelSpan()
    {
        var activities = new List<Activity>();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<OpenTelemetryObservabilityFeature>(),
            services: services => services.ConfigureOpenTelemetryTracerProvider((_, tracing) => tracing.AddInMemoryExporter(activities)));

        // 提供者在启动时已经建出，这里取出来是为了导出前 ForceFlush
        var tracer = host.Services.GetRequiredService<TracerProvider>();
        await host.InvokeAsync(static context =>
        {
            context.SetOutcome(Result.Success());
            return ValueTask.CompletedTask;
        });

        tracer.ForceFlush();
        var span = Assert.Single(activities, static a => a.OperationName == "xihan.invoke");
        Assert.Equal("success", span.GetTagItem("xihan.outcome"));
    }
}
```

`AddInMemoryExporter` 来自 `OpenTelemetry.Exporter.InMemory` 包，只在测试项目里引用。只断言内核信号、不关心导出时，用 `XiHan.Framework.Testing` 的 `SpanCapture` 与 `MetricCapture` 更轻，见[日志与可观测性](/common/observability#扩展与二次开发)。

去掉指标的操作维度、换直方图的桶，写法见[日志与可观测性](/common/observability#去掉操作维度)。

## 行为与限制

- 能力没被选中时（另有显式 Provider 提供 `observability.export@1`）只登记选项，不注册任何提供者。
- `Tracing`、`Metrics`、`Logging` 为假时对应的提供者不注册，`TracerProvider` 等服务不存在。
- 提供者在内核的启动核对里建出，早于任何特性启动，特性启动期间产生的 Span 与指标都收得到，与特性的先后无关；导出器配置有误、提供者建不出时应用启动失败。
- `xihan.invoke` 的父级与采样：同一 trace 的当前 Activity 是父级，否则以上游 `traceparent` 为远端父级（上游「不采样」就不采样），没有上游时是按 `SamplingRatio` 采样的根 Span；HTTP 与消息两种载体的细节见[日志与可观测性](/common/observability#采样)。采样只影响追踪，指标与日志不受影响。
- 指标 `xihan.invocations` 与 `xihan.invocation.duration` 的序列按 `xihan.operation` × `xihan.outcome` 分开；要去掉操作维度，给这两个仪表各加一个只留 `xihan.outcome` 的视图，见[日志与可观测性](/common/observability#去掉操作维度)。
- 只写 `Otlp:Protocol` 不写 `Otlp:Endpoint` 时装配失败：没有端点时导出器只看标准环境变量，配置里的协议不会生效，所以在装配时报出来。
- 本包没有健康条目；导出失败（后端不可达、超时）由 OpenTelemetry SDK 自身重试与丢弃，不影响调用。

## 进阶与大型项目

- **采样率**：开发与测试用 1，生产按流量取 0.1 到 0.01；要「失败全留、成功抽样」，`SamplingRatio` 保持 1，在 Collector 做尾部采样。只在入口服务设比例，下游沿用上游的决定。
- **导出走 Collector**：应用只把 OTLP 发给同节点或同集群的 [Collector](https://opentelemetry.io/zh/docs/collector/)，批处理、重试、尾部采样与多后端分发都在 Collector 里做，换后端不改应用。
- **服务名**：`ServiceName` 显式写成稳定的服务名，不要依赖入口程序集名；同一服务的所有实例用同一个名字，靠 `service.instance.id`（机器名，Kubernetes 里是 Pod 名）区分实例。
- **控制量**：指标的基数与日志的级别控制见[日志与可观测性](/common/observability#进阶与大型项目)。不需要导出日志（已有日志采集）时把 `Logging` 设为 `false`，避免同一份日志进两套系统。
- **开发环境**：`Console = true` 打印三类信号，量大时会拖慢应用，只在本机排查时开。

## 扩展与二次开发

- **追加处理器与导出器**：`ConfigureOpenTelemetryTracerProvider`、`ConfigureOpenTelemetryMeterProvider`、`ConfigureOpenTelemetryLoggerProvider` 是 OpenTelemetry 的标准扩展点，本包注册的提供者会合并这些配置。示例（把慢调用记成警告日志的导出器）见[日志与可观测性](/common/observability#扩展与二次开发)。
- **追加资源属性**：部署环境、区域这类属性用 OpenTelemetry 的标准环境变量 `OTEL_RESOURCE_ATTRIBUTES`（如 `deployment.environment=prod,cloud.region=cn-east`）。
- **换掉整套导出**：写一个提供 `observability.export@1` 的 Provider（清单 `Role = ManifestRole.Provider`），它被选中后本包只登记选项。写法见[写一个 Provider](/extending/provider)。

## 常见问题

### 配了 `Sources` 还是看不到自己的 Span

确认写的是逗号分隔的字符串而不是数组，名字与 `ActivitySource` 的名字完全一致（区分大小写），并且这次调用被采样了（`SamplingRatio` 或上游的采样标志）。先打开 `Console` 看本机有没有输出。

### 启动时报 `Otlp:Protocol only applies together with …`

写了 `Otlp:Protocol` 却没写 `Otlp:Endpoint`。要么两个一起写，要么都不写、改用标准环境变量 `OTEL_EXPORTER_OTLP_ENDPOINT` 与 `OTEL_EXPORTER_OTLP_PROTOCOL`。

### 没有收集器时会不会一直重试

不会。没写 `Otlp:Enabled`、没配端点也没设环境变量时根本不装配 OTLP 导出器，信号照常产生，只是没人导出。

### 想用 HTTP 而不是 gRPC

写 `"Otlp": { "Endpoint": "http://collector:4318", "Protocol": "HttpProtobuf" }`。HTTP 方式的端点是基地址，SDK 按信号追加路径。

## 相关

- [日志与可观测性](/common/observability#导出到-opentelemetry)
- [Observability.Abstractions](/packages/observability-abstractions)
- [Observability.Host](/packages/observability-host)
- [Kernel](/packages/kernel)
- 规范：RFC-0023《可观测性：导出与运行信息》
- 外部参考：[OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/)、[OTLP 导出器规范](https://opentelemetry.io/docs/specs/otel/protocol/exporter/)
