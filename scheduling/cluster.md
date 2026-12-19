来源：https://framework.docs.xihanfun.com/scheduling/cluster

# 集群与管理

这一页接着[作业与计划](/scheduling/jobs)讲两件事：运行时管理，用 `IJobScheduler` 登记、暂停、恢复、触发、取消作业，查状态与运行历史；多实例部署，引擎怎样轮询与抢占、存储共享与否的差别、三种领导选举、失联恢复、调度事件与配置。读完你能给管理界面提供完整的作业操作，并把调度部署到多个实例上而不重复运行。

## 概念

### 为什么需要

作业一旦上线，就有人要在运行时动它：临时跑一次、出问题时暂停、改一下计划、看最近几次为什么失败。多实例部署又带来另一组问题：三个副本各跑一遍夜间清理，或者谁都以为别人在跑；跑着作业的节点宕了，那次运行就此蒸发。

框架把运行时管理收进一个批量优先的接口 `IJobScheduler`；多实例的协调交给两个窄契约：共享存储靠原子抢占保证每条到期触发器只被一个节点拿到，不共享的存储靠领导租约保证只有一个实例按计划运行。引擎的轮询、心跳、抢占、维护都在抽象包里实现一份，换 Provider 不改行为。

### 抢占与领导权

`IJobStore.IsShared` 决定集群唯一的作业怎样保证只跑一次：

| 存储 | `IsShared` | 只跑一次的机制 |
| --- | --- | --- |
| `Scheduling.Database` | `true` | **抢占**：`AcquireDueAsync` 原子地把到期触发器改成 `Acquired(nodeId)`，每条只被一个节点拿到；`TryBeginRunAsync(exclusive: true)` 原子地占用作业的 `ActiveRunId`，实现全集群串行。节点按周期写心跳，超过 `NodeTimeoutSeconds` 即失联 |
| `Scheduling.InMemory` | `false` | **领导权**：只有持有租约的实例按计划运行集群唯一的作业，其他实例把抢到的按计划触发器放回等待；入队、重试这类一次性触发器只有本进程看得到，不受领导权限制 |

共享存储下领导者不负责分发，只负责维护（失联恢复、清理历史）：所有节点都抢占，谁先拿到谁运行。下图是两个节点竞争同一条到期触发器的过程：

> 图：共享存储下两个节点竞争同一条到期触发器：抢占与占用都是存储里的原子操作，失联节点的运行由领导者收回

### 怎样选部署方式

> 图：三种部署组合在多实例下的差别：只换选举保证集群唯一的作业只跑一份，换数据库实现才有共享的运行时作业、历史与失联恢复

- 单实例，或多实例但只有本地作业（`RunOnEveryInstance`）：内存实现。
- Kubernetes 多副本、作业都写在代码里、不在运行时增删、能接受「重启丢历史」：内存实现加 [Kubernetes 选举](/packages/scheduling-kubernetes)，不必为调度建表。
- 管理界面要在运行时按租户增删作业、要跨实例查历史、作业长而且必须在节点崩溃后接着跑、或者接口节点与后台节点分开部署：[数据库实现](/packages/scheduling-database)。

## 快速开始

为每个租户在运行时建一个同步作业。运行时作业引用的类型要事先用 `AddJobType<TJob>()` 登记，每个节点都要登记同一组类型：

```csharp
builder.Services.AddJobType<TenantSyncJob>();
```

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Abstractions.Schedules;

public sealed class TenantSyncJob : IJob
{
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
        => ValueTask.FromResult(Result.Success());
}

public sealed class TenantSyncPlanner(IJobScheduler scheduler)
{
    // 租户 ID 只能含小写字母、数字、点、下划线与连字符，否则 JobName 抛 ArgumentException
    private static JobName NameOf(string tenantId) => new($"tenant-{tenantId}.sync");

    public ValueTask<Result> EnableAsync(string tenantId, CancellationToken cancellationToken)
        => scheduler.ScheduleAsync(new JobDefinition(NameOf(tenantId), JobSchedule.Every(TimeSpan.FromMinutes(10)), typeof(TenantSyncJob))
        {
            Data = new JsonObject { ["tenant"] = tenantId },
            Retry = JobRetryPolicy.Fixed(3, TimeSpan.FromSeconds(30)),
        }, cancellationToken);

    public ValueTask<Result> DisableAsync(string tenantId, CancellationToken cancellationToken)
        => scheduler.UnscheduleAsync(NameOf(tenantId), cancellationToken);
}
```

调用 `EnableAsync("acme")` 后，`tenant-acme.sync` 每十分钟运行一次，失败后每 30 秒重试、最多三次。类型未登记时 `ScheduleAsync` 返回 `SCHEDULING_NOTFOUND_002`；某个节点抢到了类型在它那里没登记的触发器，触发器转为 `Error` 并记下原因。

## 详细用法

### 运行时管理

`IJobScheduler`（实现是 `JobSchedulerEngine`）是单例，所有方法都是批量的：以集合为入参，逐项返回结果，单条写法是 `JobSchedulerExtensions` 里的扩展方法。

| 方法 | 作用 | 主要错误 |
| --- | --- | --- |
| `ScheduleAsync(definitions)` | 登记新作业，或整体替换已有作业与触发器，立即生效，其他节点下一个周期看到 | `SCHEDULING_NOTFOUND_002`、`SCHEDULING_VALIDATION_001` |
| `UnscheduleAsync(names)` | 删除作业与触发器；进行中的运行照常结束，历史保留 | `SCHEDULING_NOTFOUND_001` |
| `PauseAsync` / `ResumeAsync(names)` | 暂停或恢复作业的全部触发器；暂停期间手动触发仍可用，恢复后按 misfire 策略处理 | `SCHEDULING_NOTFOUND_001` |
| `PauseTriggersAsync` / `ResumeTriggersAsync(keys)` | 按 `TriggerKey(job, trigger)` 暂停或恢复单个触发器 | `SCHEDULING_NOTFOUND_003` |
| `TriggerAsync(requests)` | 在本实例立即运行并等待结果，按顺序逐项；不受暂停和领导权限制 | `SCHEDULING_NOTFOUND_001`、`SCHEDULING_CONFLICT_001`、`SCHEDULING_UNAVAILABLE_001` |
| `EnqueueAsync(requests)` | 插入一个立即到期的一次性触发器（`manual-` 前缀），由集群任一节点运行，不等待；返回触发器名 | `SCHEDULING_NOTFOUND_001` |
| `CancelRunsAsync(runIds)` | 本实例的运行立即取消令牌，其他节点的在下一个轮询周期取消 | `SCHEDULING_NOTFOUND_004` |
| `FindStatusesAsync(names)` / `ListStatusesAsync(query)` | 作业状态：按名批量（与入参同序、未登记为无值），或按名字分页列出 | `SCHEDULING_VALIDATION_003` |
| `ListRunsAsync(query)` / `CountRunsAsync(query)` | 运行历史（只读视图 `JobRunView`）与同一组过滤条件下的总数 | `SCHEDULING_VALIDATION_002` |
| `RestoreAsync(names)` | 把运行时改过的代码作业恢复为代码定义 | `SCHEDULING_NOTFOUND_005` |

手动触发的请求是 `JobTriggerRequest`：`new JobTriggerRequest(name) { Data = … }`，也能从 `JobName` 隐式转换；带的数据覆盖作业数据的同名键。`TriggerAsync` 在本实例同步运行并拿到结果，适合「立即执行」；`EnqueueAsync` 只写存储，由集群任一节点运行，适合「排队跑一次」。

```csharp
public sealed class JobConsole(IJobScheduler scheduler)
{
    // 「立即执行」在本实例运行并等结果；「排队执行」只写存储，由集群任一节点运行
    public ValueTask<Result> RunNowAsync(JobName job, CancellationToken cancellationToken)
        => scheduler.TriggerAsync(job, new JsonObject { ["mode"] = "full" }, cancellationToken);

    public ValueTask<Result<string>> QueueAsync(JobName job, CancellationToken cancellationToken)
        => scheduler.EnqueueAsync(job, null, cancellationToken);

    // 批量暂停：逐项结果与入参同序
    public ValueTask<IReadOnlyList<Result>> PauseAllAsync(IReadOnlyList<JobName> jobs, CancellationToken cancellationToken)
        => scheduler.PauseAsync(jobs, cancellationToken);

    public ValueTask<IReadOnlyList<Result>> PauseTriggerAsync(JobName job, string trigger, CancellationToken cancellationToken)
        => scheduler.PauseTriggersAsync([new TriggerKey(job, trigger)], cancellationToken);
}
```

批量方法的共同约定：

- 结果与入参等长、同序；空集合不访问存储，返回空结果。
- 重复项按入参顺序逐项施加，后一项看见前一项的效果。
- 取消在开始前检查，已取消时抛出 `OperationCanceledException`；开始之后取消，已开始的项照常完成并给出结果，尚未开始的项以 `KERNEL_CANCELLED_001` 结束，方法不抛出。
- 存储不可达是该项的 `SCHEDULING_UNAVAILABLE_003`，不伪装成成功。

### 查询状态与历史

查一个作业用扩展方法 `FindStatusAsync(name)`，返回 `Result<Maybe<JobStatus>>`：未登记的作业是成功且无值，存储读不到时整批失败（`SCHEDULING_UNAVAILABLE_003`），不当作未登记。`JobStatus` 的成员：

| 成员 | 说明 |
| --- | --- |
| `Job` | 作业的只读视图 `JobView`（名字、类型、来源、暂停、并发与恢复标志、重试、时限、说明、数据、更新时刻） |
| `Name`、`Paused`、`NextRun` | 作业名、是否暂停、等待／抢占／阻塞的触发器里最早的下一次时刻 |
| `Triggers` | 各触发器的 `JobTriggerStatus`：`Name`、`Schedule`、`State`、`NextFireAt`、`PreviousFireAt`、`FireCount`、`Error` |
| `RunningCount` | 运行中的数量 |
| `Last` | 最近一次已结束的运行 `JobOutcome`（`Run`、`StartedAt`、`CompletedAt`、`Result`） |

管理界面列全部作业用 `ListStatusesAsync(new JobStatusQuery { PageSize = 50 })`：按作业名的序数升序，`PageSize` 缺省 100、最大 1000；把返回的 `ContinuationToken` 原样传给下一页，读到为空为止。每页条数越界或令牌不是调度器给出的，返回 `SCHEDULING_VALIDATION_003`。

```csharp
public async ValueTask<JobStatusPage> PageAsync(string? token, CancellationToken cancellationToken)
    => (await scheduler.ListStatusesAsync(new JobStatusQuery { PageSize = 50, ContinuationToken = token }, cancellationToken)).ValueOrThrow();

// 最近一天失败的运行，按计划时刻降序
public async ValueTask<IReadOnlyList<JobRunView>> FailuresAsync(JobName job, CancellationToken cancellationToken)
    => (await scheduler.ListRunsAsync(new JobRunQuery { Job = job, States = [JobRunState.Failed], From = DateTimeOffset.UtcNow.AddDays(-1), Take = 50 }, cancellationToken)).ValueOrThrow();
```

`ListRunsAsync` 返回只读视图 `JobRunView`（`Id`、`Job`、`TriggerName`、`Trigger`、`Attempt`、`RetryOf`、`ScheduledAt`、`StartedAt`、`CompletedAt`、`State`、`NodeId`、`Outcome`、`CancelRequested`、`Data`），结果按计划时刻降序。`JobRunQuery` 的过滤项：

| 属性 | 说明 |
| --- | --- |
| `Job` | 作业名 |
| `States` | 状态集合：`Running`、`Succeeded`、`Failed`、`Canceled`、`Lost` |
| `From` / `To` | 计划时刻范围，`From` 含、`To` 不含 |
| `TriggerName` | 触发器名 |
| `Triggers` | 触发来源集合：`Schedule`、`Manual`、`Recovery`、`Retry` |
| `Node` | 执行节点 |
| `HasError` | 有无错误码 |
| `Skip` / `Take` | 缺省 0 / 100，`Take` 最大 1000（`JobRunQuery.MaxTake`） |

`CountRunsAsync` 用同一组过滤项给出总数，不看分页。分页越界不在构造时抛出，`ListRunsAsync` 返回 `SCHEDULING_VALIDATION_002`（HTTP 400）：查询常由请求绑定而来，越界是调用方可以改正的输入。

### 代码作业的运行时修改

管理界面常要改代码作业的计划。`ScheduleAsync` 替换一个代码作业时，来源记为 `Overridden`，并保留代码定义的指纹（类型键、数据、标志、说明、各触发器的名字、计划文本、数据、优先级、misfire 策略与说明的 SHA-256；重试策略与执行时限设置了才计入）。下次启动同步代码作业时：

- 存储里是 `Overridden` 且指纹与当前代码定义相同：代码没改，保留运行时的修改。
- 其余情况：按代码写入，来源回到 `Code`；覆盖了运行时修改的记一条警告日志。
- 暂停状态一律保留。

`RestoreAsync` 随时把作业恢复为代码定义，保留暂停状态与同名触发器的进度；作业没有代码定义（来源 `Runtime`）时返回 `SCHEDULING_NOTFOUND_005`。删除代码作业只到下次启动为止，启动时会按代码重新写入。`JobTypeRegistry.Keys` 列出已登记的类型键，供界面新建作业时选择。

### 引擎的轮询周期

`JobSchedulerEngine` 由 Provider 特性装配，在应用进入服务状态后开始轮询，每 `PollIntervalSeconds`（缺省 1 秒）执行一个周期：

> 图：JobSchedulerEngine 每个轮询周期按固定顺序做八件事，周期间隔是 PollIntervalSeconds

1. 应用不在服务状态（启动中、排空中）时什么都不做，只释放持有的领导租约，另一个在服务的实例下一个周期就接手。
2. 首个周期把代码登记的作业写入存储；存储写不进去时记日志，下个周期重试。定义不合法的代码作业在登记与启动时就已失败，不会走到这里。
3. 存储共享时写节点心跳。
4. 续约领导租约，没有时尝试获取（资源 `LeaseResource`，存活 `LeaseTimeToLiveSeconds`）。
5. 领导者每 `HousekeepingIntervalSeconds`（缺省 60 秒）维护一次：恢复失联节点，删除结束早于 `HistoryRetentionDays`（缺省 7 天）的历史。
6. 取消本节点上被请求取消的运行。
7. 运行到期的本地触发器与本实例的本地重试。
8. 抢占到期触发器并在后台运行：名额 = `min(AcquireBatchSize, MaxConcurrentRuns − 本节点运行中数量)`，按到期时刻升序、优先级降序。

停止时引擎先停轮询，再等待进行中的运行结束；宿主的停止令牌触发时取消这些运行，最后释放领导租约。实例被强杀、没来得及释放时，别的实例要等 `LeaseTimeToLiveSeconds`（缺省 30 秒）过期才接手。启动之前与开始停止之后没有轮询照看运行，本实例的 `TriggerAsync` 返回 `SCHEDULING_UNAVAILABLE_001`（HTTP 503）、不起新的运行；`EnqueueAsync` 只写存储，不受影响，排空期间要排队运行的用它。

### 节点失联

共享存储下，每个节点每个周期写一次心跳。领导者维护时列出节点，心跳超过 `NodeTimeoutSeconds`（缺省 90 秒）的节点视为失联，一次 `RecoverNodesAsync` 收回它的一切：

- 它抢占或阻塞的触发器改回 `Waiting`（没有下一次时刻的补为现在），由别的节点接着抢占。
- 它 `Running` 的运行记为 `Lost`（结束时刻为现在），释放占用的 `ActiveRunId`，发布 `scheduling.run.lost`。
- `RequestsRecovery = true` 的作业，以一次性触发器（`recovery-` 前缀，`JobTrigger.Recovery`）重新入队一次。
- 删除节点记录。

作业结束时存储恰好不可用，结果写不回去：节点在之后的每个周期补写，写回之前这次运行仍显示为运行中，独占的作业也等它。停止时再补写一次，仍写不回就按节点失联处理。

`NodeTimeoutSeconds` 要明显大于轮询周期与一次存储往返之和：设得太短，正常但卡顿（长时间 GC、数据库慢）的节点会被误判失联，它手上的作业被别人重跑。不共享的内存存储没有节点表，也就没有失联恢复。

### 领导选举

`ILeaderElection.TryAcquireAsync(resource, timeToLive)` 在资源空闲或租约已过期时授予 `LeaderLease`，被他人持有时返回 `SCHEDULING_CONFLICT_002`。`LeaderLease` 有 `Holder`、`ExpiresAt`、`IsHeld`，`RenewAsync` 延长一个存活时间（已过期或被接管时同样返回 `SCHEDULING_CONFLICT_002`），`ReleaseAsync` 立即放弃。租约不可重入。

| 实现 | 持有者 | 存储 | 不可达时 |
| --- | --- | --- | --- |
| `InMemoryLeaderElection` | 每次获取新生成的随机值 | 进程内字典，只在本进程内互斥 | — |
| `DatabaseLeaderElection` | 节点 ID（`XiHan:Scheduling:NodeId`），每次获取另带随机令牌 | 与作业同库的一行，并发戳裁决 | `SCHEDULING_UNAVAILABLE_002`，持有状态不变 |
| `KubernetesLeaderElection` | Pod 名 | `coordination.k8s.io/v1` Lease，`resourceVersion` 裁决并发 | `SCHEDULING_UNAVAILABLE_002`，下个周期重试；按 Lease 名与原因记日志，同一原因只在第一次记 Warning |

应用自己的单例工作也可以用它竞争领导权：

```csharp
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Leadership;

public sealed class IndexRebuilder(ILeaderElection election)
{
    public async ValueTask<bool> TryRebuildAsync(CancellationToken cancellationToken)
    {
        var acquired = await election.TryAcquireAsync(new JobName("search.rebuild"), TimeSpan.FromMinutes(5), cancellationToken);
        if (!acquired.TryGetValue(out var lease))
        {
            return false;   // 别的实例正在做，或选举存储不可达
        }

        await using (lease)
        {
            return true;    // 长于存活时间的工作要定期 RenewAsync，续约失败时停下
        }
    }
}
```

资源名用作业名的文法，不要与引擎的 `LeaseResource`（缺省 `scheduling.jobs`）重名。`JobSchedulerEngine.IsLeader` 与 `NodeId` 能放进端点展示当前谁是领导者；Kubernetes 上的装配写法与 ServiceAccount 需要的 `leases` 权限见 [Scheduling.Kubernetes](/packages/scheduling-kubernetes)。

### 事件

装配了消息能力时，引擎经 `IMessagePublisher` 发布 CloudEvents 信封：`Source` 为 `/scheduling`，`Subject` 为运行 ID（作业级事件为作业名），`Data` 是 `SchedulingEventData` 的 JSON（作业、触发器名、运行 ID、触发来源、状态、各时刻、错误码与消息、`Attempt`、`RetryOf`、节点）。没有发布者时跳过，发布失败只记日志。

| 主题（`SchedulingTopics`） | 时机 |
| --- | --- |
| `scheduling.job.scheduled` / `scheduling.job.unscheduled` | 作业登记或替换 / 删除 |
| `scheduling.job.paused` / `scheduling.job.resumed` | 作业暂停 / 恢复 |
| `scheduling.run.started` | 运行开始 |
| `scheduling.run.succeeded` / `scheduling.run.failed` / `scheduling.run.canceled` | 运行结束 |
| `scheduling.run.lost` | 运行所在节点失联 |

信封的 `Type` 是主题。应用用 `services.AddMessageDataSchema(SchedulingTopics.RunFailed, "https://schemas.example.com/scheduling/run.json")` 给某个主题登记了数据模式时（也可以写在配置节 `XiHan:Messaging:DataSchemas`），信封带上这个 `dataschema`，没登记的不带，见[领域事件](/messaging/domain-events)。订阅方式见[发布与订阅](/messaging/pubsub)；Kafka 关了自动建主题时，上表的主题要预先建好，见 [Messaging.Kafka](/packages/messaging-kafka)。

### 配置

引擎选项在 `XiHan:Scheduling`（`SchedulerOptions`），各 Provider 读同一节；值不合法时启动抛 `ArgumentException`。

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `PollIntervalSeconds` | 秒（小数） | 1 | 轮询周期 |
| `NodeId` | 字符串 | `机器名:进程 ID:8 位随机` | 节点身份：心跳、抢占、租约持有者都用它；多节点时每个节点唯一 |
| `MaxConcurrentRuns` | 整数 | 32 | 本节点同时运行的上限 |
| `AcquireBatchSize` | 整数 | 16 | 每个周期最多抢占几条 |
| `MisfireThresholdSeconds` | 秒（小数） | 60 | 到期时刻落后超过它算 misfire，可为 0 |
| `LeaseResource` | 作业名文法 | `scheduling.jobs` | 引擎竞争的领导租约资源名 |
| `LeaseTimeToLiveSeconds` | 秒（小数） | 30 | 领导租约的存活时间 |
| `NodeTimeoutSeconds` | 秒（小数） | 90 | 心跳超过它即失联 |
| `HousekeepingIntervalSeconds` | 秒（小数） | 60 | 领导者维护的周期 |
| `HistoryRetentionDays` | 天（小数） | 7 | 运行历史保留天数，0 为不删 |

各键的取值范围见 [Scheduling.Abstractions](/packages/scheduling-abstractions#配置)；各 Provider 自己的键（`XiHan:Scheduling:InMemory:MaxRuns`、`XiHan:Scheduling:Database:HealthProbeIntervalSeconds`、`XiHan:Scheduling:Kubernetes:*`）见对应包页。

### 错误码

| 错误码 | 含义 |
| --- | --- |
| `SCHEDULING_NOTFOUND_001` | 作业未登记 |
| `SCHEDULING_NOTFOUND_002` | 作业类型未登记 |
| `SCHEDULING_NOTFOUND_003` | 触发器不存在 |
| `SCHEDULING_NOTFOUND_004` | 运行不存在或已结束 |
| `SCHEDULING_NOTFOUND_005` | 作业没有代码定义，不能恢复为代码定义 |
| `SCHEDULING_VALIDATION_001` | 作业定义不合法 |
| `SCHEDULING_VALIDATION_002` | 运行历史查询的分页越界 |
| `SCHEDULING_VALIDATION_003` | 作业状态列表的查询不合法 |
| `SCHEDULING_CONFLICT_001` | 作业正在运行且不允许并发 |
| `SCHEDULING_CONFLICT_002` | 领导租约被其他持有者占用 |
| `SCHEDULING_CONFLICT_003` | 运行被取消 |
| `SCHEDULING_UNAVAILABLE_001` | 调度器未运行（启动前、停止中、非 `worker` 节点） |
| `SCHEDULING_UNAVAILABLE_002` | 领导选举的存储不可达或超时 |
| `SCHEDULING_UNAVAILABLE_003` | 作业存储不可达 |
| `SCHEDULING_UNAVAILABLE_004` | 作业存储容量已满 |
| `SCHEDULING_TIMEOUT_001` | 运行超过作业的执行时限 |
| `SCHEDULING_UNEXPECTED_001` | 作业抛出未处理异常 |

## 进阶与大型项目

### 接口节点与后台节点

分角色部署时（`XiHan:Hosting:Roles`，见[按节点角色启动](/startup/lifecycle#按节点角色启动)），只有承担 `worker` 角色的节点运行引擎。没有 `worker` 的节点照样在启动时核对代码作业，但不轮询、不心跳、不参与选主、不运行作业（`RunOnEveryInstance` 的也不运行），`TriggerAsync` 返回 `SCHEDULING_UNAVAILABLE_001`；`ScheduleAsync`、`EnqueueAsync` 与查询照常。于是管理端放在接口节点上，用 `EnqueueAsync` 排队、用查询看结果，作业全部由后台节点运行。这种部署要用共享的数据库实现。

### 容量规划

- `MaxConcurrentRuns` 是单节点的总闸：所有作业共用这些名额，长作业多时适当调大，或者把重的作业拆到单独的后台节点组。
- `AcquireBatchSize` 决定一个周期最多拿几条：作业多、到期集中（整点）时，名额不够的留到下一个周期，`Priority` 大的先运行。
- 数据库实现每个周期至少一次心跳、一次抢占查询；节点多、`PollIntervalSeconds` 小时数据库的负担随之上升。秒级精度不重要的场景可以把轮询调到 2～5 秒。
- 历史表随运行次数线性增长：`HistoryRetentionDays` 按排障需要设短，要做长期统计的订阅 `scheduling.run.*` 事件另行汇总。

### 监控

- **健康条目**：内存实现登记 `scheduling.inmemory.leader`，数据库实现登记 `scheduling.database.leader`（定期读一次租约行，周期 `XiHan:Scheduling:Database:HealthProbeIntervalSeconds`），汇进应用的健康快照，见[健康贡献者](/startup/lifecycle#健康贡献者)。
- **失败告警**：订阅 `scheduling.run.failed` 与 `scheduling.run.lost`；或者定时用 `CountRunsAsync(new JobRunQuery { States = [JobRunState.Failed], From = … })` 统计最近的失败数。
- **卡住的作业**：`ListStatusesAsync` 里 `RunningCount > 0` 而 `Last.CompletedAt` 早已过去的，或者触发器长时间处于 `Blocked`、`Error` 的。
- **追踪**：每次运行经完整管道，观测阶段与请求一样记录，来源协议是 `job`、关联 ID 是运行 ID，日志与追踪里按运行 ID 能串起整次运行。

## 扩展与二次开发

调度的扩展点集中在两个窄契约：

- `IJobStore`：作业、触发器、运行历史与节点的存储。关键是三个原子操作——`AcquireDueAsync`（多个节点同时调用时每条只被一个拿到）、`TryBeginRunAsync(exclusive)`（占用 `ActiveRunId`）、`BlockTriggerAsync`（与 `CompleteRunAsync` 的释放互斥）。
- `ILeaderElection`：资源 + 存活时间的租约。

写自己的实现（比如基于 Redis 或别的协调服务）时，计划推算、misfire、重试与失联恢复都不用管，它们在引擎里。实现要通过 `Scheduling.Conformance` 的三套用例，写法见 [Scheduling.Abstractions](/packages/scheduling-abstractions#扩展点) 与[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 两个实例都跑了同一个作业

只装配了内存实现：每个实例都有自己的存储与进程内租约，各自都是领导者。加 `KubernetesSchedulingFeature` 或换 `DatabaseSchedulingFeature`。用数据库实现仍然重复的，查每个节点的 `XiHan:Scheduling:NodeId` 是否唯一。

### 节点崩溃后作业没有接着跑

失联恢复只在数据库实现下发生，而且要等心跳超过 `NodeTimeoutSeconds`（缺省 90 秒）、领导者的下一次维护（`HousekeepingIntervalSeconds`，缺省 60 秒）。那次运行记为 `Lost`，只有 `RequestsRecovery = true` 的作业会重新入队一次；不打开它的，由触发器下一次到期时照常运行。

### 管理界面点了「立即执行」，返回调度器未运行

`TriggerAsync` 在本实例运行，本实例要处在服务状态并承担 `worker` 角色。接口节点不运行作业时改用 `EnqueueAsync`，由后台节点运行。

### 取消了运行，作业却还在跑

`CancelRunsAsync` 只取消作业拿到的令牌：本实例立即取消，其他节点要等它的下一个轮询周期。作业不把 `context.CancellationToken` 传给下游调用，就要等它自己返回。

### 换了领导者后有一会儿没有作业运行

实例被强杀、没来得及释放租约时，别的实例要等 `LeaseTimeToLiveSeconds`（缺省 30 秒）过期才接手；正常停止会先释放租约，下一个周期就有实例接手。

## 延伸阅读

- 包参考：[Scheduling.Abstractions](/packages/scheduling-abstractions)、[Scheduling.InMemory](/packages/scheduling-inmemory)、[Scheduling.Database](/packages/scheduling-database)、[Scheduling.Kubernetes](/packages/scheduling-kubernetes)
- 事件的订阅：[发布与订阅](/messaging/pubsub)；部署到 Kubernetes：[Kubernetes](/deployment/kubernetes)
- Provider 必过的套件：[一致性套件与门禁](/testing/conformance)
- 下一步：[定义与发布](/workflow/definitions)，工作流的 `Delay` 活动与定时启动复用这里的 cron 文法
- [Kubernetes 租约](https://kubernetes.io/zh-cn/docs/concepts/architecture/leases/)
