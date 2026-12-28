来源：https://framework.docs.xihanfun.com/persistence/sqlsugar

# SqlSugar Provider

这一页讲 `XiHan.Framework.Persistence.SqlSugar`：两种创建客户端的方式、协议约定与建表、多库落点与命名连接、按时间分表、读写分离、差异日志、命令超时，以及各数据库上要注意的地方。读完它，你能把应用切到 SqlSugar，并用上它独有的多库、分表与读写分离能力。前置知识是[持久化与 Provider](/persistence/overview)与[工作单元与事务](/persistence/unit-of-work)。

## 概念

SqlSugar 是一个 .NET ORM，以链式 API 写查询，原生支持多库、分表与读写分离，覆盖的数据库很多（见 [SqlSugar 官方文档](https://www.donet5.com/Home/Doc)）。SqlSugar Provider 以作用域内的 `ISqlSugarClient` 实现仓储与事务型工作单元：实体不继承 SqlSugar 基类、不必标 `[SugarColumn]`，映射由协议约定推出；原生查询继续用自己的客户端。

它解决两类问题。一是已经用 SqlSugar 的项目不该为了接入框架推倒重来；二是有些场景 EF Core 做不到：一次调用既写平台表又写租户分片库、日志类实体按月分表、写入时拿到前后值做差异日志、读走从库写走主库、运行时按记录连外部库并读出它的表结构。

### SqlSugar 还是 EF Core

> 图：三个持久化实现提供同一个能力 persistence.relational@1，操作代码不变；差别在建模方式、多库能力与数据库覆盖面

选择建议：

- 一次业务事务要同时写平台库与租户分片库、要在业务事务里读写命名连接上的表、要分表或读写分离、要运行时数据源与读库结构（代码生成器、零代码平台）：选 SqlSugar。
- 新项目、团队熟悉 EF Core、表结构想用 EF Core 迁移管理：选 [EF Core Provider](/persistence/entity-framework-core)。
- 数据库是 MySQL、Oracle 又要软删除实体上的唯一索引：选 SqlSugar，它用函数索引建出只约束未删除行的唯一索引，EF Core 写不出来。

| 优点 | 代价 |
| --- | --- |
| 一个客户端带多个连接，一次调用触及的连接在同一个工作单元里 | 跨库提交是顺序提交，不是两阶段提交 |
| 分表、读写分离、差异日志、运行时数据源开箱可用 | 没有变更跟踪，更新与删除先加锁读一遍当前行 |
| 覆盖的数据库多，部分唯一索引在 MySQL 与 Oracle 上也能建 | 表结构演进没有迁移工具，`InitTables` 只建缺表、加缺列 |
| 实体不用继承基类，原有 SqlSugar 实体只要实现 `IEntity<TKey>` | 有几处上游缺陷要绕开（见[直接用客户端时的已知限制](#直接用客户端时的已知限制)）；不兼容 Native AOT |

### 两种创建客户端的方式

| | 方式一：特性创建客户端 | 方式二：应用注册客户端 |
| --- | --- | --- |
| 写法 | `new SqlSugarPersistenceFeature((binding, config) => …)` | 应用注册 `ISqlSugarClient`，再装配无参的 `new SqlSugarPersistenceFeature()` |
| 协议约定 | 特性自动施加 | 应用对每个 `ConnectionConfig` 调 `SqlSugarConventions.Apply` |
| 连接 | 绑定 `db` 是默认连接，`Connections:<name>` 是命名连接，带分片的调用多一个 `shard` | 应用自己组装，默认连接的 `ConfigId` 用 `SqlSugarConnections.Default` |
| 从库探测、命令超时配置 | 支持 | 不适用：从库不探测，`CommandTimeoutSeconds` 与 `Connections` 写了即装配失败 |
| 适合 | 新接入、配置驱动 | 已有一套自己的 `SqlSugarScope` 组装逻辑 |

两种方式下仓储、工作单元与查询语义相同。不确定时用方式一。

## 最小示例

### 安装

```bash
dotnet add package XiHan.Framework.Persistence.SqlSugar
```

本包依赖 `SqlSugarCore`，它自带各数据库的驱动；应用改用 `SqlSugarCoreNoDrive` 加单个驱动时要整体替换，两者不能并存。

### 装配特性

接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上，只多两处：登记实体，在 `AddXiHan` 的链上加一个 `UseFeature`（其余特性照旧）。方式一，特性按回调创建客户端，连接串来自绑定 `db`：

::: code-group

```csharp [Program.cs]
using SimpleApp.Orders;
using SqlSugar;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.SqlSugar;

builder.Services.AddRepository<Order, Guid>();
builder.AddXiHan(x => x
    .UseStandardProfile()
    // 显式 Provider 顶替 Standard 里的内存默认实现
    .UseFeature(new SqlSugarPersistenceFeature(static (binding, config) =>
    {
        config.DbType = DbType.PostgreSQL;
        config.ConnectionString = binding.ValueOrThrow().Value;
    })));
```

```json [appsettings.json]
{
  "XiHan": {
    "Bindings": {
      "db": "Host=localhost;Database=app;Username=app"
    },
    "Persistence": {
      "SqlSugar": {
        "InitTables": true
      }
    }
  }
}
```

:::

回调设置数据库类型与连接串，之后特性施加协议约定；默认连接的 `ConfigId` 由特性定为 `default`，回调里改了也以特性为准。默认连接与命名连接的配置在装配时各建一份，回调对它们各调用一次，每个作用域用它们的副本；带分片的调用在作用域里再调用一次，建出 `shard` 连接。

SqlSugar 在执行中途会改连接配置上的值、做完再改回来：分表写入临时把 `AopEvents.DataExecuting` 置空，读从库临时把连接串换成从库的。配置在作用域之间共用时，别的请求在这段时间里的写入会跳过 `DataExecuting` 回调（回调里填的创建人、修改人等字段留空），或连到从库，所以每个作用域都用一份副本。

### 运行结果

启动时 `InitTables` 按已登记的实体建出 `Order` 表，`POST /orders` 的写入进入 PostgreSQL，`GET /orders` 只看到当前租户、未删除的订单。操作代码与内存实现时完全相同。

### 应用自己注册客户端

方式二替换上例里的装配：每个 `ConnectionConfig` 在创建客户端前先经 `SqlSugarConventions.Apply`，默认连接的 `ConfigId` 用 `SqlSugarConnections.Default`：

```csharp
builder.Services.AddScoped<ISqlSugarClient>(_ => new SqlSugarClient(
[
    SqlSugarConventions.Apply(new ConnectionConfig { ConfigId = SqlSugarConnections.Default, DbType = DbType.PostgreSQL, ConnectionString = appDb, IsAutoCloseConnection = true }),
    SqlSugarConventions.Apply(new ConnectionConfig { ConfigId = "audit", DbType = DbType.PostgreSQL, ConnectionString = auditDb, IsAutoCloseConnection = true }),
]));
builder.AddXiHan(x => x.UseStandardProfile().UseFeature(new SqlSugarPersistenceFeature()));
```

方式二要自己保证每个作用域用一份配置副本（`UtilMethods.CopyConfig`；`SqlSugarScope` 自己会复制），原因同上；`Apply` 之前先设好数据库类型与连接串。

## 协议约定

`SqlSugarConventions.Apply` 在连接配置上登记的约定（保留配置里已有的实体服务与表服务回调，先执行它们）：

- 主键可以由几列组成：另外的列标 `[SugarColumn(IsPrimaryKey = true)]`。`Id` 仍要在表内唯一，仓储只按它查找；更新与物理删除按全部主键列写，更新时改了别的主键列返回 `PERSISTENCE_CONFLICT_001`。
- 名为 `Id` 的属性是主键，缺省不自增；`ConcurrencyStamp` 长度 32；`[StringLength(n)]` 映射为长度 n，`[LongText]` 映射为长文本类型，实体自己的 `[SugarColumn]` 已给长度或类型时不动。
- `DateTimeOffset` 经转换器按 UTC 时刻往返；可空类型的列可空；没有公开 setter 的属性与集合属性不映射。
- `[EntityIndex]` 经表服务回调转成 `SugarIndexAttribute`；软删除实体的唯一索引由 `InitTables` 建表后补建成部分唯一索引（MySQL 与 Oracle 上是函数索引）。
- 字符串的 `Contains` / `StartsWith` / `EndsWith` 以同名外部函数接管翻译，按字面匹配，直接用施加了约定的客户端写的查询也一样；要通配用 `SqlFunc.Like`。
- PostgreSQL 连接串的启动参数追加 `standard_conforming_strings=on`、会话时区固定为 UTC，见下文[PostgreSQL 注意事项](#postgresql-注意事项)。
- 实体映射按数据库类型分开缓存：`ConfigId` 相同、库类型不同的连接（如不同库类型的租户分片都是 `shard`）各用各的列定义。

软删除与租户过滤以表达式显式施加在每个查询上，不用 SqlSugar 的全局过滤器，不会与应用自己的过滤器互相覆盖。列与索引的通用规则见[建表约定与索引](/persistence/schema)，逐项约定与各数据库上的差异见 [Persistence.SqlSugar](/packages/persistence-sqlsugar#协议约定)。

## 直查入口

分页、投影、联表要直接用 SqlSugar 时，从 `VisibleAsync` 起手，拿到的查询与仓储同一套可见性条件：按实体落点选好连接，加上软删除、当前租户与[实体过滤器](/persistence/repositories#实体过滤器)的条件。

```csharp
var unitOfWork = context.Services.GetRequiredService<SqlSugarUnitOfWork>();
var filters = context.Services.GetService<EntityFilters>();
var page = await (await unitOfWork.VisibleAsync<Order>(filters, ct))
    .Where(o => o.Amount >= 100)
    .OrderByDescending(o => o.CreatedAt)
    .ToPageListAsync(1, 20);
```

工作单元不活动时抛出 `PERSISTENCE_UNAVAILABLE_001`；没有当前租户时多租户实体一行都查不到。直接用客户端写入（`Insertable` / `Updateable` / `Deleteable`）之前先调 `unitOfWork.EnsureTransactionAsync(ct)`：写入这才在事务里，只读工作单元里也才会被拒绝。

## 建表：InitTables

`XiHan:Persistence:SqlSugar:InitTables` 为 `true` 时，启动按已登记的实体建缺表、加缺列，每种实体建在它落的连接上（启动时没有分片，租户实体建在默认连接），软删除实体的部分唯一索引随之建出。删列、改名、改类型不在范围内，生产库的结构演进走迁移脚本。应用自己建表（租户独立库、迁移工具）要调 `SqlSugarConventions.InitTables(client, entityTypes)`，直接调 `CodeFirst.InitTables` 建不出部分唯一索引。给已有行的表加非可空列、索引重名、表里已有重复数据与不支持部分唯一索引的数据库这些边界见 [Persistence.SqlSugar](/packages/persistence-sqlsugar#建表与索引)。

## 多库落点

客户端可以带多个连接，每种实体落在哪个连接由 `IEntityConnectionSelector` 决定。默认实现 `SqlSugarConnectionSelector` 按顺序判定，第一条成立的规则生效：

> 图：SqlSugarConnectionSelector 按顺序判定每种实体落在客户端的哪个连接，第一条成立的规则生效，不成立时不回退到默认连接

- 实体带 SqlSugar 的 `[Tenant(configId)]`：落到该 `ConfigId` 的连接；客户端里没有这个连接是装配错误（`PERSISTENCE_VALIDATION_004`），不回退到默认连接。
- 实体以 `AddRepository<TEntity, TKey>(connection)` 登记到命名连接：落到同名 `ConfigId` 的连接，校验同上；与 `[Tenant]` 不一致同样是 `PERSISTENCE_VALIDATION_004`。
- 实体实现 `IMultiTenant`，且客户端里有 `shard` 连接：落到分片连接。
- 其余：根（默认）连接。

带 `[Tenant]` 或登记到命名连接的已登记实体在启动时就校验，不成立即中断启动；`shard` 只在带分片的调用里存在，不在启动时校验。

装配了 `multitenancy.sharding@1` 时，带分片的调用把分片绑定交给同一个回调，再建一个 `ConfigId = shard` 的连接：租户实体落分片库，租户目录、授予、发件箱这类平台表仍落默认库，同一调用里一起提交或回滚。发件箱投递循环的分片轮次因此查到的仍是默认库，可以把 `XiHan:Messaging:Outbox:IncludeShards` 设为 `false` 省去多余的查询。方式二由应用自己提供名为 `shard` 的连接。见[租户分片与分库](/multi-tenancy/sharding)。

把审计类实体固定到 `audit` 库（配合上面方式二的客户端），实体类上标 SqlSugar 的 `[Tenant("audit")]` 即可，其余照常实现协议接口：

```csharp
using System.ComponentModel.DataAnnotations;
using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace SimpleApp.Auditing;

[Tenant("audit")]
public sealed class AuditTrail : IEntity<Guid>
{
    public Guid Id { get; init; }

    [StringLength(256)]
    public string Action { get; set; } = string.Empty;
}
```

替换规则时，在装配特性之前注册自己的实现：`builder.Services.AddSingleton<IEntityConnectionSelector, MySelector>()`。同一工作单元里对同一实体类型的选择结果必须稳定。

### 跨库事务

一次调用触及的连接都在同一个工作单元里：第一次写入时开事务，此后首次取用的连接再补开，提交逐连接提交，回滚逐连接回滚。事务用数据库的缺省隔离级别；应用登记了分表实体时，MySQL 连接上的事务改用读已提交，原因见[分表](#分表)。

::: warning 跨库提交是顺序提交，不是两阶段提交
一次调用写了多个连接时，提交逐连接进行；后一个连接提交失败时，先提交的已经生效。需要严格原子性的写入放在同一个库。时序见 [Persistence.SqlSugar](/packages/persistence-sqlsugar#写入与事务)。
:::

### 命名连接

要与业务事务互不等待的平台数据（如 SQLite 上的工作流租约表）放到命名连接：方式一在 `XiHan:Persistence:SqlSugar:Connections:<name>` 声明，回调对每个命名连接各调用一次，`config.ConfigId` 是连接名；方式二由应用把同名 `ConfigId` 的连接加进自己注册的客户端。普通工作单元里，登记到命名连接的实体照常参与整体事务（与 EF Core 不同）；业务调用不碰命名连接时，那个库不被业务事务锁住。事务怎样开、绑定连接的工作单元有什么限制见 [Persistence.SqlSugar](/packages/persistence-sqlsugar#命名连接)，配置与代码示例见[连接与运行时数据源](/persistence/connections#命名连接)。

## 分表

带 SqlSugar `[SplitTable]` 的实体自动走分表入口：表名含 `{year}{month}{day}` 占位符，`[SplitField]` 是按 UTC 写入的 `DateTime` 列（SqlSugar 按 `DateTime` 推表名，不能用 `DateTimeOffset`）。

```csharp
using SqlSugar;
using XiHan.Framework.Domain.Entities;

namespace SimpleApp.Auditing;

[SugarTable("login_logs_{year}{month}{day}")]
[SplitTable(SplitType.Month)]
public sealed class LoginLog : IEntity<Guid>, IHasCreationTime, IHasConcurrencyStamp
{
    public Guid Id { get; init; }

    // 决定落在哪张分表；写入后不要再改，更新与删除按它定位表
    [SplitField]
    public DateTime LoggedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public string ConcurrencyStamp { get; set; } = string.Empty;
}
```

查询用 `EntityQuery.All<LoginLog>().Within(from, to)` 限定扫描的表（两端都含，只是扫描提示、不过滤行），没有提示时扫全部分表：

```csharp
var october = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
// 只扫 2026 年 10 月那张表；范围是扫描提示，不是过滤条件
var query = EntityQuery.All<LoginLog>().Within(october, october.AddMonths(1).AddTicks(-1));
var logs = await loginLogs.ListAsync(query, cancellationToken);
```

写入按 `[SplitField]` 的值落表，缺少的分表在写入前建出，不用提前建。PostgreSQL、SQL Server、MySQL、Oracle 上用独立连接建表并立即提交，写入的事务回滚后空表会留下；其他数据库由 SqlSugar 在写入的事务里建。分表实体的更新与删除先跨分表找到行，再到它所在的表上加行锁重读，防并发的效果与不分表的实体相同；分表字段改到别的周期时更新返回并发冲突。分表实体不用 `[EntityIndex]`，直接用 `[SugarIndex]` 与 `{split_table}` 占位符。

::: warning MySQL 上用分表时，binlog 格式不能是 STATEMENT
分表由另一个连接建出，MySQL 缺省的可重复读看不到事务开始之后才有的表：新月份的第一笔写得进去，同一事务里再读、再改就报错。所以登记了分表实体的应用，MySQL 连接上的事务一律用读已提交，与 PostgreSQL、SQL Server、Oracle 的缺省级别相同：同一事务里读两次，中间别人提交的改动第二次会看到。读已提交下 `binlog_format` 设成 `STATEMENT` 的 MySQL 拒绝写入（错误 1665），要改成 `ROW`（缺省）或 `MIXED`。应用不经仓储、自己开事务写分表的，也要用读已提交开。
:::

::: warning 连接池要大于并发的写事务数
SqlSugar 每次插入分表都另开一个连接核对表，写事务自己还占着一个。并发的写事务数到连接池上限时会互等到连接超时，按峰值调大连接池（连接串的 `Maximum Pool Size`，缺省 100），数据库的最大连接数要大于所有实例的连接池之和。
:::

## 读写分离

只有只读工作单元的读走从库，其余读写都在主库上：

> 图：读写分离按工作单元路由：只有只读工作单元的读走从库；探测把不可读的从库摘除，全部不可读时读回到主库

从库在配置回调里给。回调对每个连接都调用，所以要看 `ConfigId`，只给它所属的连接：

```csharp
new SqlSugarPersistenceFeature((binding, config) =>
{
    config.DbType = DbType.PostgreSQL;
    config.ConnectionString = binding.ValueOrThrow().Value;
    if (Equals(config.ConfigId, SqlSugarConnections.Default))
    {
        config.SlaveConnectionConfigs =
        [
            new SlaveConnectionConfig { ConnectionString = replicaA, HitRate = 10 },
            new SlaveConnectionConfig { ConnectionString = replicaB, HitRate = 10 },
        ];
    }
});
```

`HitRate` 是字段，配置绑定绑不上，从配置读时自己赋值；不大于 0 的权重按 `Replicas:DefaultHitRate`（缺省 10）归一化。

只读工作单元（动词 `get`、`list`，或 `UnitOfWorkOptions { IsReadOnly = true }`）的读走从库，设了 `ReadsPrimary` 的读主库；其余工作单元的读写都走主库，第一次写入之前的读也一样。工作单元之外直接用客户端时，事务内与写入走主库，事务外的读走从库。分片连接默认没有从库。

::: warning 跨调用读己之写不保证
写完马上发起的只读调用可能读到落后的从库。框架读授予和租户目录时因此读主库；应用里要立即读到刚写数据的只读路径同样设 `ReadsPrimary = true`，或把读写放进同一个可写调用。
:::

周期探测把不可读的从库摘除，全部不可读时读回到主库，恢复之后过了冷却窗口才放回读流量；健康项 `persistence.sqlsugar.replicas` 有从库不可读时是 Degraded（`PERSISTENCE_UNAVAILABLE_009`），应用仍然就绪，只探连通、不看复制延迟。主库不同的连接共用同一个从库是装配错误（`PERSISTENCE_VALIDATION_009`）：回调不看 `ConfigId` 时，租户的读会读到平台库。

## 批量写入分段

SqlSugar 把一次多行写入拼成一条命令：约定的 `DateTimeOffset` 列（经转换器写入）、`TimeOnly`、`DateOnly` 等列、文本列与 `DateTime` 列每行生成一个参数，数字、Guid 等其余值内联成字面量；按主键取行时文本主键一个值一个参数，其余主键内联成 `IN` 列表；开了差异日志的更新按主键逐行 `OR` 起来查前后值。行一多就撞上数据库的上限：SQL Server 一次请求最多 2100 个参数，Oracle 19c 及以前的 `IN` 列表最多 1000 项，SQLite 的表达式深度最多 1000。

所以仓储的批量方法分段执行，对调用方透明：

- 按主键取行（`FindManyAsync`、批量方法的标识预查与加锁取回）每段最多 500 个主键。
- 写入每条命令的行数是参数预算除以实体映射的列数，最多 500 行。预算 SQL Server 2000，PostgreSQL、MySQL、Oracle 60000，SQLite 500，其他数据库按 2000；按列数算是上界，每列最多一个参数。SQLite 取得小，是因为它的驱动绑定参数的开销随一条命令的参数个数增长，多发几条命令反而快。
- 各段在同一连接、同一事务里依次执行。逐项结果与读己之写不变；任何一段写入失败时，标识重复与唯一键重复按这次写入的全部项核对与报告，工作单元只能回滚，前面几段写入的行一起撤销。
- 分表实体每段再按分表字段落表；开了差异日志的实体每段各自触发回调，前后值只含这一段的行。

行数不超过这些值时与一条命令完全相同。应用自己用客户端写入（`Insertable(list)` 等）不经仓储，不分段，文本与时间也拼成字面量，有些值会被改掉，见[拼字面量的已知限制](/packages/persistence-sqlsugar#拼字面量的已知限制)。

## 差异日志

`DiffLog` 选出的实体，仓储的插入、更新（含软删除）、物理删除与批量方法都带 SqlSugar 的 `EnableDiffLogEvent`，应用在连接配置的 `AopEvents.OnDiffLogEvent` 上收到操作类型、表、主键与前后值，`BusinessData` 是 `SqlSugarDiffLogData`（`EntityType` 与仓储所在作用域的 `Services`）：

```csharp
var feature = new SqlSugarPersistenceFeature(static (binding, config) =>
{
    config.DbType = DbType.PostgreSQL;
    config.ConnectionString = binding.ValueOrThrow().Value;
    config.AopEvents = new AopEvents
    {
        OnDiffLogEvent = static diff =>
        {
            if (diff.BusinessData is SqlSugarDiffLogData data)
            {
                // 回调在写入后同步触发、不等提交：只复制需要的值进本调用的缓冲，提交成功后再落库
                data.Services.GetRequiredService<ChangeBuffer>().Add($"{data.EntityType.Name}:{diff.DiffType}");
            }
        },
    };
})
{
    // 只给需要前后值的实体开：每次写入多一次按主键的读取
    DiffLog = static type => type == typeof(Order),
};
```

`ChangeBuffer` 是应用自己的作用域服务（`builder.Services.AddScoped<ChangeBuffer>()`）；`feature` 照常 `UseFeature`。缺省一个实体都不开；开启的实体必须有公开的无参构造函数。回调在写入执行后同步触发、不等提交，事务回滚由应用按调用缓冲后再落库。分表实体同样支持，但回调里不要保存 `DiffLogModel` 的引用（分表插入的各组之间复用同一个）。行多的批量写入分成几条命令（见[批量写入分段](#批量写入分段)），每条命令各自触发回调；主键里有时间，或文本主键两头有空白、值是 `null` 或 `[null]` 的行逐行更新，每行各触发一次。按行合并，不要假设一次批量只有一条事件。差异日志与读写分离的 API 是 Experimental。审计子系统本身见[审计](/common/auditing)。

## 命令超时

`XiHan:Persistence:SqlSugar:CommandTimeoutSeconds`（缺省 300）设在特性建的客户端的每个连接上；不是正整数即启动失败，0 不接受（ADO.NET 的 0 是无限等待）。方式二要在自己的客户端上设 `Ado.CommandTimeOut`，这个键配成缺省以外的值启动失败。个别长任务在调用点用 `Ado.CommandTimeOut` 临时调大。

## 可空值类型判空

规约在交给 SqlSugar 前先改写：可空值类型与 `null` 的 `==` 改写成 `SqlFunc.EqualsNull(x, null)`，`!=` 改写成 `HasValue` 或取反的 `EqualsNull`，避免译成 `= NULL` 后静默返回错误的结果，也避免 SQL Server 上把 0、`false` 当成没有值；逻辑非下推到叶子（德摩根律展开、`!(a < b)` 换成 `a >= b`），因为 SqlSugar 在 `A && (!x.HasValue || B)` 这类位置会漏写 `OR` / `AND`。应用直接用客户端写查询时没有这层改写，判空要自己写 `SqlFunc.EqualsNull`；SQL Server 上整数、布尔与枚举列不要写 `HasValue`，SqlSugar 会多比一次空文本，漏掉值是 0 或 `false` 的行，写 `!SqlFunc.EqualsNull(x, null)`。

## PostgreSQL 注意事项

### standard_conforming_strings

SqlSugar 在多行插入、批量更新、按实体删除、`In`、集合 `Contains` 里内联的字符串字面量只在 `standard_conforming_strings = on` 时正确；库或角色设成 off 时含反斜杠的值会让语句报错或被静默改掉，按主键的更新、删除与查找静默漏行。`SqlSugarConventions.Apply` 在连接串（含从库）的启动参数 `Options` 追加 `-c standard_conforming_strings=on`，服务器在建连时施加它，优先于库与角色的缺省值；连接串已显式写成别的值时 `Apply` 抛 `ArgumentException`。经这个配置的全部连接（含应用的原生 SQL）都是 on，原生 SQL 里要转义用 `E'…'`。PgBouncer 要能透传启动参数；运行时数据源不加这个参数。PostgreSQL 19 起这项设置只能为 on，库与角色设不成 off，这个问题只出现在 18 及以前的服务器上，启动参数在 19 上照样被接受。

### 会话时区

时刻一律按 UTC 写入：`DateTimeOffset` 写成 UTC 日期时间参数，legacy 时间戳模式下是不带时区的 `timestamp`，写进 `timestamptz` 列与同它比较时服务器按会话的 `TimeZone` 解释。会话时区缺省取服务器的 `timezone`，库装在非 UTC 时区的系统上时会是当地时区，存下的时刻就早了这个时区的偏移。所以 `SqlSugarConventions.Apply` 在连接串（含从库）写上 Npgsql 的 `Timezone=UTC`（连接串写了它，Npgsql 就不读 `PGTZ` 环境变量），会话从建立起就是 UTC，与服务器装在哪个时区无关；连接串已把 `Timezone` 或启动参数里的 `TimeZone` 写成 UTC 以外的时区时 `Apply` 抛 `ArgumentException`。原生 SQL 里的 `now()::date`、`date_trunc`、`extract` 随之按 UTC 计算，要按某个时区切日的写 `AT TIME ZONE`。

### 时间戳的 Kind

SqlSugar 的 PostgreSQL 提供器自己打开 Npgsql 的 legacy 时间戳模式，`timestamptz` 列读出来是换算成本地时间、`Kind = Local` 的 `DateTime`。约定的 `DateTimeOffset` 转换器按 Kind 处理：`Local` 先换回 UTC，`Unspecified` 按写入时的 UTC 解释，最终都交出偏移为零的 `DateTimeOffset`。应用直接用客户端读 `DateTime` 列时没有这层转换，要自己看 Kind：把 `Local` 值直接当 UTC 会多出本地时区偏移，经实体回写后逐次累加。

## 直接用客户端时的已知限制

仓储写入的文本与文本主键都按参数传，可以有引号、反斜杠与汉字。应用直接用 `ISqlSugarClient` 时没有这层保护，下面几条是 SqlSugar 的上游缺陷：

- `In(…)`（两个及以上值）、`Deleteable(实体)`、`Deleteable<T>().In(…)` 把字符串拼进语句。MySQL 上来自用户输入的字符串可以借反斜杠改写语句，这是 SQL 注入；SQL Server 上汉字查不到。改用 `Where(d => SqlFunc.ContainsArrayUseSqlParameters(ids, d.Id))` 与 `Deleteable<T>().Where(d => d.Id == id)`。
- 集合 `Contains` 也拼进语句：SQL Server 上汉字查不到，MySQL 开了 `NO_BACKSLASH_ESCAPES` 时带反斜杠的查不到。仓储规约里的集合 `Contains` 同样。

直接用 `Insertable(列表)`、`Updateable(列表)` 写入时，几种文本与 `DateTime` 列的值还会被悄悄改掉。详见 [Persistence.SqlSugar](/packages/persistence-sqlsugar#拼字面量的已知限制)。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Bindings:db` | 字符串 | — | 方式一的连接绑定主值；绑定可选，缺失时回调自行决定连接 |
| `XiHan:Persistence:SqlSugar:InitTables` | 布尔 | `false` | 启动时建缺表、加缺列；只宜在开发与测试开启 |
| `XiHan:Persistence:SqlSugar:HealthProbeIntervalSeconds` | 正数 | `15` | 健康项 `persistence.sqlsugar.database` 的重探间隔，也是单次探测的超时 |
| `XiHan:Persistence:SqlSugar:CommandTimeoutSeconds` | 正整数 | `300` | 命令超时（秒）；方式二配成缺省以外的值装配即失败 |
| `XiHan:Persistence:SqlSugar:Connections:<name>` | 字符串 | — | 方式一的命名连接，值是连接串；方式二写了这一节装配即失败 |
| `XiHan:Persistence:SqlSugar:Replicas:DefaultHitRate` | 正整数 | `10` | 权重不大于 0 的从库归一化成的权重 |
| `XiHan:Persistence:SqlSugar:Replicas:HealthCheck` | 布尔 | `true` | 是否周期探测从库；配了从库才有探测 |
| `XiHan:Persistence:SqlSugar:Replicas:HealthCheckIntervalSeconds` | 正数 | `30` | 从库的探测间隔 |
| `XiHan:Persistence:SqlSugar:Replicas:FailureCooldownSeconds` | 非负数 | `120` | 从库最后一次失败之后，过了这段时间并且探通才恢复读流量 |

差异日志开关 `DiffLog` 不从配置读取，在特性上设置。运行时数据源的 `XiHan:Persistence:DataSources:*` 见[连接与运行时数据源](/persistence/connections#运行时数据源)。

## 错误码

| 错误码 | 什么时候出现 |
| --- | --- |
| `PERSISTENCE_CONFLICT_001` | 更新或删除时并发戳与当前行不符，或按主键更新影响 0 行 |
| `PERSISTENCE_CONFLICT_002` | 新增的标识已存在（含并发新增同一标识） |
| `PERSISTENCE_CONFLICT_003` | 撞上唯一索引，参数 `index` 是索引名 |
| `PERSISTENCE_UNEXPECTED_001` | 只读工作单元里写入 |
| `PERSISTENCE_UNAVAILABLE_001` | 工作单元不活动时调 `VisibleAsync` |
| `PERSISTENCE_VALIDATION_004` | 实体落点不成立：`[Tenant]` 或命名连接在客户端里不存在、两者不一致、绑定连接的工作单元里操作落在别处的实体 |
| `PERSISTENCE_VALIDATION_009` | 主库不同的连接共用同一个从库 |
| `PERSISTENCE_VALIDATION_010` | 工作单元的租户与客户端所在分片的租户不符 |
| `PERSISTENCE_UNAVAILABLE_008` | 软删除实体的唯一索引落在不支持部分唯一索引的数据库上（启动失败） |
| `PERSISTENCE_UNAVAILABLE_009` | 从库不可读（健康项 `persistence.sqlsugar.replicas` Degraded） |

## 进阶与大型项目

### 连接池与客户端

方式一每个作用域建一个 `SqlSugarClient`，连接设 `IsAutoCloseConnection = true`：每条命令用完就把连接还回 ADO.NET 连接池，事务期间连接一直占着。池的大小写在连接串里（如 Npgsql 的 `Maximum Pool Size`）。连接池按连接串区分，租户分片库越多，数据库端的总连接数越接近「分片数 × 每池上限 × 实例数」；租户很多时让几家租户共用一个分片库，见[租户分片与分库](/multi-tenancy/sharding)。

### 表结构演进

`InitTables` 只建缺表、加缺列，适合开发与测试。生产库用迁移脚本或数据库迁移工具管理结构；新库与租户分片库由部署脚本调 `SqlSugarConventions.InitTables(client, entityTypes)` 建出，这样软删除实体的部分唯一索引也一起建好。

### 读写分离与一致性

从库只承接只读工作单元的读。读写一致性要求高的只读路径（刚下单就查订单详情）设 `ReadsPrimary = true`；从库探测只看连通，复制延迟要由数据库侧的监控盯住。SQL Server 的库要打开 `READ_COMMITTED_SNAPSHOT`（`ALTER DATABASE [库名] SET READ_COMMITTED_SNAPSHOT ON`）：缺省的读已提交是加锁读，别的工作单元读未提交的行要等写入方结束。

### 多库事务的边界

一次调用能写多个连接，但提交是逐连接的顺序提交。资金、库存这类要严格原子的写入放在同一个库；跨库的一致性用发件箱与领域事件做最终一致，见[领域事件与发件箱](/messaging/domain-events)。

### 监控

健康项 `persistence.sqlsugar.database` 启动时同步探一次，之后按间隔在后台对默认连接走一次数据库往返；连不上或超时为 Degraded，应用仍在服务。`persistence.sqlsugar.replicas` 报告从库的可读状态。命名连接与分片库不在探测范围内。

## 扩展与二次开发

- **实体落点**：实现 `IEntityConnectionSelector`（`ConnectionFor(entityType, client)` 返回这种实体用的连接），在装配特性之前注册为单例，即可按自己的规则分库，如按实体所在的命名空间。
- **原生能力**：AOP 事件、`SqlFuncServices`、实体服务回调照 SqlSugar 的做法写在回调的 `ConnectionConfig` 上；`Apply` 保留已有的回调并先执行它们。
- **写自己的持久化 Provider**：实现 `IFeature` 与 `IRepositoryRegistrar`、在清单里提供 `persistence.relational@1`，再继承 Persistence.Conformance 的 `RepositoryConformance`、`DataSourceConformance`、`SchemaConformance` 跑通一致性套件，见[写一个 Provider](/extending/provider)与[一致性套件](/packages/conformance#persistence)。本包在 SQLite、PostgreSQL、MySQL、SQL Server 上跑仓储套件，库结构套件另在 Oracle 上跑。

## 常见问题

### 原有的 SqlSugar 实体要改成什么样

实现 `IEntity<TKey>` 并把主键属性命名为 `Id`，其余 `[SugarTable]`、`[SugarColumn]` 照常保留。想让仓储维护创建时间、租户、软删除就实现对应的协议接口；不实现的字段仓储不碰。原生查询继续用自己的客户端。

### 更新与删除为什么要先读一遍

仓储在事务内加行锁取回当前行、比对并发戳后把调用方的实例整行写入，保证读取与写入之间别人改不了这一行，创建时间、租户与删除标记不被调用方的值覆盖。哪些情况不加行锁、冲突时返回什么见 [Persistence.SqlSugar](/packages/persistence-sqlsugar#写入与事务)。

### 按条件更新、删除用哪个

用仓储的 `UpdateWhereAsync` 与 `PurgeWhereAsync`，见[常用方法与按条件写入](/persistence/repositories#常用方法与按条件写入)。直接写 `Updateable().SetColumns().Where()` 会绕过租户、审计字段与并发戳，它的取值也有几处翻译不对（带逗号的分支、可空列的 `.Value`、列上的转换器）。

在 SqlSugar 上还要知道：

- 应用在 `AopEvents.DataExecuting` 里填的修改人照常写入：每次更新触发一次，回调拿到的是一个空实体，不是被改的行。`AsModification = false` 时不触发。
- 分表实体逐张表各发一条语句，给了时间范围就只到范围内的表。分表字段不能设置。
- 开了差异日志的实体先锁行取出主键，再按主键分段写，日志里正好是写到的那些行；没有开的只有一条语句。
- 几列互相读对方的值（如交换两列）在 MySQL 上做不到，它从左到右逐列赋值，仓储抛出 `NotSupportedException`，拆成几次更新。
- 实体要有公开的无参构造函数。

### 回调里配了从库，租户的读跑到了平台库

回调对每个连接都调用。从库只能给它所属的连接：按 `config.ConfigId` 判断；分片连接的从库从分片绑定的属性里取。主库不同的连接共用同一个从库时装配即失败（`PERSISTENCE_VALIDATION_009`）。

## 延伸阅读

- [EF Core Provider](/persistence/entity-framework-core)、[建表约定与索引](/persistence/schema)、[连接与运行时数据源](/persistence/connections)
- [租户分片与分库](/multi-tenancy/sharding)
- 包页：[Persistence.SqlSugar](/packages/persistence-sqlsugar)、[Persistence.Abstractions](/packages/persistence-abstractions)、[Persistence.Generators](/packages/persistence-generators)
- 规范：RFC-0005《领域协议与持久化》
- 官方文档：[SqlSugar](https://www.donet5.com/Home/Doc)
