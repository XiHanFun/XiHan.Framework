来源：https://framework.docs.xihanfun.com/packages/auditing-database

# XiHan.Framework.Auditing.Database

审计的数据库 Provider：事件先进有界队列，后台批量写成 `AuditRecord`，查询按写入序号分页。这页讲它的写入流程、表结构与索引、四个计数怎样接到指标与健康，以及生产环境里的容量、保留与告警。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Auditing.Database` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `auditing.trail@1`（`role: provider`）；依赖 `kernel.hosting@1`、`persistence.relational@1` |
| 特性入口 | `DatabaseAuditingFeature`（清单 `xihan.auditing.database`，`IHostedFeature`） |
| 配置节 | `XiHan:Auditing`（中间件选项）、`XiHan:Auditing:Database` |
| 依赖 | `XiHan.Framework.Auditing.Abstractions`、`XiHan.Framework.Persistence.Abstractions`；不引用数据库驱动，具体数据库由持久化 Provider 决定 |
| AOT | 兼容（细节与错误细节的 JSON 手写，不经反射序列化） |
| 稳定性 | Preview |

## 概述

`DatabaseAuditTrail` 是单例，同时实现 `IAuditSink` 与 `IAuditTrail`。它把「记录」与「落库」拆开：调用路径上只做一次不阻塞的入队，落库由后台循环按批完成。

> 图：数据库实现把写入与落库拆开：调用路径只入队，后台循环攒批后在自己的工作单元里一次写入，失败只计数不重试

- **写入**：`WriteAsync` 先按 `LogEvents` 写一行日志，再把事件放进容量为 `QueueCapacity` 的队列，不等待、不抛出。队列满了或特性已停止时，新到的事件被丢弃并计入 `DroppedCount`，警告每 10 秒最多一条并附累计数。入队后队列长度达到 `BatchSize` 时立即唤醒后台循环。
- **落库**：特性启动后运行后台循环 `auditing.database.flush`，被唤醒或每过 `FlushIntervalSeconds` 就把队列里的事件按 `BatchSize` 一批批取出，映射成 `AuditRecord`，一次 `AddRangeAsync` 写入。整批异常、提交失败或逐项被仓储拒绝，都只记 Error 日志、计入 `FailedCount` 并丢弃，不重试；成功的计入 `PersistedCount`。
- **序号**：出队时分配 `Sequence`，取「上一个加一」与时钟 UTC 刻度的较大者。刷写串行（后台循环与 `FlushAsync` 互斥），同一节点内序号严格递增、与提交顺序一致；不同节点之间只按时钟大致有序。
- **查询**：`query.Validate(AuditQuery.Revision)` 后把过滤项组合成规约，按 `Sequence` 升序、多取一条判断下一页；续页令牌是本页最后一条的 `Sequence`。
- **作用域**：读写都在根提供者的新作用域里直接开工作单元（查询是只读工作单元），不带租户，返回即提交、异常即回滚；不经管道，也不加入调用方的事务。审计在调用结束后才知道结果，此时 Transaction 阶段已经提交或回滚，失败的调用同样要记。
- **停止**：先停循环（在宿主给的期限内等当前这一批），再停止接收，把队列里剩余的事件刷完；之后到达的事件按丢弃计数。

审计记录是平台级数据：`AuditRecord` 不实现 `IMultiTenant`，租户只是普通列，不参与租户分片，独立库租户的记录也落在应用的默认连接（规范 RFC-0015《审计》）。

## 何时使用

生产环境需要留存审计、多实例共享一份审计、管理界面要按条件分页查询时用本包；只要近期留痕、不需要持久化时用 [Auditing.InMemory](/packages/auditing-inmemory)，两者的对比见那一页。装配本包即顶替内存实现，同时装配两者时内存实现不被选中。

本包与业务共用 `persistence.relational@1` 的 Provider（SqlSugar 或 EF Core），不另开连接；审计写入很重、要与业务库隔离时见下文「进阶与大型项目」。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Auditing.Database
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包要求 `persistence.relational@1`，与一个持久化 Provider 一起装配：

::: code-group

```csharp [SqlSugar]
using SqlSugar;
using XiHan.Framework.Auditing.Database;
using XiHan.Framework.Persistence.SqlSugar;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    }))
    .UseFeature<DatabaseAuditingFeature>());
```

```csharp [EF Core 的 DbContext]
using Microsoft.EntityFrameworkCore;
using XiHan.Framework.Auditing.Database.Trail;
using XiHan.Framework.Persistence.EntityFrameworkCore;

namespace MyApp.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // 没有标长度的三个长文本列按 EF Core 的缺省映射成长文本类型
        modelBuilder.Entity<AuditRecord>();
        // 索引由实体上的 [EntityIndex] 建出，与 SqlSugar 建出的同名
        modelBuilder.ApplyPersistenceConventions(Database);
    }
}
```

:::

特性登记 `AuditRecord` 的仓储。SqlSugar 的连接串来自绑定 `db`，写法见[资源绑定](/configuration/bindings)；EF Core 要在应用自己的 `DbContext` 里登记实体，Provider 的装配见 [EF Core Provider](/persistence/entity-framework-core)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Auditing:Database:QueueCapacity` | int，大于 0 | 10000 | 等待落库的事件数上限，满了丢弃新到的 |
| `XiHan:Auditing:Database:BatchSize` | int，大于 0 | 100 | 一批落库的事件数上限；队列攒够一批即唤醒刷写 |
| `XiHan:Auditing:Database:FlushIntervalSeconds` | 秒，大于 0，可带小数 | 1 | 不足一批时的刷写周期 |
| `XiHan:Auditing:Database:LogEvents` | bool | `true` | 每条事件（含被丢弃的）入队前以 Information 级写一行日志 |

中间件的 `Selection`、`IncludeSuccesses` 与 `Exclude` 在 `XiHan:Auditing`，见 [Auditing.Abstractions](/packages/auditing-abstractions#配置)。值不合法时 `DatabaseAuditingOptions.FromConfiguration` 抛出 `ArgumentException`，应用在装配阶段失败。

```json
{
  "XiHan": {
    "Auditing": {
      "Selection": "Protected",
      "IncludeSuccesses": true,
      "Database": { "QueueCapacity": 10000, "BatchSize": 100, "FlushIntervalSeconds": 1, "LogEvents": true }
    }
  }
}
```

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `DatabaseAuditingFeature` | 能力包入口；启动后运行刷写循环，停止时刷完剩余事件 |
| `DatabaseAuditingOptions` | `QueueCapacity`、`BatchSize`、`FlushInterval`（`TimeSpan`，配置键是 `FlushIntervalSeconds`）、`LogEvents`；`ConfigurationSection` 为 `XiHan:Auditing:Database` |
| `Trail.DatabaseAuditTrail` | 单例接收器与查询端；`FlushAsync(CancellationToken)` 立即刷写并等待完成；计数 `PendingCount`（`int`）、`PersistedCount`、`FailedCount`、`DroppedCount`（`long`，进程启动以来累计） |
| `Trail.AuditRecord` | 存储行，`IEntity<Guid>`，只追加 |

`AuditRecord` 的列：

| 列 | 类型 | 说明 |
| --- | --- | --- |
| `Id` | `Guid` | 主键，由 `IIdGenerator<Guid>` 生成；同毫秒内不单调，不当顺序用 |
| `Sequence` | `long` | 写入序号，排序与续页令牌 |
| `Timestamp` | `DateTimeOffset` | 事件时间 |
| `Action` | 字符串，256 | 动作 |
| `Succeeded` | `bool` | 是否成功 |
| `ErrorCode` | 字符串，64 | 失败时的错误码 |
| `ErrorMessageKey` | 字符串，256 | 失败时的消息键；字面错误为空 |
| `ErrorMessage` | 长文本 | 写入时按进程默认区域渲染的错误文案 |
| `ErrorDetailsJson` | 长文本 | 错误细节的 JSON 对象 |
| `TraceId` | 字符串，64 | trace-id |
| `Resource` | 字符串，512 | `xrn:` 资源名 |
| `PrincipalId` | 字符串，256 | 主体 ID |
| `TenantId` | 字符串，128 | 租户 ID，普通列 |
| `DetailsJson` | 长文本 | 细节的 JSON 对象 |

字符串列以 `[StringLength(n)]` 声明长度，长文本列以 `Persistence.Abstractions` 的 `[LongText]` 标记；SqlSugar 的 CodeFirst 据此建出长文本类型，EF Core 对没有长度的字符串本来就映射成长文本类型。

索引由实体上的 `[EntityIndex]` 声明，SqlSugar 的 `InitTables` 与 EF Core 的 `ApplyPersistenceConventions(Database)` 都按它建，名字相同：

| 索引 | 列 | 服务的查询 |
| --- | --- | --- |
| `IX_AuditRecord_Se` | `Sequence` | 不带过滤的分页、续页 |
| `IX_AuditRecord_Ti` | `Timestamp` | 时间范围、按时间清理 |
| `IX_AuditRecord_TrId` | `TraceId` | 按 trace-id 查一次请求 |
| `IX_AuditRecord_TeId_Se` | `TenantId`、`Sequence` | 按租户分页 |
| `IX_AuditRecord_Re_Se` | `Resource`、`Sequence` | 查某个资源的全部历史 |

索引都不唯一：不同节点的序号只按时钟大致有序、可能相同，唯一索引会让撞号的整批审计写入失败。

## 使用示例

把四个计数接到应用自己的 `Meter`，经 OpenTelemetry 导出时在 `XiHan:Observability:OpenTelemetry:Meters` 里加上 `MyApp.Auditing`：

```csharp
using System.Diagnostics.Metrics;
using XiHan.Framework.Auditing.Database.Trail;

namespace MyApp.Diagnostics;

public sealed class AuditingMetrics : IDisposable
{
    private readonly Meter _meter = new("MyApp.Auditing");

    public AuditingMetrics(DatabaseAuditTrail trail)
    {
        // 计数在 DatabaseAuditTrail 里原子累加，这里只是按需读出
        _meter.CreateObservableGauge("myapp.audit.pending", () => trail.PendingCount, "{event}");
        _meter.CreateObservableCounter("myapp.audit.persisted", () => trail.PersistedCount, "{event}");
        _meter.CreateObservableCounter("myapp.audit.failed", () => trail.FailedCount, "{event}");
        _meter.CreateObservableCounter("myapp.audit.dropped", () => trail.DroppedCount, "{event}");
    }

    public void Dispose() => _meter.Dispose();
}
```

以 `builder.Services.AddSingleton<AuditingMetrics>()` 登记，并在启动后解析一次（如 `app.Services.GetRequiredService<AuditingMetrics>()`），仪表才会创建。`Meters` 的写法见 [Observability.OpenTelemetry](/packages/observability-opentelemetry#配置)。

测试里断言前要让队列立即落库时调用 `FlushAsync`，不用等刷写周期：

```csharp
[Fact]
public async Task Flush_MakesEventsQueryable()
{
    await using var host = await TestHost.StartAsync(static b => b
        .UseFeature<InMemoryPersistenceFeature>()
        .UseFeature<InMemoryLocalizationFeature>()
        .UseFeature<DatabaseAuditingFeature>());

    await host.InvokeAsync(static context =>
    {
        context.SetAuditAction("reports.rebuild");
        return ValueTask.CompletedTask;
    });

    // 写入只是进队列；断言前立即落库，不等刷写间隔
    await host.Services.GetRequiredService<DatabaseAuditTrail>().FlushAsync(CancellationToken.None);
    var page = (await host.Services.GetRequiredService<IAuditTrail>().QueryAsync(new AuditQuery { Action = "reports.rebuild" }, CancellationToken.None)).ValueOrThrow();
    Assert.Single(page.Items);
}
```

`Persistence.InMemory` 提供不连数据库的 `persistence.relational@1`，适合测试；`Localization.InMemory` 与框架自己的测试一样一并装配。

## 行为与限制

- **丢审计而不是拒服务**：存储不可用或写入速度跟不上时，事件在队列满后被丢弃，丢了多少看 `DroppedCount` 与告警日志；落库失败的看 `FailedCount`。审计不可用不改变应用健康等级，清单不声明健康条目。
- **进程崩溃会丢队列**：队列只在内存里，进程被强杀时还没落库的事件丢失；正常停止会刷完。
- **写入顺序**：同一节点内续页不会越过尚未落库的事件；跨节点只是时钟序，不引入中心计数器。
- **细节原样落库**：事件的细节已经是 JSON（`JsonElement`），写成一个 JSON 对象存进 `DetailsJson`，读回时每个值仍是 `JsonElement`。
- **错误还原**：错误细节按值的类型写成 JSON（`null`、字符串、布尔、数值、`DateTimeOffset` / `DateTime` / `Guid` 写成字符串、`JsonElement` / `JsonNode`、嵌套字典与列表，其余按 `ToString()`），读回时每个值是 `JsonElement`。带消息键的错误还原为 `new Error(code, key, details)`，读取方可再按调用方区域翻译；没有键的字面错误按写入时渲染的 `ErrorMessage` 原样还原。`Error.Inner` 不持久化。
- **表结构由应用管理**：`XiHan:Persistence:SqlSugar:InitTables` 只用于开发与测试，生产环境的建表与改表由应用自己的数据库脚本负责。
- **查询**：过滤项为空即不参与；可空字符串列只做相等比较。页大小达到仓储一次查询的上限（`EntityQuery.DefaultMaxTake`）时，满页之后再单独查一条判断有没有下一页。

| 错误码 | 何时出现 |
| --- | --- |
| `AUDITING_VALIDATION_001` | 页大小越界、起止颠倒、续页令牌不是非负整数 |
| `AUDITING_UNAVAILABLE_001` | 查询时存储抛出异常，`reason` 只写异常类型的全名，完整异常以 Warning 记进日志；只读工作单元提交失败时，`reason` 是提交返回的错误码 |

日志（类别 `XiHan.Framework.Auditing.Database.Trail.DatabaseAuditTrail`）：

| 级别 | 模板 |
| --- | --- |
| Information | `Audit {Action} {Outcome} by {PrincipalId} in tenant {TenantId} on {Resource} ({TraceId}).`（`LogEvents`） |
| Warning | `Audit event '{Action}' was dropped because the queue is full or the trail has stopped; {DroppedCount} events dropped so far.`（10 秒最多一条） |
| Error | `Persisting a batch of {Count} audit events failed; the batch is dropped.` |
| Error | `{Count} audit records were rejected by the repository (first error '{ErrorCode}'); they are dropped.` |
| Warning | `Querying the audit trail failed.` |

## 进阶与大型项目

**容量估算。** `QueueCapacity` 按「峰值写入速率 × 能容忍的存储停顿秒数」估：峰值每秒 2000 条、希望数据库切主的 10 秒内不丢，就要 20000 以上。`BatchSize` 决定一次 `AddRangeAsync` 的行数，峰值高时调到几百；`FlushIntervalSeconds` 决定低峰时的落库延迟，也决定进程被强杀时最多丢多久的事件。

**与业务库隔离。** 审计写入是持续的批量插入，量大时与业务事务争锁、争连接池。把审计表放在单独的库或单独的表空间；SqlSugar 的多库落点见 [SqlSugar Provider](/persistence/sqlsugar#多库落点)，连接串写法见[资源绑定](/configuration/bindings)。

**保留与归档。** 框架只追加、不删除，也没有内置的过期清理；仓储也不提供按条件批量删除。按合规要求定保留期，用定时作业（见[作业与计划](/scheduling/jobs)）执行数据库自己的 SQL：先把 `Timestamp` 早于保留期的行导出到冷存储，再按 `Timestamp` 删除（`IX_AuditRecord_Ti` 支撑这个范围）。量大的库按月分区，到期直接删除整个分区；SqlSugar 应用可以用它的[直查入口](/persistence/sqlsugar#直查入口)执行这些语句。

**补索引。** 内置索引覆盖按序号、时间、trace-id、租户、资源的查询。按主体查询多的应用自己加 `(PrincipalId, Sequence)`；按动作统计多的加 `(Action, Sequence)`。索引越多写入越慢，只加真正用到的。

**多实例与时钟。** 各实例写同一张表，跨实例的顺序靠时钟。保持各节点时钟同步（NTP），否则续页可能跳过时钟落后的节点刚写入、序号更小的记录；严格对账时按 `Timestamp` 范围分段查询。

**告警。** 把上面的计数接成指标后：`myapp.audit.dropped` 或 `myapp.audit.failed` 在一段时间内增长即告警；`myapp.audit.pending` 长期高于 `QueueCapacity` 的八成说明存储跟不上。日志里的丢弃警告与落库失败也要进告警。

**安全。** 应用账号对审计表只需要插入与查询权限；清理作业用单独的账号。查询接口只开放给专门的权限，租户管理员只能查自己的租户（`AuditTenantFilter.Of(当前租户)`）。

## 扩展与二次开发

**健康条目。** 审计不可用不影响应用健康，需要在 `/health/details` 里看到队列水位时，写一个 `IHealthContributor`。`Check()` 必须立即返回，这里只读计数，不碰数据库：

```csharp
using XiHan.Framework.Auditing.Database;
using XiHan.Framework.Auditing.Database.Trail;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace MyApp.Diagnostics;

public sealed class AuditQueueHealth(DatabaseAuditTrail trail, DatabaseAuditingOptions options) : IHealthContributor
{
    // Check 必须快速返回且不抛出：只读两个计数，不碰数据库
    public IReadOnlyList<ContributorStatus> Check()
    {
        var pending = trail.PendingCount;
        var state = pending >= options.QueueCapacity * 8 / 10 ? LifecycleState.Degraded : LifecycleState.Ready;
        return
        [
            new ContributorStatus("myapp.auditing.queue", state)
            {
                Description = "Audit events waiting to be persisted.",
                Data = new Dictionary<string, object?>
                {
                    ["pending"] = pending,
                    ["capacity"] = options.QueueCapacity,
                    ["dropped"] = trail.DroppedCount,
                    ["failed"] = trail.FailedCount,
                },
            },
        ];
    }
}
```

以 `builder.Services.AddSingleton<IHealthContributor, AuditQueueHealth>()` 登记。`Degraded` 会让应用整体变为 `Degraded`，但不影响就绪探针，见[生命周期与健康](/startup/lifecycle#健康贡献者)。

**一致性测试。** 写入只进队列的实现，套件写完就查，夹具里的接收器要在写入后立即落库。本包的测试这样包一层：

```csharp
// 写入后立即落库：套件写完就查，不等刷写间隔
internal sealed class FlushingAuditSink(DatabaseAuditTrail trail) : IAuditSink
{
    public async ValueTask WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken)
    {
        await trail.WriteAsync(auditEvent, cancellationToken);
        await trail.FlushAsync(CancellationToken.None);
    }
}

public sealed class DatabaseAuditTrailConformanceTests : AuditTrailConformance, IAsyncLifetime
{
    private sealed class Fixture(DatabaseAuditTrail trail) : AuditTrailFixture
    {
        public override IAuditSink Sink { get; } = new FlushingAuditSink(trail);

        public override IAuditTrail Trail { get; } = trail;
    }

    private TestHost? _host;

    public async ValueTask InitializeAsync()
        => _host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryPersistenceFeature>().UseFeature<InMemoryLocalizationFeature>().UseFeature<DatabaseAuditingFeature>());

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    protected override Task<AuditTrailFixture> CreateFixtureAsync()
        => Task.FromResult<AuditTrailFixture>(new Fixture(_host!.Services.GetRequiredService<DatabaseAuditTrail>()));
}
```

写到别的存储（日志平台、数据仓库）时自写 Provider，步骤见 [Auditing.Abstractions](/packages/auditing-abstractions#扩展与二次开发)。

## 常见问题

### 写入成功了，为什么马上查不到

写入只是进队列，落库要等队列攒够 `BatchSize` 或过了 `FlushIntervalSeconds`。管理界面查询有一两秒的延迟是正常的；测试里调用 `FlushAsync`。

### 数据库挂了一阵子，审计会补写吗

不会。落库失败的那一批丢弃并计入 `FailedCount`；数据库不可用期间新到的事件先堆在队列里，队列满了之后丢弃并计入 `DroppedCount`。恢复后从队列里剩下的事件继续写。要求「一条都不能丢」的审计，用支持持久化队列的自写 Provider。

### 独立库的租户，审计落在哪里

落在应用的默认连接，靠 `TenantId` 列区分。审计记录是平台级数据，不参与租户分片。

### 表里的 `Sequence` 为什么不连续

序号取「上一个加一」与时钟刻度的较大者，空闲一段时间后会跳到当前时钟值。它只用于排序与续页，不是计数。

## 相关

- [审计](/common/auditing)
- [Auditing.Abstractions](/packages/auditing-abstractions)
- [Auditing.InMemory](/packages/auditing-inmemory)
- [持久化与 Provider](/persistence/overview)
- [Persistence.SqlSugar](/packages/persistence-sqlsugar)
- [Persistence.EntityFrameworkCore](/packages/persistence-entityframeworkcore)
- 规范：RFC-0015《审计》
