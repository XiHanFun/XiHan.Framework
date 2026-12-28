来源：https://framework.docs.xihanfun.com/packages/persistence-sqlsugar

# XiHan.Framework.Persistence.SqlSugar

`persistence.relational@1` 的 SqlSugar Provider：以作用域内的 `ISqlSugarClient` 实现仓储与事务型工作单元，实体不继承 SqlSugar 基类、不必标注 `[SugarColumn]`，映射由协议约定推出。面向已有 SqlSugar 代码的应用，并支持一次调用写多个库、按时间分表、读写分离、差异日志、运行时数据源与读库结构；教程见 [SqlSugar Provider](/persistence/sqlsugar)。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Persistence.SqlSugar` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `persistence.relational@1`（清单 ID `xihan.persistence.sqlsugar`，`role: provider`）；依赖 `kernel.hosting@1`，可选依赖 `multitenancy.sharding@1`；绑定 `db`（`connection:relational`，可选） |
| 特性入口 | `SqlSugarPersistenceFeature`（`IHostedFeature`）：无参构造用应用注册的客户端，带回调的构造 `Action<Maybe<BindingValue>, ConnectionConfig>` 由特性创建客户端 |
| 配置节 | `XiHan:Persistence:SqlSugar`；运行时数据源读 `XiHan:Persistence:DataSources`，所以清单登记的配置节是 `XiHan:Persistence` |
| 依赖 | `XiHan.Framework.Persistence.Abstractions`、`XiHan.Framework.MultiTenancy.Abstractions`、`SqlSugarCore`（自带各数据库驱动）、`Microsoft.Data.Sqlite` |
| 管道 | Transaction 阶段的 `UnitOfWorkMiddleware` |
| 健康项 | `persistence.sqlsugar.database`；配了从库时另有 `persistence.sqlsugar.replicas`；每个运行时数据源一条 `persistence.datasource.<name>` |
| AOT | 不兼容（`IsAotCompatible` 为 `false`：SqlSugar 的实体映射与表达式翻译基于运行时反射） |
| 稳定性 | 特性清单为 Preview；公开 API 中特性、选项、约定、落点与工作单元为 Stable，数据源（`SqlSugarDataSource`、`SqlSugarDataSourceExtensions`）与直查入口（`SqlSugarVisibility`）为 Preview，读写分离（`SqlSugarReplicaOptions` 与 `Replicas`）与差异日志（`SqlSugarDiffLogData` 与两处 `DiffLog`）为 Experimental |

## 概述

客户端有两种来源。方式一由特性按配置回调创建作用域内的 `SqlSugarClient`，自动施加 `SqlSugarConventions`；方式二由应用自己注册 `ISqlSugarClient`（`SqlSugarScope`、多库等），应用在创建客户端前对每个 `ConnectionConfig` 调用 `SqlSugarConventions.Apply`。两种方式下仓储、工作单元与查询语义相同。

SqlSugar 没有变更跟踪，仓储的每次写入立即执行。工作单元在第一次写入时经 `AsTenant()` 在默认连接与已经取用过的连接上开事务，此后首次取用的连接再补开，只读调用不开事务；提交逐连接提交，回滚逐连接回滚。开没开由 `HasTransaction` 报告：第一次 `EnsureTransactionAsync`（仓储每次写入前都经它）开事务即为真，多连接时一个值，提交、回滚或作用域释放时复位；绑定命名连接的工作单元只报告那个连接。更新与删除先在事务内加行锁取回当前行，比对并发戳后把调用方的实例整行写入；批量方法用主键 `IN` 查询取回目标行，逐项校验后多行插入、更新或删除；行多时按数据库的参数个数与 `IN` 列表上限分成几条命令，在同一事务里依次执行（见下文[写入与事务](#写入与事务)）。

软删除与租户过滤以表达式显式施加在每个查询上，不用 SqlSugar 的全局过滤器，不会与应用自己的过滤器互相覆盖。规约在交给 SqlSugar 前先改写：可空值类型与 `null` 的比较换成 `SqlFunc.EqualsNull` / `HasValue`（字面量 null、求值为 null 的变量或静态成员、左右互换都算，与非 null 值的比较不动），逻辑非下推到叶子，结果在 SQL 三值逻辑下不变；改写的原因与直接用客户端时的写法见 [SqlSugar Provider](/persistence/sqlsugar#可空值类型判空)。

字符串的 `Contains`、`StartsWith`、`EndsWith` 按字面匹配：`SqlSugarConventions.Apply` 以同名的外部函数接管这三个方法的翻译，所以不只是仓储的规约，直接用施加了约定的客户端写的查询、删除条件、投影与子查询也一样；集合的 `Contains`（`IN`）不受影响。各数据库上的差异见下文[协议约定](#协议约定)的「字符串匹配」一行。

## 何时使用

> 图：三个持久化实现提供同一个能力 persistence.relational@1，操作代码不变；差别在建模方式、多库能力与数据库覆盖面

- 已有 SqlSugar 代码的应用：实体不推倒重来，原生查询继续用自己的客户端，逐步收进仓储。
- 一次调用既写平台表又写租户分片库，或需要 `[Tenant]` 把实体固定到某个库。
- 按月 / 按日分表的日志类实体；读多写少要读写分离。
- 需要 SqlSugar 差异日志取写入前后值。
- 代码生成、零代码运行时要连用户登记的外部库并读出它的表结构。
- MySQL、Oracle 上要软删除实体的唯一索引（函数索引）。

新项目、用 EF Core 迁移管理表结构的应用见 [Persistence.EntityFrameworkCore](./persistence-entityframeworkcore)。

## 安装与启用

```bash
dotnet add package XiHan.Framework.Persistence.SqlSugar
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包依赖 `SqlSugarCore`；应用改用 `SqlSugarCoreNoDrive` 加单个驱动时要整体替换，两者不能并存。

本包还显式依赖 `Microsoft.Data.Sqlite`。`SqlSugarCore` 声明的下限版本带着连接池激活的竞态（dotnet/efcore#39008），NuGet 按下限解析就会用到它：SQLite 上并发打开连接时两个连接可能共用同一个原生连接，报 "cannot start a transaction within a transaction"，清池时正在打开的连接被释放、报 `ObjectDisposedException`。有了这条依赖，引用本包的应用解析到修复后的版本，不用自己钉版本；项目里直接引用了更低版本的，NuGet 报降级 `NU1605`，删掉那条引用或抬到本包要求的版本。

装配有两种方式，代码见 [SqlSugar Provider](/persistence/sqlsugar#最小示例)：

- 方式一：`new SqlSugarPersistenceFeature((binding, config) => …)`，特性按回调创建客户端。回调设置数据库类型与连接串，之后特性施加协议约定；默认连接的 `ConfigId` 由特性定为 `default`，回调里改了也以特性为准。默认连接与每个命名连接的配置在装配时各建一份、各调用一次回调，每个作用域用它们的副本：SqlSugar 分表写入时临时置空配置上的 `AopEvents.DataExecuting`、读从库时临时换连接串，共用时别的作用域的写入会跳过回调或落到从库上；带分片的调用在作用域里再调用一次，建出 `shard` 连接。
- 方式二：应用自己注册 `ISqlSugarClient`，每个 `ConnectionConfig` 先经 `SqlSugarConventions.Apply`、默认连接用 `SqlSugarConnections.Default` 命名，再以无参构造的 `SqlSugarPersistenceFeature` 装配。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Persistence:SqlSugar:InitTables` | 布尔 | `false` | 启动时按已登记的实体建缺表、加缺列；只宜在开发与测试开启 |
| `XiHan:Persistence:SqlSugar:HealthProbeIntervalSeconds` | 正数 | `15` | 健康项的重探间隔，也是单次探测的超时 |
| `XiHan:Bindings:db` | 字符串 | — | 方式一的连接绑定主值；绑定可选，缺失时回调自行决定连接 |
| `XiHan:Persistence:SqlSugar:Connections:<name>` | 字符串 | — | 方式一的命名连接，值是连接串（见下文[命名连接](#命名连接)）；方式二写了这一节装配即失败 |
| `XiHan:Persistence:SqlSugar:CommandTimeoutSeconds` | 正整数 | `300` | 命令超时（秒），设在特性建的客户端的每个连接上；不是正整数即启动失败，0 不接受（ADO.NET 的 0 是无限等待）。方式二时这个键不起作用，配了与缺省不同的值也启动失败，要在自己的客户端上设 `Ado.CommandTimeOut`。个别长任务在调用点用 `Ado.CommandTimeOut` 临时调大 |
| `XiHan:Persistence:SqlSugar:Replicas:DefaultHitRate` | 正整数 | `10` | 权重不大于 0 的从库归一化成的权重 |
| `XiHan:Persistence:SqlSugar:Replicas:HealthCheck` | 布尔 | `true` | 是否周期探测从库；配了从库才有探测 |
| `XiHan:Persistence:SqlSugar:Replicas:HealthCheckIntervalSeconds` | 正数 | `30` | 从库的探测间隔 |
| `XiHan:Persistence:SqlSugar:Replicas:FailureCooldownSeconds` | 非负数 | `120` | 从库最后一次失败之后，过了这段时间并且探通才恢复读流量 |
| `XiHan:Persistence:DataSources:MaxCount` | 正整数 | `64` | 运行时数据源的上限（1～1024） |
| `XiHan:Persistence:DataSources:HealthProbeIntervalSeconds` | 正数 | `15` | 运行时数据源的探测间隔，也是测试连接与单次探测的上限 |

差异日志开关 `DiffLog` 不从配置读取，在特性上设置。运行时数据源的规则见[连接与运行时数据源](/persistence/connections#运行时数据源)；配置 JSON 的例子见 [SqlSugar Provider](/persistence/sqlsugar#最小示例)。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `SqlSugarPersistenceFeature` | 特性入口；无参构造用应用注册的客户端，带回调的构造由特性创建客户端；`DiffLog` 选出开启差异日志的实体；常量 `ConnectionBinding`（`db`）、`HealthName`（`persistence.sqlsugar.database`）与 `ReplicaHealthName`（`persistence.sqlsugar.replicas`） |
| `SqlSugarPersistenceOptions` | 选项：`InitTables`、`HealthProbeInterval`、`CommandTimeout`（`TimeSpan`，缺省 `StandardCommandTimeout` 300 秒，配置键是 `CommandTimeoutSeconds`）、`Connections`（方式一的命名连接）、`DiffLog`、`Replicas`；`FromConfiguration(configuration)` |
| `SqlSugarReplicaOptions` | 从库的权重与健康探测选项：`DefaultHitRate`（常量 `StandardHitRate` 10）、`HealthCheck`、`HealthCheckInterval`、`FailureCooldown` |
| `SqlSugarConventions` | `Apply(config)` 在连接配置上登记协议约定（保留配置里已有的实体服务与表服务回调，先执行它们）；`Configure(property, column)` 对单个属性施加约定；`ConfigureIndexes(type, entityInfo)` 把实体上的 `[EntityIndex]` 登记为 SqlSugar 索引（软删除实体的部分唯一索引除外）；`InitTables(client, entityTypes)` 按约定建表并补建软删除实体的部分唯一索引，应用自己建表（租户独立库）用它 |
| `SqlSugarConnections` | 连接的 `ConfigId` 约定：`Default`（`default`）、`Shard`（`shard`） |
| `IEntityConnectionSelector`、`SqlSugarConnectionSelector` | 实体落在哪个连接（`ConnectionFor(entityType, client)`）；默认实现构造时收 `RepositoryRegistrations`，规则见 [SqlSugar Provider](/persistence/sqlsugar#多库落点) |
| `SqlSugarUnitOfWork` | 事务型工作单元；`Client` 是根连接，`ConnectionFor(Type)` 返回某种实体所用的连接，`EnsureTransactionAsync` 开事务（只读工作单元里抛出），`HasTransaction` 报告是否已开；以 `UnitOfWorkOptions.Connection` 开启时只用那个命名连接 |
| `SqlSugarVisibility` | `unitOfWork.VisibleAsync<TEntity>(filters, ct)`：按落点选好连接、带上软删除、当前租户与实体过滤器条件的 `ISugarQueryable<TEntity>`，见[直查入口](/persistence/sqlsugar#直查入口) |
| `SqlSugarDiffLogData` | 差异日志的业务数据：`EntityType` 与仓储所在作用域的 `Services` |
| `SqlSugarDataSource`、`SqlSugarDataSourceExtensions` | 运行时数据源：`Client` 是每个数据源一个的 `SqlSugarScope`；`source.GetSqlSugarClient()` 从中立的 `IDataSource` 取它 |

`Guid` 标识缺省由 `GuidV7IdGenerator` 生成（`IIdGenerator<Guid>`，应用先注册的优先）；库结构读取 `ISchemaReader` 与实体目录 `IEntityCatalog` 由本包注册。

## 使用示例

示例在教程页 [SqlSugar Provider](/persistence/sqlsugar)，按场景找：

| 场景 | 示例 |
| --- | --- |
| 两种创建客户端的方式、配置 JSON | [最小示例](/persistence/sqlsugar#最小示例) |
| 直接用 SqlSugar 分页、投影、联表 | [直查入口](/persistence/sqlsugar#直查入口) |
| 实体落在哪个连接、`[Tenant]`、替换落点规则 | [多库落点](/persistence/sqlsugar#多库落点) |
| 按时间分表的实体与 `Within` 查询 | [分表](/persistence/sqlsugar#分表) |
| 从库与只读工作单元 | [读写分离](/persistence/sqlsugar#读写分离) |
| 取写入前后值的回调 | [差异日志](/persistence/sqlsugar#差异日志) |
| 命名连接的配置、绑定连接的工作单元、运行时数据源、读库结构 | [连接与运行时数据源](/persistence/connections) |

## 命名连接

一部分平台数据要放在另一个库里、并在业务事务进行中另行提交时，用两样东西：实体登记到命名连接（`AddRepository<TEntity, TKey>(connection)`），管道外的写入开绑定那个连接的工作单元（`UnitOfWorkOptions { Connection = name }`）。典型场景是 SQLite 上的工作流租约表——SQLite 只有一个写者，业务事务写过之后，同一个库文件上的另一个事务要等它结束（见 [Workflow.Database](./workflow-database)）。配置与代码示例见[连接与运行时数据源](/persistence/connections#命名连接)。

- 方式一在 `XiHan:Persistence:SqlSugar:Connections:<name>` 声明，值是连接串；回调对每个命名连接各调用一次：绑定的主值换成该连接串、属性沿用 `db` 绑定（`provider` 等），`config.ConfigId` 是连接名，回调据此区分。方式二由应用把同名 `ConfigId` 的连接加进自己注册的客户端，配置里的 `Connections` 节对它不适用，写了即装配失败。
- 名字合 `^[a-z0-9][a-z0-9-]{0,63}$`，不能是 `default` 或 `shard`；值不能空白、不能写成子节。不合法时装配即抛 `ArgumentException`（消息只带名字，不带连接串）。
- 每个作用域的客户端都带上命名连接，排在默认连接之后，根连接仍是默认连接。工作单元首次写入时只在默认连接与已经取用过的连接上开事务，此后首次取用的连接再补开：业务调用不碰命名连接，那个库就不被业务事务锁住。
- 普通工作单元里，登记到命名连接的实体照常参与整体事务（同一调用触及的连接顺序提交）；`InitTables` 把它建在那个连接上。
- 绑定连接的工作单元只用这一个连接：操作落在别处的实体抛 `PERSISTENCE_VALIDATION_004`；连接不在客户端里，`BeginAsync` 抛出同码异常。

## 行为与限制

### 协议约定

`SqlSugarConventions.Apply` 在连接配置上登记的约定；列与索引的通用规则见[建表约定与索引](/persistence/schema)。

| 约定 | 内容 |
| --- | --- |
| 主键 | 名为 `Id` 的属性是主键；是否自增沿用实体自己的 `[SugarColumn(IsIdentity)]`，缺省不自增 |
| 并发戳 | `ConcurrencyStamp` 长度 32 |
| 字符串长度 | `[StringLength(n)]` 或 `[MaxLength(n)]` → 长度 n；`[LongText]` 或无参 `[MaxLength]` → 长文本类型；实体自己的 `[SugarColumn]` 已给长度或类型时不动；没有注解的沿用 SqlSugar 缺省（PostgreSQL 为 `varchar(255)`） |
| `DateTimeOffset` | 经转换器按 UTC 时刻往返；读取按驱动交出的 `DateTime.Kind` 还原；PostgreSQL 的会话时区固定为 UTC，写入的时刻不随服务器时区变化 |
| 日期时间精度 | `DateTimeOffset` 与 `DateTime` 在 MySQL 上建成 `datetime(6)`、在 Oracle 上建成 `timestamp(6)`，SQL Server 的 `DateTime` 建成 `datetime2(6)`，都到微秒；实体自己给了列类型的不动，已经建成的列不改。没有赋过值的 `DateTime` 写成 SqlSugar 的最小日期（缺省 1900-01-01），只有 SQL Server 逐个写入与 PostgreSQL 批量写入时存成 0001-01-01；连接开了 `MoreSettings.DisableMillisecond` 时，批量写入的时间仍由 SqlSugar 拼成字面量，SQLite 与 Oracle 上不带小数秒 |
| SQL Server 与 Oracle 字符串 | 有长度的字符串列建成 SQL Server `nvarchar(n)`、Oracle `nvarchar2(n)`，存 Unicode、按字符计长；Oracle 最长 2000，更长的用 `[LongText]` |
| 可空 | 可空值类型与可空引用类型的列可空 |
| 忽略 | 没有公开 setter 的属性与集合属性（字符串、字节数组除外）不映射 |
| PostgreSQL 缺省值 | 非可空的数值、枚举、布尔与 `Guid` 列配 CLR 缺省值（`0`、`false`、全零 Guid），`InitTables` 才能给已有行的表加这类列 |
| 索引 | 实体上的 `[EntityIndex]` 转成 `SugarIndexAttribute`，名字按映射出的表名推出（配置里已有的表服务回调先执行，表名以它们改过的为准）；实体自己的 `[SugarIndex]` 与之同名时以实体的为准；分表实体声明它抛 `NotSupportedException`，改用 `[SugarIndex]` 与 `{split_table}` 占位符 |
| 部分唯一索引 | 软删除实体的唯一索引只约束未删除的行：不交给 SqlSugar（它写不出条件），由 `SqlSugarConventions.InitTables` 建表后补建——PostgreSQL、SQLite 与 SQL Server 是带条件的索引，MySQL（要求 8.0.13 及以上）与 Oracle 是函数索引；其余数据库上启动即失败（`PERSISTENCE_UNAVAILABLE_008`，名单见下文「建表与索引」），列里显式写 `IsDeleted` 的普通唯一索引不受限制 |
| 字符串匹配 | `string.Contains` / `StartsWith` / `EndsWith` 在 SQLite、PostgreSQL、MySQL、SQL Server、Oracle 上译成 `LIKE … ESCAPE '!'`，`%`、`_`（SQL Server 上还有 `[`）按字面；SqlSugar 自己的翻译是不转义的 `LIKE`，`t_2` 会命中 `budgetx2026`。转义符不用反斜杠，结果与 MySQL 的 `NO_BACKSLASH_ESCAPES`、PostgreSQL 的 `standard_conforming_strings` 无关（MySQL 开了 `NO_BACKSLASH_ESCAPES` 时连接串要写 `NoBackslashEscapes=true`，这是 MySqlConnector 对所有参数的要求）。大小写照各库：SQLite 只对 ASCII 字母不区分，PostgreSQL 与 Oracle 区分，MySQL 与 SQL Server 按排序规则；`MoreSettings.EnableILike` 仍用 `ilike`；带 `StringComparison` 的重载忽略比较方式。要通配用 `SqlFunc.Like`。其余数据库（TiDB、OceanBase、openGauss、人大金仓、达梦等兼容库，没有在真实库上验证）沿用 SqlSugar 自己的翻译、按通配匹配，运行时数据源不施加约定，同样按通配匹配；应用在 `Apply` 之前自己登记了同名外部函数的以应用的为准，之后整体替换 `SqlFuncServices` 列表会丢掉这三个翻译 |
| PostgreSQL 会话 | 连接串（含从库）的启动参数 `Options` 追加 `-c standard_conforming_strings=on`，并写上 `Timezone=UTC`（连接串写了它，Npgsql 就不读 `PGTZ` 环境变量），服务器在建连时施加它们，优先于库与角色的缺省值；连接串把 `Timezone` 或 `-c TimeZone` 写成 UTC 以外的时区时 `Apply` 抛 `ArgumentException`；原因与对原生 SQL 的影响见 [SqlSugar Provider](/persistence/sqlsugar#postgresql-注意事项)。连接串已显式写成 on 以外的值时 `Apply` 抛 `ArgumentException`，方式二要在 `Apply` 之前设好数据库类型与连接串；会话里自己 `SET … = off` 的不支持；PgBouncer 要 1.20 及以上（按其文档，没有实测）；PostgreSQL 系其他 `DbType` 与运行时数据源不加 |
| 作用范围 | 只管实体：声明在 `System.*` 类型上的属性原样交还 |
| 映射缓存 | 实体映射按数据库类型分开缓存：`Apply` 把配置的反射信息缓存包一层（应用设过的也一样），键带上数据库类型，`ConfigId` 相同、库类型不同的连接（如不同库类型的租户分片都是 `shard`）各建各的映射，同类型的共用一份 |

### 建表与索引

- `InitTables` 建缺表、加缺列，按落点分组：启动时没有调用也就没有分片，租户实体在默认连接建表（分片库的表结构由应用管理）；带 `[Tenant]` 或登记到命名连接的实体在各自的连接上建表；分表实体走 `CodeFirst.SplitTables()`。删列、改名、改类型不在范围内，生产库的结构演进走迁移脚本。
- 给已有行的表加非可空列：PostgreSQL 上数值、枚举、布尔与 `Guid` 列由约定回填缺省值，代价是此后每次 `InitTables` 都对这些列重发一次 `SET DEFAULT`；SQLite 由 SqlSugar 加成可空列，已有的行读回 CLR 缺省值；非可空字符串、日期时间列与其他数据库不受支持，新列声明成可空，或重建开发库、走迁移脚本。
- 索引：`InitTables` 建表后按名字查不到才建，已有的不改不删，再次建表不重复建。表里已有重复数据时唯一索引建不出来，`InitTables` 失败、启动失败，先去重。一起建表的实体之间索引同名（不区分大小写，多半是显式的名字撞了）时，`InitTables` 在建任何表之前抛 `InvalidOperationException`：PostgreSQL、SQLite 与 Oracle 的索引名按架构唯一，按名字查到已有的就跳过，后建的那张表会静默少一个索引。
- 部分唯一索引：特性开着 `InitTables` 时经 `SqlSugarConventions.InitTables` 补建；应用自己建表（租户独立库、迁移工具）也要调它，直接调 `CodeFirst.InitTables` 建不出。键含可空列时，含 NULL 的键不受约束，各数据库一致。已有同名的不改不删：库里已有同名的带 `IsDeleted` 列的唯一索引时会被跳过，要先手动删掉那个索引。MySQL 的函数索引要求 8.0.13 及以上，更早的版本与 MariaDB 上语句失败、`InitTables` 报错。
- 不支持部分唯一索引的数据库：MySQL 的兼容库（TiDB、OceanBase、Doris、GoldenDB、TDSQL，以及 `DbType.MySqlConnector`）、Oracle 的兼容库（达梦、OceanBase Oracle 模式）、ClickHouse、QuestDB、TDengine、DuckDB、Access、DB2、HANA，以及源自 PostgreSQL 而没有验证过的人大金仓、openGauss、GaussDB、瀚高、Vastbase、PolarDB。已登记的软删除实体声明了唯一索引（列里没有 `IsDeleted`）而它落的连接是这些数据库时，启动即失败，一次列出全部实体，不论是否开着 `InitTables`；`InitTables(client, …)` 在建任何表之前同样抛出。
- 事务：`SqlSugarConventions.InitTables` 在连接上没有事务时，每个实体的表先开事务再建、建完提交；连接上已有事务时在其中建，由事务的持有者提交。SqlSugar 自己的建表入口先进进程级的建表锁再开事务，与分表首写（写事务里按需建当月的表）次序相反，SQLite 上同一个库两边会互等到忙等超时，所以应用自己建表也经 `SqlSugarConventions.InitTables`。
- 写入的文本按参数传：`SqlSugarConventions.Apply` 还装上 `StaticConfig.CompleteInsertableFunc` 与 `StaticConfig.CompleteUpdateableFunc` 两个进程级的扩展点，只对仓储发起的写入生效。应用自己也设时用 `+=`，用 `=` 会覆盖掉，文本退回拼成字面量。
- 分表按需建表：`SqlSugarConventions.Apply` 给 SqlSugar 装上进程级的扩展点 `StaticConfig.CompleteInsertableFunc` 与 `StaticConfig.SplitTableCreateTableFunc`，`Insertable(…).SplitTable()` 缺少的表先用独立连接（不取自连接池、只连主库）建好再写入。应用自己也设这两个扩展点时用 `+=`，用 `=` 会覆盖掉。SQLite 等其他数据库、自定义分表规则（`SplitTableService`）、`SplitTable(SplitType)` 与 `Fastest<T>().SplitTable()` 仍由 SqlSugar 在写入的事务里建。
- MySQL 事务的隔离级别：登记了分表实体时，工作单元在 `DbType.MySql` 与 `DbType.MySqlConnector` 的连接上用读已提交开事务，含事务开着之后才首次取用的连接；没有登记分表实体的应用与其他数据库照旧用缺省级别。应用先在连接上自己开了事务的，级别以应用的为准。

### 实体落点、读写分离与差异日志

- 实体落点（规则见 [SqlSugar Provider](/persistence/sqlsugar#多库落点)）：落点不成立时抛出的是携带 `PERSISTENCE_VALIDATION_004` 的 `FrameworkException`。用缺省落点规则时，带 `[Tenant]` 或登记到命名连接的已登记实体在启动时就校验，不成立即中断启动；`shard` 只在带分片的调用里存在，不在启动时校验。带分片的调用交给回调的分片绑定，主值是租户连接串，属性含 `tenant`、`provider` 与透传属性。
- 读写分离（读写怎样路由与从库怎样配置见 [SqlSugar Provider](/persistence/sqlsugar#读写分离)）：提交之后同一作用域的读也在主库上。作用域的配置副本上只有此刻能读的从库。默认连接与命名连接的从库周期探测，健康项是 `SqlSugarPersistenceFeature.ReplicaHealthName`（`persistence.sqlsugar.replicas`）；分片连接的从库由回调按分片绑定给出，不探测。没配从库时没有探测与健康条目。
- 差异日志（开启方式与注意事项见 [SqlSugar Provider](/persistence/sqlsugar#差异日志)）：开启的实体走 SqlSugar 的泛型构建器。回调里调用方的 AsyncLocal 可读，当前调用经 `SqlSugarDiffLogData.Services` 里的 `IInvocationAccessor` 取；缓冲时在回调里复制值。更新时，SqlSugar 按主键查前后值会把主键先转成文本：两头的空白裁掉，`null` 当成空值，`DateTime` 只留到毫秒，`DateTimeOffset` 转不回来。这几种主键的行改成一行一条按条件的更新，前后值用更新语句自己的条件查。

### 写入与事务

> 图：SqlSugar 工作单元在第一次写入时才开事务，之后首次碰到的连接再补开；提交逐连接进行，是顺序提交而不是两阶段提交

- 行锁：更新与删除的读取带 `TranLock`（`FOR UPDATE` / `UPDLOCK`），读取与写入之间别人改不了这一行；SQLite 不支持行锁，由它的数据库级写锁保证。
- 分表实体：跨分表的查询是多表 `UNION ALL`，加不了行锁，所以先跨分表找到行，再按它的分表字段到所在的那张表上加行锁重读，比对与写回以重读的行为准；每次更新与删除因此多一次按主键的单表查询。分表字段写入后不要再改：指到别的表时更新返回 `PERSISTENCE_CONFLICT_001`，批量时只影响那一项。
- 游离实例更新：并发戳与当前行不同返回 `PERSISTENCE_CONFLICT_001`；通过后把调用方的实例整行写入，创建时间、租户与删除标记取当前行的值，调用方实例上的这几个值不生效，写入后调用方实例拿到它们。按主键更新影响 0 行（行在加锁前已被删除）也返回 `PERSISTENCE_CONFLICT_001`。
- 并发新增同一标识：检查之后别的事务提交了同一标识，插入撞上主键约束。PostgreSQL 系语句失败后整个事务进入中止状态，所以仓储另开一个不在事务里的连接核对这些标识：确已存在就返回 `PERSISTENCE_CONFLICT_002`，批量时这次写入的项统一报告；否则异常原样抛出。之后工作单元只能回滚：处理器忽略失败返回成功时，提交回滚并返回同一错误，不会对一个已中止的事务执行 `COMMIT`。
- 唯一键重复：新增、更新、软删除的写入失败又不是标识重复时，同样另开连接核对实体的唯一索引（这次写入里两项同键，或已提交的另一行同键；软删除实体的部分唯一索引只比较未删除的行；实体自己的唯一 `[SugarIndex]` 也核对，分表实体不核对），撞上返回 `PERSISTENCE_CONFLICT_003`（参数 `index` 是索引名），这次写入的项统一报告，工作单元随后只能回滚；核对不到的（与本工作单元先前未提交的行冲突、大小写不敏感排序规则下只差大小写、键含空值）异常原样抛出。
- 批量分段（规则见 [SqlSugar Provider](/persistence/sqlsugar#批量写入分段)）：按主键取行每段最多 500 个主键；写入每条命令的行数是参数预算（SQL Server 2000，PostgreSQL、MySQL、Oracle 60000，SQLite 500，其他按 2000）除以实体的列数、最多 500 行；各段在同一事务里依次执行，任何一段失败按这次写入的全部项报告并整体回滚；开了差异日志的实体每段各自触发回调。
- 几列主键：更新与删除按全部主键列找行。批量更新时别的主键列与当前行不同，那一项返回 `PERSISTENCE_CONFLICT_001`；主键里的时间只差不到一微秒（.NET 到 100 纳秒，库里只到微秒）算同一个值，写入前换成库里的。
- 物理删除：要删的行都已加锁取到，语句却少删了（多半是数据库的触发器拦下了），抛出 `InvalidOperationException`，不当成删掉了；数据库不报行数时（SQL Server 开了 `NOCOUNT`）不核对。
- 软删除：在取回的当前行上打标并整行写回，调用方实例随后拿到删除标记，以及当前行的修改时间与并发戳。
- 实体类型没有 `new()` 约束（开了差异日志的实体与按条件写入除外）。
- 按条件写入（`UpdateWhereAsync`、`PurgeWhereAsync`）：一条语句写完，条件里带上租户、软删除与实体过滤器；分表实体按表名的次序逐张表各发一条；开了差异日志的先锁行取主键，再按每段最多 500 个主键写。用法见 [SqlSugar Provider](/persistence/sqlsugar#按条件更新、删除用哪个)。
- 锁行读取（`FindForUpdateAsync`、`FindManyForUpdateAsync`）：与更新、删除同一条加锁取行路径，按标识排序取。
- 只读工作单元不开事务、拒绝写入（`PERSISTENCE_UNEXPECTED_001`，仓储写入的通用规则见 [Persistence.Abstractions](./persistence-abstractions)）。直接用客户端写入（`Insertable` / `Updateable` / `Deleteable`）之前先调 `EnsureTransactionAsync`，它在只读工作单元里抛出携带这个码的 `FrameworkException`（Transaction 阶段转为同码结果）；不经它直接执行的写入不受守卫，也不在事务里。
- 作用域结束时事务仍未提交（中间件之外直接使用），释放即回滚。
- 跨库提交是顺序提交，不是两阶段提交：一次调用写了多个连接时，后一个连接提交失败，前一个已经提交；需要严格原子性的写入放在同一个库。
- SQL Server 的库要打开 `READ_COMMITTED_SNAPSHOT`（`ALTER DATABASE [库名] SET READ_COMMITTED_SNAPSHOT ON`）：缺省的读已提交是加锁读，别的工作单元读未提交的行要等写入方结束。

### 健康项、运行时数据源与库结构读取

- 健康项 `persistence.sqlsugar.database`：启动时同步探一次，之后按间隔在后台重探并缓存结果；探测对默认连接走一次数据库往返（打开连接并执行一条语句；`MongoDb`、`Custom`、`Odbc` 没有通用的语句，只打开连接），不开工作单元、不经管道，单次上限是这个间隔，驱动不理取消令牌时也不等它。连不上或超时为 Degraded（`KERNEL_UNAVAILABLE_005`，`reason` 写异常类型，完整异常进日志），应用仍在服务。
- 运行时数据源（用法见[连接与运行时数据源](/persistence/connections)）：数据库类型是 SqlSugar `DbType` 的名字（不区分大小写，`Custom` 与数字不认）；登记时由驱动解析连接串，格式错即 `PERSISTENCE_VALIDATION_006`。客户端是每个数据源一个的 `SqlSugarScope`，不施加协议约定、不挂过滤器与 AOP、不进工作单元，PostgreSQL 上不自动转小写、Oracle 上不自动转大写；不加进作用域客户端，`default` / `shard` 与实体落点不受影响。清单的配置节因此写 `XiHan:Persistence`（读 `XiHan:Persistence:SqlSugar` 与 `XiHan:Persistence:DataSources`）。
- 库结构读取与实体目录（规则见[连接与运行时数据源](/persistence/connections)）：缺省连接另开不在事务里的连接读，运行时数据源按定义登记后另建客户端；分表按已登记实体的模板折叠（模板里 `{year}` 四位，`{month}`、`{day}` 两位，不区分大小写）；驱动与 SqlSugar 的异常翻译为 `PERSISTENCE_UNAVAILABLE_006`，其余异常原样抛出。在 SQLite、PostgreSQL、MySQL、SQL Server 与 Oracle 上验证过：SQLite 没有注释，`INTEGER PRIMARY KEY` 报告可空（按主键改为不可空）；缺省值是数据库报告的原文（MySQL `x`、SQL Server `('x')`、Oracle `'x'`）；Oracle 读的是连接用户自己的数据字典，要 12c 及以上，11g 及更早的版本读列以 `PERSISTENCE_UNAVAILABLE_006` 失败。达梦、OceanBase Oracle 模式等 Oracle 兼容库走 SqlSugar 自己的读列（类型名可能是 CLR 类型名，identity、缺省值、大小写混合的表名可能读不对），没有验证，读到的结构不作保证。

### 拼字面量的已知限制

SqlSugar 在一些路径上把字符串拼成字面量，只把单引号写成两个（上游编号 DotNetNext/SqlSugar#1460，待上游修复）。仓储已经避开（ADR-0100）：写入的文本与 `DateTime` 按参数传；按主键的几条，即 `FindManyAsync`、`FindManyForUpdateAsync`、批量方法的标识核对与加锁取回、物理删除，文本主键一个值一个参数；主键由几列组成时，物理删除按全部主键列比对，每个值都是参数。

不经仓储、直接用客户端的仍受影响：

| 写法 | 影响 | 改用 |
| --- | --- | --- |
| `Queryable<T>().In(ids)`（两个及以上值） | MySQL 上带反斜杠的字符串可以改写语句（SQL 注入）；SQL Server 上汉字查不到 | `Where(d => SqlFunc.ContainsArrayUseSqlParameters(ids, d.Id))` |
| `Deleteable(实体)`、`Deleteable<T>().In(ids)` | 同上；主键由几列组成时，各数据库上一个单引号就能改写语句 | `Deleteable<T>().Where(d => d.Id == id)` |
| `Insertable(列表)`、`Updateable(列表)` | 值里同时有 `'`、`)` 与 `\'` 时（如 `x\')`）多存反斜杠，不报错；Oracle 上文本里的 `@列名`、`:type` 等被改写，新增时含 `{SugarSeq:=}` 的可以改写语句（SQL 注入） | 仓储的 `AddRangeAsync`、`UpdateRangeAsync` |
| 同上，`DateTime` 列 | SQLite、MySQL、SQL Server 上只留到毫秒，SQLite 上整秒的多出 `.000`、按相等查不到；除 PostgreSQL 外早于 1900 年的变成 1900-01-01 | 同上 |
| 集合 `Contains`（仓储的规约里也是） | SQL Server 上汉字查不到；MySQL 开了 `NO_BACKSLASH_ESCAPES` 时带反斜杠的查不到 | `SqlFunc.ContainsArrayUseSqlParameters` |

```csharp
// db：本作用域的 ISqlSugarClient；unitOfWork：本作用域的 SqlSugarUnitOfWork
var docs = await db.Queryable<Doc>().Where(d => SqlFunc.ContainsArrayUseSqlParameters(ids, d.Id)).ToListAsync();
await unitOfWork.EnsureTransactionAsync(ct); // 在调用的工作单元里直接用客户端写入之前
await db.Deleteable<Doc>().Where(d => d.Id == id).ExecuteCommandAsync();
```

## 扩展点

| 扩展点 | 做法 |
| --- | --- |
| 实体落点 | 实现 `IEntityConnectionSelector`，在装配特性之前注册为单例；同一工作单元里对同一实体类型的选择结果必须稳定 |
| SqlSugar 原生能力 | AOP 事件、`SqlFuncServices`、实体服务与表服务回调写在回调的 `ConnectionConfig` 上；`Apply` 保留已有的回调并先执行它们，之后整体替换 `SqlFuncServices` 列表会丢掉字符串匹配的翻译 |
| 列与索引约定 | `SqlSugarConventions.Configure(property, column)`、`ConfigureIndexes(type, entityInfo)` 接进应用自己的实体服务回调；自己建表经 `SqlSugarConventions.InitTables` |
| 标识生成 | 在装配前注册自己的 `IIdGenerator<Guid>`，特性用 `TryAdd` 登记缺省实现 |
| 运行时数据源 | 再登记一个 `IDataSourceProvider`（`AddDataSourceProvider<TProvider>`）接 SqlSugar 不支持的数据库类型；注册表按顺序取第一个支持该类型的 Provider |
| 库结构读取 | 在装配前注册自己的 `ISchemaReader`，特性用 `TryAdd` 登记 `SqlSugarSchemaReader` |

本包的测试继承 Persistence.Conformance 的套件：仓储套件在 SQLite、PostgreSQL、MySQL、SQL Server 上跑，库结构套件另在 Oracle 上跑；写自己的 Provider 时照同样的方式验证，见[一致性套件](./conformance#persistence)与[写一个 Provider](/extending/provider)。

## 相关

- [SqlSugar Provider](/persistence/sqlsugar)、[持久化与 Provider](/persistence/overview)、[工作单元与事务](/persistence/unit-of-work)
- [建表约定与索引](/persistence/schema)、[连接与运行时数据源](/persistence/connections)、[租户分片与分库](/multi-tenancy/sharding)、[审计](/common/auditing)
- [Persistence.Abstractions](./persistence-abstractions)、[Persistence.EntityFrameworkCore](./persistence-entityframeworkcore)
- 规范：RFC-0005《领域协议与持久化》
- 官方文档：[SqlSugar](https://www.donet5.com/Home/Doc)
