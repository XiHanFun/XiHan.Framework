来源：https://framework.docs.xihanfun.com/packages/workflow-inmemory

# XiHan.Framework.Workflow.InMemory

工作流的默认实现，提供 `workflow.execution@1`：有界内存的定义、实例与书签存储，进程内实例锁，单进程轮询到期书签。零外部基础设施，适用于单实例部署、开发与测试；`Profiles.Full` 已经包含它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Workflow.InMemory` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `workflow.execution@1`（`role: default`）；依赖 `kernel.hosting@1` |
| 特性入口 | `InMemoryWorkflowFeature`（清单 ID `xihan.workflow.inmemory`） |
| 配置节 | `XiHan:Workflow`（引擎选项）、`XiHan:Workflow:InMemory` |
| 依赖 | `XiHan.Framework.Workflow.Abstractions`、`XiHan.Framework.Persistence.Abstractions`（只读拒绝的错误码与消息键）；无第三方依赖 |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概念

引擎、定义目录、任务服务与内置活动都来自 [Workflow.Abstractions](/packages/workflow-abstractions)，本包只实现存储、事务与实例锁：

| 类型 | 做法 |
| --- | --- |
| `InMemoryWorkflowDefinitionStore`、`InMemoryWorkflowInstanceStore`、`InMemoryWorkflowBookmarkStore` | 有界内存表（单例），按分区（平台、每个租户一个）存放；保存与返回都是深拷贝，调用方改不到存储里的对象；容量满时写入返回 `WORKFLOW_UNAVAILABLE_002`，不淘汰旧数据 |
| `InMemoryWorkflowInstanceLock` | 每个实例一个进程内信号量，没人用时回收；等待超过 `LockTimeout` 返回 `WORKFLOW_TIMEOUT_001` |
| `InMemoryWorkflowTransaction` | 在调用里即可加入，但没有事务：写入立即生效，调用方回滚不撤销；只读的调用里写入以 `PERSISTENCE_UNEXPECTED_001` 拒绝 |

特性被能力求解选中提供 `workflow.execution` 时，把契约指向本包的实现并调用 `AddWorkflowEngine`；被 [Workflow.Database](/packages/workflow-database) 顶替时只注册本包自己的具体类型。

与数据库实现的语义一致（同一组一致性套件），差别只在状态放在哪、写入是否随调用方提交：

> 图：同一个「写申请并发起流程」的操作：内存实现的写入立即生效，业务回滚后流程还在；数据库实现的写入加入调用方的工作单元，随业务一起提交或回滚

取舍：

- **零依赖，启动即用**：不要数据库、不用建表，单元测试与本地开发直接装配。
- **不持久化**：进程重启后定义、实例、书签全部丢失；代码里的定义每次启动要重新建并发布。
- **不跨进程**：实例锁只在本进程内互斥，部署多个实例时各用各的内存，彼此看不到对方的定义与实例。
- **没有事务**：要求「写申请并发起流程」原子的业务用数据库实现。
- **有容量上限**：满了写入失败而不是淘汰，长期运行要打开保留期清理。

## 快速开始

```bash
dotnet add package XiHan.Framework.Workflow.InMemory
```

`Profiles.Full` 已经装配本包；用别的组合时显式装配。下面接在[第一个应用](/getting-started/first-app)上，用一个端点按需发布并启动问候流程：

```csharp
using System.Text.Json.Nodes;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Primitives;
using XiHan.Framework.Profiles.Minimal;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.InMemory;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddScoped<Greetings>();

builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature<InMemoryWorkflowFeature>());   // 定义、实例、书签存储与引擎

var app = builder.Build();
app.UseXiHan();

app.MapPost("/greetings/{name}", async (string name, Greetings greetings, CancellationToken cancellationToken) =>
{
    var started = await greetings.StartAsync(name, cancellationToken);
    return started.TryGetValue(out var text) ? text : started.Error!.Code;
});

app.Run();

public sealed class Greetings(IWorkflowDefinitionCatalog catalog, IWorkflowEngine engine)
{
    private static readonly WorkflowName Name = new("demo.greeting");

    public async ValueTask<Result<string>> StartAsync(string name, CancellationToken cancellationToken)
    {
        // 内存实现重启即丢失定义：没有已发布版本时建一份并发布
        var published = await catalog.FindPublishedAsync(Name, null, cancellationToken);
        if (!published.TryGetValue(out var existing))
        {
            return Result.Failure<string>(published.Error!);
        }

        if (!existing.HasValue)
        {
            var draft = await catalog.CreateAsync(Define(), cancellationToken);
            if (!draft.TryGetValue(out var created))
            {
                return Result.Failure<string>(draft.Error!);
            }

            var publish = await catalog.PublishAsync(created.Id, cancellationToken);
            if (publish.IsFailure)
            {
                return Result.Failure<string>(publish.Error!);
            }
        }

        var instance = await engine.StartAsync(new WorkflowStartRequest { Name = Name, Variables = new JsonObject { ["name"] = name } }, cancellationToken);
        return instance.TryGetValue(out var started)
            ? Result.Success($"{started.Status} {started.Variables["greeting"]?.GetValue<string>()}")
            : Result.Failure<string>(instance.Error!);
    }

    private static WorkflowDefinition Define() => WorkflowDefinitionBuilder.Create(Name)
        .AddVariable("name", required: true)
        .AddStart()
        .AddNode("greet", new ActivityType(ActivityTypes.SetVariable), configure: node => node
            .WithProperty(SetVariableActivity.ExpressionsProperty, new JsonObject { ["greeting"] = "'hello ' + upper(name)" }))
        .AddEnd()
        .AddTransition("start", "greet").AddTransition("greet", "end")
        .Build();
}
```

```bash
curl -X POST http://localhost:5000/greetings/ada
# Completed hello ADA
```

流程没有等待节点，`StartAsync` 在第一个波次就走到了 `End`。重启进程后第一次调用会重新建并发布 `demo.greeting` 的 1 号版本。

## 详细用法

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Workflow:InMemory:MaxDefinitions` | 整数 ≥ 1 | 1000 | 定义（所有版本）上限 |
| `XiHan:Workflow:InMemory:MaxInstances` | 整数 ≥ 1 | 10000 | 实例上限 |
| `XiHan:Workflow:InMemory:MaxNodeInstances` | 整数 ≥ 1 | 100000 | 节点实例上限 |
| `XiHan:Workflow:InMemory:MaxBookmarks` | 整数 ≥ 1 | 100000 | 书签上限 |
| `XiHan:Workflow:InMemory:PollIntervalSeconds` | 正数 | 1 | 到期书签的轮询周期 |
| `XiHan:Workflow:InMemory:BatchSize` | 整数 ≥ 1 | 100 | 每次轮询最多恢复的书签数 |

值写错即启动失败：解析不了抛 `ArgumentException`，超出取值范围抛 `ArgumentOutOfRangeException`，消息带出配置键与原值。引擎选项（锁超时、波次上限、子流程深度、保留期等）在 `XiHan:Workflow`，见 [Workflow.Abstractions](/packages/workflow-abstractions#配置)。

```json
{
  "XiHan": {
    "Workflow": {
      "RetentionDays": 30,
      "InMemory": { "MaxInstances": 10000, "PollIntervalSeconds": 1, "BatchSize": 100 }
    }
  }
}
```

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `InMemoryWorkflowFeature` | 特性：注册存储与锁，被选中时装配引擎；启动与停止轮询器 |
| `InMemoryWorkflowDefinitionStore` | `IWorkflowDefinitionStore` 实现 |
| `InMemoryWorkflowInstanceStore` | `IWorkflowInstanceStore` 实现 |
| `InMemoryWorkflowBookmarkStore` | `IWorkflowBookmarkStore` 实现 |
| `InMemoryWorkflowTransaction` | `IWorkflowTransaction` 实现 |
| `InMemoryWorkflowInstanceLock` | `IWorkflowInstanceLock` 实现 |
| `InMemoryWorkflowOptions` | 容量、轮询周期与批量 |

### 轮询

特性启动时按 `PollIntervalSeconds` 起 `DueBookmarkPoller` 的循环，每次取 `BatchSize` 条到期书签逐条恢复；应用不在服务状态（启动中、排空中）的周期什么也不做、不记告警；停止时等进行中的轮询结束。分角色部署时只有承担 `worker` 角色的节点起循环。

测试里想立即推进定时与超时，推进注入的 `TimeProvider` 后从容器取 `DueBookmarkPoller` 手动轮询一次：

```csharp
using XiHan.Framework.Workflow.Abstractions.Engine;

public sealed class WorkflowClock(DueBookmarkPoller poller)
{
    // 返回本次恢复的书签数
    public ValueTask<int> TickAsync(CancellationToken cancellationToken) => poller.PollOnceAsync(100, cancellationToken);
}
```

### 事务与只读调用

- 没有事务：引擎的写入立即生效，调用方回滚不撤销；实例锁照样持有到调用的服务作用域结束。
- 只读的调用（操作契约只读：`get` / `list` 或声明了只读）里，引擎、任务服务、定义目录的写入在取锁、执行活动之前返回 `PERSISTENCE_UNEXPECTED_001`（HTTP 500），与数据库实现相同。不需要装持久化，特性自己登记持久化的消息目录，拒绝的消息照样翻译。

### 查询与排序

- 待办查询由书签存储与实例存储连接完成（先筛书签，再取运行中实例的定义名、标题与关联 ID），分页与计数在内存里做；两步之间没有事务。
- 定义列表与实例列表的排序项 `Sorts` 在内存里做：文本按序数比较（区分大小写，大写字母排在小写之前；数据库按列的排序规则，结果可能不同），状态按生命周期的先后，没发布的定义与没结束的实例的空时间当作最小，标题按前 256 个字符；接上次序键（定义：名字升序、版本降序；实例：创建时间降序、写入先后降序）即是全序，分页不重不漏。

### 行为与限制

- 进程重启后，定义、实例、书签全部丢失。
- 容量满时写入失败（`WORKFLOW_UNAVAILABLE_002`），不会淘汰旧实例；长期运行的应用配置 `XiHan:Workflow:RetentionDays` 自动清理已结束的实例。
- 按分区存放，平台与租户互不可见，与数据库实现语义一致。
- 本包不注册健康项。
- 通过 `Workflow.Conformance` 的存储、引擎与任务套件。

## 进阶与大型项目

- **只用在单实例**：部署两个以上实例时，同一个流程的任务、定时、信号只在建它的那个进程里，负载均衡把请求打到另一台就是 `WORKFLOW_NOTFOUND_002`。多实例一律换 [Workflow.Database](/packages/workflow-database)。
- **测试与生产用同一套活动**：业务活动、指派规则与定义放在只引用抽象包的类库里，测试宿主装配本包，生产宿主装配数据库实现；两者通过同一组一致性套件，行为一致。
- **定义在启动或部署时发布**：快速开始里按需发布只为演示；正式应用在部署流程里（或一个受控的管理接口里）发布，避免并发的首次调用各建一个版本。
- **按业务量收紧容量**：`MaxInstances`、`MaxBookmarks` 是整个进程所有分区共用的上限，演示或开发环境给租户开放时按租户数估算，并打开 `RetentionDays`。
- **集成测试控时间**：用 `FakeTimeProvider` 替换 `TimeProvider`，推进时钟后 `PollOnceAsync` 一次，不必等真实时间。

## 扩展与二次开发

本包没有自己的扩展点：活动、指派规则、结果处理器与 `WorkflowHttpClient` 在 [Workflow.Abstractions](/packages/workflow-abstractions#扩展点) 登记，对内存实现与数据库实现同样生效。要换存储（文档库、键值库）时不要改本包，照[写自己的 Provider](/packages/workflow-abstractions#写自己的-provider)实现五个契约并跑一致性套件；本包的源码可以当作最小的参考实现。

## 常见问题

### 重启后定义与待办都没了

内存实现不持久化。代码里的定义每次启动重新建并发布；需要保留实例与待办换 [Workflow.Database](/packages/workflow-database)。

### 写入报 `WORKFLOW_UNAVAILABLE_002`

容量满了。调大 `XiHan:Workflow:InMemory` 下对应的上限，或配置 `XiHan:Workflow:RetentionDays` 让已结束的实例按期清理；内存实现不会自己淘汰旧数据。

### 业务回滚了，流程实例还在

内存实现没有事务，引擎的写入立即生效。要让业务行与流程一起提交或回滚，换数据库实现，并让二者在同一个操作调用里。

### 两个实例的待办列表不一样

每个进程一份内存，彼此看不到。多实例部署换数据库实现。

### 列表的排序与数据库环境不一样

内存实现的文本按序数比较（区分大小写），数据库按列的排序规则。要两边一致，数据库用二进制或区分大小写的排序规则，见 [Workflow.Database](/packages/workflow-database#推荐的排序规则)。

## 延伸阅读

- [定义与发布](/workflow/definitions)、[实例与用户任务](/workflow/instances)、[活动与扩展](/workflow/activities)
- [Workflow.Abstractions](/packages/workflow-abstractions)、[Workflow.Database](/packages/workflow-database)
- [Profiles.Full](/packages/profiles-full)、[一致性套件与门禁](/testing/conformance)
- [流程设计器](https://flow.docs.xihanfun.com)
- 规范：RFC-0021《工作流：持久化执行》
