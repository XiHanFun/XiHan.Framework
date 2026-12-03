来源：https://framework.docs.xihanfun.com/packages/scheduling-abstractions

# XiHan.Framework.Scheduling.Abstractions

调度子系统的契约与引擎：作业与触发器、四种计划、排除日历、misfire、经内核管道的派发、运行时管理接口 `IJobScheduler`、作业存储契约 `IJobStore`、集群引擎 `JobSchedulerEngine` 与租约式领导选举 `ILeaderElection`。应用写作业、Provider 写存储与选举，都引用本包。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Scheduling.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `scheduling.jobs@1`（`SchedulingCapabilities.Jobs`）与 `scheduling.leader@1`（`SchedulingCapabilities.Leader`）的契约，本包不提供能力 |
| 特性入口 | —（引擎由 Provider 特性用 `AddJobSchedulerEngine` 装配） |
| 配置节 | `XiHan:Scheduling`（`SchedulerOptions`，由 Provider 读取） |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`、`XiHan.Framework.Messaging.Abstractions`；`Microsoft.Extensions.Configuration.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions`、`Microsoft.Extensions.Logging.Abstractions` |
| AOT | 兼容 |
| 稳定性 | 应用面 Stable：`IJob`、`IJobScheduler` 与其扩展、作业定义、计划与日历、状态与运行视图、查询、`TriggerState`、`AddJob` / `AddJobType` / `AddJobCalendar`、错误码与消息键；存储（`IJobStore` 与 `*Record`）、引擎、选举（`ILeaderElection`、`LeaderLease`）、登记表与事件为 Preview |

## 概念

引擎和全部规则都在本包里：计划推算、misfire、并发阻塞、暂停与恢复、重试与执行时限、失联恢复、运行历史与事件。Provider 只实现两个窄契约：

- **作业存储 `IJobStore`**：作业、触发器、运行、节点的读写，以及原子抢占、独占开始、阻塞、失联恢复。
- **领导选举 `ILeaderElection`**：资源加存活时间的租约。

Provider 再调用 `AddJobSchedulerEngine(options)` 装配引擎、在特性的生命周期里启停它。所以内存实现与数据库实现的语义只有一份，由 `Scheduling.Conformance` 的三套用例约束。

> 图：规则全部在抽象包的引擎里，Provider 只实现存储与选举两个窄契约，所以各实现的语义只有一份

每次运行由 `JobDispatcher` 在新作用域、新调用上下文里经应用的完整管道执行：关联 ID 是运行 ID，调用来源是 `InvocationProtocols.Job`，目标是作业名。作业返回失败或抛出异常都记为失败，异常翻译为 `SCHEDULING_UNEXPECTED_001`。本包还被 `Workflow.Abstractions` 引用，它的 `Delay` 活动与定时启动用的是这里的 `CronExpression`。

### 与实现包的取舍

| 实现 | 提供 | 适合 |
| --- | --- | --- |
| [Scheduling.InMemory](/packages/scheduling-inmemory) | 作业 + 选举（默认实现） | 开发、单实例；多副本时配 Kubernetes 选举 |
| [Scheduling.Database](/packages/scheduling-database) | 作业 + 选举 | 多实例共享作业与历史、失联恢复、分角色部署 |
| [Scheduling.Kubernetes](/packages/scheduling-kubernetes) | 只有选举（Lease） | Kubernetes 多副本、不想为调度建表 |

本包没有可装配的特性，单独引用不会运行任何东西。怎样选见[作业与计划](/scheduling/jobs#选择-provider)与[集群与管理](/scheduling/cluster#怎样选部署方式)。

## 快速开始

```bash
dotnet add package XiHan.Framework.Scheduling.Abstractions
```

各 Provider 包与 `Profiles.Full` 都传递引用本包，应用通常不单独安装。在 `builder.AddXiHan` 之前登记作业：

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedules;

// 代码作业：同时登记类型
builder.Services.AddJob<CleanupJob>(new JobName("cleanup.nightly"), JobSchedule.FromCron("0 3 * * *", "Asia/Shanghai"));
// 只登记类型：供运行时 ScheduleAsync 新建的作业引用
builder.Services.AddJobType<ArchiveJob>();

public sealed class CleanupJob : IJob
{
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
        => ValueTask.FromResult(Result.Success());
}

public sealed class ArchiveJob : IJob
{
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
        => ValueTask.FromResult(Result.Success());
}
```

再装配一个 Provider（如 `UseFeature<InMemorySchedulingFeature>()`），完整的可运行示例见[作业与计划](/scheduling/jobs#快速开始)。

## 详细用法

### 配置

`SchedulerOptions.FromConfiguration` 读 `XiHan:Scheduling`，各 Provider 读同一节；值不合法时启动抛 `ArgumentException`，不按缺省处理。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Scheduling:PollIntervalSeconds` | 正数（秒） | 1 | 轮询周期 |
| `XiHan:Scheduling:NodeId` | 字符串 | `机器名:进程 ID:8 位随机` | 节点身份（心跳与抢占者用它，数据库实现的租约持有者也是它），进程内固定；多节点部署时每个节点唯一；空白视为没配，有孤立的代理项时启动失败 |
| `XiHan:Scheduling:MaxConcurrentRuns` | 整数 ≥ 1 | 32 | 本节点同时运行的上限 |
| `XiHan:Scheduling:AcquireBatchSize` | 整数 ≥ 1 | 16 | 一个周期最多抢占的触发器数；每周期名额 = `min(AcquireBatchSize, MaxConcurrentRuns − 本节点运行中数量)` |
| `XiHan:Scheduling:MisfireThresholdSeconds` | ≥ 0（秒） | 60 | misfire 阈值 |
| `XiHan:Scheduling:LeaseResource` | 作业名文法 | `scheduling.jobs` | 引擎的领导租约资源名；空白视为没配 |
| `XiHan:Scheduling:LeaseTimeToLiveSeconds` | 正数（秒） | 30 | 领导租约存活时间 |
| `XiHan:Scheduling:NodeTimeoutSeconds` | 正数（秒） | 90 | 心跳超过它即失联 |
| `XiHan:Scheduling:HousekeepingIntervalSeconds` | 正数（秒） | 60 | 领导者维护（失联恢复、历史清理）周期 |
| `XiHan:Scheduling:HistoryRetentionDays` | ≥ 0（天） | 7 | 运行历史保留天数，0 为不删 |

秒与天都可以写小数。

```json
{
  "XiHan": {
    "Scheduling": {
      "PollIntervalSeconds": 1,
      "NodeId": "node-1",
      "MaxConcurrentRuns": 32,
      "AcquireBatchSize": 16,
      "MisfireThresholdSeconds": 60,
      "HistoryRetentionDays": 7
    }
  }
}
```

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `IJob` | 作业：`RunAsync(JobRun, InvocationContext)` → `ValueTask<Result>`（取消用 `context.CancellationToken`），作用域服务 |
| `JobName`、`TriggerKey` | 作业名（`^[a-z0-9][a-z0-9._-]{0,127}$`，构造或从字符串显式转换，`IsValid` 先判断）；触发器键 `(Job, Trigger)` |
| `JobDefinition` | 作业定义：`Name`、`JobType`、`Triggers`、`Data`、`AllowConcurrent`、`RunOnEveryInstance`、`RequestsRecovery`、`Retry`、`Timeout`（不超过 `TimeoutLimit`，30 天）、`Description` |
| `JobTriggerDefinition` | 触发器：`Name`、`Schedule`、`Data`、`Priority`（缺省 5）、`MisfirePolicy`、`Description`；`DefaultName` 是 `default` |
| `JobRetryPolicy`、`JobRetryBackoff` | 重试：`MaxRetries` 1–100、`Delay`、`Fixed` / `Exponential`、`MaxDelay`，等待最长 30 天；`DelayFor(n)` 给出第 n 次重试前的等待 |
| `JobSchedule`、`JobScheduleKind` | 计划：`Manual`、`Every`、`FromCron`、`Once`，加 `StartAt` / `EndAt` / `Calendar`；`NextRun(after)` 推算下一次；`ToString` / `Parse` / `TryParse` 文本往返，文法见[计划的文本形式](/scheduling/jobs#计划的文本形式) |
| `CronExpression` | 秒精度 cron：5 / 6 / 7 段、`?`、`L`、`W`、`#`、名字、时区与夏令时；星期 0/7 = 周日，见 [cron 文法](/scheduling/jobs#cron-文法) |
| `MisfirePolicy` | `RunOnce`（缺省）、`Skip`、`RunAll` |
| `IJobCalendar`、`HolidayCalendar`、`WeeklyCalendar`、`DailyCalendar`、`CronCalendar`、`CompositeCalendar`、`JobCalendars` | 排除日历与按名登记表；按日历推算下一次由引擎完成 |
| `JobRun`、`JobTrigger` | 一次运行（`Id`、`Name`、`TriggerName`、`ScheduledAt`、`Trigger`、`Attempt`、`RetryOf`、`Data`）；触发来源 `Schedule` / `Manual` / `Recovery` / `Retry` |
| `JobDispatcher` | 经管道执行一次运行；`FindRun(context)` 在管道内取当前运行 |
| `IJobScheduler`、`JobSchedulerExtensions` | 运行时管理，全部批量，单条是扩展方法，见[运行时管理](/scheduling/cluster#运行时管理) |
| `JobTriggerRequest` | 手动触发的请求：`new JobTriggerRequest(name) { Data = … }`，或从 `JobName` 隐式转换 |
| `JobStatus`、`JobView`、`JobTriggerStatus`、`JobOutcome` | 作业状态（`Job`、`Name`、`Paused`、`NextRun`、`IsRunning`、`RunningCount`、`Triggers`、`Last`）、作业的只读视图、触发器状态、一次运行的结果 |
| `JobStatusQuery`、`JobStatusPage` | `ListStatusesAsync` 的分页查询（`PageSize` 1～1000、缺省 100，续页令牌）与一页 |
| `JobRunView`、`JobRunRecord`、`JobRunQuery`、`JobRunState` | 运行历史的只读视图（`ListRunsAsync` 返回）、存储记录（只给 `IJobStore`）、查询（`Take` 缺省 100、最大 1000）、状态 `Running` / `Succeeded` / `Failed` / `Canceled` / `Lost` |
| `JobSource` | 作业来源：`Code`、`Runtime`、`Overridden` |
| `JobRegistry`、`JobTypeRegistry` | 代码作业登记表；作业类型登记表（`Keys` 列出可选类型） |
| `JobSchedulerEngine`、`SchedulerOptions` | 引擎（同时是 `IJobScheduler`）与选项；`NodeId`、`IsLeader`、`IsRunning`、`RunningCount`、`PollOnceAsync`（测试与一致性套件用：执行一个轮询周期，并等本周期起的运行连同收尾结束）；前缀常量 `ManualTriggerPrefix`、`RetryTriggerPrefix`、`RecoveryTriggerPrefix` |
| `IJobStore`、`JobRecord`、`TriggerRecord`、`TriggerState`、`SchedulerNodeRecord` | Provider 契约与存储形态 |
| `ILeaderElection`、`LeaderLease` | 租约式领导选举：`TryAcquireAsync(resource, timeToLive)`；租约的 `Holder`、`ExpiresAt`、`IsHeld`、`RenewAsync`、`ReleaseAsync` |
| `SchedulingTopics`、`SchedulingEventData` | `scheduling.job.*` / `scheduling.run.*` 事件与它的数据，见[事件](/scheduling/cluster#事件) |
| `SchedulingErrors`、`SchedulingMessages`、`SchedulingCapabilities` | 错误码、消息键（目录 `scheduling`）、能力 ID |

`SchedulingServiceCollectionExtensions` 提供 `AddJob<TJob>`（两个重载）、`AddJobType<TJob>`（两个重载）、`AddJobCalendar`、`GetJobRegistry`、`GetJobTypeRegistry`、`GetJobCalendars`，以及给 Provider 用的 `AddJobSchedulerEngine(options)`。

### 使用示例

带两个触发器、数据与重试的作业：

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Calendars;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedules;

builder.Services.AddJobCalendar("weekends", new WeeklyCalendar());
builder.Services.AddJob<ExportJob>(new JobDefinition(new JobName("exports.daily"), typeof(ExportJob))
{
    Triggers =
    [
        new JobTriggerDefinition("morning", JobSchedule.FromCron("0 30 8 * * *", "Asia/Shanghai") with { Calendar = "weekends" }),
        new JobTriggerDefinition("hourly", JobSchedule.Every(TimeSpan.FromHours(1))) { Data = new JsonObject { ["mode"] = "delta" }, Priority = 2 },
    ],
    Data = new JsonObject { ["mode"] = "full" },
    Retry = JobRetryPolicy.Fixed(5, TimeSpan.FromMinutes(2)),
    Timeout = TimeSpan.FromMinutes(15),
});

public interface IExporter
{
    ValueTask<Result> ExportAsync(string mode, CancellationToken cancellationToken);
}

public sealed class ExportJob(IExporter exporter) : IJob
{
    // hourly 触发器的数据覆盖作业数据的同名键 mode
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
        => exporter.ExportAsync(run.Data["mode"]?.GetValue<string>() ?? "full", context.CancellationToken);
}
```

手动触发并读取结果：

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;

public sealed class ExportRunner(IJobScheduler scheduler)
{
    public async ValueTask<string?> RunNowAsync(CancellationToken cancellationToken)
    {
        // 在本实例运行并等待；作业正在运行且不允许并发时返回 SCHEDULING_CONFLICT_001
        var outcome = await scheduler.TriggerAsync(new JobName("exports.daily"), cancellationToken);
        return outcome.Error?.Code;
    }
}
```

### 行为与限制

- 名字、计划、策略的取值在构造时校验，越界抛 `ArgumentException` / `ArgumentOutOfRangeException`：作业名最长 128；`Every` 的间隔为正、`repeatCount` 至少 1；`MaxRetries` 1–100；`Delay`、`MaxDelay`、`Timeout` 大于零且不超过 30 天。运行历史与状态列表的分页例外：越界由 `ListRunsAsync` / `ListStatusesAsync` 以结果返回（HTTP 400），因为查询常由请求绑定而来。
- cron 的下一次与起点的墙上时间（去掉秒以下）相差超过 1830 天即没有下一次；排除日历连续排除 10000 个候选时刻即视为没有下一次。
- cron 各段只按空格与制表符分隔，别的空白出现即不合法，`CronExpression.Parse` 抛出、`TryParse` 返回 `false`；步长超出这一段能写的最大值时，失败原因是 `step '<文本>' in field '<段>' must be 1-<上限>`。
- cron 不是 Quartz 的超集：星期数字按 Unix 约定（0 / 7 = 周日、1 = 周一）；周段单独的 `L` 与反向范围（`FRI-MON`、`22-2`）不支持；多了 5 段写法，日与周同时限定时取并集。
- 本包不做持久化：运行时登记的作业、历史、节点放在哪里由 `IJobStore` 决定。`IJobStore.IsShared` 为假时，集群唯一的作业只在持有领导租约的实例上按计划运行。
- 引擎在应用不在服务状态时（进入服务状态之前、开始排空之后）不按计划运行，领导租约也不拿不续，持有就立即释放；停止时等待进行中的运行，宿主停止令牌触发后取消它们并再等它们收尾，最后释放租约。`ILeaderElection` 的 Provider 要保证应用不在服务状态时 `LeaderLease.ReleaseAsync` 照样生效。
- 一次运行用到的数据按「作业数据 ← 触发器数据 ← 手动触发数据」逐键覆盖；执行时限靠取消令牌实现，不响应取消的作业要等它返回才结束，作业返回之前时限已过的运行记为 `SCHEDULING_TIMEOUT_001`。
- 代码登记的作业不合法即启动失败：说明与数据有孤立的代理项、触发器名重复时 `AddJob` 抛 `ArgumentException`（参数 `definition`），作业不进登记表；触发器引用的日历没有登记时 `JobSchedulerEngine.StartAsync` 在开始轮询之前抛 `FrameworkException`（`SCHEDULING_VALIDATION_001`），实现包的特性随之启动失败（`KERNEL_HOSTING_002`）。原因与运行时 `ScheduleAsync` 返回的 `reason` 是同一段文本。
- 代码登记的作业被运行时 `ScheduleAsync` 改过后来源是 `Overridden`：启动同步时代码定义没变（指纹 `CodeFingerprint` 相同）就保留运行时的修改，代码改了以代码为准并记警告；`RestoreAsync` 随时恢复为代码定义。
- 本节点没有 `worker` 角色时引擎核对代码作业但不轮询，见[接口节点与后台节点](/scheduling/cluster#接口节点与后台节点)。
- 事件只在装配了消息能力时发布，发布失败只记日志。

### 错误码

`SchedulingErrors` 的全部错误码。文案在消息目录 `scheduling` 里，十种区域都有译文，见[全球化和本地化](/common/localization)。

| 错误码 | 常量 | 含义 |
| --- | --- | --- |
| `SCHEDULING_NOTFOUND_001` | `JobNotFound` | 作业未登记 |
| `SCHEDULING_NOTFOUND_002` | `JobTypeNotRegistered` | 作业类型未登记 |
| `SCHEDULING_NOTFOUND_003` | `TriggerNotFound` | 触发器不存在 |
| `SCHEDULING_NOTFOUND_004` | `RunNotFound` | 运行不存在或已结束 |
| `SCHEDULING_NOTFOUND_005` | `CodeDefinitionNotFound` | 作业没有代码定义，不能恢复 |
| `SCHEDULING_VALIDATION_001` | `DefinitionInvalid` | 作业定义不合法（触发器名重复、日历未登记、作业或触发器的说明与数据有孤立的代理项） |
| `SCHEDULING_VALIDATION_002` | `RunQueryInvalid` | 运行历史查询的分页越界（HTTP 400） |
| `SCHEDULING_VALIDATION_003` | `StatusQueryInvalid` | 作业状态列表的查询不合法：每页条数越界或续页令牌不是调度器给出的（HTTP 400） |
| `SCHEDULING_CONFLICT_001` | `JobRunning` | 作业正在运行且不允许并发 |
| `SCHEDULING_CONFLICT_002` | `LeaseHeld` | 领导租约被其他持有者占用 |
| `SCHEDULING_CONFLICT_003` | `RunCanceled` | 运行被取消 |
| `SCHEDULING_UNAVAILABLE_001` | `SchedulerUnavailable` | 调度器未运行：本实例的调度器尚未启动、已开始停止或不是 `worker` 节点，`TriggerAsync` 不起新的运行（HTTP 503） |
| `SCHEDULING_UNAVAILABLE_002` | `LeaseUnavailable` | 领导选举的存储（数据库、API Server）不可达或超时 |
| `SCHEDULING_UNAVAILABLE_003` | `StoreUnavailable` | 作业存储不可达 |
| `SCHEDULING_UNAVAILABLE_004` | `StoreCapacity` | 作业存储容量已满（内存实现的运行历史全部在运行中） |
| `SCHEDULING_TIMEOUT_001` | `RunTimedOut` | 运行超过作业的执行时限 |
| `SCHEDULING_UNEXPECTED_001` | `JobFailed` | 作业抛出未处理异常 |

## 进阶与大型项目

- 作业写成幂等的、分批处理、尊重取消令牌，见[把作业写成幂等的](/scheduling/jobs#把作业写成幂等的)。
- 多实例、分角色部署、容量与监控见[集群与管理](/scheduling/cluster#进阶与大型项目)。
- 管理界面直接用 `IJobScheduler`：它的方法都是批量的，逐项结果与入参同序，部分失败不影响其余项。

## 扩展与二次开发

### 扩展点

| 扩展点 | 用途 |
| --- | --- |
| `IJob` | 作业本身 |
| `IJobCalendar` | 自定义排除日历，见[自定义排除日历](/scheduling/jobs#自定义排除日历) |
| `ILeaderElection` | 应用自己的单例工作竞争领导权；或替换选举的实现 |
| `IJobStore` | 替换作业存储 |
| `SchedulingTopics` 的事件 | 订阅运行结果做告警、统计、联动 |

### 写自己的 Provider

一个调度 Provider 是一个 `IHostedFeature`：在清单里声明提供的能力，在 `Configure` 里把契约指向自己的实现并装配引擎，在 `StartAsync` / `StopAsync` 里启停引擎。下面是提供作业与选举两个能力的骨架（`MyJobStore`、`MyLeaderElection` 是你的实现）：

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Leadership;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Abstractions.Storage;

public sealed class MySchedulingFeature : IHostedFeature
{
    private JobSchedulerEngine? _engine;

    public Manifest Manifest { get; } = new()
    {
        Id = "acme.scheduling.redis",
        Package = "Acme.Scheduling.Redis",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides =
        [
            new CapabilityDeclaration(SchedulingCapabilities.Jobs, SchedulingCapabilities.Version),
            new CapabilityDeclaration(SchedulingCapabilities.Leader, SchedulingCapabilities.Version),
        ],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions { Config = new ConfigContribution(SchedulerOptions.ConfigurationSection) },
        Entry = typeof(MySchedulingFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.Services.AddMessageCatalog(SchedulingMessages.Catalog);
        context.Services.AddSingleton<MyJobStore>();
        context.Services.AddSingleton<MyLeaderElection>();
        // 只在被选中提供某个能力时才把契约指向自己的实现
        if (context.Node.IsSelectedFor(SchedulingCapabilities.Leader))
        {
            context.Services.TryAddSingleton<ILeaderElection>(static sp => sp.GetRequiredService<MyLeaderElection>());
        }

        if (context.Node.IsSelectedFor(SchedulingCapabilities.Jobs))
        {
            context.Services.TryAddSingleton<IJobStore>(static sp => sp.GetRequiredService<MyJobStore>());
            // 引擎、计划推算、misfire、重试与失联恢复都在抽象包里
            context.Services.AddJobSchedulerEngine(SchedulerOptions.FromConfiguration(context.Configuration));
        }
    }

    public Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _engine = services.GetService<JobSchedulerEngine>();
        return _engine?.StartAsync(cancellationToken) ?? Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_engine is not null)
        {
            await _engine.StopAsync(cancellationToken);
            _engine = null;
        }
    }
}
```

实现 `IJobStore` 的要点：

- 读出来的记录都是快照，调用方改了不影响存储。
- `AcquireDueAsync`：`Waiting`、非本地、`NextFireAt` ≤ `dueBefore` 的触发器按到期时刻升序、优先级降序取至多 `limit` 条，置为 `Acquired` 并返回；多个节点同时调用时每条只被一个节点拿到。
- `TryBeginRunAsync(run, exclusive)`：`exclusive` 时原子地占用作业的 `ActiveRunId`，已被占用返回 `false` 且不写记录。
- `BlockTriggerAsync` 与 `CompleteRunAsync` 的释放互斥：阻塞的触发器总能在占用释放时回到等待。
- `SaveJobsAsync` 保留已有行的 `ActiveRunId`，只有开始、完成与失联恢复改它。
- `RecoverNodesAsync`：失联节点抢占或阻塞的触发器改回 `Waiting`，`Running` 的运行记为 `Lost` 并释放占用，删除节点记录，返回标为 `Lost` 的运行。
- 不可达返回 `SCHEDULING_UNAVAILABLE_003`，容量已满返回 `SCHEDULING_UNAVAILABLE_004`。

### 跑一致性套件

`Scheduling.Conformance` 有三个抽象基类，Provider 的测试项目（xUnit v3）各继承一个，实现工厂方法，套件里的用例随之执行：

| 基类 | 要实现的成员 | 覆盖 |
| --- | --- | --- |
| `JobStoreConformance` | `CreateAsync()` → `(IJobStore Store, IAsyncDisposable Host)` | 查询与排序、抢占的原子性、独占运行与阻塞、历史、节点与恢复 |
| `LeaderElectionConformance` | `CreateElection(TimeProvider)`、`StartNodeAsync(TimeProvider, IFeature)` | 占用期间拒绝、释放后可得，不续约即过期，引擎只在应用服务时持有租约 |
| `JobSchedulerConformance` | `StartAsync(configure, configuration)` → `JobSchedulerHost` | 整个 `scheduling.jobs@1` 的行为：手动触发与入队、并发冲突、间隔计划、多触发器、misfire、暂停与恢复、取消、历史与分页、本地作业与日历、重试与时限、运行时覆盖与恢复、状态分页、批量取消 |

```csharp
using XiHan.Framework.Scheduling.Abstractions.Storage;
using XiHan.Framework.Scheduling.Conformance;

public sealed class MyJobStoreConformanceTests : JobStoreConformance
{
    protected override Task<(IJobStore Store, IAsyncDisposable Host)> CreateAsync()
    {
        var store = new MyJobStore();
        return Task.FromResult<(IJobStore, IAsyncDisposable)>((store, store));
    }
}
```

`JobSchedulerConformance` 由用例自己驱动时间：套件登记一个只由用例推进的时钟，`StartAsync` 里把轮询周期设得很长（如 `XiHan:Scheduling:PollIntervalSeconds = 3600`），让后台循环不动作，用例推进时钟、经 `JobSchedulerHost.PollAsync` 轮询一次再断言。内存实现自己的测试是这样写的：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Conformance;
using XiHan.Framework.Scheduling.InMemory;
using XiHan.Framework.Testing;

public sealed class MySchedulerConformanceTests : JobSchedulerConformance
{
    protected override async Task<JobSchedulerHost> StartAsync(Action<IServiceCollection> configure, IEnumerable<KeyValuePair<string, string?>>? configuration = null)
    {
        var settings = new List<KeyValuePair<string, string?>> { new("XiHan:Scheduling:PollIntervalSeconds", "3600") };
        settings.AddRange(configuration ?? []);
        // 换成你的特性
        var host = await TestHost.StartAsync(static b => b.UseFeature<InMemorySchedulingFeature>(), settings, configure);
        var engine = host.Services.GetRequiredService<JobSchedulerEngine>();
        return new JobSchedulerHost(engine, engine.PollOnceAsync, host);
    }
}
```

更多见 [Conformance](/packages/conformance)、[一致性套件与门禁](/testing/conformance)与[写一个 Provider](/extending/provider)。

## 常见问题

### 只引用了本包，作业为什么不运行

本包只有契约与引擎，没有特性。装配 `InMemorySchedulingFeature` 或 `DatabaseSchedulingFeature`（`Profiles.Full` 已含内存实现）。

### `new JobDefinition("reports.nightly", …)` 编译不过

作业名是 `JobName` 类型，字符串只能显式转换：写 `new JobName("reports.nightly")` 或 `(JobName)"reports.nightly"`。名字不合文法时抛 `ArgumentException`，来自外部输入的先用 `JobName.IsValid` 判断。

### 测试里怎样不等真实时间就让作业跑起来

在测试宿主里登记一个可推进的 `TimeProvider`（如 `FakeTimeProvider`），把轮询周期设得很长，推进时钟后调用 `JobSchedulerEngine.PollOnceAsync`：它执行一个轮询周期，并等本周期起的运行连同收尾结束，返回后即可断言。

## 延伸阅读

- [作业与计划](/scheduling/jobs)、[集群与管理](/scheduling/cluster)
- [Scheduling.InMemory](/packages/scheduling-inmemory)、[Scheduling.Database](/packages/scheduling-database)、[Scheduling.Kubernetes](/packages/scheduling-kubernetes)
- [Workflow.Abstractions](/packages/workflow-abstractions)：`Delay` 活动与定时启动用本包的 cron
- [Conformance](/packages/conformance)
- 规范：RFC-0013《调度与领导选举》
