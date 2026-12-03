来源：https://framework.docs.xihanfun.com/packages/observability-host

# XiHan.Framework.Observability.Host

运行信息的默认实现：单例 `IHostMonitor` 读进程与所在主机的 CPU、内存、磁盘、网卡、GPU、主板与运行时长，后台采样 CPU 使用率与网卡速率。这页讲它怎样采样、各平台从哪里读、读不到什么，以及容器与生产环境里要注意的地方。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Observability.Host` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `observability.host@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `HostObservabilityFeature`（清单 `xihan.observability.host`，`IHostedFeature`） |
| 配置节 | `XiHan:Observability:Host` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Observability.Abstractions`、`Microsoft.Extensions.Logging.Abstractions`；没有其他第三方包 |
| AOT | 兼容（系统调用经 `LibraryImport` 源生成） |
| 稳定性 | Preview |

## 概述

特性被选中时注册三个单例：按当前操作系统创建的平台读取器（Linux、Windows，其他平台只用 BCL）、后台采样器与 `IHostMonitor`。`StartAsync` 同步采第一次样，再起后台循环 `observability.host.sampler`；`StopAsync` 结束循环，最近算出的值保留。没被选中时只登记选项。

读取分三类，契约见 [Observability.Abstractions](/packages/observability-abstractions#概述)：

- **首次读取后缓存**：CPU 型号与核心、GPU、主板。第一次读取放到线程池，之后直接返回缓存。
- **每次当场读**：内存、磁盘、网卡与运行时。内存、磁盘与网卡的读取放到线程池，按调用方的取消令牌放弃等待，挂起的网络盘不占请求线程。
- **后台采样的差值**：使用率与速率要两次采样求差，由采样器按间隔计算，读取只返回最近算出的值。

> 图：使用率与速率是相邻两次采样之差：启动时同步采第一次，此后按间隔采；读取只拿最近算出的值，第一个间隔内为 null

| 量 | 算法 |
| --- | --- |
| 系统 CPU 使用率 | 1 − 空闲增量 / 总增量 |
| 进程 CPU 使用率 | 进程处理器时间增量 /（经过时间 × 逻辑核心数） |
| 网卡收发速率 | 累计字节增量 / 经过时间 |

计数变小（回绕、网卡重建）或总增量为零时该项为空；百分比限制在 0 到 100，不取整。一次采样失败以 Warning 记一条日志（`Host sampling failed; the previous usage values are kept.`），保留上一次的值，循环继续。

## 何时使用

管理界面要显示服务器状态、运维脚本要按阈值做简单检查时。它给的是当前快照，不保留历史；要看趋势和持续告警，用 [Observability.OpenTelemetry](/packages/observability-opentelemetry) 导出的运行时指标，以及 Collector 的主机指标采集。两个包互不依赖。

`Profiles.Full` 已装配本包；不需要运行信息、又想省下后台采样时，改用 `Profiles.Standard` 自行组合。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Observability.Host
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HostObservabilityFeature>());
```

服务监控页的端点与序列化上下文见[日志与可观测性](/common/observability#运行信息)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Observability:Host:SampleIntervalSeconds` | 秒，(0, 3600]，可带小数 | 5 | 采样间隔，CPU 使用率与网卡速率是相邻两次采样之差 |

```json
{ "XiHan": { "Observability": { "Host": { "SampleIntervalSeconds": 5 } } } }
```

取值越界或不是数值时 `HostObservabilityOptions.FromConfiguration` 抛出 `ArgumentException`（消息带配置键），应用在装配阶段失败；上限是 `HostObservabilityOptions.MaxSampleInterval`（1 小时）。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `HostObservabilityFeature` | 能力包入口；启动时采第一次样并起采样循环 |
| `HostObservabilityOptions` | `SampleInterval`（`TimeSpan`，缺省 5 秒，配置键是 `SampleIntervalSeconds`）、`MaxSampleInterval`；`ConfigurationSection` 为 `XiHan:Observability:Host`；`FromConfiguration(IConfiguration)` |
| `IHostMonitor`（抽象包） | 七个读取方法，见 [Observability.Abstractions](/packages/observability-abstractions#主要类型) |

平台读取器与采样器是内部类型，应用只通过 `IHostMonitor` 读取。

## 使用示例

在测试里把采样间隔调短，等第一次使用率出来再断言：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Observability.Abstractions;
using XiHan.Framework.Observability.Host;
using XiHan.Framework.Testing;
using Xunit;

namespace MyApp.Tests;

public sealed class MonitorTests
{
    [Fact]
    public async Task CpuUsage_AppearsAfterOneInterval()
    {
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<HostObservabilityFeature>(),
            [new("XiHan:Observability:Host:SampleIntervalSeconds", "0.1")]);
        var monitor = host.Services.GetRequiredService<IHostMonitor>();

        // 只有 Linux 与 Windows 读得到系统 CPU 时间
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while ((await monitor.ReadProcessorAsync(timeout.Token)).UsagePercent is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }

            Assert.InRange((await monitor.ReadProcessorAsync(CancellationToken.None)).UsagePercent!.Value, 0d, 100d);
        }
    }
}
```

## 行为与限制

- 不启动外部命令：只读 BCL、`/proc` 与 `/sys`、`pci.ids`、注册表与 kernel32 的 `GetSystemTimes`、`GetLogicalProcessorInformation`、`K32GetPerformanceInfo`；不用 WMI、PowerShell、`dmidecode`、`lspci`、`nvidia-smi`、`top`。
- 读不到的项为 `null`，列表读不到为空列表；字符串去掉首尾空白后为空也视为读不到。单项失败（权限不足、文件缺失、平台不支持）不影响其他项，读取不抛出、不睡眠、不等待采样；取消令牌触发时抛出 `OperationCanceledException`。
- 不暴露命令行参数、环境变量与当前目录。

各平台的读取来源：

| 项 | Linux | Windows | 其他（macOS 等） |
| --- | --- | --- | --- |
| CPU 型号、厂商 | `/proc/cpuinfo` 的 `model name`（没有时取 `Hardware`）、`vendor_id` | 注册表 `HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0` 的 `ProcessorNameString`、`VendorIdentifier` | 空 |
| 物理核心、最后一级缓存 | `/sys/devices/system/cpu/cpu<N>/topology/` 里不同的（`physical_package_id`，`core_id`）组合数；`cpu0/cache/index<N>/` 里 `level` 最高、`type` 不是 `Instruction` 的一项的 `size`，同一级有几项时取目录名按字节序最前的 | `GetLogicalProcessorInformation`：处理器核心条目数；缓存条目里级别最高、不是指令缓存的一项，同一级取先出现的 | 空 |
| 标称频率 | `cpu0/cpufreq/base_frequency`，没有时取 `cpuinfo_max_freq`（kHz 除以 1000，不取整） | 注册表 `~MHz` | 空 |
| CPU 使用率 | `/proc/stat` 第一个以 `cpu` 加空格起头的行，名字之后的前八列（至少四列）：空闲 = `idle` + `iowait`，总计 = 这几列之和，`guest` 两列不再加 | `GetSystemTimes`：空闲 = 空闲时间，总计 = 内核时间 + 用户时间 | 空 |
| 内存 | `/proc/meminfo` 的 `MemTotal`、`MemAvailable`、`MemFree`、`Buffers` + `Cached`，数值是 kB、乘以 1024 | `K32GetPerformanceInfo` 的页数乘以页大小（空闲为空） | 空 |
| 系统运行时长 | `/proc/uptime` 的第一列，按十进制小数读（只有数字与至多一个小数点），带符号、指数的写法读成空 | `Environment.TickCount64` | `Environment.TickCount64` |
| 磁盘 | `/proc/self/mounts` 里以 `/dev/` 开头、不是 `/dev/loop` 的设备，每个设备取第一个挂载点，容量取 `DriveInfo` | `DriveInfo` 里就绪的固定、可移动与网络盘 | 同 Windows |
| 网卡 | `NetworkInterface`，平台不支持的属性为空 | 同左 | 同左 |
| GPU | `/sys/class/drm/card<N>/device`，名称与厂商名查 `pci.ids`（`/usr/share/hwdata`、`/usr/share/misc`、`/usr/share`） | 注册表显示适配器类 `{4d36e968-e325-11ce-bfc1-08002be10318}` 下 `MatchingDeviceId` 以 `pci` 开头的子键 | 空列表 |
| 主板 | `/sys/class/dmi/id/` 的 `board_*`、`sys_vendor`、`product_name`、`bios_*` | 注册表 `HKLM\HARDWARE\DESCRIPTION\System\BIOS`（没有序列号） | 空 |

每一项的逐条取法（各列的含义、单位、`pci.ids` 的查法、读不出的写法）写在 RFC-0023「平台读取路径」，Linux 的取法另有一致性向量 `observability/host-usage.json` 的 `linux` 一节，本包的测试回放它。

已知的取舍：没有 NVIDIA 专有驱动的显存与温度、GPU 与显存使用率；Windows 没有 GPU 温度与主板序列号、没有空闲内存；Linux 的 `board_serial` 只有 root 读得到；容器里的内存与 CPU 使用率是宿主机的数值，不是 cgroup 限额，逻辑核心数是 .NET 看到的可用核心数。完整的取舍列在 RFC-0023。

## 进阶与大型项目

- **采样间隔**：缺省 5 秒对服务监控页足够。调短（如 1 秒）让使用率更跟手，代价是每秒多读一次 `/proc/stat` 或 `GetSystemTimes` 与网卡计数，开销很小但不为零；调长则使用率是更长时间的平均值，短时尖峰会被抹平。
- **容器**：Kubernetes 里读到的是节点的 CPU 与内存，多个 Pod 读到同一组数。按容器限额显示时，界面上另给 `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes` 与 `Environment.ProcessorCount`；容量告警交给 Collector 的 cgroup 或 kubelet 指标。
- **安全**：运行信息含机器名、运行账户、网卡地址、网关与 DNS，监控端点只给认证过的管理员，不要挂在匿名路由上。
- **多实例**：每个实例只读自己所在的主机。管理界面要汇总时，逐个实例调用它们的监控端点，或者改用集中的指标系统。

## 扩展与二次开发

- **自写实现**：要在其他平台读到更多项，或从外部监控代理读取，写一个提供 `observability.host@1` 的 Provider，要点见 [Observability.Abstractions](/packages/observability-abstractions#扩展与二次开发)。显式 Provider 被选中后，本包只登记选项。
- **健康条目**：把磁盘、内存阈值变成 `/health/details` 里的条目时，在后台定时读取，`Check()` 只交出算好的状态，示例见[日志与可观测性](/common/observability#扩展与二次开发)。
- **一致性向量**：Linux 的取法有向量 `observability/host-usage.json` 的 `linux` 一节，本包的测试回放它；自写实现可以用同一份向量核对 `/proc` 的解析。

## 常见问题

### 启动后 CPU 使用率为什么是空的

使用率要两次采样之差，启动后第一个间隔内还没有第二次采样，读取返回 `null`。界面显示「采样中」即可，等一个 `SampleIntervalSeconds` 就有值。

### macOS 上大部分字段都是空的

内置实现只为 Linux 与 Windows 读系统文件与系统调用，其他平台只有 BCL 读得到的部分（运行时、磁盘、网卡、系统运行时长）。

### 读取会不会卡住请求

不会。使用率与速率只返回后台算好的值；可能阻塞的读取（磁盘、首次的硬件探测）放在线程池，调用方的取消令牌触发就不再等待。

## 相关

- [日志与可观测性](/common/observability#运行信息)
- [Observability.Abstractions](/packages/observability-abstractions)
- [Observability.OpenTelemetry](/packages/observability-opentelemetry)
- [Profiles.Full](/packages/profiles-full)
- 规范：RFC-0023《可观测性：导出与运行信息》
