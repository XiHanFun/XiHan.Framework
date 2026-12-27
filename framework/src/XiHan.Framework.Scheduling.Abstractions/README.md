# XiHan.Framework.Scheduling.Abstractions

## 关于

`XiHan.Framework.Scheduling.Abstractions` 定义调度的契约并包含调度引擎：作业、触发器、计划、排除日历、失败重试，以及运行时管理作业的 `IJobScheduler`。它不包含作业存储与领导选举的实现，单独引用不会运行任何作业。

## 主要特性

* 计划支持固定间隔、cron（5 / 6 / 7 段、时区）、一次性与手动触发
* 排除日历、misfire 策略、失败重试与执行时限
* 运行时登记、暂停、恢复、触发、取消作业，并查询运行历史
* 作业存储与领导选举是窄契约，由提供程序实现
* 没有 `worker` 角色的节点（`XiHan:Hosting:Roles`）上引擎不轮询、不参与选主、不运行作业，增删改作业与入队照常
* 装配了消息能力时作业与运行的变化发布成 CloudEvents（`SchedulingTopics`）；应用用 `AddMessageDataSchema(SchedulingTopics.RunFailed, …)` 给某个主题登记了数据模式，信封就带上 `dataschema`

## 如何使用

### 安装

```bash
dotnet add package XiHan.Framework.Scheduling.Abstractions
```

### 使用

一般由实现包带入，写作业或自定义提供程序时才直接引用；运行作业需要同时装配 `Scheduling.InMemory` 或 `Scheduling.Database`。写一个 `IJob` 并登记计划：

```csharp
builder.Services.AddJob<CleanupJob>(new JobName("cleanup.nightly"), JobSchedule.FromCron("0 3 * * *", "Asia/Shanghai"));

public sealed class CleanupJob : IJob
{
    public ValueTask<Result> RunAsync(JobRun run, InvocationContext context)
        => ValueTask.FromResult(Result.Success());
}
```

代码登记的作业不合法即失败，不等到写入存储：说明与数据有孤立的代理项、触发器名重复时 `AddJob` 抛出 `ArgumentException`；触发器引用的日历没有登记时，调度器随实现包启动时抛出 `FrameworkException`（`SCHEDULING_VALIDATION_001`），应用启动失败。

## 主要类型

此库提供的主要类型：

* `IJob`：作业，每次运行在新的作用域里执行
* `JobDefinition`、`JobTriggerDefinition`、`JobSchedule`、`JobRetryPolicy`：作业、触发器、计划与失败重试
* `IJobCalendar`：排除日历，用 `AddJobCalendar` 按名登记，计划以名字引用
* `IJobScheduler`：运行时登记、暂停、恢复、触发与查询运行历史；运行时登记的作业，类型须先由 `AddJob` 或 `AddJobType` 登记
* `SchedulerOptions`：引擎选项，对应 `XiHan:Scheduling`
* `IJobStore`、`ILeaderElection`：写自定义提供程序时实现的契约

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/scheduling-abstractions)

## 相关包

* 内存实现：[XiHan.Framework.Scheduling.InMemory](https://www.nuget.org/packages/XiHan.Framework.Scheduling.InMemory)
* 数据库实现：[XiHan.Framework.Scheduling.Database](https://www.nuget.org/packages/XiHan.Framework.Scheduling.Database)
* Kubernetes 领导选举：[XiHan.Framework.Scheduling.Kubernetes](https://www.nuget.org/packages/XiHan.Framework.Scheduling.Kubernetes)
* 一致性套件：[XiHan.Framework.Scheduling.Conformance](https://www.nuget.org/packages/XiHan.Framework.Scheduling.Conformance)

## 反馈与贡献

`XiHan.Framework.Scheduling.Abstractions` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
