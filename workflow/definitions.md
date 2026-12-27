来源：https://framework.docs.xihanfun.com/workflow/definitions

# 定义与发布

这一页讲工作流的前半段：流程定义是什么模型，怎样用构造器或 JSON 写出一份定义，怎样校验、发布、管理版本与列出定义。读完后，我们能把一个请假审批流定义出来、发布到目录，供[实例与用户任务](/workflow/instances)启动与处理待办。前置知识是[特性与清单](/startup/features)与[结果与错误处理](/web/errors)。

## 概念

审批、订单履约、对账这类业务要跨越几小时到几天：中间要等人审批、等外部系统回调、等定时到点。把「走到哪一步、在等什么」写成业务表里的几个状态字段，分支一多就失控，服务重启后还要自己想办法接着跑。工作流把这件事抽出来：定义是一张有向图，实例是定义的一次执行，所有状态落在存储里；需要等待的节点以书签挂起，到点或被唤醒时从存储恢复。

> 图：定义是按名字加版本管理的有向图；实例是定义某个版本的一次执行，走过的节点留下节点实例，等待中的节点挂着书签

| 元素 | 类型 | 说明 |
| --- | --- | --- |
| 定义 | `WorkflowDefinition` | 一张有向图，按名字加版本管理，状态是 `Draft`、`Published`、`Disabled` 或 `Archived` |
| 节点 | `WorkflowNode` | 执行某种活动（`ActivityType`） |
| 转移 | `WorkflowTransition` | 连接节点，可带条件表达式 |
| 变量 | `WorkflowVariableDefinition` | 声明实例的输入 |
| 实例 | `WorkflowInstance` | 定义的一次执行，状态全部落在存储里 |
| 节点实例 | `WorkflowNodeInstance` | 每执行一个节点留一条 |
| 书签 | `WorkflowBookmark` | 等待中的节点（人工审批、定时、信号、子流程、外部任务、重试、超时）挂起的凭据，被消费时恢复执行 |

值模型是 JSON（规范 RFC-0021《工作流：持久化执行》）：变量、节点属性、输入、输出、节点状态与书签载荷都是 `JsonObject`，存储以 JSON 文本持久化，序列化走源生成，Native AOT 下可用。时间一律是 UTC 的 `DateTimeOffset`。

引擎在实例锁内按「波次」推进：从队列逐个执行节点，直到队列空或实例离开运行状态，然后一次写回实例、节点实例与书签。活动在引擎这次操作所在的调用里执行（同一作用域、同一事务），看到的主体、租户与追踪都是这次调用的。

应用直接使用的四个服务都是作用域服务：

| 服务 | 用途 |
| --- | --- |
| `IWorkflowDefinitionCatalog` | 定义的生命周期：草稿、发布、新版本、停用、归档、删除、列表 |
| `IWorkflowEngine` | 启动、恢复书签、信号，以及挂起、恢复、取消、终止、重试、改变量、跳转、迁移、清理与查询实例 |
| `IWorkflowTaskService` | 用户任务：待办查询、完成、转办、加签与减签、认领与释放、退回、撤销、重新提交、催办 |
| `IWorkflowExternalTaskService` | 外部任务：外部工作者按主题领取、完成、失败、延长锁 |

发布之前想看流程会怎么走，另有只读的 `IWorkflowSimulator`，见[推演](#推演)。

### 写定义的三种方式

| 方式 | 适合 | 不足 |
| --- | --- | --- |
| 构造器 `WorkflowDefinitionBuilder` | 写死在代码里的流程：编译期发现属性名写错，能单元测试 | 改流程要发版 |
| JSON（`WorkflowJson`） | 存库、导入导出、运营改流程 | 属性名写错到发布校验时才发现 |
| [流程设计器](https://flow.docs.xihanfun.com) | 让业务人员可视化编辑；它的 XiHan 工作流节点预设与这里的活动类型一一对应，产出的就是上面的 JSON | 需要前端集成 |

三种方式得到的是同一个 `WorkflowDefinition`。选择建议：框架或产品自带的固定流程用构造器；要让租户或运营改的流程存 JSON、用设计器编辑，发布前用 `WorkflowDefinitionValidator.Diagnose` 逐条提示问题。

### 选哪个实现

[Workflow.InMemory](/packages/workflow-inmemory)（`Profiles.Full` 已包含）适合单实例、开发与测试，重启后定义与实例都丢失；[Workflow.Database](/packages/workflow-database) 把状态放在应用的关系库里，随业务事务提交，适合多实例与需要持久化的部署。两者语义一致，业务代码注入的四个服务不变，逐项对比见[存储与实例锁](/workflow/activities#存储与实例锁)。

## 快速开始

```bash
dotnet add package XiHan.Framework.Workflow.InMemory
```

下面定义一个请假审批：主管审批，超过 3 天的再由人事三人会签、60% 通过即可，主管 3 天不处理视为超时。先用构造器写出定义（`LeaveWorkflow.cs`）：

```csharp
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Assignees;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Tasks;

public static class LeaveWorkflow
{
    public static WorkflowDefinition Build() => WorkflowDefinitionBuilder.Create(new WorkflowName("hr.leave"), "请假审批")
        .WithCategory("hr")
        .WithTimeout(TimeSpan.FromDays(7), WorkflowTimeoutAction.Terminate)
        .AddVariable("applicant", required: true)
        .AddVariable("days", required: true)
        .AddVariable("approvers", required: true, description: "主管，逗号分隔")
        .AddStart()
        .AddUserTask("manager", "主管审批", node => node
            .WithAssigneeRule(AssigneeRuleTypes.Expression, "approvers")
            .WithProperty(UserTaskActivity.TitleProperty, "{{ applicant }} 请假 {{ days }} 天")
            .WithProperty(UserTaskActivity.DueAfterSecondsProperty, 86400)
            .WithTimeout(TimeSpan.FromDays(3)))
        .AddDecision("route")
        .AddUserTask("hr", "人事会签", node => node
            .WithAssigneeRule(AssigneeRuleTypes.User, "hr-1", "hr-2", "hr-3")
            .WithProperty(UserTaskActivity.CompletionPolicyProperty, "All")
            .WithProperty(UserTaskActivity.ApprovalThresholdProperty, "60%"))
        .AddEnd("approved", outcome: UserTaskOutcomes.Approved)
        .AddEnd("rejected", outcome: UserTaskOutcomes.Rejected)
        .AddTransition("start", "manager")
        .AddTransition("manager", "route")
        // 决策节点按优先级（小者先）取第一条成立的出边
        .AddTransition("route", "hr", "outcome == 'approved' && days > 3")
        .AddTransition("route", "approved", "outcome == 'approved'", priority: 1)
        .AddDefaultTransition("route", "rejected")
        .AddTransition("hr", "approved", "outcome == 'approved'")
        .AddDefaultTransition("hr", "rejected")
        .Build();
}
```

再在 `Program.cs` 里装配内存实现，加一个端点把定义建成草稿并发布：

```csharp
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Primitives;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.InMemory;

var builder = WebApplication.CreateBuilder(args);
builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<InMemoryWorkflowFeature>());   // 存储、实例锁、引擎与到期书签轮询

var app = builder.Build();
app.UseXiHan();

app.MapPost("/workflows/leave/publish", async (IWorkflowDefinitionCatalog catalog, CancellationToken cancellationToken) =>
{
    var draft = (await catalog.CreateAsync(LeaveWorkflow.Build(), cancellationToken)).ValueOrThrow();
    // 发布前先校验；不合法返回 WORKFLOW_VALIDATION_001，details.errors 列出全部问题
    var published = (await catalog.PublishAsync(draft.Id, cancellationToken)).ValueOrThrow();
    return $"{published.Name} v{published.Version} {published.Status}";
});

app.Run();
```

运行后请求一次：

```bash
curl -X POST http://localhost:5000/workflows/leave/publish
# hr.leave v1 Published
```

再请求一次得到 `hr.leave v2 Published`：同名定义的版本号在分区里递增，版本 1 仍是 `Published`。按名字启动时取最新的已发布版本，下一页用 `IWorkflowEngine.StartAsync` 按名字 `hr.leave` 启动它。

## 详细用法

### 用构造器定义

`WorkflowDefinitionBuilder.Create(name, displayName)` 以流式 API 生成定义。构造器为 `Start`、`End`、`Decision`、`Parallel`、`Join`、`Delay`、`UserTask`、`EventGateway`、`Http`、`ExternalTask`、`Compensate` 提供专用方法（`AddStart`、`AddEnd`、`AddDecision`、`AddParallel`、`AddJoin`、`AddDelay`、`AddUserTask`、`AddEventGateway`、`AddHttp`、`AddExternalTask`、`AddCompensate`），其余活动用 `AddNode(id, activityType, displayName, configure)` 加 `WithProperty` 设置属性。

| 层级 | 方法 | 作用 |
| --- | --- | --- |
| 节点 | `WithProperty(name, value)` / `WithProperties(properties)` | 设置活动属性，字符串值支持模板 |
| 节点 | `WithDisplayName(name)` | 显示名 |
| 节点 | `WithAssigneeRule(type, values...)` | 用户任务的指派规则 |
| 节点 | `WithRetry(maxAttempts, firstDelay, backoffFactor)` | 失败重试，`firstDelay` 缺省 10 秒、`backoffFactor` 缺省 2 |
| 节点 | `WithTimeout(timeout)` | 挂起后多久超时 |
| 节点 | `WithContinueOnError()` | 失败不让实例故障，以 `error` 标签流出 |
| 节点 | `WithOutputMapping(variable, expression)` | 节点输出映射到变量 |
| 转移 | `AddTransition(source, target, condition, priority)` / `AddDefaultTransition(source, target)` | 带条件或默认的出边 |
| 定义 | `AddVariable(name, required, defaultValue, description)` | 声明变量 |
| 定义 | `WithCompensation()` / `WithCompensateOnFault()` | 取消时补偿、故障时也补偿 |
| 定义 | `WithTimeout(timeout, action)` | 实例级超时，`action` 是 `Fault`（缺省）或 `Terminate` |
| 定义 | `WithCategory`、`WithDescription`、`WithProperties` | 分类、说明与扩展属性 |

### 用 JSON 定义

存库、导入导出与设计器交换都用 JSON。`WorkflowJson.Serialize` 与 `WorkflowJson.DeserializeDefinition` 做往返，属性名是 camelCase，枚举是字符串，时长是 `TimeSpan` 的常量格式：

```json
{
  "id": "draft",
  "name": "hr.expense",
  "version": 1,
  "displayName": "报销",
  "variables": [{ "name": "amount", "required": true }],
  "nodes": [
    { "id": "start", "activityType": "Start" },
    {
      "id": "approve",
      "activityType": "UserTask",
      "displayName": "财务审批",
      "properties": {
        "AssigneeRules": [{ "type": "User", "values": ["finance-1"] }],
        "Title": "报销 {{ amount }} 元"
      },
      "timeout": "2.00:00:00"
    },
    {
      "id": "notify",
      "activityType": "Http",
      "properties": { "Url": "https://erp.localhost/expense", "Method": "POST", "Body": "{\"amount\": {{ amount }}}" },
      "retryPolicy": { "maxAttempts": 3, "firstDelay": "00:00:10", "backoffFactor": 2 }
    },
    { "id": "end", "activityType": "End" }
  ],
  "transitions": [
    { "id": "t1", "sourceNodeId": "start", "targetNodeId": "approve" },
    { "id": "t2", "sourceNodeId": "approve", "targetNodeId": "notify", "condition": "outcome == 'approved'" },
    { "id": "t3", "sourceNodeId": "approve", "targetNodeId": "end", "isDefault": true },
    { "id": "t4", "sourceNodeId": "notify", "targetNodeId": "end" }
  ]
}
```

```csharp
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Serialization;

public static class JsonDefinitions
{
    public static WorkflowDefinition Load(string path)
    {
        var parsed = WorkflowJson.DeserializeDefinition(File.ReadAllText(path));
        // 不是合法 JSON 或名字不合文法时返回 WORKFLOW_VALIDATION_001
        return parsed.ValueOrThrow();
    }

    // 把构造器写的定义导出给设计器当模板
    public static string Export() => WorkflowJson.Serialize(LeaveWorkflow.Build());
}
```

`id`、`version`、`status` 在 `CreateAsync` 时由目录重新分配，JSON 里的值只是占位。必填的成员只有：定义的 `id`、`name`，节点的 `id`、`activityType`，转移的 `id`、`sourceNodeId`、`targetNodeId`，变量的 `name`；没写报 `workflow.definition.member_missing`。其余成员都可省略，取模型的初值：`version` 1、`status` `Draft`、`nodes` / `transitions` / `variables` 空列表、节点的 `properties` 空对象、重试策略的 `maxAttempts` 1、`firstDelay` 10 秒、`backoffFactor` 2，其余为空、`false` 或 0；写成 `null` 与不写相同。`WorkflowJson.Serialize` 写出全部成员（只省略值为 `null` 的），等于初值的也写出，读回来的值不变。

### 节点、转移与变量

::: v-pre
| 元素 | 字段 |
| --- | --- |
| `WorkflowNode` | `Id`（`^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`，定义内唯一）、`ActivityType`、`DisplayName`、`Properties`（字符串值支持 `{{ 表达式 }}` 模板）、`RetryPolicy`、`Timeout`（挂起后多久超时）、`ContinueOnError`、`OutputMappings`（变量名 → 表达式） |
| `WorkflowTransition` | `Id`、`SourceNodeId`、`TargetNodeId`、`Condition`（表达式，空为无条件）、`Priority`（小者先）、`IsDefault` |
| `WorkflowVariableDefinition` | `Name`、`Required`、`DefaultValue`、`Description` |
:::

定义名 `WorkflowName` 用主题文法 `^[a-z0-9][a-z0-9._-]{0,127}$`，一个名字下有多个版本。活动类型 `ActivityType` 的文法是 `^[A-Za-z][A-Za-z0-9._-]{0,63}$`，内置活动用 PascalCase 名。`Category` 最多 128 个字符（`WorkflowDefinition.MaxCategoryLength`），超长构造即抛 `ArgumentException`，从 JSON 读入时返回 `WORKFLOW_VALIDATION_001`。表达式的文法见[活动与扩展](/workflow/activities#表达式)。

### 出边与结果标签

节点以结果标签完成时（用户任务的 `approved` / `rejected` / `timeout`、事件网关的信号名、`ContinueOnError` 的 `error`、活动自定的标签），标签写进节点输出，也写进实例变量 `outcome`；当前节点与后继决策节点的出边条件都按它选边。没有标签的节点不覆盖 `outcome`。

出边选择由活动登记时的 `ActivityOutgoing` 决定：

| 模式 | 行为 | 使用者 |
| --- | --- | --- |
| `AllMatched`（缺省） | 取全部无条件或条件成立的出边；一条都没有时取默认出边 | 大多数活动 |
| `Exclusive` | 按优先级取第一条无条件或条件成立的出边；没有时取默认出边 | `Decision` |
| `All` | 取全部出边 | `Parallel` |
| `None` | 不流出 | `End`、`Terminate`、`Fault` |

`AllMatched` 与 `Exclusive` 一条也选不到时实例故障，决策节点都加一条 `AddDefaultTransition` 作兜底。默认出边只作兜底，有条件成立时不走它。条件引用了未知变量是表达式错误，实例故障，不会悄悄当成假；可选变量在 `AddVariable` 里给默认值。

### 校验

`WorkflowDefinitionValidator`（作用域服务）在发布与启动前执行，创建草稿时不校验。失败返回 `WORKFLOW_VALIDATION_001`，`details.errors` 列出全部问题（每条的路径、消息键与参数见[设计期诊断](/workflow/activities#设计期诊断)）。检查项：

- 名字与版本合法；至少一个节点；节点 ID 唯一；活动类型都已登记。
- 恰好一个 `Start` 且没有入边；转移两端存在；所有节点从 `Start` 可达；每个节点最多一条默认出边。
- 条件与输出映射的表达式语法合法。
- `Join` 的 `Mode`、`UserTask` 的 `CompletionPolicy`、`EmptyAssigneeStrategy` 与 `ApprovalThreshold` 取值合法；`End` 的 `Outcome` 不是空串；每个 `UserTask` 至少一个指派来源且规则类型已登记。
- `Start.Cron` 是合法 cron；`EventGateway` 至少一个信号；`Http` 的 `Url` 非空、`Method` 合法。

设计器在保存前就想逐条提示，注入校验器调用 `Diagnose`，返回与发布时同一组问题：

```csharp
using XiHan.Framework.Workflow.Abstractions.Definitions;

public sealed class DefinitionLint(WorkflowDefinitionValidator validator)
{
    // 每条问题的 Path 是定义 JSON 里的位置，如 $.nodes[2].properties.Cron
    public IReadOnlyList<string> Check(WorkflowDefinition definition)
        => validator.Diagnose(definition).Select(static issue => issue.Path).ToList();
}
```

### 推演

发布之前想看流程会怎么走、每一步派给谁，注入 `IWorkflowSimulator`（作用域服务）推演。它在调用里执行，不建实例、不写存储、不发布事件，草稿与已发布的定义都可以：

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Simulation;

public sealed class LeavePreview(IWorkflowSimulator simulator)
{
    // 请 5 天假、经理驳回：看会走到哪里
    public ValueTask<Result<WorkflowSimulation>> RejectedAsync(WorkflowDefinition draft, CancellationToken cancellationToken)
        => simulator.SimulateAsync(new WorkflowSimulationRequest(draft)
        {
            Variables = new JsonObject { ["days"] = 5 },
            StarterId = "u-1001",
            Outcomes = new Dictionary<string, string> { ["manager"] = "rejected" },
        }, cancellationToken);
}
```

规则与执行相同：用户任务按节点属性解析指派人（`ExcludeStarter`、空指派策略照用），取 `Outcomes` 里假定的结果（缺省 `approved`，须在节点允许的范围里）写进变量 `outcome`；判断、并行与汇合按引擎的规则选边与计数。有外部作用的活动（`Http`、外部任务、子流程、延时、等待信号等）不执行，只按出边走过，这一步的 `Simulated` 为 `false`。每个节点只走一次：几条并行路径不经汇合节点直接汇到同一个节点时，推演里它只出现一次，执行时则每到达一次执行一次，只想执行一次要加汇合节点。

| `End` | 含义 |
| --- | --- |
| `Completed` | 走到结束节点（`Outcome` 是它的结果），或所有路径都走完 |
| `Terminated` | 走到终止节点 |
| `Faulted` | 走到故障节点，或某一步出错：解析不出指派人、条件求值失败、没有可走的出边；错误在那一步的 `Fault` 上，`StoppedAtNodeId` 是出错的节点 |
| `Looped` | 没有路径走到上面几种节点，而按假定的结果会绕回自己上游的节点（如驳回回到上一步），`StoppedAtNodeId` 是那个节点 |
| `Stalled` | 汇合没有等齐，`StoppedAtNodeId` 是那个汇合 |

定义不合法返回 `WORKFLOW_VALIDATION_001`；缺必填变量、变量超限、假定的结果不在允许范围返回 `WORKFLOW_VALIDATION_002`。

### 发布与版本

> 图：定义每个版本是一条独立记录：草稿可改可删，发布后只读；新版本从最新版本复制成草稿，旧版本的状态不受影响

目录按版本管理定义。同名定义的每个版本是一条独立记录：

| 方法 | 允许的状态 | 作用 |
| --- | --- | --- |
| `CreateAsync(definition)` | — | 新建草稿：新 ID，租户取当前调用的租户（写了别的租户 → `WORKFLOW_NOTFOUND_001`），版本号 = 该分区里同名最大版本 + 1 |
| `UpdateAsync(definition)` | `Draft` | 整体替换草稿，名字、版本、租户不变 |
| `PublishAsync(ids)` | `Draft` | 先校验再发布；带 `Start.Cron` 的定义同时排一个定时启动书签 |
| `NewVersionAsync(name)` | — | 以当前分区里的最新版本为底复制出一个草稿 |
| `DisableAsync(ids)` | `Published` | 停用，删除定时启动书签 |
| `ArchiveAsync(ids)` | 任意 | 归档，删除定时启动书签 |
| `DeleteAsync(ids)` | `Draft` | 删除草稿 |
| `FindAsync(id)` / `FindPublishedAsync(name, version)` | — | 查询；`version` 为空取最新已发布版本 |
| `QueryAsync(WorkflowDefinitionQuery)` | — | 定义列表：摘要的一页与总数（`WorkflowDefinitionPage`） |
| `ActivityTypes()` | — | 已登记活动的描述符（类型、显示名、分类、输入属性），供设计器列出可用节点；显示名、分类显示名、说明与输入说明按调用方的区域渲染 |

状态不允许时返回 `WORKFLOW_CONFLICT_002`。按标识的操作都是批量、逐项结果，单条写法是 `WorkflowDefinitionCatalogExtensions` 里的扩展方法（快速开始里的 `PublishAsync(draft.Id, …)` 就是）。发布、停用与归档时，同一批里重复的 ID 按次序逐项处理，后一次看到前一次改过的状态：`PublishAsync([a, a])` 的第二项已经不是草稿，返回 `WORKFLOW_CONFLICT_002`。

已发布的版本不能改。要改流程，以最新版本为底复制出草稿，改完再发布：

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Definitions;

public sealed class LeaveRevisions(IWorkflowDefinitionCatalog catalog)
{
    public async ValueTask<Result<WorkflowDefinition>> ReviseAsync(CancellationToken cancellationToken)
    {
        var draft = (await catalog.NewVersionAsync(new WorkflowName("hr.leave"), cancellationToken)).ValueOrThrow();
        var changed = draft with { Description = "超过 3 天的再由人事会签" };
        var updated = (await catalog.UpdateAsync(changed, cancellationToken)).ValueOrThrow();
        return await catalog.PublishAsync(updated.Id, cancellationToken);
    }

    // version 为空：最新的已发布版本
    public async ValueTask<Maybe<WorkflowDefinition>> LatestAsync(CancellationToken cancellationToken)
        => (await catalog.FindPublishedAsync(new WorkflowName("hr.leave"), null, cancellationToken)).ValueOrThrow();
}
```

发布新版本不改变旧版本的状态。按名字启动时取最新的已发布版本，已经在跑的实例留在原来的版本上，需要时用 `MigrateAsync` 迁到新版本（见[控制实例](/workflow/instances#控制实例)）。只想让新实例不再用某个旧版本时，对它调用 `DisableAsync`。

改写已有定义的五个操作（`UpdateAsync`、`PublishAsync`、`DisableAsync`、`ArchiveAsync`、`DeleteAsync`）先读出调用方分区里看得到的定义，按 ID 的序数次序逐个取定义 ID 的锁（与实例锁同一套，同一 ID 只取一次），在锁内重读再核对、写回，锁持有到调用结束（事务提交或回滚之后）。别人持有时那一项等 `XiHan:Workflow:LockTimeoutSeconds` 后以 `WORKFLOW_TIMEOUT_001` 失败，同一批里别的项照常；看不到的 ID 是 `WORKFLOW_NOTFOUND_001`。同时改同一份定义的两次调用由此串行，后提交的不会覆盖先提交的；同一调用里再改同一份定义复用这把锁。

### 定义列表

`QueryAsync(WorkflowDefinitionQuery)` 列当前分区的定义，返回这一页的摘要与同条件的总数。摘要 `WorkflowDefinitionSummary` 只有列表要的字段：`Id`、`Name`、`Version`、`DisplayName`、`Description`、`Category`、`Status`、`TenantId`、`CreatedAt`、`PublishedAt`，以及显示名或名字 `Title`；节点、转移、变量与扩展属性不在里面，要整份定义按 `Id` 调 `FindAsync`。

| 条件 | 说明 |
| --- | --- |
| `Keyword` | 关键字：不区分大小写地包含在名字、显示名或说明里即匹配 |
| `Name` | 定义名 |
| `Category` | 分类，精确匹配 |
| `Status` | 状态 |
| `CreatedFrom` / `CreatedTo` | 创建时间区间：下界含、上界不含 |
| `Sorts` | 排序项（字段加方向），有序、可多个；空或没给时名字升序、版本降序 |
| `Skip` / `Take` | 缺省 0 与 100，`Take` 最大 1000（`WorkflowDefinitionQuery.MaxTake`） |

条件同时给出时取交集。过滤、排序、分页与计数都由存储执行，数据库实现是 SQL。分页越界（`Skip` 为负、`Take` 不在 1～1000）不在构造时抛出，`QueryAsync` 返回 `WORKFLOW_VALIDATION_002`（HTTP 400，消息键 `workflow.definition.query_page_invalid`），不进存储；排序项不合法同样是 400。

```csharp
var page = (await catalog.QueryAsync(new WorkflowDefinitionQuery
{
    Keyword = "报销",
    Category = "finance",
    Status = WorkflowDefinitionStatus.Published,
    CreatedFrom = monthStart,
    CreatedTo = monthStart.AddMonths(1),
    // 状态升序（生命周期），同状态的创建时间降序
    Sorts = [new(WorkflowDefinitionSortField.Status), new(WorkflowDefinitionSortField.CreatedAt, Descending: true)],
    Skip = 0,
    Take = 20,
}, cancellationToken)).ValueOrThrow();
// page.Items：这一页的摘要；page.Total：同条件的总数
```

### 列表排序

定义查询与实例查询各有一个有序的排序项列表 `Sorts`（`WorkflowDefinitionSort` / `WorkflowInstanceSort`：白名单里的字段 `Field` 加方向 `Descending`，缺省升序），可以多个字段：第一项是主排序字段，第一项相同的按第二项，依此类推。排序在存储里执行（数据库实现是 SQL 的 `ORDER BY`），全部排序项之后接固定的次序键，同值的行在各页之间不重不漏。

| 查询 | 排序项的字段 | `Sorts` 为空或没给 | 次序键（排序项里已有的跳过） | 项数上限 |
| --- | --- | --- | --- | --- |
| `WorkflowDefinitionQuery` | `Name`（名字）、`Title`（显示名，没有取名字）、`Version`、`Status`、`CreatedAt`、`PublishedAt` | 名字升序、版本降序 | 名字升序、版本降序（数据库实现最后再按 ID） | `WorkflowDefinitionQuery.MaxSorts` = 6 |
| `WorkflowInstanceQuery` | `CreatedAt`、`EndedAt`、`Status`、`DefinitionName`、`Title`（实例标题） | 创建时间降序 | 创建时间降序、写入先后降序；排序项里有创建时间时写入先后随它的方向 | `WorkflowInstanceQuery.MaxSorts` = 5 |

- 空列表与没给一样是缺省排序；每一项的方向缺省升序，实例列表要最新的在前得写 `new(WorkflowInstanceSortField.CreatedAt, Descending: true)`。
- 排序项不合法时 `QueryAsync` / `ListInstancesAsync` 返回 `WORKFLOW_VALIDATION_002`（HTTP 400），不进存储；按这个顺序检查、报第一个：项数超过上限（消息键 `workflow.definition.query_sorts_too_many` / `workflow.instance.query_sorts_too_many`，参数 `count`、`max`），某项为空或字段不在白名单（`…query_sort_invalid`，参数 `sort`），同一字段出现两次、不论方向（`…query_sort_duplicate`，参数 `sort`）。`CountInstancesAsync` 不看排序。请求里给不认识的字段名在反序列化时就被拒绝。
- 文本（名字、标题、定义名）按数据库列的排序规则比较，内存实现按序数：大小写、标点与中文的先后可能随库不同。
- 状态按生命周期的先后：定义 `Draft` → `Published` → `Disabled` → `Archived`；实例 `Running` → `Suspended` → `Completed` → `Canceled` → `Faulted` → `Terminated`。升序是这个顺序、降序反过来；状态变了位置随之变化。
- 没发布过的定义 `PublishedAt` 为空、没结束的实例 `EndedAt` 为空：空值排在哪头照数据库（PostgreSQL、Oracle 当作最大，SQLite、MySQL、SQL Server 当作最小），内存实现当作最小。
- 标题按前 256 个字符比较（`WorkflowSortKeys.Title`）。

### 关键字

列表查询的 `Keyword` 都按同一套规则匹配（`WorkflowKeyword`）：去掉首尾空白，为空或只有空白不过滤；关键字与被搜的文本先折叠成小写，再判断包含，任一被搜字段包含即匹配，不跨字段。

- 小写是逐个码位的 Unicode 简单小写映射，不随区域与上下文：`İ` 折成 `i`，`ẞ` 折成 `ß`，`Σ` 总是折成 `σ`，开尔文符号折成 `k`，切罗基大写字母折成小写字母，基本多文种平面以外的字母同样折叠，`ı` 不变；折叠前后的长度相同。新近收录进 Unicode 的字符怎样折叠随实现所带的 Unicode 数据。
- 关键字里的 `%`、`_`、`[`、`\` 按字面匹配，与全角的 `％`、`＿`、`［`、`＼` 是不同的字符；内存实现与各数据库 Provider 的结果一致，按字面由持久化保证（见[仓储读写](/persistence/repositories)），小写折叠抹平各库大小写规则的差异。SqlSugar 只在 SQLite、PostgreSQL、MySQL、SQL Server、Oracle 上按字面匹配，在兼容库（达梦、人大金仓、openGauss、TiDB 等）上 `%`、`_` 当通配，与应用自己实体的查询相同。
- 数据库的排序规则另有放宽（如 MySQL 缺省排序规则不区分重音）时以排序规则为准，各库推荐的排序规则见 [Workflow.Database](/packages/workflow-database#推荐的排序规则)。
- 数据库实现把折叠后的值存在查询列里；查询列为空或与当前算法算出的不同的行用回填补齐，见 [Workflow.Database](/packages/workflow-database#回填查询列)。

三处查询各自匹配的字段：

| 查询 | 匹配的字段 |
| --- | --- |
| 定义列表 `WorkflowDefinitionQuery` | 名字、显示名、说明 |
| 实例列表 `WorkflowInstanceQuery` | 实例标题、关联 ID |
| 待办 `UserTaskQuery` | 任务标题、实例标题、定义名、关联 ID（所属实例的） |

关联 ID 是按包含匹配的，搜索框里输单据号的一段就能找到；要按一组单据号精确查进度，用实例查询的 `CorrelationIds`。

### 事务

在一次调用里使用这四个服务时，它们加入调用方的事务：存储写入、活动与结果处理器的写入、事件都随业务一起提交或回滚。「写申请并发起流程」「授予并完成实例」这样的组合是原子的：业务失败、调用回滚，实例、节点实例、书签都不留。

- 事件在事务里经作用域的 `IMessagePublisher` 发出。装配了发件箱时随事务提交、回滚即丢弃；没有发件箱时直接发布，可能早于提交、回滚不撤回。要求一致的应用要装配发件箱，见[领域事件与发件箱](/messaging/domain-events)。
- 引擎取得的实例锁持有到调用的服务作用域结束（事务提交或回滚之后）才释放，别的节点拿到锁时读到的一定是提交后的状态。同一调用里再操作同一个实例直接复用这把锁。
- 只读调用（规范 RFC-0005「只读工作单元」，如 `get` / `list` 操作）里只能查询；写入在取锁、执行活动之前返回 `PERSISTENCE_UNEXPECTED_001`（操作实现的缺陷，HTTP 500）。内存实现与数据库实现相同：数据库实现看工作单元，内存实现看调用的操作契约，没装持久化也一样拒绝。
- 在调用之外使用（后台任务、托管服务、轮询器、定时器）时，引擎自己开一次经完整管道的调用（来源协议 `workflow`，目标是操作名，如 `workflow.start`），在那次调用的事务里执行；租户取所在作用域的调用，没有即平台。应用不在服务状态时返回 `WORKFLOW_UNAVAILABLE_001`。
- 活动失败按重试 / 继续 / 实例故障处理，它在失败之前做的写入留在同一事务里、不单独回滚：会写入的活动与结果处理器先校验、后写入。
- `Workflow.InMemory` 没有事务：写入立即生效，调用回滚不撤销。

### 分区

工作流的数据分成平台分区与每个租户一个分区。一次调用只读写自己的分区：分区是当前调用的租户，没有租户的调用（平台）是平台分区。平台与租户互不可见：租户看不到平台和别的租户的定义、实例与任务，平台也看不到任何租户的。看不到的一律按不存在处理（定义 `WORKFLOW_NOTFOUND_001`、实例 `_002`、书签 `_003`），不暴露别的分区有没有这条记录。平台要管理某个租户的流程，以那个租户的身份发起调用。用 `Workflow.Database` 时租户的记录随租户分库，见[租户分片与分库](/multi-tenancy/sharding)。

每个分区是一个名字空间：定义的 `TenantId` 是分区的租户（平台为空），同名定义在不同分区里各自从版本 1 编号，互不占号；按名字解析（启动、`FindPublishedAsync`、子流程与 `ForEach`）只在自己的分区里找。没有全局定义：各租户共用的流程模板要在每个租户里各建一份，由应用的租户初始化（种子）负责。

### 到期书签的轮询

特性启动时起到期书签的轮询（缺省每秒一次，见各实现的 `PollIntervalSeconds`），定时、超时、重试、提醒、定时启动都靠它推进。每个周期先看应用是否在服务状态：启动中与排空中管道不接受调用，这时的周期什么也不做、不记告警，进入服务状态后照常轮询与清理。数据库实现的轮询领导权也只在服务状态拿与续：排空中的节点在下一个周期就释放，另一个在服务的实例随即接手。分角色部署时只有承担 `worker` 角色的节点轮询：没有它的节点不起轮询循环、不竞争领导权，手动的 `PollOnceAsync`、`HousekeepAsync` 照常，见[按节点角色启动](/startup/lifecycle#按节点角色启动)。

## 进阶与大型项目

- **代码里的定义怎样上线**：每次调 `CreateAsync` 都会新建一个版本。数据库实现下不要在每次启动时无条件建定义，先 `FindPublishedAsync` 看有没有，没有才建并发布；流程改了要发新版本时，可以在定义的扩展属性 `Properties` 里记应用自己的修订号，启动时比对，不同才 `NewVersionAsync` 再发布；内存实现每次启动都是空的，照常建一次即可。
- **多租户的流程模板**：没有全局定义。租户开通时在租户初始化里以那个租户的身份建并发布一份；平台改了模板，要逐个租户发新版本，已在跑的实例按需迁移。
- **让运营改流程**：定义存成 JSON、用[流程设计器](https://flow.docs.xihanfun.com)编辑，保存时跑 `Diagnose` 给出逐条提示，发布由有权限的人在管理端操作。流程定义由租户用户编辑时，`Http` 活动的地址与超时、`ForEach` 的项数、变量大小都受引擎上限约束，见[扇出与变量的上限](/workflow/activities#扇出与变量的上限)。
- **版本治理**：还有实例在跑的版本不要删，也删不了（只有草稿能删）；新实例不该再用的版本 `DisableAsync`，用不着查看的 `ArchiveAsync`。
- **列表性能**：定义列表的过滤、排序与分页都下推到存储，`Take` 最大 1000；管理端按需分页，不要一次全取。

## 扩展与二次开发

- **自定义活动**：实现 `IActivity` 并 `AddActivity<T>(type, outgoing, descriptor)` 登记，校验认得它的类型，`ActivityTypes()` 把它的描述符交给设计器，见[写自己的活动](/workflow/activities#写自己的活动)。
- **自定义指派规则**：实现 `IAssigneeProvider` 并 `AddAssigneeProvider<T>()` 登记，发布时校验规则类型与它的 `Validate`，见[自定义指派规则](/workflow/instances#自定义指派规则)。
- **存储**：定义存储是 `IWorkflowDefinitionStore`，写自己的 Provider 见 [Workflow.Abstractions](/packages/workflow-abstractions#写自己的-provider)。

## 常见问题

### 构造器与 JSON 该用哪个

代码里固定的流程用构造器，编译期就能发现属性名写错；设计器产出、要存库、要让运营改的流程用 JSON。两者生成的是同一个 `WorkflowDefinition`，`WorkflowJson.Serialize` 可以把构造器的结果导出给设计器当模板。

### 发布返回 `WORKFLOW_VALIDATION_001`，怎样知道哪里错了

看错误的 `details.errors`：每条一个 `SchemaViolation`，`Path` 指到定义 JSON 里的位置（如 `$.nodes[2].properties.Cron`），消息按调用方的区域翻译。经 HTTP 时宿主把它写成 Problem Details 的字段级 `errors`。

### 改了已发布的定义为什么报 `WORKFLOW_CONFLICT_002`

已发布的版本只读，`UpdateAsync` 只接受草稿。用 `NewVersionAsync` 复制出草稿，改完再发布；新启动的实例用新版本，已在跑的留在原来的版本。

### 租户里启动 `hr.leave` 报 `WORKFLOW_NOTFOUND_001`，平台上明明发布了

平台与租户是不同的分区，按名字只在自己的分区里找。在那个租户里建并发布一份，或以平台身份启动。

### 内存实现重启后定义没了

内存实现不持久化，进程重启后定义、实例、书签全部丢失，代码里的定义每次启动重新建并发布。需要跨重启保留换 [Workflow.Database](/packages/workflow-database)。

## 延伸阅读

- 下一步：[实例与用户任务](/workflow/instances)——启动实例、处理待办、等待外部事件与控制实例
- [活动与扩展](/workflow/activities)：内置活动、表达式、故障与补偿、事件
- [Workflow.Abstractions](/packages/workflow-abstractions)、[Workflow.InMemory](/packages/workflow-inmemory)、[Workflow.Database](/packages/workflow-database)
- [流程设计器](https://flow.docs.xihanfun.com)
- [有向图](https://zh.wikipedia.org/wiki/%E6%9C%89%E5%90%91%E5%9B%BE)
- 规范：RFC-0021《工作流：持久化执行》
