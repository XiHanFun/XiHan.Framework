来源：https://framework.docs.xihanfun.com/packages/observability-abstractions

# XiHan.Framework.Observability.Abstractions

可观测性的抽象包：两项能力的 ID（导出与运行信息），以及进程与主机运行信息的契约 `IHostMonitor` 与七份记录。读完这页，我们知道服务监控页能拿到哪些字段、哪些值会是空的，以及怎样自己实现一个 `IHostMonitor`。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Observability.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `observability.export@1` 与 `observability.host@1`（`ObservabilityCapabilities`），本包不提供 |
| 特性入口 | 无 |
| 配置节 | 无 |
| 依赖 | `XiHan.Framework.Primitives`；无第三方包 |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概述

内核的追踪与指标直接基于 `System.Diagnostics`，不需要抽象，内核发出的信号见[日志与可观测性](/common/observability#内核发出什么)。本包只承载两件事：

- **能力 ID**：`observability.export`（导出，由 [Observability.OpenTelemetry](/packages/observability-opentelemetry) 提供）与 `observability.host`（运行信息，由 [Observability.Host](/packages/observability-host) 提供），供实现包与应用清单共用。
- **运行信息的契约**：`IHostMonitor` 与它返回的七份不可变记录，供管理界面的服务监控读取（规范 RFC-0023《可观测性：导出与运行信息》）。

> 图：IHostMonitor 的七个方法按取值方式分三类：硬件信息首次读后缓存，容量类每次当场读，使用率与速率取后台采样的差值

契约对实现的要求：

- 读取不抛出：读不到的项为 `null`，列表读不到为空列表，不以 0 或空串顶替；单项失败不影响其他项。
- 不启动外部命令，不暴露命令行参数、环境变量与当前目录。
- 方法都收取消令牌：可能阻塞的系统调用（挂起的网络盘、首次的硬件探测）不占调用方的线程，取消即不再等待。
- 使用率与速率取后台采样器最近一次的值，读取不睡眠、不等待采样，启动后第一个采样间隔内为空。
- CPU 型号与核心、GPU、主板首次读取后缓存。

## 何时使用

| 场景 | 引用 |
| --- | --- |
| 应用代码依赖 `IHostMonitor`（服务监控端点、容量检查） | 本包；装配时再选实现 [Observability.Host](/packages/observability-host) |
| 清单里按能力 ID 声明依赖 | 本包的 `ObservabilityCapabilities` |
| 导出链路、指标与日志 | 不需要本包的类型，直接装配 [Observability.OpenTelemetry](/packages/observability-opentelemetry) |

## 安装与启用

```bash
dotnet add package XiHan.Framework.Observability.Abstractions
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。两个实现包都依赖本包，`Profiles.Full` 已包含。本包没有特性入口，`IHostMonitor` 由被选中的实现注册。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `ObservabilityCapabilities` | `Export`（`observability.export`）、`Host`（`observability.host`）、`Version`（1） |
| `IHostMonitor` | `ReadRuntimeAsync`、`ReadProcessorAsync`、`ReadMemoryAsync`、`ReadDisksAsync`、`ReadNetworkInterfacesAsync`、`ReadGpusAsync`、`ReadBoardAsync`，都接受 `CancellationToken`、返回 `ValueTask` |
| `RuntimeInfo` | `OsDescription`、`OsPlatform`（`windows` / `linux` / `macos` / `freebsd` / `other`）、`OsVersion`、`OsArchitecture`、`Framework`、`RuntimeIdentifier`、`ProcessArchitecture`、`MachineName`、`UserName`、`Interactive`、`ProcessId`、`ProcessName`、`ProcessStartedAt`、`ProcessUptime`、`SystemStartedAt`、`SystemUptime`、`WorkingSetBytes`、`PrivateBytes`、`ManagedHeapBytes`、`ThreadCount`、`HandleCount`、`Gen0Collections` / `Gen1Collections` / `Gen2Collections`、`ProcessCpuUsagePercent` |
| `ProcessorInfo` | `Name`、`Vendor`、`Architecture`、`PhysicalCores`、`LogicalCores`、`FrequencyMhz`、`CacheBytes`、`UsagePercent` |
| `MemoryInfo` | `TotalBytes`、`AvailableBytes`、`FreeBytes`、`CachedBytes`、`UsedBytes`（总量减可用）、`UsagePercent` |
| `DiskInfo` | `Name`、`Device`、`Label`、`Format`、`Type`、`TotalBytes`、`FreeBytes`、`AvailableBytes`（当前用户可用）、`UsedBytes`（总量减空闲）、`UsagePercent` |
| `NetworkInterfaceInfo` | `Id`、`Name`、`Description`、`Type`、`Status`、`SpeedBitsPerSecond`、`PhysicalAddress`、`IPv4Addresses`、`IPv6Addresses`、`Gateways`、`DnsServers`、`BytesReceived` / `BytesSent`、`PacketsReceived` / `PacketsSent`、`ReceiveBytesPerSecond` / `SendBytesPerSecond` |
| `GpuInfo` | `Name`、`Vendor`、`VendorId`、`DeviceId`、`Driver`、`DriverVersion`、`MemoryBytes`、`TemperatureCelsius` |
| `BoardInfo` | `Manufacturer`、`Product`、`Version`、`SerialNumber`、`SystemManufacturer`、`SystemProduct`、`BiosVendor`、`BiosVersion`、`BiosDate` |

各方法的取值方式：

| 方法 | 返回 | 取值 |
| --- | --- | --- |
| `ReadRuntimeAsync` | `RuntimeInfo` | 每次当场读；`ProcessCpuUsagePercent` 取后台采样 |
| `ReadProcessorAsync` | `ProcessorInfo` | 型号、核心、频率、缓存首次读取后缓存；`UsagePercent` 取后台采样 |
| `ReadMemoryAsync` | `MemoryInfo` | 每次当场读 |
| `ReadDisksAsync` | `IReadOnlyList<DiskInfo>` | 每次当场读 |
| `ReadNetworkInterfacesAsync` | `IReadOnlyList<NetworkInterfaceInfo>` | 每次当场读；收发速率取后台采样 |
| `ReadGpusAsync` | `IReadOnlyList<GpuInfo>` | 首次读取后缓存 |
| `ReadBoardAsync` | `BoardInfo` | 首次读取后缓存 |

## 使用示例

在后台作业或服务里读取并判断阈值，空值表示读不到，不当作 0：

```csharp
using XiHan.Framework.Observability.Abstractions;

namespace MyApp.Diagnostics;

public sealed class CapacityCheck(IHostMonitor monitor)
{
    public async ValueTask<IReadOnlyList<string>> FindAlertsAsync(CancellationToken cancellationToken)
    {
        var alerts = new List<string>();
        if ((await monitor.ReadMemoryAsync(cancellationToken)).UsagePercent is > 90)
        {
            alerts.Add("memory");
        }

        // 启动后第一个采样间隔内 UsagePercent 为 null，这里自然跳过
        if ((await monitor.ReadProcessorAsync(cancellationToken)).UsagePercent is > 95)
        {
            alerts.Add("cpu");
        }

        // 挂起的网络盘不占调用方的线程；取消即不再等待
        foreach (var disk in await monitor.ReadDisksAsync(cancellationToken))
        {
            if (disk.UsagePercent is > 85)
            {
                alerts.Add($"disk:{disk.Name}");
            }
        }

        return alerts;
    }
}
```

`is > 90` 这样的模式匹配对 `null` 自然为假，不会把「读不到」误判成「为零」或「超阈值」。服务监控页的端点写法见[日志与可观测性](/common/observability#运行信息)。

## 行为与限制

- 契约只规定读取的语义；平台读取路径、采样与缓存由实现决定，内置实现的规则见 [Observability.Host](/packages/observability-host#行为与限制)。
- 百分比在 0 到 100 之间、不取整；收发速率 `ReceiveBytesPerSecond` / `SendBytesPerSecond` 的单位是字节每秒，网卡链路速率 `SpeedBitsPerSecond` 的单位是 bit/s。
- 网卡地址读得到前缀长度时带上，如 `192.168.1.5/24`。
- 记录不包含命令行参数、环境变量与当前目录。
- `RuntimeInfo.UserName` 是运行进程的系统账户，不是登录凭据，`ToString()` 照常打印。
- 取消令牌触发时，读取抛出 `OperationCanceledException`；这是唯一会抛出的情形。

## 扩展与二次开发

内置实现覆盖 Linux 与 Windows。要在别的平台读到更多项，或从外部的监控代理读取，自写一个提供 `observability.host@1` 的 Provider：

1. 实现 `IHostMonitor`，遵守上文的契约：读不到给 `null`，不抛出，不启动外部命令，可能阻塞的读取放到线程池并按取消令牌放弃等待。
2. 清单声明 `Provides = [new CapabilityDeclaration(ObservabilityCapabilities.Host, ObservabilityCapabilities.Version)]`、`Role = ManifestRole.Provider`；被选中时登记 `IHostMonitor` 单例；内置的 `Observability.Host` 没被选中时只登记选项，不注册读取器与采样器。
3. 使用率与速率需要两次采样之差时，在特性的 `StartAsync` 里起后台循环，读取只返回最近的值。

写法见[写一个 Provider](/extending/provider)，后台循环见[生命周期与健康](/startup/lifecycle#特性里的后台循环)。本包没有一致性套件，测试按上面的契约写断言。

## 常见问题

### 为什么有的字段一直是 `null`

平台读不到，或者权限不够（例如 Linux 的主板序列号只有 root 读得到）。契约要求读不到就给 `null`，界面显示「不可用」即可。各平台能读到哪些项见 [Observability.Host](/packages/observability-host#行为与限制)。

### `UsedBytes` 为什么和系统工具显示的不一样

内存的 `UsedBytes` 是总量减可用（可用含可回收的缓存），磁盘的 `UsedBytes` 是总量减空闲。不同工具对「已用」的定义不同，比较时看清口径。

### 能用它做告警吗

能做简单的阈值检查（如上例），但它只给当前快照，不保留历史。要看趋势、做持续告警，用 OpenTelemetry 导出的运行时指标与 Collector 的主机指标。

## 相关

- [日志与可观测性](/common/observability#运行信息)
- [Observability.Host](/packages/observability-host)
- [Observability.OpenTelemetry](/packages/observability-opentelemetry)
- 规范：RFC-0023《可观测性：导出与运行信息》
