# ADR-0390 SqlSugar 分表在写入前用独立连接建好

## 状态

已采纳。改动范围：
- `Persistence.SqlSugar`：新增内部类型 `SplitTableCreation`，`SqlSugarConventions.Apply` 首次调用时装上。分表实体插入时缺少的表，先用独立连接建好并提交，再写入。
- 测试：`Persistence.SqlSugar.Tests` 加 `SqlSugarSplitTableCreationTests` 与实体 `SplitCreationRecord`。
- 文档：`persistence/sqlsugar.md`、`packages/persistence-sqlsugar.md`、更新日志。

公开签名不变，`PublicAPI` 文件不动；规范不涉及分表的建表时机，不改。

## 日期

2026-12-18

## 背景

应用在一个事务里写几张按月分表的表。PostgreSQL 上压测时把当月的表改名、模拟换月，第一批写入全部卡住，直到命令超时（SqlSugar 缺省 300 秒）才有人失败、其余继续。两个并发事务就能复现。

## 查明的事实

- **SqlSugar 的分表插入**：`SplitInsertable.CreateTable` 在写入之前查表在不在，不在就在写入所在的事务里调 `CodeFirst.InitTables<T>()`，后者占着进程级的静态锁 `CodeFirstProvider.LockObject` 执行建表。
- **互等**：事务 1 建好 A 的新表、没提交，接着写 B，要建 B 的新表，等 `LockObject`；事务 2 占着 `LockObject` 建 A 的同一张表，被数据库挡住，等事务 1 提交。数据库看不到进程内的锁，检测不出死锁，只能等命令超时。
- **只在换周期时发生**：表建好之后的写入不建表。
- **SQL Server 上没有卡死**：没有本改动时，LocalDB 上 2 与 40 个并发事务首写都成功。
- **MySQL 与 Oracle 上的另一个后果**：建表语句会隐式提交当前事务，缺表时业务事务的前半段提前提交，之后的失败回滚不了它。本机没有环境，按两种库的文档推断。
- **SqlSugar 的扩展点**：`StaticConfig.SplitTableCreateTableFunc` 在 `SplitTable()` 一开始、查表之前调用，参数只有实体类型与实体数组，没有连接。`StaticConfig.CompleteInsertableFunc` 在插入构建器建好时调用，构建器上有连接与同一个实体数组。`SplitTableGetTablesFunc` 与 `ICacheService` 不在插入的路径上，重写它们不起作用（实测）。

## 备选

1. **用 SqlSugar 的扩展点在独立连接上先建表**：采纳。所有 `Insertable(…).SplitTable()` 都经过它，仓储与直接用客户端的写入不用改。
2. **改 SqlSugar**：提过，维护者建议用扩展点，不合并。
3. **应用定时提前建好下一周期的表**：否决。分表按需建出是 SqlSugar 自己的功能，不该让每个应用再维护一个任务。
4. **仓储插入前自己核对、按表名直接插入**：否决。只管得到经仓储的写入，直接用客户端的要逐处改。
5. **扩展点里用线程变量记下连接**：否决。`Insertable()` 与 `SplitTable()` 不在同一个线程上调用时会拿错。改用实体数组作键。

## 决策

1. `Track` 在插入构建器建好时，把「实体数组 → 连接」记进弱引用表，只记带 `[SplitTable]` 的实体。
2. `Create` 按 `[SplitField]` 的值算出要写的表，没核对过的逐张核对，不在就建。同一张表在进程内只由一个线程建；核对过的记下来，此后不再查。
3. 建表用 `CopyNew()` 的客户端，实体约定随之带过去；只连主库；连接串加 `Pooling=false`，池被等表的事务占满时也建得了。多个进程同时建时，后到的核对到表已在就继续。
4. 只管 PostgreSQL、SQL Server、MySQL、Oracle 上施加过 `SqlSugarConventions.Apply` 的连接。SQLite 整库只有一个写者，另开连接会等自己；其余的库没有验证。应用自己定分表规则的（`SplitTableService`、`[SplitTable]` 的 `CustomSplitTableService`）也不管。这些照旧由 SqlSugar 在事务里建。

## 影响

- **使用方**：不用改代码。应用自己也设 `StaticConfig` 这两个扩展点时用 `+=`，用 `=` 会把框架的覆盖掉。
- **回滚**：写入的事务回滚后，新建的空表留下；以前在 PostgreSQL 与 SQL Server 上随事务一起回滚。
- **ADR-0385** 的锁序只涉及 SQLite，那里仍由 SqlSugar 在事务里建，不受影响。
- **验证**（本机 Windows，Release）：
  - `SqlSugarSplitTableCreationTests` 10 例（PostgreSQL）：改动前失败 8 例，改动后全部通过、连跑三遍都过。另两例（从库落后、表被删后重建）守住原有行为。
  - 解决方案零警告构建；全量测试 6818 例（PostgreSQL 开着）0 失败。`Persistence.SqlSugar.Tests` 的 SQL Server 用例在 LocalDB 上 52 例通过。MySQL 与 Oracle 没有环境，没有实测。
  - 一个应用的下单接口，每单一个事务写三张按月分表的表。宿主停着时把当月的表改名、关掉启动建表，再启动并立即压，命令超时设 20 秒。换月后的第一波：

    | 连接池 | 并发 | 改动前 | 改动后 |
    | --- | --- | --- | --- |
    | 60 | 20 | 20 单里 2 单返回 500，其余卡满 20 秒 | 460 单全部成功，最长 1 秒 |
    | 60 | 40 | 未测 | 640 单全部成功，最长 0.9 秒 |
    | 200 | 100 | 未测 | 755 单全部成功，最长 1.2 秒 |
    | 30 | 100 | 未测 | 全部返回 500，连接池耗尽，见下一节 |

## 没有解决的

- **每次分表插入仍另占一个连接**：SqlSugar 每次都用 `CopyNew()` 另开连接核对表，没有扩展点能绕开。写事务已经占着一个，并发的写事务数到连接池上限就会互等到连接超时。连接池上限要大于并发的写事务数，数据库的最大连接数相应放开。
- **`SplitTable(SplitType)` 与 `Fastest<T>().SplitTable()`**：前者不调扩展点；后者给的实体数组是另一份，认不出连接。两者仍由 SqlSugar 在事务里建。

> 修订（2026-12-29）：补上 MySQL 的隔离级别。有了 MySQL 与 Oracle 的测试环境，查明 MySQL 上还有一个后果：
>
> - 分表由另一个连接建出，写入的事务用的是缺省的可重复读。事务取过快照（读过任何表）之后，新表写得进去，但 `information_schema` 里看不到它，对它的 `SELECT`、`SELECT … FOR UPDATE`、`UPDATE … WHERE` 与 `UNION ALL` 都报 1412「Table definition has changed」。仓储新增之前要核对标识，快照总是已经取过，所以每个新周期的第一笔写入之后，同一事务里再查找就是「找不到」，再列出就报错。
> - PostgreSQL、SQL Server、Oracle 缺省是读已提交，每条语句看到的都是最新提交的，没有这个问题。SQLite 的分表建在写入的事务里，也没有。
> - MySqlConnector 开事务时总是写明 `REPEATABLE READ`，改服务器或会话的缺省级别不起作用，只能在开事务时指定。
>
> 改法：
>
> - 登记了带 `[SplitTable]` 的实体时，工作单元在 MySQL 连接上用读已提交开事务，其他数据库的连接照旧。没有分表实体的应用不变：不为用不到的功能改它的隔离级别。
> - 事务开着之后才首次取用的连接，SqlSugar 在取连接时已按缺省级别补开。工作单元取到它时，还没执行过语句就回滚这个空事务、按读已提交重开；执行过语句的（应用绕过仓储直接用了它）不动，否则会丢掉已写的行。
> - 应用自己先开了事务的，级别以应用的为准。
>
> 没有采用的：加锁读绕过快照（同样报 1412）；在写入的事务里建表（MySQL 的建表语句隐式提交事务，写到一半的数据提前提交）；所有 MySQL 应用都改（没有必要，而且 `binlog_format` 是 `STATEMENT` 的数据库会拒绝读已提交下的写入，错误 1665）。
>
> 验证：`SqlSugarSplitTableVisibilityTests` 在五种数据库上写进三张还不存在的分表，每写一张就在同一事务里查找、更新、计数，再锁行读取、按条件更新、删除与清除；另有失败时整体回滚、命名连接（事务开始前后首次取用各一种）、绑定命名连接的工作单元、应用自己的级别与直接执行的语句。改之前 MySQL 上全部失败，改之后全部通过。临时让所有 MySQL 事务都用读已提交，仓储一致性、批量写入、唯一键冲突、按条件写入与分表并发的用例照样通过。
>
> 仍然没有解决的：应用不经仓储、自己开事务写分表的，要自己用读已提交开。
