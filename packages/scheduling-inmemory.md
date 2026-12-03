来源：https://framework.docs.xihanfun.com/packages/scheduling-inmemory

# XiHan.Framework.Scheduling.InMemory

调度的默认实现，同时提供 `scheduling.jobs@1`（进程内作业存储加抽象包的引擎）与 `scheduling.leader@1`（进程内租约）。适用于单实例部署、开发与测试；`Profiles.Full` 已经包含它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Scheduling.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `scheduling.jobs@1`、`scheduling.leader@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemorySchedulingFeature`（清单 ID `xihan.scheduling.inmemory`） |
| 配置节 | `XiHan:Scheduling`（引擎选项）、`XiHan:Scheduling:InMemory`（`MaxRuns`） |
| 依赖 | `XiHan.Framework.Scheduling.Abstractions`；无第三方依赖 |
| AOT | 兼容 |
| 稳定性 | `InMemorySchedulingFeature`、`InMemorySchedulingOptions` 为 Stable；`InMemoryJobStore`、`InMemoryLeaderElection` 实现 Preview 的存储与选举接口，为 Preview；清单标 Preview |

## 概念

本包只有作业存储与领导选举两样东西：misfire、并发阻塞、暂停与恢复、动态登记、重试、取消、历史都由抽象包的 `JobSchedulerEngine` 完成，语义与数据库实现一致。

- **`InMemoryJobStore`**：把作业、触发器、运行历史与节点放在进程内的表里，全部操作在一把锁内完成，读出来的是深拷贝，调用方改不到存储里的对象。运行历史有界，最多 `MaxRuns` 条，超出时丢弃最旧的已结束记录。存储不跨实例共享（`IsShared` 为假）。
- **`InMemoryLeaderElection`**：进程内的租约表。同一资源在本进程内只有一个持有者，每次获取生成新的持有者标识，过期的记录视为空闲。它不能在实例之间互斥。

存储不共享，所以集群唯一的作业（`RunOnEveryInstance = false`）只在持有领导租约的实例上按计划运行，`RunOnEveryInstance` 的作业每个实例各自运行：

> 图：内存实现的存储与租约都在各自进程里：两个实例各当自己是领导者，换成 Kubernetes 选举后集群唯一的作业只在持有 Lease 的 Pod 上运行

### 与其他实现的取舍

| | InMemory | [Database](/packages/scheduling-database) | 加 [Kubernetes](/packages/scheduling-kubernetes) 选举 |
| --- | --- | --- | --- |
| 基础设施 | 无 | 一个关系库、五张表 | Lease 权限 |
| 运行时作业、历史 | 进程内，重启即失 | 持久、集群共享 | 仍在进程内 |
| 集群唯一的作业 | 单实例才唯一 | 抢占保证 | Lease 持有者运行 |
| 失联恢复、跨节点取消 | 无 | 有 | 无 |

选择建议：开发、测试与单实例用本包；Kubernetes 多副本且作业都写在代码里，保留本包加 Kubernetes 选举；需要共享运行时作业、历史与失联恢复的，换数据库实现。

## 快速开始

```bash
dotnet add package XiHan.Framework.Scheduling.InMemory
```

`Profiles.Full` 已经装配本包；用别的组合或自己组合时显式装配：

```csharp
using XiHan.Framework.Scheduling.InMemory;

builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<InMemorySchedulingFeature>());
```

在 `builder.AddXiHan` 之前登记一个每 10 秒运行的作业：

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedules;

builder.Services.AddJob<HeartbeatJob>(new JobName("heartbeat"), JobSchedule.Every(TimeSpan.FromSeconds(10)));

public sealed class HeartbeatJob(ILogger<HeartbeatJob> logger) : IJob
{
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
    {
        logger.LogInformation("Heartbeat run {RunId}.", run.Id);
        return ValueTask.FromResult(Result.Success());
    }
}
```

启动后日志先出现 `Acquired the leader lease for 'scheduling.jobs'.`，之后大约每十一秒一行 `Heartbeat run <运行 ID>.`（十秒间隔加上轮询周期的粒度）。`framework/samples/KubernetesApp` 的 `HeartbeatFeature` 用同样的写法在特性的 `Configure` 里登记作业，本地运行时就由本包调度。

## 详细用法

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Scheduling:InMemory:MaxRuns` | 正整数 | 1000 | 运行历史上限，超出丢弃最旧的已结束记录 |

引擎选项（轮询周期、并发上限、misfire 阈值、租约、历史保留）在 `XiHan:Scheduling`，见 [Scheduling.Abstractions](/packages/scheduling-abstractions#配置)。值不合法时启动抛 `ArgumentException`。

```json
{
  "XiHan": {
    "Scheduling": {
      "PollIntervalSeconds": 1,
      "MaxConcurrentRuns": 32,
      "HistoryRetentionDays": 7,
      "InMemory": { "MaxRuns": 1000 }
    }
  }
}
```

### 装配

特性按能力求解的结果注册契约：

| 被选中的能力 | 注册 |
| --- | --- |
| `scheduling.leader` | `ILeaderElection` → `InMemoryLeaderElection` |
| `scheduling.jobs` | `IJobStore` → `InMemoryJobStore`，并装配 `JobSchedulerEngine` 与 `IJobScheduler` |

只有 `scheduling.leader` 被别的 Provider 顶替时（如装配了 `Scheduling.Kubernetes`），引擎用那个 Provider 的选举，作业存储仍在本进程内。具体类型与健康项总是注册。

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemorySchedulingFeature` | 特性：注册存储、选举与健康项，被选中提供作业能力时装配引擎；应用启动时启动引擎，停止时等进行中的运行结束并释放租约 |
| `InMemoryJobStore` | 进程内 `IJobStore`，`IsShared` 为假；构造参数是 `InMemorySchedulingOptions` |
| `InMemoryLeaderElection` | 进程内 `ILeaderElection` |
| `InMemorySchedulingOptions` | `MaxRuns` |
| `InMemorySchedulingFeature.HealthName` | 健康项名 `scheduling.inmemory.leader`（实现不公开） |

### 行为与限制

- 进程重启后，运行时登记的作业、暂停状态、运行历史都丢失；代码登记的作业在下次启动时重新写入。
- 运行历史全部是运行中的记录、已经没有可丢弃的已结束记录时，开始新运行返回 `SCHEDULING_UNAVAILABLE_004`。
- 存储不共享，没有节点心跳与失联恢复：`RequestsRecovery` 不起作用，集群唯一的作业的重试也只有本进程看得到。
- 多个实例各用一份本包时，每个实例都持有自己的进程内租约，集群唯一的作业会在每个实例上各跑一份。
- 健康项 `scheduling.inmemory.leader` 同步计算：引擎在跑为 Ready（进程内租约持有与否都不影响服务），引擎停止为 Stopped；作业能力被别的 Provider 顶替、没有引擎时也是 Ready。
- 通过 `Scheduling.Conformance` 的调度器、存储与领导选举三个套件。

## 进阶与大型项目

- `MaxRuns` 是进程内历史的硬上限，`HistoryRetentionDays` 是按时间的清理，两者同时生效。运行频繁的作业多时，历史很快被挤掉，排障需要更长历史的换数据库实现。
- 分角色部署（接口节点与后台节点分开）时不要用本包：接口节点上 `ScheduleAsync`、`EnqueueAsync` 写进的是接口节点自己的进程内存储，后台节点看不到。
- 本包是测试的好帮手：测试宿主里登记一个可推进的 `TimeProvider`、把 `PollIntervalSeconds` 设得很长，推进时钟后调用 `JobSchedulerEngine.PollOnceAsync` 即可断言，不依赖墙钟。

## 扩展与二次开发

本包没有自己的扩展点：作业、日历、选举的扩展都在 [Scheduling.Abstractions](/packages/scheduling-abstractions#扩展点)。写自己的 Provider 时，本包的 `InMemorySchedulingFeature` 是最小的参照：一个存储、一个选举、按能力注册、装配引擎、在生命周期里启停。它的测试项目继承三个一致性套件，写法见[跑一致性套件](/packages/scheduling-abstractions#跑一致性套件)。

## 常见问题

### 部署了两个副本，夜间作业跑了两次

内存实现的租约只在进程内互斥，两个副本都是领导者。在 Kubernetes 上加 `KubernetesSchedulingFeature`，否则换 `DatabaseSchedulingFeature`。

### 重启之后，运行时建的作业不见了

运行时登记的作业只在进程内。代码作业（`AddJob`）每次启动重新写入；要在运行时增删并持久的作业，换数据库实现。

### 开始运行时返回 `SCHEDULING_UNAVAILABLE_004`

历史表满了而且全是运行中的记录：同时在跑的运行数达到了 `MaxRuns`。调大 `XiHan:Scheduling:InMemory:MaxRuns`，或者查一查为什么有那么多运行没结束（不理会取消令牌、没有执行时限）。

## 延伸阅读

- [作业与计划](/scheduling/jobs)、[集群与管理](/scheduling/cluster)
- [Scheduling.Abstractions](/packages/scheduling-abstractions)、[Scheduling.Database](/packages/scheduling-database)、[Scheduling.Kubernetes](/packages/scheduling-kubernetes)
- [Profiles.Full](/packages/profiles-full)
- 规范：RFC-0013《调度与领导选举》
