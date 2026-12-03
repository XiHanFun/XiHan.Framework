来源：https://framework.docs.xihanfun.com/packages/workflow-database

# XiHan.Framework.Workflow.Database

工作流的数据库 Provider，提供 `workflow.execution@1`。定义、实例、节点实例与书签存放在应用的关系库里，在调用方的工作单元里经 `persistence.relational@1` 的仓储读写，随业务提交或回滚；租户的记录随租户分库。实例锁与到期书签轮询的领导权都是平台库同一张表里的租约行，多个节点共用。适用于多实例部署，以及实例需要跨进程重启保留的场景。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Workflow.Database` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `workflow.execution@1`（`role: provider`）；依赖 `kernel.hosting@1`、`persistence.relational@1`；可选依赖 `multitenancy.context@1` |
| 特性入口 | `DatabaseWorkflowFeature`（清单 ID `xihan.workflow.database`） |
| 配置节 | `XiHan:Workflow`（引擎选项）、`XiHan:Workflow:Database` |
| 依赖 | `XiHan.Framework.Workflow.Abstractions`、`XiHan.Framework.Persistence.Abstractions`、`XiHan.Framework.MultiTenancy.Abstractions`；不引用数据库驱动 |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概念

引擎仍在 [Workflow.Abstractions](/packages/workflow-abstractions) 里，本包实现三个存储、事务与实例锁契约并驱动轮询：

| 组件 | 做法 |
| --- | --- |
| 三个存储（`Storage.DatabaseWorkflowDefinitionStore` 等） | 作用域服务；在所在作用域的工作单元里经仓储读写，不经管道、不自己提交。分区为空读写平台表，否则读写租户表；分区必须等于工作单元的租户 |
| 事务 `DatabaseWorkflowTransaction` | 在调用里且 Transaction 阶段已开启工作单元时可加入；只读工作单元里写入返回 `PERSISTENCE_UNEXPECTED_001` |
| 实例锁 | 租约式分布式锁：插入行即拿到；过期的行按并发戳接管；未过期就等待（50 毫秒起每次翻倍、封顶 500 毫秒），超过 `LockTimeout` 返回 `WORKFLOW_TIMEOUT_001`；持有期间每三分之一租约续约一次；释放只删自己的行。每一步在根提供者的新作用域里开可写工作单元自己提交，不经管道 |
| 轮询 | 每个周期先拿或续资源 `workflow.poller` 的租约（全局一份），持有时才逐个分区（平台与租户目录里启用的租户）轮询到期书签，到了维护周期按保留期清理；应用不在服务状态（启动中、排空中）的周期不拿也不续，持有就立即释放，另一个在服务的实例下个周期接手；没有 `worker` 角色的节点不起循环、从不拿领导权 |

> 图：实例、书签随调用方的工作单元提交；租约行在自己的工作单元里立即提交，别的节点马上看得见，实例锁持有到业务事务结束之后才释放

存储加入调用方的工作单元，租约行不加入：引擎把取得的实例锁持有到调用的服务作用域结束（事务提交或回滚之后）才释放，别的节点拿到锁时读到的一定是提交后的状态；租约行自己提交，别的节点立刻看得见、不随业务回滚。轮询的领导权只为节省资源：多个节点同时轮询也不会重复执行，到期书签的恢复由实例锁串行化。

每张表是过滤与排序用的列加一列整份模型的 JSON 文档（`Document`）。实例、节点实例与书签另有写入序号 `Sequence`，首次写入时分配、替换时保留，作同一时刻排序的次关键字（UUID v7 只到毫秒单调，不能当写入顺序用）。数据按分区落表：租户分区的四张表实现 `IMultiTenant`，持久化按工作单元的租户写入与过滤，租户有独立库时落它的分片连接；平台分区是四张 `Platform*` 表，没有租户列，落平台库。平台与租户互不可见。

### 与其他实现的取舍

| | Workflow.InMemory | Workflow.Database |
| --- | --- | --- |
| 跨重启保留 | 否 | 是 |
| 多实例 | 否，各进程各一份 | 是，任一节点推进任一实例 |
| 与业务事务 | 写入立即生效 | 随调用方提交或回滚 |
| 外部依赖 | 无 | 关系库与一个持久化 Provider，表结构由应用管理 |
| 每次操作的代价 | 内存读写 | 租约行的插入与删除各一次提交，加上业务事务里的读写 |

开发、测试与演示用 [Workflow.InMemory](/packages/workflow-inmemory) 即可；多实例部署，或单实例但要求重启后实例、待办与定时继续有效，用本包。

## 快速开始

```bash
dotnet add package XiHan.Framework.Workflow.Database
dotnet add package XiHan.Framework.Persistence.SqlSugar
```

装配一个持久化 Provider 和本包，接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上；装配后顶替默认的 `Workflow.InMemory`：

```csharp
using SqlSugar;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Workflow.Database;

builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    }))
    .UseFeature<DatabaseWorkflowFeature>());
```

连接串来自绑定 `db`（`XiHan:Bindings:db`），持久化 Provider 的写法见[持久化](/persistence/overview)。开发库可以打开 `XiHan:Persistence:SqlSugar:InitTables` 让它建表；生产库的表结构由迁移脚本管理。用 EF Core 的应用在自己的 `DbContext` 里登记九个实体（四张租户表、四张平台表、租约表），并给 `Document` 列用长文本类型：

```csharp
using Microsoft.EntityFrameworkCore;
using XiHan.Framework.Persistence.EntityFrameworkCore;
using XiHan.Framework.Workflow.Database.Entities;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // 租户分区四张表
        modelBuilder.Entity<WorkflowDefinitionRecord>(static d => d.Property(static x => x.Document).HasColumnType("text"));
        modelBuilder.Entity<WorkflowInstanceRecord>(static i => i.Property(static x => x.Document).HasColumnType("text"));
        modelBuilder.Entity<WorkflowNodeInstanceRecord>(static n => n.Property(static x => x.Document).HasColumnType("text"));
        modelBuilder.Entity<WorkflowBookmarkRecord>(static b => b.Property(static x => x.Document).HasColumnType("text"));
        // 平台分区四张表
        modelBuilder.Entity<PlatformWorkflowDefinitionRecord>(static d => d.Property(static x => x.Document).HasColumnType("text"));
        modelBuilder.Entity<PlatformWorkflowInstanceRecord>(static i => i.Property(static x => x.Document).HasColumnType("text"));
        modelBuilder.Entity<PlatformWorkflowNodeInstanceRecord>(static n => n.Property(static x => x.Document).HasColumnType("text"));
        modelBuilder.Entity<PlatformWorkflowBookmarkRecord>(static b => b.Property(static x => x.Document).HasColumnType("text"));
        // 租约表
        modelBuilder.Entity<WorkflowLockRecord>();
        // 索引由实体上的 [EntityIndex] 建出
        modelBuilder.ApplyPersistenceConventions(Database);
    }
}
```

两个节点连同一个库、各自配置不同的 `HolderId` 即组成集群，应用代码与单实例相同：

::: code-group

```json [节点 A]
{ "XiHan": { "Workflow": { "Database": { "HolderId": "approval-a" } } } }
```

```json [节点 B]
{ "XiHan": { "Workflow": { "Database": { "HolderId": "approval-b" } } } }
```

:::

节点 A 上启动的审批实例停在用户任务上，审批人的请求落到节点 B 时，B 拿到实例锁、读到最新状态、完成任务并推进流程；定时与超时由持有 `workflow.poller` 租约的节点推进：A 正常停止时释放租约，B 下一个周期接管；A 宕机时，B 等租约过期（缺省 60 秒）后接管。

## 详细用法

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Workflow:Database:PollIntervalSeconds` | 正数 | 1 | 到期书签的轮询周期 |
| `XiHan:Workflow:Database:BatchSize` | 整数 ≥ 1 | 100 | 每次轮询最多恢复的书签数 |
| `XiHan:Workflow:Database:LockLeaseSeconds` | 正数 | 60 | 实例锁与轮询领导权的租约时长 |
| `XiHan:Workflow:Database:HolderId` | 字符串 | `机器名:进程 ID:8 位随机十六进制` | 租约持有者标识，每个节点唯一；有孤立的代理项时启动失败（`ArgumentException`） |
| `XiHan:Workflow:Database:LockConnection` | 字符串 | — | 租约表的命名连接；SQLite 上必须配，见 [SQLite 上的租约表](#sqlite-上的租约表) |
| `XiHan:Workflow:Database:HealthProbeIntervalSeconds` | 正数 | 15 | 健康项重探间隔 |

值写错即启动失败：解析不了抛 `ArgumentException`，超出取值范围抛 `ArgumentOutOfRangeException`，消息带出配置键与原值；`HolderId` 与 `LockConnection` 空白视为未配置。引擎选项（`LockTimeoutSeconds`、`MaxNodeExecutionsPerBurst`、`RetentionDays` 等）在 `XiHan:Workflow`，见 [Workflow.Abstractions](/packages/workflow-abstractions#配置)。

```json
{
  "XiHan": {
    "Bindings": { "db": "Host=localhost;Database=app;Username=app" },
    "Workflow": {
      "LockTimeoutSeconds": 10,
      "RetentionDays": 180,
      "Database": { "PollIntervalSeconds": 1, "BatchSize": 100, "LockLeaseSeconds": 60, "HolderId": "node-1" }
    }
  }
}
```

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `DatabaseWorkflowFeature` | 特性：登记九个实体的仓储，装配存储、事务、实例锁、引擎与健康项；启动时起轮询循环（应用不在服务状态的周期不轮询、不记告警、不持有领导权），停止时等进行中的轮询结束并释放领导权 |
| `DatabaseWorkflowOptions` | 轮询周期、批量、租约时长、持有者、租约连接、健康探针间隔 |
| `Entities.WorkflowDefinitionRow` 等四个基类 | 两个分区共用的列 |
| `Entities.WorkflowDefinitionRecord` / `PlatformWorkflowDefinitionRecord` | 定义行：`Name`、`Version`、`Status`、`StatusOrder`、`Category`、`SearchText`、`Title`、`CreatedAt`、`PublishedAt`、`Document`；租户表另有 `TenantId`（`IMultiTenant`） |
| `Entities.WorkflowInstanceRecord` / `PlatformWorkflowInstanceRecord` | 实例行：定义引用、`Status`、`StatusOrder`、`CorrelationId`、`StarterId`、`ParentInstanceId`、`SearchText`、`Title`、时间列、`Sequence`、`Document`；租户表另有 `TenantId` |
| `Entities.WorkflowNodeInstanceRecord` / `PlatformWorkflowNodeInstanceRecord` | 节点实例行：`InstanceId`、`StartedAt`、`Sequence`、`Document`；租户表另有 `TenantId` |
| `Entities.WorkflowBookmarkRecord` / `PlatformWorkflowBookmarkRecord` | 书签行：`InstanceId`、`NodeInstanceId`、`NodeId`、`Kind`、`Key`、`CorrelationId`、`DueAt`、`Sequence`、`Document`、`SearchTitle`，以及所属实例的 `DefinitionName`、`InstanceStatus` 与 `SearchInstanceText`（待办查询下推用）；租户表另有 `TenantId` |
| `Entities.WorkflowLockRecord` | 租约行：`Id` 是实例 ID 或资源名，`Holder`、`ExpiresAt`、并发戳 |
| `Storage.DatabaseWorkflowDefinitionStore` / `DatabaseWorkflowInstanceStore` / `DatabaseWorkflowBookmarkStore` | 三个存储实现 |
| `DatabaseWorkflowTransaction` | 与调用方事务的关系 |
| `DatabaseWorkflowBackfill` / `DatabaseWorkflowBackfillReport` | 按分区、分批重算已有行的查询列（Preview），见[回填查询列](#回填查询列) |

查询列（`StatusOrder`、`Category`、`SearchText`、`Title`、`SearchTitle`、`SearchInstanceText`）的算法见[排序与查询列](#排序与查询列)。

### 表结构与索引

表结构由应用管理，`InitTables` 只用于开发与测试。`Document` 列用长文本类型（`text` / `nvarchar(max)` / `longtext`）。索引由实体上的 `[EntityIndex]` 声明，SqlSugar 的 `InitTables` 与 EF Core 的 `ApplyPersistenceConventions(Database)` 都按它建：

| 索引 | 列 | 用途 |
| --- | --- | --- |
| `UX_WorkflowDefinitionRecord_Na_TeId_Ve` | `(Name, TenantId, Version)` 唯一，租户列不为空 | 按名字查找、取最大版本与最新发布版本 |
| `UX_PlatformWorkflowDefinitionRecord_Na_Ve` | `(Name, Version)` 唯一 | 同上，平台分区 |
| `IX_WorkflowInstanceRecord_PaInId` | `ParentInstanceId` | 级联子实例 |
| `IX_WorkflowInstanceRecord_CoId` | `CorrelationId` | 按关联 ID 启动时查重 |
| `IX_WorkflowInstanceRecord_TeId_EnAt` | `(TenantId, EndedAt)` | 保留期清理 |
| `IX_WorkflowInstanceRecord_TeId_CrAt` | `(TenantId, CreatedAt)` | 列表倒序分页 |
| `IX_WorkflowInstanceRecord_TeId_StId_CrAt` | `(TenantId, StarterId, CreatedAt)` | 「我发起的」按发起人倒序分页 |
| `IX_WorkflowNodeInstanceRecord_InId` | `InstanceId` | 实例的节点实例 |
| `IX_WorkflowBookmarkRecord_InId` | `InstanceId` | 实例的书签 |
| `IX_WorkflowBookmarkRecord_Ki_Ke` | `(Kind, Key)` | 按信号、受理人、子流程节点查书签 |
| `IX_WorkflowBookmarkRecord_TeId_DuAt` | `(TenantId, DueAt)` | 到期书签的轮询 |

平台表有同样的索引，时间列不带租户前缀；租约表只按主键读写。有独立库的租户，四张租户表要建在它自己的库里（`InitTables` 只作用于默认连接）。实例列表的其他过滤组合由应用按查询习惯自己加。

到期书签与实例列表按时间过滤和排序，EF Core 的 SQLite Provider 把 `DateTimeOffset` 存成文本时翻译不了：SQLite 上 `ApplyPersistenceConventions(Database)` 把它存成 UTC ticks 整数（见 [EF Core 的行为与限制](/packages/persistence-entityframeworkcore#行为与限制)），应用不用自己配；应用自己在 `ConfigureConventions` 里配了 `DateTimeOffsetToBinaryConverter` 的，显式配置保留。

### 读写与查询

- 保存是「新增或整体替换」：按 ID 批量取回已有行（每 1000 个一批），有的整行更新、没有的新增，同一批里同一 ID 后者覆盖前者；保存在调用方的事务里，失败随调用一起回滚。删实例级联删节点实例。
- 实例列表的每个过滤项都是 SQL 条件，按排序项 `Sorts` 依次（空时创建时间降序）再接创建时间降序、写入序号降序、ID 降序在 SQL 里排序后分页（排序项里有创建时间时它不再作次序键，写入序号与 ID 随它的方向）；`CountAsync` 是 SQL 计数。关联 ID 集合是 `IN`（空集合不匹配），只取顶层是 `ParentInstanceId IS NULL`，关键字对 `SearchText` 做包含判断：实例标题或关联 ID 包含即匹配。
- 定义列表（`ListSummariesAsync` / `CountAsync`）是 SQL：关键字对 `SearchText` 做包含判断，两边都已小写折叠（见[关键字](/workflow/definitions#关键字)），按字面由持久化的 `Contains` 保证，排序规则另有放宽时以排序规则为准（见[推荐的排序规则](#推荐的排序规则)）；分类、名字、状态等值，创建时间区间按列比较；按排序项 `Sorts` 依次（空时名字升序）再接名字升序、版本降序、ID 升序在 SQL 里排序（次序键跳过排序项里已有的列、重复的排序项只取第一次，SQL Server 不许同一列在 `ORDER BY` 里出现两次）；摘要从读回的 `Document` 取。
- 待办查询（`ListUserTasksAsync` / `CountUserTasksAsync`）同样是 SQL：书签行带所属实例的定义名、状态与实例一侧的关键字查询列，写书签时从实例行算出，实例新增或这几列变化时同步到它的书签行（同一事务），只取状态为 `Running` 的；关键字对任务标题列 `SearchTitle` 与实例一侧的 `SearchInstanceText` 各自做包含判断、取或：任务标题、实例标题、定义名、关联 ID 任一包含即匹配。到期书签按到期时间升序，其余书签与节点实例按时间升序、同刻按写入序号。
- 读出来的模型来自 JSON 反序列化，天然是快照；按 ID 批量查找每 1000 个一批，列表与级联查询按全序排序分页读完。删除对不存在的 ID 忽略，`DeleteByInstanceAsync` 删该实例全部书签；写入的记录的 `TenantId` 不等于分区时抛 `ArgumentException`。
- 可空时间列的条件不写 `!= null`：SQL 的 `NULL <= 值` 本就不成立，而 SqlSugar 会把它翻译成 `<> @参数(NULL)`。
- 仓储失败 → `WORKFLOW_UNAVAILABLE_001`，`reason` 是原错误码，原错误在 `Inner`；只读工作单元的拒绝 `PERSISTENCE_UNEXPECTED_001` 原样返回。

### 锁、租约与健康项

- 插入时别人先插入、接管时并发戳冲突都重试；续约失败只记日志。
- 租约行与业务写入不在同一个事务里：SQLite 上要把租约表放到另一个库文件，见下一节；PostgreSQL 等行锁数据库不需要。
- 健康项 `workflow.database.poller`：启动时同步读一次 `workflow.poller` 的租约行，之后按 `HealthProbeIntervalSeconds` 在后台重探（独立作用域、只读工作单元、读后回滚、不经管道）；租约表不可达时条目为 Degraded（`KERNEL_UNAVAILABLE_005`），应用仍在服务。

### SQLite 上的租约表

租约行不随业务事务：引擎在调用方事务里写过实例、书签之后，再在自己的工作单元里写租约行。SQLite 只有一个写者（库级写锁），同一个库文件上这个工作单元要等调用方事务结束，等的正是自己，忙等超时后以 `WORKFLOW_TIMEOUT_001` 失败。所以 SQLite 上要把租约表放到另一个库文件：

```json
{
  "XiHan": {
    "Bindings": { "db": "Data Source=app.db" },
    "Persistence": {
      "SqlSugar": { "Connections": { "leases": "Data Source=app.leases.db" } }
    },
    "Workflow": { "Database": { "LockConnection": "leases" } }
  }
}
```

- `LockConnection` 指向持久化的命名连接（[SqlSugar 的命名连接](/packages/persistence-sqlsugar#命名连接)、[EF Core 的命名连接](/packages/persistence-entityframeworkcore#命名连接)）：特性把 `WorkflowLockRecord` 登记到这个连接（`InitTables` / `EnsureCreated` 把租约表建在那里），租约的每一步与健康探针开绑定这个连接的工作单元，事务只开在租约库上；业务调用不碰租约库，业务事务也就不锁它。
- SqlSugar 方式一在 `XiHan:Persistence:SqlSugar:Connections:<name>` 声明连接，回调按 `config.ConfigId` 区分；方式二由应用把同名 `ConfigId` 的连接加进自己注册的客户端。连接不在客户端里时启动即失败（`PERSISTENCE_VALIDATION_004`）。
- EF Core 在 `XiHan:Persistence:EntityFrameworkCore:Connections:<name>` 声明这个连接：租约的每一步与健康探针本来就在自己的作用域里开绑定连接的工作单元，作用域里的 `DbContext` 按租约库的连接串建出；连接没有声明时装配即失败（`PERSISTENCE_VALIDATION_004`）。`DbContext` 里照常登记租约表 `WorkflowLockRecord`。
- 内存持久化不支持命名连接，配了 `LockConnection` 即装配失败（`PERSISTENCE_UNAVAILABLE_008`）。
- 不配置时租约表在平台库（默认连接）；PostgreSQL、SQL Server、MySQL 等行级锁的数据库不需要配。
- 多个节点共用租约库：租约库的连接串在各节点上要指向同一个库，SQLite 文件只适合单机的开发与集成测试。

### 回填查询列

定义、实例与书签的行除了整份文档，还存着由文档算出、供 SQL 过滤与排序的查询列（见[排序与查询列](#排序与查询列)）。查询列为空或与 `WorkflowKeyword` 等算法算出的值不同时，列表就查不准：空的列不被分类与关键字匹配，按标题与状态排序时落在空值的位置，没折成小写的关键字列（如 `İ` 没有折成 `i`）匹配不到。常见于给已有行的表加了列、从别的库导入或手工改过行。表结构由应用管理，本包不做自动迁移；遇到这些情况，为平台与每个租户调用一次 `DatabaseWorkflowBackfill`（特性登记的单例）：

```csharp
using XiHan.Framework.Workflow.Database;

public sealed class QueryColumnBackfill(DatabaseWorkflowBackfill backfill, ILogger<QueryColumnBackfill> logger)
{
    // null 是平台分区；租户按租户 ID 逐个回填，每批 500 行
    public async ValueTask RunAsync(IReadOnlyList<string> tenantIds, CancellationToken cancellationToken)
    {
        var partitions = new List<string?> { null };
        partitions.AddRange(tenantIds);
        var results = await backfill.RunAsync(partitions, 500, cancellationToken);
        for (var i = 0; i < results.Count; i++)
        {
            if (results[i].TryGetValue(out var report))
            {
                // Busy 不为零：有实例或定义的锁被占用而跳过，过一会儿再跑一次
                logger.LogInformation("{Partition}: scanned {Scanned}, rewritten {Rewritten}, busy {Busy}.", partitions[i] ?? "platform", report.Scanned, report.Rewritten, report.Busy);
            }
            else
            {
                logger.LogWarning("{Partition}: {Error}", partitions[i] ?? "platform", results[i].Error);
            }
        }
    }
}
```

- 结果与入参等长同序，每个分区一项 `Result<DatabaseWorkflowBackfillReport>`：`Scanned`（按批扫描读到的定义、实例与书签行数）、`Rewritten`（改写的行数）、`Busy`（锁被占用而跳过的实例与定义数）、`Batches`（扫描的批数）。一个分区失败（存储不可达是 `WORKFLOW_UNAVAILABLE_001`）只让它那一项失败，别的分区照常，失败的分区里已经提交的批留着；空集合不触存储；同一个分区写两次就回填两次，第二次改写零行。
- `batchSize` 是 1 到 `DatabaseWorkflowBackfill.MaxBatchSize`（1000）；越界、入参为 `null` 或租户 ID 是空白时，在动存储之前抛出参数异常。
- 先定义、后实例，各按创建时间与 ID 的次序分批读，书签随所属实例的批走（定义级定时书签随定义）；每批在自己的只读事务里扫描，用存储写入行时同一份算法从文档重新算出查询列（书签另取所属实例的行），与行里现有的值相同就不改写（文本列的空串与 `NULL` 当作相同）。所以可以重复运行，没有过时行的库跑一遍只读不写。
- 与引擎、定义目录互斥：要改写的实例行与它的书签行在实例锁内重读再改写，要改写的定义行与它的定时启动书签在定义 ID 的锁内重读再改写（目录改写已有定义时取的是同一把锁），一次只持有一个锁；等待超过 `XiHan:Workflow:LockTimeoutSeconds` 的这次跳过、计入 `Busy`。所以不必停服务，也可以在有人编辑定义时运行：编辑的调用提交之前回填跳过这份定义，提交之后它仍是编辑后的样子。
- 取消在每批之前检查，抛出 `OperationCanceledException`，已经提交的批留着、进行中的那一批回滚。不经管道：租户分区在新作用域里绑定租户的分片，不看租户是否启用。

### 排序与查询列

下面这些列由存储维护，都可空；可空是为了 `InitTables` 能给已有行的表加上（SqlSugar 只在 PostgreSQL 上给非空数值列带缺省值，别的库给已有行的表加非空列会失败）。存储每次整行写入时一起写，没回填的行下一次保存即自愈。

待办查询用的书签列：

- 两张书签表带可空列 `NodeId`、`DefinitionName`、`InstanceStatus`：`NodeId` 取 `Document` 里的 `nodeId`，后两列取所属实例行的 `DefinitionName` 与 `Status`。没回填的行在待办查询里看不到，直到所属实例下一次改状态。

状态序号列：

- 定义表与实例表（租户与平台，独立库的租户库同样要有）带可空列 `StatusOrder`（整数：SqlSugar `int`、EF Core `INTEGER` / `integer`），值是状态在生命周期里的序号：定义 `Draft` 0、`Published` 1、`Disabled` 2、`Archived` 3，实例 `Running` 1、`Suspended` 2、`Completed` 3、`Canceled` 4、`Faulted` 5、`Terminated` 6。按状态排序时对它 `ORDER BY`；没有单独的索引（按状态排序是对过滤后的行排序，实例按状态过滤已有 `Status` 列）。
- 只缺这一列时也可以只靠 `Status` 列用 SQL 补（表名、列名按应用的命名规则换）：

```sql
UPDATE WorkflowDefinitionRecord SET StatusOrder = CASE Status WHEN 'Draft' THEN 0 WHEN 'Published' THEN 1 WHEN 'Disabled' THEN 2 WHEN 'Archived' THEN 3 END WHERE StatusOrder IS NULL;
UPDATE WorkflowInstanceRecord SET StatusOrder = CASE Status WHEN 'Running' THEN 1 WHEN 'Suspended' THEN 2 WHEN 'Completed' THEN 3 WHEN 'Canceled' THEN 4 WHEN 'Faulted' THEN 5 WHEN 'Terminated' THEN 6 END WHERE StatusOrder IS NULL;
-- 平台表 PlatformWorkflowDefinitionRecord、PlatformWorkflowInstanceRecord 同样两句
```

排序用的标题列：

- 定义表与实例表（租户与平台）带可空列 `Title`（varchar(256)）；没有单独的索引（定义每个分区的行少；实例按创建时间、结束时间排序走 `(TenantId, CreatedAt)`、`(TenantId, EndedAt)`，按标题、状态、定义名排序是对过滤后的行排序）。
- 定义行 `Title = WorkflowSortKeys.Title(displayName 为空取 name)`，实例行 `Title = WorkflowSortKeys.Title(displayName 为空取 definitionName)`（都从 `Document` 取）。没回填的行按标题排序时，空值排在哪头照数据库。

关键字查询列：

- 定义行与实例行的 `SearchText`、书签行的 `SearchTitle` 与 `SearchInstanceText` 都是折叠后的值，折叠只做逐个码位的 Unicode 简单小写映射（`WorkflowKeyword.Fold`，见[关键字](/workflow/definitions#关键字)），`%`、`_`、`[`、反斜杠原样保留。
- 定义行 `SearchText = WorkflowKeyword.Join(name, displayName, description)`，`Category` 取 `Document` 的 `category`；实例行 `SearchText = WorkflowKeyword.Join(title, correlationId)`（`title` 取 `Document` 的 `displayName`，为空取 `definitionName`；`correlationId` 取同名列）；书签行 `SearchTitle = WorkflowKeyword.Fold(Document.payload.title)`（没有标题为空），`SearchInstanceText` = 所属实例行的 `SearchText` + U+001F + `WorkflowKeyword.Fold(definitionName)`。
- SQL 的 `lower()` 在 SQLite 上只管 ASCII、各库对 `İ` 与平面以外的字母也各不相同，不要用 SQL 补这几列，用 `DatabaseWorkflowBackfill`。

### 推荐的排序规则

关键字对查询列的包含判断（`LIKE`）与按标题、名字的排序都在数据库里做，照列的排序规则比较。关键字与查询列两边都已折成小写，规范要求按字面匹配，同时写明：数据库的排序规则另有放宽时以排序规则为准。框架不检查、也不改库的排序规则，下表只是推荐；用放宽的排序规则时，关键字会命中字面上不包含它的行，结果与内存实现、别的库不同。

| 数据库 | 推荐 | 缺省排序规则的后果 |
| --- | --- | --- |
| SQL Server | `Latin1_General_100_CI_AS_KS_WS_SC`：区分重音、假名与全宽，认得平面以外的字符 | 缺省的 `SQL_Latin1_General_CP1_CI_AS` 不分全角与半角（`50％` 匹配 `50%`）；平面以外的字符在 `LIKE` 里被忽略，只含这类字符的关键字（如 `𐐨`）命中所有行 |
| MySQL | `utf8mb4_0900_bin`：按码位比较，不补空格 | 缺省的 `utf8mb4_0900_ai_ci` 不分重音与全角半角：`İ` 匹配 `i`，Deseret 字母的大小写（`𐐀` 与 `𐐨`）互相匹配，`50％` 匹配 `50%` |
| PostgreSQL | 缺省的确定性排序规则，不另指定 | `LIKE` 区分大小写、按字面比较 |
| Oracle | 缺省的 `BINARY`（`NLS_COMP` 与 `NLS_SORT`），不另指定 | `LIKE` 按码元比较 |

- SQL Server 推荐的规则仍不区分大小写：两边都已折成小写，大小写不影响关键字；SqlSugar 读库结构的语句里列名的大小写与系统视图不一致（如 `syscolumns.Id`），区分大小写的库上读不了结构，所以不用区分大小写的规则。即使用推荐的规则，`straße` 仍匹配 `strasse`。
- 排序规则在建库时定：SQL Server `CREATE DATABASE [app] COLLATE Latin1_General_100_CI_AS_KS_WS_SC`，MySQL `CREATE DATABASE app CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin`。改库的缺省排序规则不会改已经建好的列，已有的表要按数据库的文档逐列改。租户有独立库时，租户库照同样的规则建。

### 验证过的数据库

存储、引擎与任务一致性套件在 SQLite（`Persistence.SqlSugar`；`Persistence.EntityFrameworkCore`，租约表在命名连接的另一个库文件；SqlSugar 加内存消息与发件箱）、PostgreSQL、SQL Server、MySQL 与 Oracle（`Persistence.SqlSugar`）上运行，回填也在这些库上验证，含与定义编辑同时进行。这些库的测试夹具按[推荐的排序规则](#推荐的排序规则)建临时库，用缺省规则的库跑存储套件会失败。

## 进阶与大型项目

- **表结构走迁移脚本**：生产库关掉 `InitTables`，用上文的实体与索引生成迁移；有独立库的租户，四张租户表也在租户库的迁移里。
- **每个节点一个 `HolderId`**：容器里用 Pod 名或主机名配置，日志与租约表里一眼看出谁持有锁；缺省值带随机后缀，进程重启后是新的持有者。
- **租约时长的取舍**：`LockLeaseSeconds` 越短，节点宕机后实例锁与轮询领导权越快被接管，但续约写入越频繁（每三分之一租约一次）。正常停止会立即释放，只有宕机才要等租约过期。
- **锁超时与慢活动**：实例锁持有到业务事务结束；活动里调慢的外部服务会拉长持锁时间，同一实例的并发请求等满 `LockTimeoutSeconds` 得到 `WORKFLOW_TIMEOUT_001`。慢工作交给外部任务。
- **控制表的增长**：配置 `XiHan:Workflow:RetentionDays`，由持有领导权的节点在维护周期清理已结束的实例；业务需要长期留档时另行归档，不要让实例表无限增长。
- **按查询习惯补索引**：框架只建通用的索引，「某个定义下的运行中实例」等常用组合由应用加。
- **分角色部署**：只让承担 `worker` 角色的节点轮询，Web 节点只处理请求；见[按节点角色启动](/startup/lifecycle#按节点角色启动)。

## 扩展与二次开发

本包没有自己的扩展点：活动、指派规则、结果处理器与 `WorkflowHttpClient` 在 [Workflow.Abstractions](/packages/workflow-abstractions#扩展点) 登记。

- **换持久化 Provider**：本包经 `persistence.relational@1` 的仓储读写，SqlSugar 与 EF Core 都可以。
- **自己的实体配置**：EF Core 的应用可以在 `DbContext` 里给这九个实体加索引、改列类型（`Document` 必须是长文本）。
- **换存储**：文档库、键值库等非关系存储照[写自己的 Provider](/packages/workflow-abstractions#写自己的-provider)实现，并跑一致性套件。

## 常见问题

### 宕机一个节点后，定时与超时停了一分钟

持有 `workflow.poller` 租约的节点宕机时，别的节点要等租约过期（`LockLeaseSeconds`，缺省 60 秒）才接管；被宕机节点锁住的实例同样要等它的实例锁过期。正常停止会立即释放，不用等。

### SQLite 上操作总是 `WORKFLOW_TIMEOUT_001`

租约表与业务表在同一个库文件里，租约的工作单元在等调用方事务结束。按 [SQLite 上的租约表](#sqlite-上的租约表)把租约表放到另一个库文件。

### 待办或列表里少了行，关键字查不到

查询列为空或与当前算法不一致：给已有行的表加了列、导入或手工改过行之后，跑一次[回填查询列](#回填查询列)。

### 关键字匹配到了字面上不包含它的行

数据库的排序规则放宽了比较（不分重音、全角半角）。按[推荐的排序规则](#推荐的排序规则)建库或改列。

### 健康项 `workflow.database.poller` 是 Degraded

租约表不可达，探针读不到 `workflow.poller` 的行。检查平台库或 `LockConnection` 指向的连接；应用仍在服务，但轮询与实例锁都会失败。

## 延伸阅读

- [定义与发布](/workflow/definitions)、[实例与用户任务](/workflow/instances)、[活动与扩展](/workflow/activities)
- [Workflow.Abstractions](/packages/workflow-abstractions)、[Workflow.InMemory](/packages/workflow-inmemory)
- [Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)、[Scheduling.Database](/packages/scheduling-database)
- [流程设计器](https://flow.docs.xihanfun.com)
- 规范：RFC-0021《工作流：持久化执行》
