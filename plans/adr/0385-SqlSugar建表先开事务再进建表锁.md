# ADR-0385 SqlSugar 建表先开事务再进建表锁

## 状态

已采纳。改动范围：
- `Persistence.SqlSugar`：`SqlSugarConventions.InitTables` 在连接上没有事务时，按实体先开事务、再调 SqlSugar 的建表入口，建完提交、失败回滚；连接上已有事务时照旧在其中建。普通实体与分表实体都一样，部分唯一索引照旧在建表之后补建。
- 测试：`Persistence.SqlSugar.Tests` 加 `SqlSugarInitTablesLockOrderTests`。
- 文档：`packages/persistence-sqlsugar.md`。

公开签名不变，`PublicAPI` 文件不动；规范不涉及建表的事务，不改。

## 日期

2026-12-07

## 背景

BasicApp 的集成测试在 CI 上偶发失败：初始化一个 SQLite 租户独立库时，`InitTables` 等 30 秒后报 `SQLite Error 5: 'database is locked'`，失败的表随时机不同。

## 查明的事实

- **SqlSugar 建表**：`CodeFirstProvider.InitTables(Type)` 先进进程级的静态锁 `LockObject`，再在连接上没有事务时 `UseTran` 开事务执行建表；`InitTables(params Type[])` 逐个调用它。
- **SqlSugar 分表首写**：`SplitInsertable` 的写入在没有事务时先开事务，然后 `CreateTable` 发现当前周期的表不存在，调 `CodeFirst.InitTables<T>()`，进同一把 `LockObject`。经仓储写入时框架的工作单元早已开了事务。
- **SQLite 的锁**：Microsoft.Data.Sqlite 开事务是 `BEGIN IMMEDIATE`，立即拿整库的写锁；拿不到就按连接的缺省超时（连接串的 `Default Timeout`，缺省 30 秒）忙等重试。`lock` 没有超时。
- **互等**：同一个库上，建表一侧「建表锁 → 库的写锁」，分表首写一侧「库的写锁 → 建表锁」。只有建表一侧有超时，30 秒后它失败、放开建表锁，分表写入随即完成，所以只看得到建表失败。
- **BasicApp 里的链条**：工作流的到期书签轮询扫到还没建表的租户独立库，调用失败；应用为这次失败登记一条异常日志，后台写入器约 1 秒后把它写进这个租户自己的库（按月分表，当月的表还没建），正赶上同一个库正在建表。
- **复现**（BasicApp，SQLite）：外部连接在独立库上开写事务，启动建表，1 秒后在写事务里做分表首写，建表 30 秒后以 `database is locked` 失败，确定性复现；建表改为先开事务、再调 `CodeFirst.InitTables` 后，同样的交错下分表写入立即完成，建表随后建完。
- PostgreSQL、MySQL、SQL Server 的锁按表或行取，两边碰的不是同一张表就不会互等；SQLite 的写锁覆盖整个库，最容易撞上。

## 备选

1. **建表先开事务再进建表锁**：采纳。两边同为「库的写锁 → 建表锁」，不再成环；SqlSugar 在连接上已有事务时本来就在其中建表，执行的语句与原来相同。
2. **框架给分表写入加锁、写前先建好当月的表**：否决。锁不住应用直接用客户端的分表写入，也改变不了 SqlSugar 建表内部的锁序。
3. **只在应用里避开（未就绪的库不让写日志）**：否决作为唯一修法。BasicApp 照样补上这道防线，但已就绪的库上建表（升级补表、补列）与分表首写同样可能同时发生，根因在框架的建表入口。
4. **调短忙等超时让失败更快**：否决。只是更快地失败，不解决互等。

## 决策

1. `SqlSugarConventions.InitTables` 逐个实体建表：连接上没有事务时先 `Ado.BeginTran()`，再调 `CodeFirst.InitTables([type])`（分表实体调 `CodeFirst.SplitTables().InitTables([type])`），成功提交、异常回滚并重新抛出；连接上已有事务时直接调用，由事务的持有者提交。
2. 建表失败抛出的异常类型与消息格式不变（仍经 SqlSugar 按实体包装）；部分唯一索引仍在全部普通实体建表之后逐个补建，不在建表的事务里。
3. 直接调 `CodeFirst.InitTables` 的仍是原来的锁序，文档已要求应用自己建表经 `SqlSugarConventions.InitTables`。

## 影响

- **使用方**：经 `SqlSugarConventions.InitTables` 建表（含特性开着 `InitTables` 时的启动建表）不再与同一个库上的分表首写互等；不用改代码。
- **事务范围**：以前 SqlSugar 只把建表语句放进事务，现在每个实体的建表前置读（库权限检查、表与列的查询）也在同一个事务里。MySQL 与 Oracle 的 DDL 照旧隐式提交，与原来相同。
- **BasicApp**：应用侧另有防线，未就绪的独立库不接受租户调用、日志也不往里写，不依赖本改动；本改动在框架发版、BasicApp 升包后生效。
- **验证**（本机 Windows，Release）：
  - `SqlSugarInitTablesLockOrderTests`：写事务拿着库的写锁时开始建表，1 秒后写事务里做分表首写；改动前分表写入等满建表一侧 5 秒的忙等、建表以 `database is locked` 失败（与 BasicApp CI 上的报错相同），改动后分表写入立即完成、建表随后建完，连跑三次都过。后来在 CI 的 Oracle 作业里失败过一次：同一进程里并行的 Oracle 用例在别的库上建表时占着 SqlSugar 进程级的建表锁，分表首写排在后面，建表一侧等满 5 秒的忙等。本机让并行用例在另一个库上拿着建表锁慢建表，失败稳定复现。用例改进不并行的集合 `CodeFirstLockGroup` 后，同样条件下连跑三次都过。
  - `Persistence.SqlSugar.Tests` 在 SQLite、PostgreSQL 上全部通过；MySQL、SQL Server、Oracle 与 PostgreSQL 从库没有环境，照常跳过。`Workflow.Database.Tests`、`Scheduling.Database.Tests` 与架构测试通过。
  - 解决方案零警告构建；全量测试（6739 例，PostgreSQL 开着）两例失败：`ObjectStorage.S3.Tests` 的 `RecordingHttpListenerTests` 与 `SqlSugarConnectivityProbeTests` 里 PostgreSQL 断开后恢复的那一例，都不经过建表，单独各重跑五次通过。

## 没有解决的

- SqlSugar 建表内部「先进锁、再开事务」属于上游的设计，没有报上游；绕过 `SqlSugarConventions.InitTables` 直接调 `CodeFirst.InitTables` 的仍可能与分表首写互等。
