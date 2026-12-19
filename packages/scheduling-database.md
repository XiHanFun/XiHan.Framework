来源：https://framework.docs.xihanfun.com/packages/scheduling-database

# XiHan.Framework.Scheduling.Database

调度的数据库 Provider，提供 `scheduling.jobs@1` 与 `scheduling.leader@1`。作业、触发器、运行历史、节点与领导租约存放在应用的关系库里，经 `persistence.relational@1` 的仓储读写；多个节点共用一个库，每条到期触发器由先抢到的节点运行，节点失联由领导者恢复。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Scheduling.Database` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `scheduling.jobs@1`、`scheduling.leader@1`（`role: provider`）；依赖 `kernel.hosting@1`、`persistence.relational@1` |
| 特性入口 | `DatabaseSchedulingFeature`（清单 ID `xihan.scheduling.database`） |
| 配置节 | `XiHan:Scheduling`（引擎选项）、`XiHan:Scheduling:Database`（`HealthProbeIntervalSeconds`）；清单 `contributes.config` 声明两者的最近公共节 `XiHan:Scheduling` |
| 依赖 | `XiHan.Framework.Scheduling.Abstractions`、`XiHan.Framework.Persistence.Abstractions`；不引用数据库驱动 |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概念

引擎仍是抽象包的 `JobSchedulerEngine`，本包实现它的两个契约：

- **`DatabaseJobStore`**（`IJobStore`，`IsShared` 为真）。每个存储操作在根提供者的新作用域里经 `App.InvokeAsync` 走一遍完整管道，仓储在 Transaction 阶段内使用，返回即提交。存储不加入调用方的工作单元，跨节点的互斥因此成立：一个节点提交的抢占与占用，别的节点下一次读立刻看得见。
- **`DatabaseLeaderElection`**（`ILeaderElection`）。租约是同一个库里的一行，获取与续约各是一次独立的管道调用；释放不经管道（在新作用域里开可写工作单元删行后提交）：它发生在排空中的周期与引擎停止时，那时管道已拒绝调用，经管道就删不掉行、别的节点要等租约到期。

> 图：数据库实现的五张表：作业行与触发器行上的并发戳承担集群互斥，运行、节点与租约各一张

### 集群互斥怎样实现

集群分发靠并发戳做的比较并交换（CAS），不依赖数据库特有的锁语法，所以凡是 `persistence.relational@1` 支持的库都能用：

| 操作 | 做法 |
| --- | --- |
| 抢占 `AcquireDueAsync` | 按 `State = Waiting`、非本地、`NextFireAt <= 到期时刻` 取候选（到期时刻升序、优先级降序、键升序，取名额的三倍），带并发戳批量改成 `Acquired`；被别的节点先改走的跳过并用下一批补齐，拿满名额或候选用尽为止 |
| 独占开始 `TryBeginRunAsync(exclusive: true)` | 作业的 `ActiveRunId` 指向一条仍在运行的记录即拒绝；否则带并发戳换成本次运行，撞上别的节点就重读再判，最多三次 |
| 完成 `CompleteRunAsync` | 写回运行记录、清掉指向它的占用、把该作业阻塞中的触发器改回等待 |
| 阻塞 `BlockTriggerAsync` | 同一个事务里重判占用：仍被占就带并发戳改写一次作业行、把触发器存为 `Blocked`，占用已释放就存为 `Waiting`；与完成互斥，阻塞不会写在解除之后 |
| 请求取消 `RequestCancelAsync` | 对运行中的记录带并发戳打上标记；撞上节点写回结果就重读，已结束的按运行不存在报告，不会改回运行中 |
| 失联恢复 `RecoverNodesAsync` | 由领导者执行：失联节点运行中的记录带并发戳标为 `Lost`，恰好已经结束的保留结果、不再恢复；清掉占用，它抢占的触发器退回等待，删除节点行 |
| 领导租约 | 行不存在就插入；存在且过期就带并发戳接管；存在未过期即 `SCHEDULING_CONFLICT_002`。续约比对本次获取的随机令牌，令牌不符（已释放、已被接管）即失去租约 |

整个过程的时序见[集群与管理](/scheduling/cluster#抢占与领导权)。

### 与其他实现的取舍

| | Database | [InMemory](/packages/scheduling-inmemory) | InMemory + [Kubernetes](/packages/scheduling-kubernetes) |
| --- | --- | --- | --- |
| 运行时作业、历史 | 持久、集群共享 | 进程内 | 进程内 |
| 集群唯一的作业 | 抢占保证，所有节点都干活 | 单实例才唯一 | 只有 Lease 持有者干活 |
| 失联恢复、跨节点取消、存储里的重试 | 有 | 无 | 无 |
| 分角色部署（接口节点 + 后台节点） | 支持 | 不适用 | 不适用 |
| 代价 | 五张表，每个节点每周期几次查询 | 无 | Lease 权限 |

选择建议：多实例且需要共享运行时作业、历史、失联恢复或分角色部署时用本包；单实例但要求重启后保留运行时作业与历史也用本包；只想在 Kubernetes 副本间选一个领导、不需要共享存储时，内存存储加 Kubernetes 选举更轻。

## 快速开始

```bash
dotnet add package XiHan.Framework.Scheduling.Database
dotnet add package XiHan.Framework.Persistence.SqlSugar
```

装配一个持久化 Provider 和本包；装配后顶替默认的 `Scheduling.InMemory`：

```csharp
using SqlSugar;
using XiHan.Framework.Persistence.SqlSugar;
using XiHan.Framework.Scheduling.Database;

builder.AddXiHan(xihan => xihan
    .UseMinimalProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    }))
    .UseFeature<DatabaseSchedulingFeature>());
```

连接串来自绑定 `db`（`XiHan:Bindings:db`），持久化 Provider 的写法见[持久化](/persistence/overview)。用 EF Core 的应用在自己的 `DbContext` 里登记本包的五个实体，并给 `Data` 列用长文本类型：

```csharp
using Microsoft.EntityFrameworkCore;
using XiHan.Framework.Persistence.EntityFrameworkCore;
using XiHan.Framework.Scheduling.Database.Entities;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<JobEntity>(static t => t.Property(static x => x.Data).HasColumnType("text"));
        modelBuilder.Entity<TriggerEntity>(static t => t.Property(static x => x.Data).HasColumnType("text"));
        modelBuilder.Entity<JobRunEntity>(static t => t.Property(static x => x.Data).HasColumnType("text"));
        modelBuilder.Entity<SchedulerNodeEntity>();
        modelBuilder.Entity<SchedulerLeaseEntity>();
        // 索引由实体上的 [EntityIndex] 建出
        modelBuilder.ApplyPersistenceConventions(Database);
    }
}
```

两个节点连同一个库，各自用不同的节点 ID 启动，代码完全相同：

::: code-group

```json [节点 A]
{ "XiHan": { "Scheduling": { "NodeId": "orders-a" } } }
```

```json [节点 B]
{ "XiHan": { "Scheduling": { "NodeId": "orders-b" } } }
```

:::

一个节点运行时登记的作业，另一个节点下一个周期就能抢到它的触发器；节点 `orders-a` 宕机超过 90 秒后，持有租约的 `orders-b` 把它运行中的记录标为 `Lost`，`RequestsRecovery = true` 的作业重新入队一次。

## 详细用法

### 配置

本包读两节。引擎选项（节点身份、租约存活时间、失联判定、维护周期等）在 `XiHan:Scheduling`，见 [Scheduling.Abstractions](/packages/scheduling-abstractions#配置)；本包自己的只有健康探针间隔：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Scheduling:Database:HealthProbeIntervalSeconds` | 正数（秒） | 15 | 健康项重探间隔，也是单次探测的超时 |

```json
{
  "XiHan": {
    "Bindings": { "db": "Host=localhost;Database=app;Username=app" },
    "Scheduling": {
      "NodeId": "node-1",
      "PollIntervalSeconds": 1,
      "MaxConcurrentRuns": 32,
      "AcquireBatchSize": 16,
      "LeaseTimeToLiveSeconds": 30,
      "NodeTimeoutSeconds": 90,
      "HistoryRetentionDays": 7,
      "Database": { "HealthProbeIntervalSeconds": 15 }
    }
  }
}
```

节点身份是 `XiHan:Scheduling:NodeId`，同时用于心跳、抢占者与租约持有者；缺省为 `机器名:进程 ID:8 位随机`，多节点部署时保证每个节点唯一即可。空白视为没配；有孤立的代理项时读取选项抛 `ArgumentException`、应用启动失败。

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `DatabaseSchedulingFeature` | 特性：登记五个实体的仓储，装配存储、选举、引擎与健康项；应用进入服务状态后引擎开始轮询；应用开始排空后的周期与停止时释放租约（删行），另一个节点随即接手 |
| `DatabaseSchedulingOptions` | `HealthProbeInterval` |
| `Storage.DatabaseJobStore` | `IJobStore` 实现（单例） |
| `Leadership.DatabaseLeaderElection` | `ILeaderElection` 实现（单例），持有者是节点 ID |
| `Entities.JobEntity` | 作业行：主键是作业名，`Data` 是 JSON 文本，`ActiveRunId` 的占用靠并发戳；重试策略与执行时限是五个可空列（次数、等待与上限按毫秒、退避方式整数值） |
| `Entities.TriggerEntity` | 触发器行：主键 `作业名/触发器名`，`Schedule` 是 `JobSchedule.ToString()` 的文本，枚举存整数值，另有可空的 `Attempt`（空按 1）与 `RetryOf` |
| `Entities.JobRunEntity` | 运行记录行：`Sequence` 是首次写入分配的写入序号，作同一时刻排序的次关键字（UUID v7 只到毫秒单调）；`ConcurrencyStamp` 是可空的并发戳，空是加这一列之前写入的行 |
| `Entities.SchedulerNodeEntity` | 节点心跳行 |
| `Entities.SchedulerLeaseEntity` | 租约行：主键是资源名，`Holder`、`Token`、`ExpiresAt`、并发戳 |

### 表结构与索引

表结构由应用管理，`InitTables` 只用于开发与测试。`Data` 列用长文本类型（`text` / `nvarchar(max)` / `longtext`）。`JobEntity.Source`、`TriggerEntity.State` / `MisfirePolicy` / `RunAs`、`JobRunEntity.State` / `Trigger` 存枚举整数值。五张表都不分租户，落在默认连接。

索引由实体上的 `[EntityIndex]` 声明，SqlSugar 的 `InitTables` 与 EF Core 的 `ApplyPersistenceConventions(Database)` 都按它建：

| 索引 | 列 | 用途 |
| --- | --- | --- |
| `IX_TriggerEntity_St_Lo_NeFiAt` | `(State, Local, NextFireAt)` | 到期抢占的轮询 |
| `UX_TriggerEntity_Jo_Na` | `(Job, Name)` 唯一 | 按作业取触发器 |
| `IX_JobRunEntity_St_NoId` | `(State, NodeId)` | 取消请求的轮询、失联节点的运行 |
| `IX_JobRunEntity_Jo_CoAt` | `(Job, CompletedAt)` | 每个作业最近一次结束的运行 |
| `IX_JobRunEntity_CoAt` | `CompletedAt` | 保留期清理 |
| `IX_JobRunEntity_ScAt` | `ScheduledAt` | 运行记录倒序分页 |

作业、节点、租约表只按主键读写。

### 行为与限制

- 每个存储操作一个事务：读是快照，写在动作返回时提交，动作内任一非竞争失败整体回滚。管道失败（应用不在服务状态、仓储异常、提交失败）→ `SCHEDULING_UNAVAILABLE_003`，`reason` 是原错误码或异常消息，原错误在 `Inner`；调度语义的错误（作业不存在、运行不存在）原样返回。
- 租约存储不可达 → `SCHEDULING_UNAVAILABLE_002`，不改变持有状态；持有与否按本地时钟与本地记录的到期时刻判断。
- 租约：不可重入；续约比对本次获取的令牌后推后到期时刻，令牌不符（已释放、已被接管）即失效并返回 `SCHEDULING_CONFLICT_002`；释放只删自己的行，幂等。
- 失联恢复：失联节点运行中的记录结束时刻记为恢复当时；它抢占的触发器改回等待时清掉抢占者，没有下一次时刻的补为当时；作业已无占用的阻塞触发器改回等待；要求恢复的作业由引擎以恢复触发器重新入队。心跳超过 `NodeTimeoutSeconds` 即失联，本节点自己不算。
- 阻塞与完成都带并发戳改写作业行之后才继续，两边谁后提交谁看到对方；独占开始中「结束了但没清掉的占用」视为空闲。
- 保存是「插入或整体替换」：按标识批量取回已有行（每 1000 个一批），有的更新、没有的插入，与别的节点撞上的项重读后再写，最多三轮；同一批里同一标识后者覆盖前者。
- 运行历史的每个过滤项都是 SQL 条件（状态集合是 `IN`，计划时刻按范围比较），按计划时刻降序、同刻按写入序号降序分页；运行中的按开始时刻升序；每个作业最近一次已结束的运行按结束时刻取；清理删除 `CompletedAt` 早于保留期的行并返回条数。
- SQLite 这类库级写锁的数据库下，并发写入按忙等串行；行锁数据库不受影响。
- 健康项 `scheduling.database.leader`：启动时同步读一次租约行，之后按 `HealthProbeIntervalSeconds` 在后台重探（独立作用域、只读工作单元、读后回滚、不经管道）；租约表不可达时条目为 Degraded（`KERNEL_UNAVAILABLE_005`），应用仍在服务。
- 对 SQLite（`Persistence.SqlSugar`）通过 `Scheduling.Conformance` 的存储、调度器与领导选举三个套件。

## 进阶与大型项目

- **节点 ID**：容器里缺省的 `机器名:进程 ID:8 位随机` 每次重启都不同，旧的节点行会在超过 `NodeTimeoutSeconds` 后被领导者当作失联节点清掉，这是预期行为。固定写节点 ID（如用 Pod 名）时，务必保证同一时刻不会有两个进程用同一个 ID。
- **数据库负担**：每个节点每个周期一次心跳、一次抢占查询，领导者再加续约与维护。节点数 × 每秒周期数就是调度对库的基础 QPS；节点很多时把 `PollIntervalSeconds` 调到 2～5 秒。
- **历史表**：`JobRunEntity` 随运行次数线性增长，保留期按排障需要设，靠 `IX_JobRunEntity_CoAt` 删除。要长期留存的运行统计，订阅 `scheduling.run.*` 事件另行汇总。
- **多租户**：调度表不分租户，作业的调用上下文只带关联 ID（运行 ID），不带租户。按租户的作业把租户 ID 放进作业数据，在作业里显式按租户处理，见[租户分片与分库](/multi-tenancy/sharding)。
- **与业务库同库**：调度表放在默认连接里；每个存储操作是独立事务，不会与业务事务互相拖累，但会与业务共享连接池，连接池按两者之和规划。
- **分角色部署**：接口节点与后台节点共用同一个库，接口节点上的管理操作写库、后台节点运行，见[接口节点与后台节点](/scheduling/cluster#接口节点与后台节点)。

## 扩展与二次开发

本包的契约与扩展点在 [Scheduling.Abstractions](/packages/scheduling-abstractions#扩展点)。想换别的共享存储（如别的协调服务）时，本包是「共享存储」那一类的参照：抢占、独占开始、阻塞都用并发戳实现原子性，节点表配合心跳做失联判定。新实现同样继承 `Scheduling.Conformance` 的三个套件，写法见[跑一致性套件](/packages/scheduling-abstractions#跑一致性套件)。

## 常见问题

### 两个节点同时运行了同一次触发

查两个节点的 `XiHan:Scheduling:NodeId` 是否相同：同一个 ID 会让两个节点都认为触发器是自己抢到的。再查是否有节点没有装配本包（还在用内存实现）。

### 作业表建好了，作业却从不运行

先确认至少有一个节点承担 `worker` 角色并处在服务状态；再看触发器行的 `State` 与 `NextFireAt`，`Error` 状态的看 `Error` 列（多为作业类型在那个节点上没有登记）。

### 健康检查报 `scheduling.database.leader` Degraded

租约表读不到：连接串、权限，或表还没建。应用仍在服务，引擎下个周期会重试；修好后探针在下一个 `HealthProbeIntervalSeconds` 恢复。

### 用 SQLite 做集群测试时很慢

SQLite 是库级写锁，多个节点的并发写入按忙等串行。集群行为的验证请用 PostgreSQL、SQL Server 这类行锁数据库。

## 延伸阅读

- [作业与计划](/scheduling/jobs)、[集群与管理](/scheduling/cluster)
- [Scheduling.Abstractions](/packages/scheduling-abstractions)、[Scheduling.InMemory](/packages/scheduling-inmemory)
- [Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)
- [Workflow.Database](/packages/workflow-database)
- [比较并交换](https://zh.wikipedia.org/wiki/%E6%AF%94%E8%BE%83%E5%B9%B6%E4%BA%A4%E6%8D%A2)（维基百科）
- 规范：RFC-0013《调度与领导选举》
