来源：https://framework.docs.xihanfun.com/scheduling/jobs

# 作业与计划

这一页讲怎样在应用里按计划运行后台工作：作业、触发器与运行三个概念，怎样选 Provider、编写并登记作业，四种计划与起止窗口、排除日历，以及 misfire、并发、失联恢复、重试与执行时限。读完你能给自己的特性加定时任务，并说清它在停机、超时、失败时的行为。前置知识是[执行管道](/startup/pipeline)与[依赖注入](/startup/dependency-injection)；运行时管理与多实例分发见下一页[集群与管理](/scheduling/cluster)。

## 概念

### 为什么需要

每个系统都有「到点要做」的事：夜里清理过期数据、每月出报表、每十分钟同步一次外部状态。用 `BackgroundService` 加 `Task.Delay` 写得很快，问题随后就来：进程重启后错过的那次要不要补；两个实例同时跑了两份怎么办；失败了谁重试、重试几次；运行记录在哪里能查。

框架的调度子系统把这些规则实现一份放在抽象包里：计划推算、misfire、并发阻塞、重试、失联恢复、运行历史。作业的每次运行与一次请求同构，经应用的完整管道执行，租户、授权、审计、追踪中间件对作业照常生效。Provider 只需实现作业存储与领导选举两个窄契约，内存实现与数据库实现因此行为一致。框架不引入 Quartz.NET，这些都是自己实现的。

### 作业、触发器与运行

调度沿用 Quartz 的分法：

- **作业**（`IJob` 的实现 + `JobDefinition`）描述「做什么」：一段要运行的代码及其名字、数据、并发、重试与执行时限。
- **触发器**（`JobTriggerDefinition`）描述「什么时候做」：一个作业可以挂多个触发器，每个有自己的计划、数据、优先级和 misfire 策略，各自推算下一次运行。作业没有触发器时只能手动触发。
- **运行**（`JobRun`）：触发器每到期一次，或者被手动触发、失败重试、失联恢复一次，就产生一次运行，写进历史（`JobRunRecord`）。

> 图：作业描述做什么，触发器描述什么时候做；每次到期、手动触发、重试或失联恢复都产生一次运行并写进历史

`JobDispatcher` 为每次运行创建新的 DI 作用域和新的调用上下文，经完整管道执行 `IJob.RunAsync`。上下文的关联 ID（`xihan.correlation`）就是运行 ID，来源协议是 `job`，目标是作业名。作业返回失败的 `Result` 记为失败；抛出的异常翻译成 `SCHEDULING_UNEXPECTED_001`，同样记为失败。

### 选择 Provider

调度提供两个能力（规范 RFC-0013）：`scheduling.jobs@1`（`IJobScheduler`、`JobSchedulerEngine`、`IJobStore`）与 `scheduling.leader@1`（`ILeaderElection`）。默认实现都是 [Scheduling.InMemory](/packages/scheduling-inmemory)；[Scheduling.Database](/packages/scheduling-database) 同时提供两个能力的数据库实现，[Scheduling.Kubernetes](/packages/scheduling-kubernetes) 只替换领导选举（Lease 对象）。

| 部署 | 装配 | 效果 |
| --- | --- | --- |
| 单实例 | `InMemorySchedulingFeature`（[Profiles.Full](/packages/profiles-full) 已包含） | 作业、触发器、历史都在进程内，重启后运行时登记的作业与历史丢失 |
| Kubernetes 多副本，作业只需在一个 Pod 上跑 | Full 组合加 `KubernetesSchedulingFeature` | 存储仍在各自进程内，只有持有 Lease 的 Pod 按计划运行集群唯一的作业 |
| 多实例，需要持久化与分发 | 持久化 Provider 加 `DatabaseSchedulingFeature` | 所有节点共用一个库，每条到期触发器由先抢到的节点运行，节点失联由领导者恢复 |

选择建议：

- 开发、单实例、作业丢了重跑也无妨（刷新缓存、清临时文件）：内存实现就够，什么都不用配。
- 跑在 Kubernetes 上、作业全部写在代码里、不需要在运行时增删作业，也不需要跨重启的历史：内存实现加 Kubernetes 选举，不必为调度建表。
- 要在运行时按租户增删作业、要跨实例的运行历史、要失联恢复与跨节点取消：数据库实现。

::: warning 内存存储不在实例之间共享
只装配 `Scheduling.InMemory` 时，每个实例都有自己的存储和进程内租约，都当自己是领导者，集群唯一的作业会在每个实例上各跑一份。多实例部署至少要换掉领导选举（`Scheduling.Kubernetes`），需要共享运行时作业、历史与失联恢复时换 `Scheduling.Database`。
:::

## 快速开始

写一个每十秒运行一次的作业，看它在日志里跑起来。

```bash
dotnet add package XiHan.Framework.Profiles.Minimal
dotnet add package XiHan.Framework.Scheduling.InMemory
```

两步：实现 `IJob`；在 `builder.AddXiHan` 之前用 `AddJob<TJob>(name, schedule)` 登记作业，特性链上装配 `InMemorySchedulingFeature`。

```csharp{9,11}
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Primitives;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedules;
using XiHan.Framework.Scheduling.InMemory;

var builder = WebApplication.CreateBuilder(args);

// 登记 10 秒后第一次运行，之后每次运行结束再等 10 秒
builder.Services.AddJob<CleanupJob>(new JobName("cleanup.demo"), JobSchedule.Every(TimeSpan.FromSeconds(10)));
builder.AddXiHan(xihan => xihan.UseMinimalProfile().UseFeature<InMemorySchedulingFeature>());

var app = builder.Build();
app.UseXiHan();
app.Run();

public sealed class CleanupJob(ILogger<CleanupJob> logger) : IJob
{
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
    {
        logger.LogInformation("Run {RunId} (attempt {Attempt}) scheduled at {ScheduledAt:O}.", run.Id, run.Attempt, run.ScheduledAt);
        return ValueTask.FromResult(Result.Success());
    }
}
```

`dotnet run` 之后，应用进入服务状态，引擎拿到进程内的领导租约，把 `cleanup.demo` 写入存储，之后大约每十一秒出现一行（十秒间隔加上轮询周期的粒度）：

```text
info: XiHan.Framework.Scheduling.Abstractions.Schedulers.JobSchedulerEngine[36681814]
      Acquired the leader lease for 'scheduling.jobs'.
info: CleanupJob[0]
      Run 01a23b097803702ab81667e7dba80d33 (attempt 1) scheduled at 2026-12-03T08:33:25.0316011+00:00.
info: CleanupJob[0]
      Run 01a23b09a2fc7d288805e02c787f035a (attempt 1) scheduled at 2026-12-03T08:33:36.0410385+00:00.
```

把计划换成 `JobSchedule.FromCron("0 3 * * *", "Asia/Shanghai")`，就是上海时间每天 03:00 运行一次。

## 详细用法

### 编写作业

作业实现 `IJob`，是作用域服务，可以注入作用域内的其他服务。运行信息在 `JobRun` 里：

| 成员 | 说明 |
| --- | --- |
| `Id` | 运行 ID，也是调用上下文的关联 ID |
| `Name` | 作业名 |
| `TriggerName` | 触发器名；手动运行与引擎写入的一次性触发器为空 |
| `ScheduledAt` | 计划时刻（misfire 按 `RunOnce` 补运行时是补运行的时刻） |
| `Trigger` | 起因：`Schedule`、`Manual`、`Recovery`、`Retry` |
| `Attempt` | 第几次尝试，从 1 起 |
| `RetryOf` | 重试时为首次运行的 ID |
| `Data` | 已按 作业 ← 触发器 ← 手动触发 逐层合并的数据 |

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

// IReportService 是应用自己的服务
public sealed class NightlyReportJob(IReportService reports) : IJob
{
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
    {
        // Data 已按 作业 ← 触发器 ← 手动触发 逐层合并
        var format = run.Data["format"]?.GetValue<string>() ?? "pdf";
        return reports.GenerateAsync(format, context.CancellationToken);
    }
}
```

`context.CancellationToken` 在三种情况下取消：有人请求取消这次运行（`CancelRunsAsync`）、超过作业的执行时限、宿主停止。作业要把它传给每一个下游调用，否则时限与取消都要等作业自己返回才生效。管道内的其他代码可以用 `JobDispatcher.FindRun(context)` 取到当前运行。

### 登记作业

登记有四个扩展方法，都在 `IServiceCollection` 上，在 `Program.cs` 或特性的 `Configure` 里调用：

| 方法 | 作用 |
| --- | --- |
| `AddJob<TJob>(name, schedule)` | 登记作业类型和一个代码作业；计划不是 `Manual` 时生成一个名为 `default` 的触发器 |
| `AddJob<TJob>(JobDefinition)` | 登记作业类型和一个完整定义的代码作业（多个触发器、数据、并发、重试、时限） |
| `AddJobType<TJob>()` / `AddJobType<TJob>(key)` | 只登记作业类型（键缺省为类型全名），供运行时用 `ScheduleAsync` 新建的作业引用 |
| `AddJobCalendar(name, calendar)` | 按名登记排除日历，触发器的计划用 `Calendar` 引用 |

代码登记的作业在引擎首个周期写入存储，来源记为 `Code`；存储不可用时记日志、下个周期重试。完整定义的写法：

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Calendars;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedules;

var shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
builder.Services.AddJobCalendar("holidays", new HolidayCalendar([new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 2)], shanghai));

// 两个触发器、作业数据、重试与执行时限
builder.Services.AddJob<NightlyReportJob>(new JobDefinition(new JobName("reports.nightly"), typeof(NightlyReportJob))
{
    Triggers =
    [
        new JobTriggerDefinition("workdays", JobSchedule.FromCron("0 0 6 * * MON-FRI", "Asia/Shanghai") with { Calendar = "holidays" }),
        new JobTriggerDefinition("month-end", JobSchedule.FromCron("0 0 22 L * ?", "Asia/Shanghai"))
        {
            Data = new JsonObject { ["format"] = "xlsx" },
            Priority = 8,
            MisfirePolicy = MisfirePolicy.Skip,
        },
    ],
    Data = new JsonObject { ["format"] = "pdf" },
    Retry = JobRetryPolicy.Exponential(3, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(30)),
    Timeout = TimeSpan.FromMinutes(20),
    RequestsRecovery = true,
});
```

`JobDefinition` 用 `(name, type)` 或 `(name, schedule, type)` 构造，其余是可选属性：

| 属性 | 缺省 | 说明 |
| --- | --- | --- |
| `Triggers` | 空 | 空为只能手动触发；同一作业内触发器名重复是 `SCHEDULING_VALIDATION_001` |
| `Data` | 空 | 传给作业的数据，被触发器与手动触发的数据逐层覆盖同名键 |
| `AllowConcurrent` | `false` | `false` 时整个集群同一作业同一时刻最多一次运行 |
| `RunOnEveryInstance` | `false` | `true` 时每个实例按自己的时钟各自运行，不经存储抢占 |
| `RequestsRecovery` | `false` | 运行所在节点失联时由领导者重新入队一次（`JobTrigger.Recovery`） |
| `Retry` | 空 | 失败运行的重试策略，见[重试与执行时限](#重试与执行时限) |
| `Timeout` | 空 | 单次执行时限，大于零、不超过 30 天（`JobDefinition.TimeoutLimit`） |
| `Description` | 空 | 说明 |

`JobTriggerDefinition(name, schedule)` 另有 `Priority`（缺省 5，到期触发器多于本周期名额时大者先运行）、`MisfirePolicy`（缺省 `RunOnce`）、`Data` 与 `Description`；触发器的计划不能是 `Manual`，否则构造时抛出。

作业名、触发器名与领导租约的资源名用同一个文法：`^[a-z0-9][a-z0-9._-]{0,127}$`。`JobName` 用构造或显式转换从字符串创建，不合法时抛 `ArgumentException`；名字来自外部输入时先用 `JobName.IsValid` 判断。

::: details 代码登记的作业不合法时
同名重复 `AddJob` 是编程错误，启动时抛出。作业不合法同样是编程错误，启动即失败：

- 说明与数据（逐层的成员名与字符串值）有孤立的代理项、触发器名重复：`AddJob` 当场抛 `ArgumentException`（消息 `Job '<作业名>' is invalid: <原因>.`），作业不进登记表。
- 触发器引用的日历没有登记（`AddJobCalendar` 可以写在 `AddJob` 之后，登记时判定不了）：调度实现包的特性启动时以 `SCHEDULING_VALIDATION_001` 失败（消息 `Code-defined job '<作业名>' is invalid: <原因>.`，内核包成 `KERNEL_HOSTING_002`），默认的失败策略下应用不启动。登记之后才改坏的数据同样在这里拦下。

按消息里的作业名改定义，或补上 `AddJobCalendar`。运行时用 `ScheduleAsync` 登记的作业不合法则以结果返回 `SCHEDULING_VALIDATION_001`，见[集群与管理](/scheduling/cluster)。
:::

### 计划

`JobSchedule` 有四种：

| 写法 | 含义 |
| --- | --- |
| `JobSchedule.Manual` | 只手动触发 |
| `JobSchedule.Every(interval, repeatCount)` | 固定延迟：登记后等一个间隔首次运行，之后每次运行完成再等一个间隔；`repeatCount` 是总运行次数，空为无限 |
| `JobSchedule.FromCron(expression, timeZoneId)` | cron 表达式；时区是 IANA tz 数据库的名字（`Asia/Shanghai`、`UTC`），空为 UTC |
| `JobSchedule.Once(at)` | 在 `at` 运行一次 |

`FromCron` 的时区名不合文法、本机的时区库里找不到，或是 `China Standard Time`、`UTC+12` 这类 Windows 的时区 ID，抛 `ArgumentException`（Windows ID 可用 `TimeZoneInfo.TryConvertWindowsIdToIanaId` 换成 IANA 名）。

### 起止窗口与排除日历

每种计划都可以用 `with` 加三个窗口条件：

- `StartAt`：之前不运行，间隔计划的首次落在 `StartAt + 间隔`。
- `EndAt`：晚于它的时刻不运行，没有下一次时触发器转为 `Complete`。
- `Calendar`：排除日历名，推算下一次时跳过被排除的时刻。

```csharp
// 2026 年第四季度内、工作日 9 点到 18 点之间每 15 分钟一次，节假日除外
var schedule = JobSchedule.FromCron("0 */15 9-17 * * MON-FRI", "Asia/Shanghai") with
{
    StartAt = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.FromHours(8)),
    EndAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(8)),
    Calendar = "holidays",
};
```

日历实现 `IJobCalendar.IsExcluded(at)`。一次性计划的时刻被排除就不会运行；连续 10000 个候选时刻都被排除时视为没有下一次，触发器转为 `Complete`。内置日历：

| 日历 | 排除 |
| --- | --- |
| `HolidayCalendar(dates, timeZone)` | 指定日期（整天） |
| `WeeklyCalendar(excludedDays, timeZone)` | 每周指定星期几；不给星期时排除周六、周日 |
| `DailyCalendar(from, to, timeZone)` | 每天一个时段（`from` 含、`to` 不含），`from` 晚于 `to` 表示跨午夜 |
| `CronCalendar(expression, timeZone)` | 与 cron 匹配的秒，`CronExpression.Parse("* * 0-7 * * *")` 排除每天 0 点到 8 点 |
| `CompositeCalendar(calendars)` | 任一成员排除即排除 |

时区参数都可省略，缺省为 UTC。运行时登记的作业引用了未登记的日历名，返回 `SCHEDULING_VALIDATION_001`。

### 计划的文本形式

计划能和文本互相转换：`ToString()` 写出，`JobSchedule.Parse` / `TryParse` 读回，存储以这段文本持久化。例如 `every 00:10:00 x5`、`cron 0 0 9 * * MON-FRI tz=Asia/Shanghai start=2026-10-23T10:30:00.0000000+00:00`。框架写出的文本都读得回来；自己拼计划文本的地方改用工厂方法加 `ToString()`。

::: details 文本文法（规范 RFC-0013「计划的文本形式」）
| 部分 | 写法 |
| --- | --- |
| 分隔 | 各部分之间正好一个空格，开头与结尾没有空格；连着的空格、制表符、换行等别的空白出现在任何位置都不合法，cron 的各段之间在这里同样只是一个空格 |
| 种类 | `manual`；`every <间隔>`、`every <间隔> x<次数>`；`cron <表达式>`；`once <时刻>`。种类、选项名与 `x` 区分大小写 |
| 间隔 | `[d.]hh:mm:ss[.fffffff]`：天数不带前导 0、不足一天不写，时 00–23、分秒 00–59 各两位，不足一秒的部分正好七位、为 0 时不写（`00:10:00`、`1.02:03:04.0050000`）；大于 0 |
| 次数 | 1 到 2147483647，不带前导 0 |
| 时刻 | 读按 RFC 3339（必须有 `T`、秒与偏移）；写出换算成 UTC、七位小数、`+00:00` |
| 选项 | `tz=`（只跟在 cron 的表达式后面）、`start=`、`end=`、`calendar=`，按这个次序、每个至多一次；`=` 之后不能为空，日历名是作业名的文法，时区是本机时区库里查得到的 IANA 名 |

不合上表的（`00:10` 这样的间隔、`x05`、不带偏移的时刻、次序不对或重复的选项、跟在 cron 以外的种类后面的 `tz=`、Windows 的时区 ID）读不出。时区在本机的时区库里查不到时整段文本读不出，读到这一行的存储操作随之失败。
:::

### cron 文法

`CronExpression` 精确到秒，采用 Quartz 风格的文法：5 段是 `分 时 日 月 周`（秒为 0），6 段是 `秒 分 时 日 月 周`，7 段再加 `年`（1970 到 2099）。

| 写法 | 含义 |
| --- | --- |
| `*`、数值、`a,b`、`a-b` | 任意值、单值（可带前导 0）、列表、范围；范围不回绕 |
| `*/n`、`a/n`、`a-b/n` | 步长 n 为 1 到这一段能写的最大值（秒、分 59，时 23，日 31，月 12，周 7，年 2099）；`a/n` 从 a 取到这一段的最大值 |
| `?` | 只用于日与周，等同 `*` |
| `JAN`–`DEC`、`SUN`–`SAT` | 月与周的名字，不区分大小写 |
| 日段 `L`、`L-n`、`nW`、`LW` | 当月最后一天、最后一天往前 n 天（n 为 0 到 30）、离 n 日最近的工作日（不跨月）、最后一个工作日 |
| 周段 `nL` / `FRIL`、`n#k` / `FRI#2` | 当月最后一个周 n、当月第 k 个周 n（k 为 1 到 5，不存在时该月不触发） |

各段之间只用空格与制表符分隔，连着的算一个，两端的不计；换行、不换行空格等别的空白出现在表达式里即不合法，从配置或文件读来的表达式先 `Trim()`。日和周同时限定时任一匹配即可；整段正好是 `*` 或 `?` 才算不限定。

::: warning 不是 Quartz 文法的超集
`0` 与 `7` 都是周日，`1` 是周一。Quartz 的 `1` 是周日、`7` 是周六，从 Quartz 照搬带星期数字的表达式会错一天，而且不会报错；写成 `MON`、`FRI` 这类名字可以避开。另外周段单独的 `L` 与反向范围（`FRI-MON`、`22-2`）这里不支持，解析报错；`*/60` 写在分上不合法，要每小时一次写 `0`。
:::

带时区的 cron 按该时区的墙上时间匹配：夏令时跳过的时刻不运行，重复出现的时刻只运行第一次。搜索有上限：下一次的墙上时间与起点的墙上时间（去掉秒以下）相差超过 1830 天即没有下一次，年份段与多年一遇的日期组合可能因此没有下一次。

::: warning 时区来自本机的时区库
框架不自带时区数据，时区名经 .NET 的 `TimeZoneInfo` 在本机的时区库里查：Linux 上读系统的 tz 数据库（`/usr/share/zoneinfo`），Windows 用系统自带的数据。精简的 Linux 容器镜像（Alpine、distroless 一类）可能不带它，这时 `JobSchedule.FromCron` 给了时区就抛 `ArgumentException`，存储里带 `tz=` 的计划文本读不出，读到这一行的调度器与存储操作随之失败；不带时区（UTC）的计划不受影响。在镜像里装上 `tzdata`（Debian / Ubuntu 是 `apt-get install -y tzdata`，Alpine 是 `apk add tzdata`），或换用带时区数据的镜像变体。时区规则随时区库的版本更新，集群里各节点的版本宜保持一致。
:::

### 触发器的状态

触发器的状态（`TriggerState`）记在存储里，[状态查询](/scheduling/cluster#查询状态与历史)读到的就是这一份：

> 图：触发器的状态（TriggerState）：抢占、阻塞、暂停与完成都记在存储里，状态查询读到的就是这一份

| 状态 | 含义 |
| --- | --- |
| `Waiting` | 等待到期 |
| `Acquired` | 已被某个节点抢占；间隔计划在运行结束前一直保持此状态，cron 与一次性计划开始运行时就推算下一次 |
| `Blocked` | 到期了，但作业不允许并发且上一次没结束；上一次结束时回到 `Waiting`，到期时刻不变 |
| `Paused` | 已暂停（作业或单个触发器）；手动触发仍可用 |
| `Complete` | 没有下一次：一次性已运行、次数用尽、过了 `EndAt`、日历排除了一切 |
| `Error` | 无法运行，如作业类型没有登记（运行时作业引用的类型在新版本里删掉了）；原因见状态里的 `Error`，重新登记作业后回到 `Waiting` |

### misfire

触发器的到期时刻落后当前时刻超过 `MisfireThresholdSeconds`（缺省 60 秒）时算 misfire，进程停机、作业暂停、节点失联、上一次运行没结束而被阻塞都会造成它。处理按触发器的 `MisfirePolicy`：

| 策略 | 行为 | 适合 |
| --- | --- | --- |
| `RunOnce`（缺省） | 立即运行一次，计划时刻记为现在，再从现在推算下一次 | 多数作业：错过了补一次就够 |
| `Skip` | 不补运行，从现在推算下一次 | 只关心「现在」的作业：心跳、刷新缓存 |
| `RunAll` | 按原计划时刻逐次补齐，每个轮询周期补一次，直到追平 | 每个时刻都对应一份产出：按小时出的账单、按天的快照 |

`Skip` 的触发器在暂停期间错过的时刻，恢复时直接从现在推算，状态里不会出现一个不会运行的过去时刻。

### 并发、本地作业与失联恢复

`AllowConcurrent = false`（缺省）的作业在整个集群同一时刻最多一次运行。按计划的触发遇到上一次没结束时，触发器转为 `Blocked`，到期时刻不变；上一次结束时存储把它改回 `Waiting`，届时按 misfire 策略处理。间隔计划的触发器在运行标为完成之后才回到等待，不会被自己的上一次阻塞。手动 `TriggerAsync` 遇到同样情况直接返回 `SCHEDULING_CONFLICT_001`。

`RunOnEveryInstance = true` 的作业是本地作业，适合每个实例都要做的事（如刷新本地缓存）：每个实例按自己的时钟推算并运行，不经存储抢占，运行同样写入历史。本地作业的「不允许并发」只在本实例内判定：触发器遇到自己的上一次没结束时跳过这次，从现在推算下一次；被同一作业的另一个触发器、手动触发或重试挡住时到期时刻不变，等它结束后按 misfire 策略处理。本地触发器集合每 10 个轮询周期从存储刷新一次，本实例改动后立即刷新。

`RequestsRecovery = true` 的作业，运行所在节点失联时（心跳超过 `NodeTimeoutSeconds`，缺省 90 秒），领导者把那次运行记为 `Lost`，再以一次性触发器（`recovery-` 前缀，`JobTrigger.Recovery`）重新入队一次。失联恢复只在共享存储（`Scheduling.Database`）下发生，过程见[集群与管理](/scheduling/cluster#节点失联)。

### 重试与执行时限

重试策略 `JobRetryPolicy`（`JobDefinition.Retry`）：

| 成员 | 取值 | 说明 |
| --- | --- | --- |
| `MaxRetries` | 1 到 100（`MaxRetriesLimit`） | 失败后最多再运行几次，连同首次最多运行 `MaxRetries + 1` 次 |
| `Delay` | 大于零，不超过 30 天（`DelayLimit`） | 第一次重试前的等待 |
| `Backoff` | `Fixed`（缺省）/ `Exponential` | `Fixed` 每次等 `Delay`；`Exponential` 第 n 次重试等 `Delay × 2^(n-1)` |
| `MaxDelay` | 空，或大于零且不超过 30 天 | 指数退避的上限，空时以 30 天封顶 |

用 `JobRetryPolicy.Fixed(maxRetries, delay)`、`JobRetryPolicy.Exponential(maxRetries, delay)` 或 `JobRetryPolicy.Exponential(maxRetries, delay, maxDelay)` 创建，越界值在构造时抛 `ArgumentOutOfRangeException`。`Exponential(3, 1 分钟, 30 分钟)` 的三次重试依次等 1、2、4 分钟。

重试的规则：

- 只有失败的运行重试：作业返回失败、抛出异常或超过执行时限。被取消（`CancelRunsAsync`、宿主停止）与失联（`Lost`）的运行不重试。
- 重试是一次新运行：`Trigger` 为 `Retry`，`Attempt` 加一，`RetryOf` 指向首次运行的 ID，`Data` 与失败的那次相同。
- 集群唯一的作业把重试写成存储里的一次性触发器（`retry-` 前缀），任一节点抢占运行，进程重启不丢；`RunOnEveryInstance` 的作业在失败的那个实例上进程内等待，实例停止时未到期的重试直接丢弃。
- 手动 `TriggerAsync` 失败也按策略重试，调用方拿到的是第一次的结果。

执行时限 `Timeout` 到点时取消作业拿到的令牌。作业返回之前时限已过，运行记为失败，错误码 `SCHEDULING_TIMEOUT_001`，并按重试策略重试。.NET 不能安全地中止任务：作业不理会取消令牌时，运行要等它自己返回才结束，`MaxConcurrentRuns` 的名额也一直被占着。

### 错误码

| 错误码 | 含义 |
| --- | --- |
| `SCHEDULING_VALIDATION_001` | 作业定义不合法（触发器名重复、日历未登记、计划不合法、孤立的代理项） |
| `SCHEDULING_CONFLICT_001` | 作业正在运行且不允许并发 |
| `SCHEDULING_CONFLICT_003` | 运行被取消 |
| `SCHEDULING_TIMEOUT_001` | 运行超过作业的执行时限 |
| `SCHEDULING_UNEXPECTED_001` | 作业抛出未处理异常 |

管理与存储相关的错误码见[集群与管理](/scheduling/cluster#错误码)。

## 进阶与大型项目

### 把作业写成幂等的

同一份工作可能运行不止一次：重试、失联恢复、`RunAll` 补跑、有人手动又点了一次。作业要做到「重跑只接着做剩下的」：按状态挑出还没处理的数据，分批处理并改状态，而不是按时间区间一次处理完再记一个「已处理到哪」。

```csharp
public sealed class ExpireOrdersJob(IOrderStore orders) : IJob
{
    public async ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
    {
        // 每批只取仍是待支付且已过期的订单，处理后改成已过期：重跑、重试、失联恢复都只接着处理剩下的
        while (true)
        {
            var batch = await orders.ListExpiredPendingAsync(500, context.CancellationToken);
            if (batch.Count == 0)
            {
                return Result.Success();
            }

            var expired = await orders.ExpireAsync(batch, context.CancellationToken);
            if (expired.IsFailure)
            {
                return expired;
            }
        }
    }
}
```

分批还有一个好处：每批之间检查取消令牌，宿主停止或时限到点时能及时退出，下一次运行从剩下的开始。

### 长作业

- 给每个作业设 `Timeout`，把 `context.CancellationToken` 传给每一个下游调用；不理会取消的作业会一直占着 `MaxConcurrentRuns` 的名额。
- 运行很长、又必须在节点崩溃后接着跑的作业，打开 `RequestsRecovery`，并按上一节写成幂等的；恢复只在数据库实现下发生。
- 一次要处理海量数据的工作拆成多个作业或多个批次，而不是一次运行几个小时：失败重试的代价小，暂停与取消也更及时。

### 接口节点与后台节点分开部署

同一份代码可以按节点角色（`XiHan:Hosting:Roles`）部署成接口节点与后台节点，见[按节点角色启动](/startup/lifecycle#按节点角色启动)。没有 `worker` 角色的节点上调度引擎照常核对代码作业，但不轮询：不心跳、不参与选主、不抢占与运行作业，`TriggerAsync` 返回 `SCHEDULING_UNAVAILABLE_001`；写存储的方法（`ScheduleAsync`、`EnqueueAsync`、`PauseAsync` 等）照常可用。接口节点上的管理端用 `EnqueueAsync` 排队，由后台节点运行。分开部署时调度要用共享的数据库实现，否则接口节点写进自己进程内的作业没有人运行。

### 历史与容量

运行历史由领导者按 `HistoryRetentionDays`（缺省 7 天，0 为不删除）定期清理；内存实现另有总条数上限 `XiHan:Scheduling:InMemory:MaxRuns`（缺省 1000）。运行频繁的作业（每分钟一次）在数据库里一天就是 1440 行，保留期宜按排障需要设短，长期统计另行汇总。监控与告警的做法见[集群与管理](/scheduling/cluster#监控)。

### 项目组织

- 作业跟着它所属的业务特性走：在特性的 `Configure` 里 `AddJob`，作业类与特性放在一起，而不是集中在一个「Jobs」项目里。
- 作业名用 `<领域>.<动作>` 的点分写法（`orders.expire`、`reports.nightly`），按租户动态生成的加上租户段（`tenant-42.sync`），管理界面按前缀一眼能分组。
- 写在代码里的计划随发版走；要让运维在运行时调整的，用 `ScheduleAsync` 覆盖，必要时 `RestoreAsync` 回到代码定义。

## 扩展与二次开发

### 自定义排除日历

内置日历不够用时实现 `IJobCalendar`：只有一个方法 `IsExcluded(DateTimeOffset)`，返回 `true` 表示这个时刻不运行。推算下一次时会在同一个触发器上连续调用很多次，实现要快、不访问外部资源；要从数据库读的节假日表，在启动时读进内存再构造日历。

```csharp
// 发布冻结期内不运行：IsExcluded 对落在任一窗口里的时刻返回 true
public sealed class FreezeWindowCalendar(IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> windows) : IJobCalendar
{
    public bool IsExcluded(DateTimeOffset at) => windows.Any(window => at >= window.From && at < window.To);
}

builder.Services.AddJobCalendar("release-freeze", new FreezeWindowCalendar(freezes));
```

日历按名登记，所有节点要登记同一组日历：触发器只存日历名，在哪个节点上推算就用那个节点登记的同名日历。

### 自己的存储与选举

调度的 Provider 只需实现 `IJobStore` 与 `ILeaderElection` 两个契约，计划推算、misfire、重试与失联恢复都在抽象包的引擎里。契约的语义、实现要点与一致性套件见 [Scheduling.Abstractions](/packages/scheduling-abstractions#扩展点)。

## 常见问题

### 作业登记了却一直不运行

按顺序查：

1. 是否装配了 `InMemorySchedulingFeature` 或 `DatabaseSchedulingFeature`：只引用抽象包不运行作业。
2. 应用是否已进入服务状态（`Application state is 'Ready'`）。
3. 本节点是否有 `worker` 角色：配置了 `XiHan:Hosting:Roles` 而没写 `worker` 的节点不运行作业。
4. cron 的时区是否写对（空为 UTC），Linux 容器里有没有装 `tzdata`。
5. 多实例且只装配内存实现时，看的是否不是领导者。

用 [`FindStatusAsync`](/scheduling/cluster#查询状态与历史) 看触发器的 `NextFireAt` 与状态最直接。

### 用 `JobSchedule.Every` 的作业为什么节奏越来越慢

`Every` 是固定延迟：上一次运行完成后再等一个间隔，运行时长与轮询周期的粒度都会累加进去。要固定节奏用 cron（每小时整点是 `0 0 * * * *`），下一次从计划时刻推算，不随运行时长漂移。

### 从 Quartz 搬过来的 cron 差了一天

周段的数字含义不同：这里 `1` 是周一、`0` 与 `7` 是周日，Quartz 的 `1` 是周日。把星期写成 `MON`–`SUN` 的名字即可避开，见 [cron 文法](#cron-文法)。

### 停机一晚上，早上起来作业跑了好多次

触发器的 `MisfirePolicy` 是 `RunAll`：按原计划时刻逐次补齐，每个轮询周期补一次。只需要补一次的改成 `RunOnce`（缺省），完全不补的改成 `Skip`。

### 运维在运行时改过的计划，重启后还在吗

代码作业每次启动重新写入存储（来源 `Code`）。运行时用 `ScheduleAsync` 替换了代码作业，来源变为 `Overridden`，并记下当时代码定义的指纹：之后重启时代码定义没变，保留运行时的修改；代码定义变了（发版改了计划、触发器或数据），丢弃运行时的修改、按新的代码定义写入，并记一条日志。想主动回到代码定义用 `RestoreAsync`，见[集群与管理](/scheduling/cluster#运行时管理)。

## 延伸阅读

- 包参考：[Scheduling.Abstractions](/packages/scheduling-abstractions)、[Scheduling.InMemory](/packages/scheduling-inmemory)、[Scheduling.Database](/packages/scheduling-database)、[Scheduling.Kubernetes](/packages/scheduling-kubernetes)
- 作业运行经过的管道：[执行管道](/startup/pipeline)、[调用上下文](/startup/invocation-context)
- 下一步：[集群与管理](/scheduling/cluster)，运行时管理作业、查运行历史、多实例分发与领导选举
- [Cron](https://zh.wikipedia.org/wiki/Cron)（维基百科）
- [时区信息数据库](https://zh.wikipedia.org/wiki/%E6%97%B6%E5%8C%BA%E4%BF%A1%E6%81%AF%E6%95%B0%E6%8D%AE%E5%BA%93)（维基百科）
- [.NET 中的时区](https://learn.microsoft.com/zh-cn/dotnet/standard/datetime/finding-the-time-zones-on-local-system)
