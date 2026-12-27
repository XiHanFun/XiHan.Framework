来源：https://framework.docs.xihanfun.com/workflow/instances

# 实例与用户任务

这一页讲流程跑起来之后的事：怎样启动实例（含信号启动与定时启动），怎样处理待办（认领、释放、转办、加签、减签、退回、撤销、重新提交、催办、会签阈值、截止与提醒），怎样写自定义指派规则，实例在等什么又怎样被唤醒（书签、信号、外部任务），怎样查询与控制实例（挂起、重试、跳转、迁移到新版本、清理）。读完后，我们能给[定义与发布](/workflow/definitions)里的请假审批流做出发起、待办与管理界面。

## 概念

定义只是图纸，业务真正关心的是一次次执行：谁发起了、停在谁手上、超时没有、能不能撤回。这些操作有大量边界——重复提交、并发审批、会签人数不够、审批人离职要转办、流程改版后在跑的实例怎么办。引擎把它们做成带明确错误码的服务：启动有重用策略，待办有认领与会签语义，等待有书签与信号，控制有状态机与批量逐项结果，应用只写业务界面。

| 概念 | 说明 |
| --- | --- |
| 实例状态 `WorkflowInstanceStatus` | `Running`、`Suspended`、`Completed`、`Canceled`、`Faulted`、`Terminated`；故障信息在 `Fault`、`FaultNodeId`、`FaultNodeInstanceId`（`Fault` 存错误码、消息键与参数而不是文案，展示见[故障原因的展示](/workflow/activities#故障原因的展示)），`End` 节点给出的结果在 `Outcome` |
| 书签 `WorkflowBookmark` | 等待中的节点挂起的凭据，种类见下文「等待与恢复」 |
| 用户任务 `UserTask` | 待办视图：`Id`、`InstanceId`、`NodeId`、`AssigneeId`、`ClaimedBy`、`Title`、`InstanceTitle`、`FormKey`、`FormData`、`Priority`、`DueAt`、`CorrelationId`、`StarterId`、`CreatedAt` |
| 外部任务 `ExternalTask` | 交给外部工作者的工作：`Id`、`Topic`、`Payload`、`Variables`、`Attempt`、`LockedUntil` |
| 分区 | 启动、查询、任务、信号、控制与清理都只在调用方的分区（当前租户，或平台）里进行；别的分区的定义、实例与书签按不存在处理（按 ID 查找为无值，操作返回 `WORKFLOW_NOTFOUND_001` / `_002` / `_003`），见[分区](/workflow/definitions#分区) |

> 图：实例的状态（WorkflowInstanceStatus）：故障的实例可以重试或跳转回到运行中，完成、取消与终止是终态

## 快速开始

接着[定义与发布](/workflow/definitions#快速开始)的 `Program.cs`，加一个发起申请的服务和一个待办服务：

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Tasks;

public sealed class LeaveApplications(IWorkflowEngine engine)
{
    public ValueTask<Result<WorkflowInstance>> ApplyAsync(string applicant, int days, IReadOnlyList<string> approvers, string requestNo, CancellationToken cancellationToken)
        => engine.StartAsync(new WorkflowStartRequest
        {
            Name = new WorkflowName("hr.leave"),
            Variables = new JsonObject
            {
                ["applicant"] = applicant,
                ["days"] = days,
                ["approvers"] = string.Join(",", approvers),
            },
            StarterId = applicant,
            CorrelationId = requestNo,
            // 同一申请单号已有未结束的实例时拒绝，防止重复提交
            ReusePolicy = WorkflowReusePolicy.RejectActive,
        }, cancellationToken);
}

public sealed class Inbox(IWorkflowTaskService tasks)
{
    // 第 page 页（从 0 起），最新的在前；Total 用来算页数
    public ValueTask<Result<UserTaskPage>> ListAsync(string userId, int page, CancellationToken cancellationToken)
        => tasks.QueryAsync(new UserTaskQuery { AssigneeId = userId, Sorts = [new(UserTaskSortField.CreatedAt, Descending: true)], Skip = page * 20, Take = 20 }, cancellationToken);

    public ValueTask<Result<WorkflowInstance>> ApproveAsync(string taskId, string userId, string? comment, CancellationToken cancellationToken)
        => tasks.CompleteAsync(new UserTaskCompletion(taskId, userId) { Outcome = UserTaskOutcomes.Approved, Comment = comment }, cancellationToken);
}
```

在 `Program.cs` 里（`builder.Build()` 之前）登记两个作用域服务，再加三个端点：

```csharp
builder.Services.AddScoped<LeaveApplications>();
builder.Services.AddScoped<Inbox>();

// app.UseXiHan() 之后
app.MapPost("/leave", async (LeaveApplications applications, CancellationToken cancellationToken) =>
{
    var started = await applications.ApplyAsync("alice", 5, ["bob"], "LV-0001", cancellationToken);
    // 失败时返回错误码；正式接口把失败的 Result 交给宿主写成 Problem Details
    return started.TryGetValue(out var instance) ? $"{instance.Id} {instance.Status}" : started.Error!.Code;
});
app.MapGet("/inbox/{userId}", async (string userId, Inbox inbox, CancellationToken cancellationToken) =>
{
    var page = (await inbox.ListAsync(userId, 0, cancellationToken)).ValueOrThrow();
    return string.Join('\n', page.Items.Select(static task => $"{task.Id} {task.Title}"));
});
app.MapPost("/tasks/{taskId}/approve", async (string taskId, string userId, Inbox inbox, CancellationToken cancellationToken) =>
{
    var instance = (await inbox.ApproveAsync(taskId, userId, null, cancellationToken)).ValueOrThrow();
    return $"{instance.Status} {instance.Outcome}";
});
```

先发布定义，再走一遍（ID 每次不同）：

```bash
curl -X POST http://localhost:5000/workflows/leave/publish   # hr.leave v1 Published
curl -X POST http://localhost:5000/leave                     # <实例 ID> Running
curl http://localhost:5000/inbox/bob                         # <任务 ID> alice 请假 5 天
curl -X POST "http://localhost:5000/tasks/<任务 ID>/approve?userId=bob"   # Running：5 天 > 3，流到人事会签
curl http://localhost:5000/inbox/hr-1                        # <任务 ID> 人事会签
# hr-1、hr-2 各自批准自己的任务：第一次返回 Running，第二次返回 Completed approved（3 人里 2 人通过即达 60%），hr-3 的任务随之撤下
curl -X POST http://localhost:5000/leave                     # WORKFLOW_CONFLICT_005：同一单号已有未结束的实例
```

## 详细用法

### 启动实例

`WorkflowStartRequest` 的字段：

| 字段 | 说明 |
| --- | --- |
| `Name` + `Version` / `DefinitionId` | 找定义；`Version` 为空取最新已发布版本。定义不存在或不是 `Published` → `WORKFLOW_NOTFOUND_001` |
| `Variables` | 初始变量；声明了的变量缺省时补默认值，缺必填 → `WORKFLOW_VALIDATION_002` |
| `StarterId` | 发起人，`Starter` 指派规则与 `ExcludeStarter` 用它；有孤立的代理项时启动返回 `WORKFLOW_VALIDATION_002`（消息键 `workflow.instance.starter_invalid`，没有参数），排在关联 ID 之后、找定义之前，不写实例 |
| `CorrelationId` | 业务关联 ID，信号按它匹配，重用策略按它查重；有孤立的代理项时启动返回 `WORKFLOW_VALIDATION_002`（消息键 `workflow.instance.correlation_invalid`，没有参数），在找定义、开事务之前返回，`SignalAsync` 的关联 ID 同样 |
| `ReusePolicy` | `AllowDuplicate`（缺省）、`RejectActive`（已有未结束实例 → `WORKFLOW_CONFLICT_005`）、`ReturnActive`（返回已有实例）；没有 `CorrelationId` 时忽略。查重只看同一分区的实例；查重与写入在同一把实例锁里，并发的同键启动只建一个实例；等锁超时是 `WORKFLOW_TIMEOUT_001` |
| `StartAt` | 延迟启动：开始节点以定时书签挂起到该时刻 |
| `DisplayName` | 实例显示名，空取定义的 |

实例 ID 由引擎生成。子流程的父实例、父节点实例与深度只由引擎在启动子实例时设置，不在启动请求里；要幂等启动，用 `CorrelationId` 与 `ReusePolicy`。

返回的是第一个波次结束后的实例：流程一路走到 `End` 时状态已是 `Completed`，停在用户任务上时是 `Running`。定义有实例级超时时，启动时就排好 `InstanceTimeout` 书签，到期按 `TimeoutAction` 让实例故障或终止。

#### 信号启动与定时启动

`Start` 节点的两个属性让定义自己启动：

- `SignalName`：`SignalAsync(name, payload, correlationId)` 在恢复匹配的信号书签之后，为每个 `Start.SignalName` 等于该名字的已发布定义（调用方分区的）启动一个实例，载荷写进变量 `signal`，关联 ID 是信号的关联 ID。
- `Cron`（可带 `TimeZone`）：发布时建一个定义级 `DefinitionTimer` 书签，到期由轮询启动一个实例并推算下一次；停用、归档、删除定义时删除书签。文法与调度相同，见[作业与计划](/scheduling/jobs)；只复用 cron 文法，到期由工作流自己的轮询器推进，不占用调度器的作业。

```csharp
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Definitions;

var onOrder = WorkflowDefinitionBuilder.Create(new WorkflowName("orders.fulfil"))
    .AddNode("start", new ActivityType(ActivityTypes.Start), configure: node => node.WithProperty(StartActivity.SignalNameProperty, "order.created"))
    .AddExternalTask("ship", "warehouse.ship")
    .AddEnd()
    .AddTransition("start", "ship").AddTransition("ship", "end")
    .Build();

var nightly = WorkflowDefinitionBuilder.Create(new WorkflowName("finance.reconcile"))
    .AddNode("start", new ActivityType(ActivityTypes.Start), configure: node => node
        .WithProperty(StartActivity.CronProperty, "0 0 2 * * *")
        .WithProperty(StartActivity.TimeZoneProperty, "Asia/Shanghai"))
    .AddNode("log", new ActivityType(ActivityTypes.Log), configure: node => node.WithProperty(LogActivity.MessageProperty, "reconcile started"))
    .AddEnd()
    .AddTransition("start", "log").AddTransition("log", "end")
    .Build();
```

### 处理用户任务

> 图：用户任务节点：解析指派人，为每人建一个任务书签；任务服务的操作改变谁在处理，完成策略决定节点何时以哪个结果流出

`UserTask` 节点挂起时为每个指派人建一个用户任务书签，任务 ID 就是书签 ID。指派来源有三个，合并后去重保序：

| 属性 | 说明 |
| --- | --- |
| `Assignees` | 指派人列表 |
| `AssigneesExpression` | 求值为列表或逗号分隔字符串的表达式 |
| `AssigneeRules` | 规则列表 `[{ "type": ..., "values": [...] }]`；内置类型 `User`（原样）、`Starter`（发起人）、`Expression`（表达式求值） |

其余属性：

| 属性 | 缺省 | 说明 |
| --- | --- | --- |
| `CompletionPolicy` | `Any` | `Any` 任一人通过即通过；`All` 会签；`Sequential` 依次逐个审批 |
| `ApprovalThreshold` | 全部 | `All` 下的通过阈值：人数（如 `2`）或百分比（如 `"60%"`，按指派人数向上取整，3 人即 2 人）；剩余人数不可能达到时以 `rejected` 完成 |
| `ExcludeStarter` | `false` | 从指派人里去掉发起人 |
| `EmptyAssigneeStrategy` | `Fault` | 没有指派人时：`Fault` 节点故障，`AutoApprove`、`AutoReject`，`Fallback` 改用 `FallbackAssigneeRules` |
| `Title`、`FormKey` | 节点显示名、空 | 模板，写进任务视图 |
| `FormData`、`Priority` | 空 | 表单数据、优先级 |
| `DueAfterSeconds` / `DueAt` | 空 | 截止时长或截止时刻，`DueAt` 优先；只写进任务视图，不自动完成任务。`DueAt` 是合表达式时间文法的字符串（`2026-01-02`、`2026-01-02T12:30`、`2026-01-02 12:30:00+08:00`）时就是那个时刻，否则当表达式求值，结果不合文法是 `workflow.activity.property_not_datetime`；读出的时刻换算成 UTC，任务视图的 `DueAt` 是 UTC，不保留属性里写的偏移 |
| `ReminderAfterSeconds` | 空 | 每隔该时长发布一次 `workflow.task.reminder`，直到任务结束 |
| `CcUserIds` / `CcRules` | 空 | 抄送人，写进任务事件 |
| `AllowedOutcomes` | `approved`、`rejected` | 允许的完成结果 |

节点的 `Timeout` 另插一个超时书签，到期以 `outcome = "timeout"` 完成节点。`Sequential` 一次只有当前指派人的一个任务。`All` 下每个人完成时合并其变量并保留其余人的任务，通过人数达到阈值才以 `approved` 完成节点、撤下其余人的任务；`rejected` 只记入拒绝名单，剩余人数已不可能达到阈值时才以 `rejected` 完成。`approved`、`rejected` 之外的自定义结果，以及 `Any`、`Sequential` 下的非 `approved` 结果，立即以该结果完成节点。

`IWorkflowTaskService` 的操作，入参都是记录（`UserTaskCompletion`、`UserTaskTransfer`、`UserTaskAddition`、`UserTaskClaim`、`UserTaskRelease`、`UserTaskReturn`、`UserTaskUrge`），批量方法接集合、单条写法是重载：

| 方法 | 作用 | 主要错误 |
| --- | --- | --- |
| `QueryAsync(UserTaskQuery)` | 读待办的唯一入口：某人的待办给 `AssigneeId`，某实例的给 `InstanceId`，两者必填其一，可按定义名、节点、创建时间与关键字 `Keyword` 过滤，按排序项 `Sorts`（`UserTaskSort`，字段只有创建时间 `CreatedAt`，缺省升序，项数上限 `MaxSorts`；与定义、实例查询同一写法）分页；返回 `UserTaskPage`（`Items` 这一页、`Total` 总数） | `WORKFLOW_VALIDATION_002`（缺条件；`Skip` 为负或 `Take` 不在 1 到 1000） |
| `CompleteAsync(completions)` | 完成任务，可带结果、意见与变量 | `WORKFLOW_DENIED_001`（不是指派人）、`WORKFLOW_VALIDATION_002`（结果不允许）、`WORKFLOW_NOTFOUND_003` |
| `TransferAsync(transfers)` | 转办给另一个人 | `WORKFLOW_CONFLICT_004`（目标已是指派人） |
| `AddAssigneesAsync(additions)` | 加签：`Any` / `All` 立即加任务，`Sequential` 排到队尾 | `WORKFLOW_CONFLICT_004` |
| `ClaimAsync(claims)` / `ReleaseAsync(releases)` | `Any` 策略下认领（撤下其他人的任务）与释放 | `WORKFLOW_CONFLICT_004`（已被认领）、`WORKFLOW_VALIDATION_002`（不是 `Any`） |
| `ReturnAsync(returns)` | 退回：目标缺省为本节点之前最近完成的用户任务节点，没有则退回 `Start` 之后的首个节点；以跳转实现。`ToStarter` 退回发起人，见下文「退回发起人与重新提交」 | `WORKFLOW_VALIDATION_002`（目标不存在、`ToStarter` 与 `TargetNodeId` 同时给、实例没有发起人） |
| `UrgeAsync(urges)` | 催办：发布 `workflow.task.urged`，不改状态 | — |
| `RemoveAssigneesAsync(removals)` | 减签：`Any` / `All` 删掉被减的人的任务，`Sequential` 只能减还没轮到的人；`All` 按剩下的人数重算阈值；每减一人发布 `workflow.task.removed` | `WORKFLOW_DENIED_001`（操作者不是这个任务的指派人）、`WORKFLOW_VALIDATION_002`（被减的人不是指派人、是自己、已经办理过或已经轮到，减完没有人，或减后立即得出结论） |
| `RevokeAsync(revocations)` | 撤销本人在一个节点实例上的一票，见下文「撤销」；发布 `workflow.task.revoked` | `WORKFLOW_NOTFOUND_003`（没有可撤销的一票）、`WORKFLOW_CONFLICT_006`（下一步已经有人办理，或撤销后结论不变）、`WORKFLOW_CONFLICT_001`（实例不在运行中） |
| `ResubmitAsync(resubmissions)` | 发起人重新提交退回给自己的任务，可带变量与意见 | `WORKFLOW_DENIED_001`、`WORKFLOW_VALIDATION_002`（不是重新提交任务） |

在快速开始的 `Inbox` 上补搜索、转办、退回、认领、释放、催办、加签与减签、撤销、退回发起人和重新提交：

```csharp
// 待办搜索框：任务标题、流程标题、定义名或单据号（关联 ID）包含关键字即命中
public ValueTask<Result<UserTaskPage>> SearchAsync(string userId, string keyword, int page, CancellationToken cancellationToken)
    => tasks.QueryAsync(new UserTaskQuery { AssigneeId = userId, Keyword = keyword, Sorts = [new(UserTaskSortField.CreatedAt, Descending: true)], Skip = page * 20, Take = 20 }, cancellationToken);

public ValueTask<Result> HandOverAsync(string taskId, string userId, string colleague, CancellationToken cancellationToken)
    => tasks.TransferAsync(new UserTaskTransfer(taskId, userId) { TargetAssigneeId = colleague, Comment = "出差，转同事处理" }, cancellationToken);

public ValueTask<Result<WorkflowInstance>> SendBackAsync(string taskId, string userId, CancellationToken cancellationToken)
    => tasks.ReturnAsync(new UserTaskReturn(taskId, userId) { Comment = "材料不全" }, cancellationToken);

public ValueTask<Result> ClaimAsync(string taskId, string userId, CancellationToken cancellationToken)
    => tasks.ClaimAsync(new UserTaskClaim(taskId, userId), cancellationToken);

public ValueTask<Result> ReleaseAsync(string taskId, string userId, CancellationToken cancellationToken)
    => tasks.ReleaseAsync(new UserTaskRelease(taskId, userId), cancellationToken);

public ValueTask<Result> UrgeAsync(string taskId, string userId, CancellationToken cancellationToken)
    => tasks.UrgeAsync(new UserTaskUrge(taskId, userId) { Comment = "请尽快处理" }, cancellationToken);

public ValueTask<Result> CountersignAsync(string taskId, string userId, string colleague, CancellationToken cancellationToken)
    => tasks.AddAssigneesAsync(new UserTaskAddition(taskId, userId) { AssigneeIds = [colleague] }, cancellationToken);

public ValueTask<Result> DropSignerAsync(string taskId, string userId, string colleague, CancellationToken cancellationToken)
    => tasks.RemoveAssigneesAsync(new UserTaskRemoval(taskId, userId) { AssigneeIds = [colleague] }, cancellationToken);

// nodeInstanceId 取自审批记录（UserTask.NodeInstanceId 或 NodeInstancesAsync）
public ValueTask<Result<WorkflowInstance>> TakeBackAsync(string nodeInstanceId, string userId, CancellationToken cancellationToken)
    => tasks.RevokeAsync(new UserTaskRevocation(nodeInstanceId, userId) { Comment = "点错了" }, cancellationToken);

public ValueTask<Result<WorkflowInstance>> SendBackToStarterAsync(string taskId, string userId, CancellationToken cancellationToken)
    => tasks.ReturnAsync(new UserTaskReturn(taskId, userId) { ToStarter = true, Comment = "发票缺页" }, cancellationToken);

public ValueTask<Result<WorkflowInstance>> ResubmitAsync(string taskId, string userId, JsonObject changes, CancellationToken cancellationToken)
    => tasks.ResubmitAsync(new UserTaskResubmission(taskId, userId) { Variables = changes, Comment = "已补发票" }, cancellationToken);
```

#### 退回发起人与重新提交

`ToStarter` 把实例退回发起人：未结束的节点（含并行分支上的）作废、任务撤下，开始节点上挂起一个节点实例，给发起人一个任务（视图 `Resubmit = true`），发布 `workflow.instance.jumped` 与 `workflow.task.created`。实例仍是 `Running`，审批轨迹连续，实例级超时照旧计时。

这个任务只能 `ResubmitAsync`：完成、转办、加签、减签、认领、释放、退回都返回 `WORKFLOW_VALIDATION_002`，对普通任务调用 `ResubmitAsync` 也一样。重新提交合并变量（上限与改变量相同）、历史记 `resubmitted`，从开始节点的出边重新执行，发布 `workflow.task.completed`（`Outcome = resubmitted`）。

#### 撤销

`RevokeAsync` 只收回操作者自己的一票，别人的票保留：

- 节点还在等待（`All` 会签途中）：从 `approved` / `rejected` 去掉这一票，操作者重新拿到任务，别人的任务不动。
- 节点已经完成：只有投出决定性一票的人能撤销，而且节点之后只到达了还没有人办理的用户任务（中间只隔判断节点、没有汇合在等待）。这些任务作废、各发布 `workflow.task.removed`，节点在同一个节点实例上重新挂起：`All` 给操作者和还没办理的人发任务，`Any` 给操作者（认领过的）或全部指派人，`Sequential` 轮回到操作者。下一步已经有人办理，或撤销后按阈值结论不变，返回 `WORKFLOW_CONFLICT_006`。
- `Sequential` 节点等待中：只能收回最后一个通过的人的票，正轮到的人的任务作废。

撤销后节点重新计时：节点 `Timeout` 与提醒书签重新挂上。

任务标题是节点 `Title` 模板渲染的结果（缺省节点名），实例标题是启动时给的显示名、没给取定义的显示名、再没有取定义名。查询只返回实例处于运行中的任务：

- 实例挂起时它的任务退出查询结果（书签仍在，`BookmarksAsync(instanceId)` 看得到），恢复后回来。
- 实例故障时全部书签被删除（实例级超时书签也一并删掉）。`RetryAsync` 只从故障节点重新执行，并行分支上别的节点的待办不会回来；要整段重走用 `JumpAsync` 跳到合适的节点。
- 实例被取消、终止或跳转时，未结束节点的任务一并消失。

过滤、排序与分页都由存储执行，`Total` 是同条件的总数；`Take` 缺省 100、最大 1000（`UserTaskQuery.MaxTake`），越界是上表的 `WORKFLOW_VALIDATION_002`（HTTP 400）。关键字规则见[关键字](/workflow/definitions#关键字)。节点实例的 `State` 记录 `assignees`、`approved`、`rejected`、`claimedBy` 与 `history`（每条含 `actorId`、`outcome`、`comment`、`at`），审批记录从这里读；`outcome` 除了办理结果还有 `returned`（退回）、`revoked`（撤销）、`resubmitted`（重新提交）与 `timeout`（节点超时）。

#### 自定义指派规则

组织架构、角色这类规则由应用实现 `IAssigneeProvider` 并按类型登记，同类型重复登记是编程错误：

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Assignees;

public interface IOrgChart
{
    ValueTask<Result<IReadOnlyList<string>>> ManagersOfAsync(IReadOnlyList<string> departments, CancellationToken cancellationToken);
}

public sealed class DepartmentManagerProvider(IOrgChart org) : IAssigneeProvider
{
    public string RuleType => "DepartmentManager";

    public Result Validate(AssigneeRule rule) => Result.Success();

    // 失败原样返回：不能用空列表掩盖组织数据不可用
    public ValueTask<Result<IReadOnlyList<string>>> ResolveAsync(AssigneeResolution resolution, CancellationToken cancellationToken)
        => org.ManagersOfAsync(resolution.Rule.Values, cancellationToken);
}
```

`builder.Services.AddAssigneeProvider<DepartmentManagerProvider>()` 登记后，节点里写 `WithAssigneeRule("DepartmentManager", "finance")`。发布时调用它的 `Validate` 核对规则；规则类型未登记时校验与执行都返回 `WORKFLOW_NOTFOUND_004`；`ResolveAsync` 返回失败时节点故障。

### 等待与恢复

书签的种类（`BookmarkKinds`）：

| 种类 | 由谁建 | 怎样恢复 |
| --- | --- | --- |
| `UserTask` | 用户任务 | `IWorkflowTaskService.CompleteAsync` |
| `Timer` | `Delay`、延迟启动 | 到期由轮询恢复 |
| `Signal` | `WaitSignal`、`EventGateway` | `SignalAsync` |
| `SubWorkflow` | `SubWorkflow`、`ForEach` | 子实例结束时回调父实例 |
| `Retry` | 节点重试 | 到期由轮询恢复 |
| `NodeTimeout` | 节点 `Timeout` | 到期由轮询恢复 |
| `External` | `ExternalTask` | 外部工作者完成；锁到期由轮询解锁 |
| `Reminder` | 用户任务提醒 | 引擎直接处理 |
| `InstanceTimeout` | 定义 `Timeout` | 引擎直接处理 |
| `DefinitionTimer` | `Start.Cron` | 引擎直接处理，`InstanceId` 是定义 ID |
| `ChildCallback` | 子实例结束时等不到父实例的锁 | 引擎直接处理，下一次轮询送达，见[子流程](/workflow/activities#子流程) |

`ResumeAsync(bookmarkId, inputs, expectedKey)` 消费一个书签并恢复节点；实例不在运行中，或 `expectedKey` 与书签的 `Key` 不同时返回 `WORKFLOW_CONFLICT_003`，轮询器遇到这类书签把到期时间后推 `NotResumableBackoff`（缺省 5 分钟）。用户任务与外部任务的书签只能经任务服务与外部任务服务消费（它们校验指派人与持锁的工作者、发布完成事件），`ResumeAsync` 对这两种也返回 `WORKFLOW_CONFLICT_003`。`ResumeAsync` 不校验调用者身份，`inputs` 原样交给活动，是给受信代码的入口，不要把它直接做成面向最终用户的接口。

`SignalAsync(name, payload, correlationId)` 消费当前分区里匹配的全部信号书签（书签的 `CorrelationId` 为空时接受任意关联），再按信号启动规则启动实例，返回消费数加启动数：

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Workflow.Abstractions.Engine;

public sealed class PaymentCallbacks(IWorkflowEngine engine)
{
    // 支付网关回调：唤醒在等 payment.received 信号的、关联 ID 为该订单号的实例
    public async ValueTask<int> PaidAsync(string orderNo, decimal amount, CancellationToken cancellationToken)
        => (await engine.SignalAsync("payment.received", new JsonObject { ["amount"] = amount }, orderNo, cancellationToken)).ValueOrThrow();
}
```

#### 外部任务

`ExternalTask` 活动把一段工作交给外部工作者（另一个进程、另一种语言写的服务）：工作者按主题拉取并加锁，做完回报完成或失败，引擎不主动推送。

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Workflow.Abstractions.ExternalTasks;

public sealed class ShippingWorker(IWorkflowExternalTaskService external)
{
    public async ValueTask RunOnceAsync(CancellationToken cancellationToken)
    {
        // 领取并加锁 5 分钟：锁内只有本工作者能完成或失败它
        var fetched = (await external.FetchAsync("warehouse.ship", "worker-1", TimeSpan.FromMinutes(5), 10, cancellationToken)).ValueOrThrow();
        foreach (var task in fetched)
        {
            var order = task.Payload?["order"]?.GetValue<string>();
            if (order is { Length: > 0 })
            {
                await external.CompleteAsync(new ExternalTaskCompletion(task.Id, "worker-1") { Outputs = new JsonObject { ["shipped"] = true } }, cancellationToken);
            }
            else
            {
                // 带 RetryAfter：解锁并推迟，任务的 Attempt 加一；不带则节点以该错误故障，按节点重试策略处理
                await external.FailAsync(new ExternalTaskFailure(task.Id, "worker-1") { Error = "order missing", RetryAfter = TimeSpan.FromMinutes(1) }, cancellationToken);
            }
        }
    }
}
```

领取只返回当前分区里该主题未锁定（或锁已过期）且已到可领取时刻的任务，按创建时间最多 `maxTasks` 条。`maxTasks` 取 1 到 `IWorkflowExternalTaskService.MaxTasksPerFetch`（100），越界返回 `WORKFLOW_VALIDATION_002`；条数与分区、可领取时刻一起下推到存储查询。候选在实例锁内重读确认，被别的工作者抢先或实例已不在运行中的跳过，所以一次领到的可能少于 `maxTasks`，空手而归不代表主题下没有任务。`ExtendLockAsync(ExternalTaskLockExtension)` 延长锁。没有持有未过期的锁时完成、失败、延长都返回 `WORKFLOW_DENIED_002`。锁到期的任务由轮询自动解锁，别的工作者可以重新领取。

### 查询实例

实例与节点实例的查询用引擎的 `FindInstanceAsync`、`ListInstancesAsync`、`CountInstancesAsync`、`NodeInstancesAsync`、`BookmarksAsync`。

```csharp
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;

public sealed class LeaveReports(IWorkflowEngine engine)
{
    public async ValueTask<(IReadOnlyList<WorkflowInstance> Items, long Total)> PendingAsync(int page, CancellationToken cancellationToken)
    {
        // 分区取自当前调用，查询里没有租户条件
        var query = new WorkflowInstanceQuery
        {
            DefinitionName = new WorkflowName("hr.leave"),
            Statuses = [WorkflowInstanceStatus.Running, WorkflowInstanceStatus.Suspended],
            Skip = page * 20,
            Take = 20,
        };
        var items = (await engine.ListInstancesAsync(query, cancellationToken)).ValueOrThrow();
        var total = (await engine.CountInstancesAsync(query, cancellationToken)).ValueOrThrow();
        return (items, total);
    }

    // 节点实例按开始时间升序，就是流程走过的轨迹
    public async ValueTask<IReadOnlyList<WorkflowNodeInstance>> TrailAsync(string instanceId, CancellationToken cancellationToken)
        => (await engine.NodeInstancesAsync(instanceId, cancellationToken)).ValueOrThrow();

    // 实例在等什么：用户任务、定时、信号、子流程、超时……（实例详情的「待恢复」）
    public async ValueTask<IReadOnlyList<WorkflowBookmarkSummary>> WaitingAsync(string instanceId, CancellationToken cancellationToken)
        => (await engine.BookmarksAsync(instanceId, cancellationToken)).ValueOrThrow();
}
```

`WorkflowInstanceQuery` 按状态（`Status` 或 `Statuses`）、定义名、关联 ID 集合、父实例、只取顶层、发起人、关键字、创建时间范围（`CreatedFrom` / `CreatedTo`）、结束时间上界（`EndedBefore`）过滤，同时给出的取交集，按排序项 `Sorts` 排序（可多个，缺省创建时间降序，字段与规则见[列表排序](/workflow/definitions#列表排序)）；过滤、排序、分页与计数都由存储执行。`Skip` 缺省 0，`Take` 缺省 100、最大 1000（`WorkflowInstanceQuery.MaxTake`）。分页越界不在构造时抛出，`ListInstancesAsync` 返回 `WORKFLOW_VALIDATION_002`（HTTP 400），不进存储；`CountInstancesAsync` 不看分页。

| 条件 | 说明 |
| --- | --- |
| `CorrelationIds` | 一组关联 ID，实例的关联 ID 是其中之一即匹配；重复的只算一个。`null` 不过滤，**空集合不匹配任何实例**（列表为空、计数为 0，不进存储）。最多 1000 个（`WorkflowInstanceQuery.MaxCorrelationIds`），不能有空白或含孤立代理项的 ID，否则列表与计数都返回 `WORKFLOW_VALIDATION_002`（消息键 `workflow.instance.query_correlations_invalid`） |
| `StarterId` | 发起人；有孤立的代理项时列表与计数都返回 `WORKFLOW_VALIDATION_002`（消息键 `workflow.instance.starter_invalid`），不进存储 |
| `TopLevelOnly` | 只取顶层实例（`ParentInstanceId` 为空）。子流程继承父实例的发起人与关联 ID，「我发起的」与按单据查进度都要加它 |
| `Keyword` | 匹配实例标题或关联 ID，规则见[关键字](/workflow/definitions#关键字) |

```csharp
// 审批中心「我发起的」：只取顶层，带标题搜索
var mine = new WorkflowInstanceQuery { StarterId = userId, TopLevelOnly = true, Keyword = keyword, Skip = page * 20, Take = 20 };
// 实例列表点「结束时间」列升序
var finished = new WorkflowInstanceQuery { Sorts = [new(WorkflowInstanceSortField.EndedAt)], Skip = page * 20, Take = 20 };
// 状态升序（生命周期），同状态的定义名升序，再同的创建时间降序
var grouped = new WorkflowInstanceQuery
{
    Sorts =
    [
        new(WorkflowInstanceSortField.Status),
        new(WorkflowInstanceSortField.DefinitionName),
        new(WorkflowInstanceSortField.CreatedAt, Descending: true),
    ],
    Skip = page * 20,
    Take = 20,
};

// 一页单据的审批进度：一次查询，按关联 ID 分组
var progress = (await engine.ListInstancesAsync(new WorkflowInstanceQuery
{
    DefinitionName = new WorkflowName("permission-request"),
    CorrelationIds = requests.Select(static r => r.ToString()).ToList(),
    TopLevelOnly = true,
    Take = WorkflowInstanceQuery.MaxTake,
}, cancellationToken)).ValueOrThrow().ToLookup(static instance => instance.CorrelationId);
```

### 控制实例

| 方法 | 允许的状态 | 作用 |
| --- | --- | --- |
| `SuspendAsync(ids, reason)` | `Running` | 挂起，到期书签暂不推进；期间子流程结束的回调先记下 |
| `ResumeInstancesAsync(ids)` | `Suspended` | 恢复；补送挂起期间记下的子流程回调，到期书签由轮询接续 |
| `CancelAsync(ids, reason)` | `Running`、`Suspended`、`Faulted` | 取消：清掉未结束节点与全部书签，`EnableCompensation` 时补偿，级联到未结束的子流程 |
| `TerminateAsync(ids, reason)` | `Running`、`Suspended`、`Faulted` | 终止：同取消，但不补偿 |
| `RetryAsync(ids)` | `Faulted` 且有故障节点 | 清故障，从故障节点再执行一次（`Attempt + 1`） |
| `SetVariablesAsync(updates)` | `Running`、`Suspended` | `new WorkflowVariableUpdate(instanceId) { Variables = …, Remove = … }`：合并变量、删除指定键 |
| `JumpAsync(jumps)` | `Running`、`Suspended`、`Faulted` | `new WorkflowJump(instanceId, targetNodeId) { Reason = …, Variables = …, ActorId = … }`：取消全部未结束节点与书签（实例级超时保留），从目标节点重新执行；挂起的实例跳转后仍挂起 |
| `MigrateAsync(migrations)` | `Running`、`Suspended` | `WorkflowMigration(instanceId, targetDefinitionId)`：迁到同名的另一个已发布版本；未结束节点在目标版本里必须存在且活动类型相同 |
| `PurgeAsync(request)` | 已结束 | `WorkflowPurgeRequest`：删除早于 `EndedBefore` 结束的实例及其节点实例与书签，可按 `Statuses` 与 `DefinitionName` 过滤，一次最多 `Limit` 条（1～1000，缺省 1000；越界返回 `WORKFLOW_VALIDATION_002`，不开事务） |

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;

public sealed class InstanceAdmin(IWorkflowEngine engine)
{
    public async ValueTask ControlAsync(string instanceId, string adminId, string newVersionId, CancellationToken cancellationToken)
    {
        // 改一个变量并删掉一个过期的键
        await engine.SetVariablesAsync(new WorkflowVariableUpdate(instanceId) { Variables = new JsonObject { ["days"] = 2 }, Remove = ["draft"] }, cancellationToken);
        // 管理员把卡住的实例跳回主管审批
        await engine.JumpAsync(new WorkflowJump(instanceId, "manager") { Reason = "重新审批", ActorId = adminId }, cancellationToken);
        // 迁到新发布的版本
        await engine.MigrateAsync(new WorkflowMigration(instanceId, newVersionId), cancellationToken);
    }

    // 批量迁移：逐项结果与入参同序，不兼容的项返回 WORKFLOW_VALIDATION_002，其余照常迁移
    public ValueTask<IReadOnlyList<Result<WorkflowInstance>>> MigrateAllAsync(IReadOnlyList<string> instanceIds, string targetDefinitionId, CancellationToken cancellationToken)
        => engine.MigrateAsync(instanceIds.Select(id => new WorkflowMigration(id, targetDefinitionId)).ToList(), cancellationToken);

    // 清理 90 天前结束的实例，一次最多 1000 条
    public ValueTask<Result<int>> PurgeAsync(CancellationToken cancellationToken)
        => engine.PurgeAsync(new WorkflowPurgeRequest { EndedBefore = DateTimeOffset.UtcNow.AddDays(-90), Limit = 1000 }, cancellationToken);
}
```

批量方法（这里的控制、任务与外部任务服务的操作）返回与入参等长、同序的逐项结果，空集合直接返回空结果、不开事务。自己开调用时整批一个事务：某一项失败不回滚其余项，失败的项没有写入；提交失败时每一项都报告提交的错误；在调用方的工作单元里时并入调用方的事务。取消在任何时刻都整批回滚并抛出 `OperationCanceledException`，不留下半批。

状态不允许时返回 `WORKFLOW_CONFLICT_001`；已经结束的实例上取消与终止幂等返回。跳转目标不存在、迁移目标不兼容返回 `WORKFLOW_VALIDATION_002`；死汇合、波次上限这类引擎级故障没有故障节点，不能重试。控制操作的单条写法在 `WorkflowEngineExtensions` 里。`XiHan:Workflow:RetentionDays` 大于 0 时，轮询器每 `HousekeepingIntervalSeconds` 逐个分区自动清理一次。

## 进阶与大型项目

- **幂等发起**：前端重复提交、消息重投都会再调一次启动。业务单号作 `CorrelationId`，配 `RejectActive`（拒绝）或 `ReturnActive`（返回已有实例）；查重与写入在同一把实例锁里，并发也只建一个。
- **把发起放进业务事务**：用数据库实现时，「写申请单 + 启动流程」放在同一个操作里，业务失败时实例一起回滚；结果回写业务表放在 `IWorkflowOutcomeHandler` 里，与实例结束同一事务，见[写自己的活动](/workflow/activities#写自己的活动)。
- **轮询放在后台节点**：分角色部署时只有 `worker` 角色的节点轮询到期书签（定时、超时、重试、提醒），接口节点只处理请求；任何节点都能推进任何实例，实例锁保证同一时刻只有一个执行者。
- **长流程**：几天到几个月的流程给定义配实例级超时（`WithTimeout`，到期故障或终止），给用户任务配 `Timeout`、`ReminderAfterSeconds`，避免永远挂着；批量子单用 `ForEach`，项数受 `MaxForEachItems` 约束，单个实例的变量受 `MaxVariablesBytes` 约束，大数据放业务表、变量里只放 ID。
- **待办通知**：订阅 `workflow.task.created` / `reminder` / `urged` 发站内信、短信或邮件，不要轮询待办表；事件要与业务一致时装配发件箱，见[事件](/workflow/activities#事件)。
- **数据清理**：已结束的实例与节点实例会一直累积。配 `XiHan:Workflow:RetentionDays` 自动清理，或在后台作业里定期 `PurgeAsync`；需要长期保留审批记录的，在结果处理器或订阅 `workflow.instance.completed` 时把需要的字段归档到业务表。
- **监控**：订阅 `workflow.instance.faulted` 与 `workflow.node.faulted`（`WillRetry` 为假的）告警；管理端用 `ListInstancesAsync` 按 `Faulted` 状态列出故障实例，处理后 `RetryAsync` 或 `JumpAsync`。

## 扩展与二次开发

- **指派规则**：实现 `IAssigneeProvider`（见上文），对接组织架构、角色、上级链；返回失败让节点故障，不要用空列表掩盖数据不可用。
- **外部工作者**：任何语言写的服务都能当外部工作者。把 `FetchAsync`、`CompleteAsync`、`FailAsync`、`ExtendLockAsync` 包成应用自己的[操作](/web/operations)暴露给它们，鉴权与限流照常走管道。
- **事件**：订阅 `workflow.*` 主题接通知、审计与报表，主题全表见[事件](/workflow/activities#事件)。
- **自定义活动**：等待外部系统回调的节点实现 `IResumableActivity`，用自己的书签键恢复，见[活动与扩展](/workflow/activities#写自己的活动)。

## 常见问题

### 审批人离职了，流程卡住怎么办

管理员用 `TransferAsync` 转办给别人，或 `AddAssigneesAsync` 加签；没人能操作时用 `JumpAsync` 跳到别的节点。这些操作都记在节点实例的 `history` 里。要从源头避免，指派规则写成按部门或角色解析的 `IAssigneeProvider`，不写死人。

### 待办列表里少了任务

查询只返回运行中实例的任务。实例挂起时任务暂时退出列表，恢复后回来；实例故障时全部书签被删除，`RetryAsync` 只重建故障节点的任务。用 `BookmarksAsync(instanceId)` 看实例此刻在等什么。

### 流程发了新版本，在跑的实例还是旧流程

实例启动时就固定在当时的版本上。要让它们走新流程，用 `MigrateAsync` 迁到新版本；未结束节点在新版本里必须存在且活动类型相同，否则那一项返回 `WORKFLOW_VALIDATION_002`，其余照常迁移。

### 同一单号点两次提交，建了两个实例

启动请求没带 `CorrelationId` 或用了缺省的 `AllowDuplicate`。带上业务单号并设 `ReusePolicy = WorkflowReusePolicy.RejectActive`，第二次返回 `WORKFLOW_CONFLICT_005`。

### 定时、超时一直不触发

到期书签靠轮询推进。确认装配了工作流 Provider、应用已进入服务状态；分角色部署时确认有节点承担 `worker` 角色。数据库实现只在持有 `workflow.poller` 租约的节点上轮询，查健康项 `workflow.database.poller`。

## 延伸阅读

- 上一步：[定义与发布](/workflow/definitions)；下一步：[活动与扩展](/workflow/activities)——内置活动、表达式、故障与补偿、自定义活动、事件、存储与配置
- [Workflow.Abstractions](/packages/workflow-abstractions)：引擎、任务服务、外部任务与查询类型
- [Workflow.InMemory](/packages/workflow-inmemory)、[Workflow.Database](/packages/workflow-database)：两种实现的轮询、锁与容量
- [发布与订阅](/messaging/pubsub)（订阅 `workflow.task.*` 做待办通知）、[租户解析与隔离](/multi-tenancy/resolution)
- [流程设计器](https://flow.docs.xihanfun.com)
- [工作流](https://zh.wikipedia.org/wiki/%E5%B7%A5%E4%BD%9C%E6%B5%81)
