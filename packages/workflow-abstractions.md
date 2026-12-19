来源：https://framework.docs.xihanfun.com/packages/workflow-abstractions

# XiHan.Framework.Workflow.Abstractions

工作流子系统的契约与引擎：定义模型与校验、定义目录、内置活动、实例与书签、用户任务与外部任务、表达式语言、存储契约，以及经内核管道执行活动的引擎与到期书签轮询器。能力 `workflow.execution@1` 由 Provider 提供，应用与 Provider 都引用本包。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Workflow.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 定义 `workflow.execution@1`（`WorkflowCapabilities.Execution`）的契约，本包不提供能力 |
| 特性入口 | — |
| 配置节 | `XiHan:Workflow`（`WorkflowOptions`，由 Provider 读取） |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`、`XiHan.Framework.Messaging.Abstractions`、`XiHan.Framework.MultiTenancy.Abstractions`（租户目录）、`XiHan.Framework.Scheduling.Abstractions`（cron）；`Microsoft.Extensions.Configuration.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions`、`Microsoft.Extensions.Logging.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Preview；定义模型（`WorkflowDefinition`、`WorkflowNode`、`WorkflowTransition`、`WorkflowVariableDefinition`、`WorkflowRetryPolicy`、`WorkflowTimeoutAction`）、`WorkflowName`、`ActivityType`、状态枚举与 `WorkflowJson` 为 Stable；`HttpActivity`、`WorkflowHttpClient` 为 Experimental |

## 概念

引擎、校验器、表达式求值器、活动登记表、指派解析、任务服务、外部任务服务、轮询器与全部内置活动都在本包里。Provider 只实现三个存储（定义、实例、书签）、事务与实例锁，再调用 `AddWorkflowEngine(options)` 装配引擎、在特性的生命周期里驱动 `DueBookmarkPoller`。内存实现与数据库实现因此语义一致，由 `Workflow.Conformance` 的存储套件、引擎套件与任务套件约束。

> 图：引擎、校验、表达式、活动与轮询器都在抽象包里，Provider 只实现存储、事务与实例锁，所以两种实现的语义一致

值模型是 JSON：变量、属性、输入输出、节点状态与书签载荷都是 `JsonObject`，`WorkflowJson` 用源生成的上下文做序列化与深拷贝，不靠反射。引擎在实例锁内以波次推进实例，一个波次结束时把实例、节点实例与书签一次写回。在调用里被调用时加入调用方的事务：存储写入、活动与结果处理器的写入、事件随业务提交或回滚，实例锁持有到调用的服务作用域结束；在调用之外被调用时自己经完整管道开一次调用（来源协议 `InvocationProtocols.Workflow`，目标是操作名）。活动在这次操作的调用里执行。数据按分区（平台、每个租户一个）隔离。

### 与实现包的取舍

| | 本包 | [Workflow.InMemory](/packages/workflow-inmemory) | [Workflow.Database](/packages/workflow-database) |
| --- | --- | --- | --- |
| 提供 | 契约、引擎、内置活动 | `workflow.execution@1`（默认） | `workflow.execution@1`（显式 Provider） |
| 状态放在哪 | — | 进程内存，有容量上限，重启丢失 | 应用的关系库，租户随租户分库 |
| 事务 | — | 没有，写入立即生效 | 加入调用方的工作单元 |
| 多实例 | — | 不支持 | 租约行实例锁，任一节点推进任一实例 |
| 适合 | 写活动、指派规则、Provider | 开发、测试、单实例 | 生产、多实例、要跨重启保留 |

只引用本包不能运行流程：还要装配一个提供 `workflow.execution` 的 Provider。选择建议：开发与测试用 InMemory（`Profiles.Full` 已包含），上线换 Database；有特殊存储（文档库、键值库）时照[写自己的 Provider](#写自己的-provider)实现并跑一致性套件。

## 快速开始

```bash
dotnet add package XiHan.Framework.Workflow.Abstractions
```

各 Provider 包与 `Profiles.Full` 都传递引用本包，写自定义活动、指派规则的类库只引用本包即可。登记自定义活动与指派规则接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上（`builder.Build()` 之前）：

```csharp
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Assignees;

builder.Services.AddActivity<AuditActivity>(new ActivityType("Audit"));
builder.Services.AddAssigneeProvider<RoleAssigneeProvider>();

public sealed class AuditActivity : IActivity
{
    public ValueTask<Result<ActivityOutcome>> ExecuteAsync(ActivityContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult(Result.Success(ActivityOutcome.Complete()));
}

public sealed class RoleAssigneeProvider : IAssigneeProvider
{
    public string RuleType => "Role";

    public Result Validate(AssigneeRule rule) => Result.Success();

    // 示例：角色名直接当指派人；实际应用查自己的授予数据
    public ValueTask<Result<IReadOnlyList<string>>> ResolveAsync(AssigneeResolution resolution, CancellationToken cancellationToken)
        => ValueTask.FromResult(Result.Success(resolution.Rule.Values));
}
```

定义并发布一个顺序流程，启动后读取结果（装配任一 Provider 后注入使用）：

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;

public sealed class GreetingFlow(IWorkflowDefinitionCatalog catalog, IWorkflowEngine engine)
{
    public async ValueTask<string?> RunAsync(string name, CancellationToken cancellationToken)
    {
        var definition = WorkflowDefinitionBuilder.Create(new WorkflowName("demo.greeting"))
            .AddVariable("name", required: true)
            .AddStart()
            .AddNode("greet", new ActivityType(ActivityTypes.SetVariable), configure: node => node
                .WithProperty(SetVariableActivity.ExpressionsProperty, new JsonObject { ["greeting"] = "'hello ' + upper(name)" }))
            .AddEnd()
            .AddTransition("start", "greet").AddTransition("greet", "end")
            .Build();
        var draft = (await catalog.CreateAsync(definition, cancellationToken)).ValueOrThrow();
        (await catalog.PublishAsync(draft.Id, cancellationToken)).ValueOrThrow();

        var instance = (await engine.StartAsync(new WorkflowStartRequest { Name = new WorkflowName("demo.greeting"), Variables = new JsonObject { ["name"] = name } }, cancellationToken)).ValueOrThrow();
        // 没有等待节点，第一个波次就走到了 End
        return instance.Status == WorkflowInstanceStatus.Completed ? instance.Variables["greeting"]?.GetValue<string>() : null;
    }
}
```

`RunAsync("ada", …)` 返回 `hello ADA`。

## 详细用法

### 配置

`WorkflowOptions.FromConfiguration` 读 `XiHan:Workflow`：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Workflow:MaxNodeExecutionsPerBurst` | 整数 ≥ 1 | 1000 | 一个波次最多执行的节点数，超过即实例故障 |
| `XiHan:Workflow:MaxSubWorkflowDepth` | 整数 ≥ 0 | 16 | 子流程嵌套深度上限 |
| `XiHan:Workflow:LockTimeoutSeconds` | 正数 | 10 | 等实例锁与定义锁（目录改写已有定义时）的上限 |
| `XiHan:Workflow:NotResumableBackoffSeconds` | 正数 | 300 | 不可恢复的到期书签后推多久 |
| `XiHan:Workflow:ExpressionCacheSize` | 整数 ≥ 1 | 10000 | 已解析表达式的缓存上限 |
| `XiHan:Workflow:RetentionDays` | ≥ 0 | 0 | 已结束实例的保留天数，0 为不自动清理 |
| `XiHan:Workflow:HousekeepingIntervalSeconds` | 正数 | 3600 | 自动清理周期 |
| `XiHan:Workflow:HttpTimeoutSeconds` | 正数 | 30 | `Http` 活动的缺省超时 |
| `XiHan:Workflow:MaxHttpTimeoutSeconds` | 正数 | 300 | 定义里 `Http` 活动 `TimeoutSeconds` 的上限，不限 `HttpTimeoutSeconds` |
| `XiHan:Workflow:MaxForEachItems` | 整数 ≥ 1 | 1000 | `ForEach` 一次最多处理的项数，超过即节点故障 |
| `XiHan:Workflow:MaxVariablesBytes` | 整数 ≥ 1 | 8388608 | 一个实例的变量序列化后的字节数上限 |

```json
{ "XiHan": { "Workflow": { "LockTimeoutSeconds": 10, "MaxSubWorkflowDepth": 16, "RetentionDays": 90 } } }
```

配置值写错即启动失败，不按缺省处理：解析不了的值（如把数字写成文字、写成 `NaN`）抛 `ArgumentException`，能解析但超出取值范围的值（如 `LockTimeoutSeconds` 为 0）抛 `ArgumentOutOfRangeException`，消息都带出完整的配置键与原值。轮询周期与批量是 Provider 的键，见 [Workflow.InMemory](/packages/workflow-inmemory#配置) 与 [Workflow.Database](/packages/workflow-database#配置)。

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `WorkflowName`、`ActivityType`、`WorkflowIdentifiers` | 定义名（`^[a-z0-9][a-z0-9._-]{0,127}$`）、活动类型名、节点与转移 ID 文法与 UUID v7 标识 |
| `WorkflowDefinition`、`WorkflowNode`、`WorkflowTransition`、`WorkflowVariableDefinition`、`WorkflowRetryPolicy`、`WorkflowTimeoutAction`、`WorkflowDefinitionStatus` | 定义模型 |
| `WorkflowDefinitionBuilder`、`WorkflowNodeBuilder` | 流式构造定义 |
| `WorkflowDefinitionValidator` | 发布与启动前的校验（作用域服务），`Validate` 返回结果，`Diagnose` 列出全部问题 |
| `WorkflowJson` | 定义、实例、节点实例、书签、事件数据的 JSON 往返与深拷贝 |
| `IWorkflowDefinitionCatalog`、`WorkflowDefinitionCatalogExtensions` | 定义生命周期：创建、更新、发布、新版本、停用、归档、删除、查询、活动描述符 |
| `WorkflowDefinitionQuery`、`WorkflowDefinitionSummary`、`WorkflowDefinitionPage` | 定义列表 `QueryAsync`：按关键字（名字、显示名、说明）、名字、分类、状态、创建时间区间过滤，按排序项 `Sorts`（最多 6 项）排序（空时名字升序、版本降序），返回摘要的一页与总数；`Take` 缺省 100、最大 1000，分页或排序项越界是 `WORKFLOW_VALIDATION_002` |
| `WorkflowDefinitionSort`、`WorkflowInstanceSort`、`WorkflowDefinitionSortField`、`WorkflowInstanceSortField`、`WorkflowSortKeys` | 列表排序的白名单与排序键：定义 `Name` / `Title` / `Version` / `Status` / `CreatedAt` / `PublishedAt`，实例 `CreatedAt` / `EndedAt` / `Status` / `DefinitionName` / `Title`；标题按前 256 个字符（见[列表排序](/workflow/definitions#列表排序)） |
| `WorkflowKeyword` | 列表查询关键字的折叠与匹配规则（见[关键字](/workflow/definitions#关键字)） |
| `IWorkflowEngine`、`WorkflowEngineExtensions`、`WorkflowStartRequest`、`WorkflowReusePolicy`、`WorkflowReservedNames` | 启动、恢复、信号、实例控制与调用方分区的实例查询（`FindInstanceAsync`、`ListInstancesAsync`、`CountInstancesAsync`、`NodeInstancesAsync`、`BookmarksAsync`（实例全部等待点的摘要 `WorkflowBookmarkSummary`，不含载荷））；`WorkflowInstanceQuery` 与 `WorkflowPurgeRequest` 的分页 / 条数越界不在构造时抛出，以 `WORKFLOW_VALIDATION_002` 返回；单条写法是扩展方法；引擎保留的变量名（`lastError`、`signal`）、子流程回调输入键与结果标签在 `WorkflowReservedNames`，引擎、目录与任务服务的实现类型不公开 |
| `WorkflowJump`、`WorkflowMigration`、`WorkflowVariableUpdate`、`WorkflowPurgeRequest` | 跳转、迁移、改变量、清理的请求 |
| `WorkflowInstance`、`WorkflowNodeInstance`、`WorkflowBookmark`、`BookmarkKinds`、`WorkflowInstanceStatus`、`WorkflowNodeInstanceStatus`、`WorkflowFault`、`WorkflowInstanceQuery` | 运行时模型与实例查询（`Take` 缺省 100、最大 1000；一组关联 ID `CorrelationIds` 最多 1000 个、空集合不匹配、不能有空白或含孤立代理项的 ID，只取顶层 `TopLevelOnly`，关键字 `Keyword` 匹配实例标题或关联 ID，排序项 `Sorts` 最多 5 项、空时创建时间降序） |
| `IActivity`、`IResumableActivity`、`ICompensableActivity`、`ActivityContext`、`ActivityResumeContext`、`ActivityOutcome`、`ActivityOutgoing`、`ActivityDescriptor`、`ActivityInputDescriptor`、`ActivityRegistry` | 活动契约、执行上下文、返回值、出边模式与设计器描述符 |
| `WorkflowInstanceView`、`WorkflowNodeInstanceView` | 交给活动、结果处理器与指派规则的实例与节点实例只读视图 |
| `ActivityTypes` 与 `StartActivity`、`UserTaskActivity`、`HttpActivity` 等 | 内置活动的类型名与属性名常量 |
| `WorkflowHttpClient` | `Http` 活动用的 HTTP 客户端（单例，可替换；缺省的过[出站地址策略](/security/outbound)）；`SendAsync(request, ct)` 不另计时，超时由活动按引擎时钟落成令牌传进来、按令牌归因 |
| `IWorkflowOutcomeHandler`、`WorkflowOutcomeContext` | `End` 节点带结果时、结束实例之前调用 |
| `IWorkflowTaskService`、`WorkflowTaskServiceExtensions`、`UserTask`、`UserTaskQuery`、`UserTaskPage`、`UserTaskCompletion`、`UserTaskTransfer`、`UserTaskAddition`、`UserTaskClaim`、`UserTaskRelease`、`UserTaskReturn`、`UserTaskUrge`、`UserTaskRemoval`、`UserTaskRevocation`、`UserTaskResubmission`、`UserTaskCompletionPolicy`、`UserTaskOutcomes` | 用户任务；`QueryAsync` 的过滤（含关键字 `Keyword`：任务标题、实例标题、定义名或关联 ID）、排序与分页下推到存储，返回 `UserTaskPage { Items, Total }`，`Take` 最大 1000，越界是 `WORKFLOW_VALIDATION_002` |
| `IWorkflowSimulator`、`WorkflowSimulationRequest`、`WorkflowSimulation`、`WorkflowSimulationStep`、`WorkflowSimulationEnd` | 推演：按变量与假定的结果走出路径与每个用户任务的指派人，不建实例（见[推演](/workflow/definitions#推演)） |
| `IWorkflowExternalTaskService`、`ExternalTask`、`ExternalTaskCompletion`、`ExternalTaskFailure`、`ExternalTaskLockExtension` | 外部任务 |
| `IAssigneeProvider`、`AssigneeRule`、`AssigneeResolution`、`AssigneeRuleTypes`、`EmptyAssigneeStrategy` | 指派规则；内置 `User`、`Starter`、`Expression` |
| `IWorkflowExpressionEvaluator`、`WorkflowExpressionEvaluator`、`ExpressionScope` | 表达式：`Evaluate` 返回 `Result<Maybe<JsonNode>>`、`EvaluateCondition`、`Render`、`Validate` |
| `WorkflowVariables` | `JsonObject` 变量的视图与类型化读取（`Get<T>`、`TryGet<T>`） |
| `IWorkflowDefinitionStore`、`IWorkflowInstanceStore`、`IWorkflowBookmarkStore`、`IWorkflowTransaction`、`IWorkflowInstanceLock` | Provider 契约，见[写自己的 Provider](#写自己的-provider) |
| `DueBookmarkPoller`、`WorkflowOptions` | 到期书签轮询与保留期清理（应用不在服务状态的周期什么也不做、不记告警，周期中途进入排空即停下、不告警；手动的 `PollOnceAsync` / `HousekeepAsync` 照实告警）；引擎选项 |
| `WorkflowTopics`、`WorkflowEventData` | `workflow.*` 事件；`AddMessageDataSchema(WorkflowTopics.…, dataSchema)` 或配置节 `XiHan:Messaging:DataSchemas` 登记了数据模式的主题，引擎与 `PublishEvent` 活动发布的信封带上 `dataschema` |
| `WorkflowErrors`、`WorkflowMessages`、`WorkflowStatusMessages`、`WorkflowCapabilities` | 错误码、消息键（目录 `workflow`，故障原因也是消息键，`WorkflowFault.Localize()` / `ToError()` 按调用方的区域本地化）、状态的展示名、能力 ID |

`WorkflowServiceCollectionExtensions` 提供 `AddActivity<TActivity>`、`AddAssigneeProvider<TProvider>`、`AddWorkflowOutcomeHandler<THandler>`，以及给 Provider 用的 `AddWorkflowEngine(options)`。`AddWorkflowEngine` 把引擎、目录、任务服务、外部任务服务、推演与校验器注册为作用域服务，表达式求值器、轮询器与 `WorkflowHttpClient` 注册为单例，并登记全部内置活动。

### 行为与限制

- 校验失败返回 `WORKFLOW_VALIDATION_001`，`details.errors` 列出全部问题（每条一个 `SchemaViolation`：定义 JSON 里的路径、消息键与参数，宿主写成 Problem Details 的字段级 `errors` 并按调用方区域翻译）；创建草稿不校验，发布与启动时校验。
- 按名字启动取最新的已发布版本；发布新版本不改变旧版本状态，已在跑的实例留在原版本，用 `MigrateAsync` 迁移（只迁到同一名字空间里的同名版本）。
- 分区隔离：平台一个分区、每个租户一个分区，调用只看得到、改得动自己分区的定义、实例与书签，别的分区的按不存在处理；平台与租户对等，平台也看不到租户的。没有全局定义：名字与版本号在分区里编号，按名字解析只在自己的分区里找。`WorkflowStartRequest` 与 `WorkflowInstanceQuery` 没有租户字段，分区取当前调用。
- 事务：在调用里加入调用方的事务，业务回滚时引擎写入一起回滚；只读调用里写入在执行活动之前返回 `PERSISTENCE_UNEXPECTED_001`；在调用之外自己开调用，应用不在服务状态时 `WORKFLOW_UNAVAILABLE_001`。事件经作用域的 `IMessagePublisher` 在事务里发出，装配了发件箱才随事务提交；没有装配消息能力时不发布，发布失败只记日志。
- 一个波次最多执行 `MaxNodeExecutionsPerBurst` 个节点；子流程最深 `MaxSubWorkflowDepth` 层；表达式缓存满了整体清空。活动的取消令牌是调用的令牌，取消即回滚。
- 启动带关联 ID 且 `ReusePolicy` 不是 `AllowDuplicate` 时，查重与写入在同一把锁里（锁键由分区、定义名与关联 ID 推出），并发启动同一关联 ID 也只建一个实例。
- 内置活动的类型、属性与出边见[内置活动](/workflow/activities#内置活动)；书签种类：用户任务、定时、信号、子流程、重试、节点超时、外部任务、提醒、实例级超时、定义级定时、等补送的子流程回调。不提供 `Script` 活动与 BPMN XML 导入。
- 表达式（RFC-0021「表达式」）：最长 4000，嵌套最多 64 层，`+` 拼出的字符串与模板渲染出的文本都不超过 4194304，一次求值的工作量不超过 16777216；未知的根变量是表达式错误（`WORKFLOW_VALIDATION_003`），null 结果是成功的无值；数字是十进制定点数，`upper` / `lower` 取 Unicode 简单大小写映射。细节见[表达式](/workflow/activities#表达式)。
- `Http` 活动的地址由流程定义给出，不可信：缺省的 `WorkflowHttpClient` 过出站地址策略，只能连公网地址，重定向的目标同样检查；超时按引擎的 `TimeProvider` 计时、按令牌归因，见 [Http 活动](/workflow/activities#http-活动)。
- 故障：实例与节点实例的 `WorkflowFault` 存错误码、消息键、参数与内层原因，不存渲染好的文案；展示用 `Localize()`，返回给调用方用 `ToError()`，见[故障原因的展示](/workflow/activities#故障原因的展示)。
- 轮询器每个周期覆盖平台与租户目录（`ITenantStore`，装配了多租户时）里启用的每个租户，逐个分区开调用；周期中途进入排空的，下一个失败的分区调用就让周期停下，剩下的分区不再调用、不告警。没有 `worker` 角色的节点不起轮询循环。

### 错误码

`WorkflowErrors` 的全部错误码。消息模板在消息目录 `workflow` 里，十种区域都有译文。

| 错误码 | 含义 |
| --- | --- |
| `WORKFLOW_VALIDATION_001` | 定义不合法，`details.errors` 列出全部问题 |
| `WORKFLOW_VALIDATION_002` | 启动或操作的输入不合法（HTTP 400）：缺必填变量、子流程深度超限、任务结果不允许、跳转目标不存在、迁移目标不兼容、任务查询缺条件或分页越界、实例查询的分页、关联 ID 集合或清理的条数越界、启动与信号的关联 ID 有孤立的代理项（`workflow.instance.correlation_invalid`）、启动与实例查询的发起人有孤立的代理项（`workflow.instance.starter_invalid`）、实例查询的关联 ID 有空白或孤立的代理项、定义查询的分页越界、定义与实例查询的排序项不合法、减签的人不可减或减后立即得出结论、重新提交任务做别的操作或对别的任务重新提交、退回发起人同时给了目标节点或实例没有发起人、推演假定的结果不在允许范围 |
| `WORKFLOW_VALIDATION_003` | 表达式语法不合法或求值失败 |
| `WORKFLOW_NOTFOUND_001` | 定义不存在、没有已发布版本或在别的分区 |
| `WORKFLOW_NOTFOUND_002` | 实例不存在或在别的分区 |
| `WORKFLOW_NOTFOUND_003` | 书签（用户任务、外部任务）不存在或在别的分区；撤销时操作者在节点实例上没有可撤销的一票 |
| `WORKFLOW_NOTFOUND_004` | 活动类型或指派规则类型未登记 |
| `WORKFLOW_CONFLICT_001` | 实例状态不允许该操作 |
| `WORKFLOW_CONFLICT_002` | 定义状态不允许该操作 |
| `WORKFLOW_CONFLICT_003` | 书签不可恢复：实例不在运行中、键不匹配，或用户任务与外部任务的书签直接经引擎恢复（要经任务服务与外部任务服务） |
| `WORKFLOW_CONFLICT_004` | 指派人已在任务上，或任务已被认领 |
| `WORKFLOW_CONFLICT_005` | 同一关联 ID 下已有未结束的实例（`RejectActive`） |
| `WORKFLOW_CONFLICT_006` | 不能撤销：节点之后已经有人办理，或撤销后节点的结论不变 |
| `WORKFLOW_DENIED_001` | 操作者不是任务的指派人 |
| `WORKFLOW_DENIED_002` | 工作者没有持有外部任务的锁，或锁已过期 |
| `WORKFLOW_TIMEOUT_001` | 等工作流的锁超时：锁键是实例 ID、定义 ID（定时启动、目录改写已有定义）或重用策略查重的派生键；消息键 `workflow.lock.timeout`，参数 `id` 是锁键。按错误码判断，不按文案匹配 |
| `WORKFLOW_UNAVAILABLE_001` | 工作流存储不可达；或引擎在调用之外被调用时应用不在服务状态 |
| `WORKFLOW_UNAVAILABLE_002` | 工作流存储容量已满 |
| `WORKFLOW_UNEXPECTED_001` | 活动抛出未处理异常，或引擎内部故障（波次上限、死汇合） |

只读调用里调用写入操作时返回的是持久化的错误码 `PERSISTENCE_UNEXPECTED_001`（操作实现的缺陷，HTTP 500），见 [Persistence.Abstractions](/packages/persistence-abstractions#错误码)。

## 进阶与大型项目

- **类库分层**：业务活动、指派规则与结果处理器放在只引用本包的类库里，宿主再选 Provider；测试时用 InMemory 跑同一套活动。
- **把定义当代码管理**：构造器写的定义放在同一类库里，CI 里对每个定义调 `WorkflowDefinitionValidator.Diagnose` 断言为空，比等到发布时报错早。
- **限额按租户用户的上限来定**：流程定义由租户编辑时，`MaxHttpTimeoutSeconds`、`MaxForEachItems`、`MaxVariablesBytes`、`MaxSubWorkflowDepth` 决定一个定义最多能占多少锁时间、子实例与存储，按业务能接受的最坏情况收紧。
- **锁超时**：`LockTimeoutSeconds` 是并发操作同一实例时的最长等待；活动里调慢的外部服务会拉长持锁时间，别的请求等超时得到 `WORKFLOW_TIMEOUT_001`。慢工作交给外部任务。
- **清理与监控**：`RetentionDays` 打开自动清理；订阅 `workflow.instance.faulted`、`workflow.node.faulted` 告警。

## 扩展与二次开发

### 扩展点

| 扩展点 | 登记 | 说明 |
| --- | --- | --- |
| `IActivity` / `IResumableActivity` / `ICompensableActivity` | `AddActivity<T>(type, outgoing, descriptor)` | 自定义节点类型，见[写自己的活动](/workflow/activities#写自己的活动) |
| `IAssigneeProvider` | `AddAssigneeProvider<T>()` | 自定义指派规则类型，同一 `RuleType` 只能有一个 Provider，重复时解析指派抛 `ArgumentException` |
| `IWorkflowOutcomeHandler` | `AddWorkflowOutcomeHandler<T>()` | 带结果的 `End` 节点结束实例之前调用 |
| `WorkflowHttpClient` | 装配前登记自己的实例 | 代理、认证、出站策略 |
| 存储、事务、实例锁 | Provider 特性里登记 | 见下文 |

### 写自己的 Provider

Provider 是一个提供 `workflow.execution@1` 的特性：被选中时登记五个契约的实现，调用 `AddWorkflowEngine` 装配引擎，启动时驱动 `DueBookmarkPoller`。

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Storage;

public sealed class MyWorkflowFeature : IHostedFeature
{
    private bool _selected;
    private DueBookmarkPoller? _poller;

    public Manifest Manifest { get; } = new()
    {
        Id = "acme.workflow.mongo",
        Package = "Acme.Workflow.Mongo",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(WorkflowCapabilities.Execution, WorkflowCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions { Config = new ConfigContribution(WorkflowOptions.ConfigurationSection) },
        Entry = typeof(MyWorkflowFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.Services.AddMessageCatalog(WorkflowMessages.Catalog);
        if (!context.Node.IsSelectedFor(WorkflowCapabilities.Execution))
        {
            return;
        }

        _selected = true;
        // 只实现存储、事务与实例锁；引擎、目录、任务服务、内置活动与轮询器都由 AddWorkflowEngine 装配
        context.Services.TryAddScoped<IWorkflowDefinitionStore, MyDefinitionStore>();
        context.Services.TryAddScoped<IWorkflowInstanceStore, MyInstanceStore>();
        context.Services.TryAddScoped<IWorkflowBookmarkStore, MyBookmarkStore>();
        context.Services.TryAddScoped<IWorkflowTransaction, MyTransaction>();
        context.Services.TryAddSingleton<IWorkflowInstanceLock, MyInstanceLock>();
        context.Services.AddWorkflowEngine(WorkflowOptions.FromConfiguration(context.Configuration));
    }

    public Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        // 到期书签（定时、超时、重试、提醒、定时启动）靠轮询器推进；没有 worker 角色的节点它自己不起循环
        // 被别的 Provider 顶替时不起轮询
        _poller = _selected ? services.GetService<DueBookmarkPoller>() : null;
        return _poller?.StartAsync(TimeSpan.FromSeconds(1), 100, cancellationToken) ?? Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_poller is not null)
        {
            await _poller.StopAsync(cancellationToken);
            _poller = null;
        }
    }
}
```

五个契约要实现的成员与要点：

| 契约 | 成员 | 要点 |
| --- | --- | --- |
| `IWorkflowDefinitionStore` | `FindAsync`（按 ID、按名字加版本）、`FindManyAsync`、`FindLatestPublishedAsync`、`MaxVersionAsync`、`ListAsync`、`ListSummariesAsync`、`CountAsync`、`SaveAsync`、`DeleteAsync` | 名字与版本号在分区里唯一；定义列表的过滤、排序、分页与计数在存储里做 |
| `IWorkflowInstanceStore` | `FindAsync`、`FindManyAsync`、`ListAsync`、`CountAsync`、`SaveAsync`、`DeleteAsync`、`FindNodeInstanceAsync`、`NodeInstancesAsync`、`SaveNodeInstancesAsync` | 删实例级联删节点实例；节点实例按开始时间升序、同刻按创建顺序返回（补偿按它逆序） |
| `IWorkflowBookmarkStore` | `FindAsync`、`FindManyAsync`、`ByInstanceAsync`、`DueAsync`、`ByKindAndKeyAsync`、`BySignalAsync`、`AvailableAsync`、`ListUserTasksAsync`、`CountUserTasksAsync`、`SaveAsync`、`DeleteAsync`、`DeleteByInstanceAsync` | `DueAsync` 按到期时间限量取；`AvailableAsync` 给外部任务领取下推条数；待办查询只取运行中实例的用户任务书签 |
| `IWorkflowTransaction` | `IsActive`、`EnsureWritable()` | 能不能加入调用方的事务；只读调用里写入返回 `PERSISTENCE_UNEXPECTED_001` |
| `IWorkflowInstanceLock` | `AcquireAsync(instanceId)` | 返回释放用的 `IAsyncDisposable`；等待超过 `LockTimeout` 返回 `WORKFLOW_TIMEOUT_001`；不可重入；多实例部署要跨进程互斥 |

共同规则：

- 每个方法的第一个参数是分区 `tenantId`（空为平台），只读写这个分区；写入的记录的 `TenantId` 不等于它时抛 `ArgumentException`。
- 写入按批量、不做乐观并发：引擎在实例锁里写，锁就是串行化手段。
- 存储不可达返回 `WORKFLOW_UNAVAILABLE_001`，容量已满返回 `WORKFLOW_UNAVAILABLE_002`；读出的对象是快照，调用方改了也不影响存储里的。
- 存储在作用域里解析：要加入调用方工作单元的实现按作用域注册（数据库实现即如此），内存实现是单例。

### 跑一致性套件

`XiHan.Framework.Workflow.Conformance` 提供三个抽象测试类：存储套件 `WorkflowStoreConformance`、引擎套件 `WorkflowEngineConformance`、任务套件 `WorkflowTaskConformance`。在测试项目里继承它们、启动装配了自己 Provider 的测试宿主，套件里的用例原样跑一遍（下面以内存实现为例，换成自己的特性即可）：

```csharp
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Conformance.Engine;
using XiHan.Framework.Workflow.Conformance.Storage;
using XiHan.Framework.Workflow.InMemory;

public sealed class MyWorkflowStoreConformanceTests : WorkflowStoreConformance
{
    protected override async Task<WorkflowStoreHost> StartAsync()
    {
        var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryWorkflowFeature>());
        return new WorkflowStoreHost(host.Services, host);
    }
}

public sealed class MyWorkflowEngineConformanceTests : WorkflowEngineConformance
{
    protected override async Task<WorkflowEngineHost> StartAsync(Action<IServiceCollection> configure, IEnumerable<KeyValuePair<string, string?>>? configuration = null)
    {
        // 锁超时调短，并发用例不必等满缺省的 10 秒
        var settings = new List<KeyValuePair<string, string?>> { new($"{WorkflowOptions.ConfigurationSection}:LockTimeoutSeconds", "2") };
        settings.AddRange(configuration ?? []);
        var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryWorkflowFeature>(), settings, configure);
        var poller = host.Services.GetRequiredService<DueBookmarkPoller>();
        // 套件经这个委托逐轮推进到期书签
        return new WorkflowEngineHost(host.Services, ct => poller.PollOnceAsync(100, ct), host);
    }
}
```

`WorkflowTaskConformance` 的 `StartAsync` 与引擎套件相同。两个内置实现都通过这三个套件，见[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 只引用了本包，注入 `IWorkflowEngine` 失败

本包只有契约与引擎，引擎由 Provider 的 `AddWorkflowEngine` 装配。装配 `Workflow.InMemory`（`Profiles.Full` 已含）或 `Workflow.Database`。

### 自定义活动的类型名有什么限制

`ActivityType` 的文法是 `^[A-Za-z][A-Za-z0-9._-]{0,63}$`。同一类型名登记两个不同的类，登记时抛 `ArgumentException`；同一个类重复登记忽略。所以不能与内置活动同名，建议带应用前缀，如 `Acme.Sms`。

### 等锁报 `WORKFLOW_TIMEOUT_001`，怎样区分是哪把锁

看错误参数 `id`：实例 ID、定义 ID 或重用策略查重的派生键。不要按文案匹配，按错误码判断。

### 想在测试里让定时与超时立刻到期

推进注入的 `TimeProvider`（如 `FakeTimeProvider`），再调 `DueBookmarkPoller.PollOnceAsync(batchSize, ct)` 手动跑一轮；不用等真实时间。

## 延伸阅读

- [定义与发布](/workflow/definitions)、[实例与用户任务](/workflow/instances)、[活动与扩展](/workflow/activities)
- [Workflow.InMemory](/packages/workflow-inmemory)、[Workflow.Database](/packages/workflow-database)
- [Scheduling.Abstractions](/packages/scheduling-abstractions)（cron 文法）、[Conformance](/packages/conformance)
- [流程设计器](https://flow.docs.xihanfun.com)
- 规范：RFC-0021《工作流：持久化执行》
