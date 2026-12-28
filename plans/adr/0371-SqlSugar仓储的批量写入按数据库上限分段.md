# ADR-0371 SqlSugar 仓储的批量写入按数据库上限分段

## 状态

已采纳（`spec/rfcs/0005-persistence.md` 随之修订：「批量」一节与 Provider 表 SqlSugar 一行）。修订 ADR-0013「修订说明（2026-11-01）」里批量写入「各自仍是一次调用」的写法；落实 ADR-0012 与 `conventions/batch-first.md` 第 8 条（Provider 可以按后端限制分片并对调用方透明）。

## 日期

2026-12-01

## 背景

BasicApp 的 CI 在 SQL Server 上报 `SqlException` 8003：「The incoming request has too many parameters. The server supports a maximum of 2100 parameters.」语句是 `INSERT [sys_user_department] (...) SELECT N'…' AS [user_id], … UNION ALL SELECT …`，来自一次 `IRepository<T, TKey>.AddRangeAsync` 写 1100 行。BasicApp 为绕开它在测试里把 1100 行拆成每批 200 行。

根因（按 SqlSugar 源码核对，并在本机 SQL Server 2022、PostgreSQL、MySQL、Oracle 23 与 SQLite 上实测）：

- 仓储把通过校验的全部行交给一次 `InsertableByObject(list)` / `UpdateableByObject(list)` / `DeleteableByObject(list)`（开启差异日志的实体走泛型构建器，ADR-0044），SqlSugar 把它们拼成一条命令。
- 插入：值多数内联成字面量，`InsertBuilder.GetDbColumn` 对带 `SqlParameterDbType` 的列每行生成一个参数——约定给每个 `DateTimeOffset` 列挂了转换器（ADR-0037），`TimeOnly`、`DateOnly`、枚举存字符串等也是。SQL Server 的 `SqlServerInsertBuilder` 按 200 / 100 / 50 行（看列数）拼成几条 `INSERT … SELECT … UNION ALL`，仍是同一条命令、同一份参数表，一次请求最多 2100 个参数：三个时间列的实体七百行就超。其他库的上限按语句算，SqlSugar 在 PostgreSQL 上每 200 行一条语句（Npgsql 一条语句 65535 个参数），SQLite 一条语句（缺省最多 32766 个参数），MySQL 由 MySqlConnector 在客户端代入参数、没有个数上限，Oracle 不到 500 行一条 `INSERT ALL`、500 行起 SqlSugar 自己每 100 行执行一次，眼下的行数都碰不到。
- 更新：SQL Server 的 `SqlServerUpdateBuilder` 同样每行经 `GetDbColumn`，按 200 行拼成 `UPDATE … FROM … INNER JOIN (SELECT … UNION ALL …)`，仍是一条命令，同理超限。开启差异日志时 SqlSugar 另按主键 `WhereClassByPrimaryKey` 把每行的主键条件用 `OR` 连起来、每行一个参数，查写前值与写后值：SQLite 的表达式深度最多 1000，三千行的批量更新报「Expression tree is too large (maximum depth 1000)」（本次的测试发现，与 SQL Server 无关）。
- 删除：按实体删除把主键内联成字面量 `IN` 列表，不生成参数，不受参数上限影响；Oracle 上 1000 项起 SqlSugar 自己拆成几个 `IN` 用 `OR` 连起来，其他库一万项起拆成几条语句。
- 按主键 `In(...)` 查询（`FindManyAsync`、`AddRangeAsync` 的标识预查、更新与删除的加锁取回、写入失败后的标识核对）：两个及以上主键内联成字面量（一个时是参数），不受参数上限影响；但 Oracle 19c 及以前的 `IN` 列表最多 1000 项（ORA-01795），SqlSugar 的查询不拆。本机的 Oracle 23.26（与 CI 同为 23 系的 Free 镜像）一千五百项照常执行，CI 上测不到。

## 备选

1. **仓储按数据库上限分段，每段一条命令，同一事务**（采纳）。
2. **SqlSugar 自带的分页写入 `PageSize(n)`**：分表入口不认它（`InsertMethodInfo.SplitTable()` 丢掉页大小）；按对象删除没有它；开启差异日志时每页以 `EnableDiffLogEventIF(…, DiffModel)` 重新开启，业务数据被换成上一份 `DiffLogModel`，回调拿不到 `SqlSugarDiffLogData`；事务外调用时它自己开事务；页大小也要调用方按参数上限去算。满足不了分表、差异日志与错误核对三项要求。
3. **批量复制（`Fastest<T>().BulkCopy` 等）**：绕开差异日志、唯一键与标识重复的核对和分表落表，各库实现不一，部分库要额外权限或临时文件。
4. **去掉转换器、让值全部内联**：转换器保证 `DateTimeOffset` 按 UTC 往返（ADR-0037、ADR-0231），内联的日期时间字面量在各库上精度与时区解释不一；`TimeOnly`、`DateOnly` 等 SqlSugar 自己也生成参数，去不干净。
5. **在文档里要求调用方自己分批**：批量优先第 8 条，批次大小由调用方控制，但 Provider 不得把后端限制转嫁给调用方；BasicApp 正是这样绕开的，每个调用方都得知道各库的上限。

## 决策

- 新增内部类型 `CommandBatches`（`Persistence.SqlSugar`）：
  - `MaxRows = 500`：一条命令最多带的行数或主键个数，低于 Oracle `IN` 列表与 SQLite 表达式深度的上限（都是 1000）并留出余量。
  - `RowsPerWrite(dbType, columns)`：写入每条命令的行数 = 参数预算 ÷ 实体映射的列数（每行最多每列一个参数，按列数算更保守），夹在 1 到 `MaxRows` 之间。
  - 参数预算按库：SQL Server 2000（上限 2100，同一命令里的多条语句共用）；PostgreSQL、MySQL、Oracle 60000（一条语句 65535）；SQLite 30000（3.32 起缺省 32766；2026-12-28 起为 500，见 ADR-0100 同日的修订）；其他 `DbType` 没有核对过，按最严的 2000。
- `SqlSugarRepository`：
  - 列表写入（`AddRangeAsync`、`UpdateRangeAsync`、软删除与物理删除的 `RemoveRangeAsync`）按 `RowsPerWrite` 分段，每段一次 `InsertableByObject` / `UpdateableByObject` / `DeleteableByObject`（或差异日志的泛型构建器），在本工作单元的同一连接、同一事务里依次执行；单个实体的写入不变。行数按所用连接的数据库类型在首次批量写入时算出，同一仓储实例里复用。
  - 按主键 `In(...)` 的查询每段最多 `MaxRows` 个主键，合并结果；加锁取回各段的行锁都留到事务结束。
  - 任何一段写入失败时，标识重复与唯一键重复的核对针对这次写入的全部项（前面几段写入的行没有提交，另开的连接看不到，不会误报；分在两段里的同键两项照样看得见），报告方式与以前相同：这次写入的项统一返回 `PERSISTENCE_CONFLICT_002` / `PERSISTENCE_CONFLICT_003`，工作单元标为失败、提交时整体回滚；都不是时异常原样抛出，同样整体回滚。
  - 分段之间不检查取消：写入阶段是一步，开始写之前已检查过（批量优先第 7 条）。
  - 分表实体每段再由 SqlSugar 按 `[SplitField]` 分组落表；开启差异日志的实体每段各自触发差异日志事件（分表实体照旧每张表一次），前后值只含这一段的行，业务数据照旧是 `SqlSugarDiffLogData`。
- 公开 API、错误码、消息键、配置键都不变。

## 理由

- 分段在仓储里一处完成，插入、更新、删除、分表、差异日志与冲突核对走同一条路径，语义与以前相同；调用方不必知道各库的上限。
- 按列数算每行的参数是上界：SqlSugar 每列最多生成一个参数。比按 SqlSugar 内部「哪些列会生成参数」去精确计数稳，内部规则变了也不越界；代价是 SQL Server 上命令多几条（七列的实体每条 285 行）。
- 最多 500 行同时兜住与参数无关的两个上限（Oracle 19c 及以前的 `IN` 列表、差异日志在 SQLite 上的 `OR` 深度），也让单条语句的文本长度有界。
- 同一事务里依次执行，不另开连接、不并发，失败时整体回滚，与「写入阶段是一步」一致。

## 影响

- 行多的批量写入从一条命令变成几条，往返次数随之增加：SQL Server 上每条命令的行数是 2000 ÷ 列数，其他库每条最多 500 行；按主键取行每 500 个主键一次查询。行数不超过这些值时与以前完全相同。
- 差异日志的回调次数随段数增加，每次只含这一段的行；按事件计数或假设一次批量只有一条事件的应用要改为按行合并。
- 应用自己用客户端写入（`Insertable(list)` 等）不经仓储，不分段。
- BasicApp：框架发版并升级后，`DataScopeTests.DepartmentsWithMoreThanAThousandMembers_ExpandToEveryOne` 里为绕开参数上限把 1100 行拆成每批 200 行的写法可以收回成一次 `AddRangeAsync`。
- 验证：
  - 新增 `SqlSugarBulkWriteTests`（门控库按各自的环境变量跑，SQLite 必跑），每例三千行：批量新增、按标识集合读回、批量更新、批量物理删除；最后一项撞上已提交行的唯一索引时整批按唯一键重复报告、前面几段一起回滚；分表实体跨两个月的批量新增、更新与删除；差异日志开启时插入、更新与删除的事件合起来正好覆盖每一行一次、业务数据都是 `SqlSugarDiffLogData`。修复前本机 SQL Server 2022 上三例失败（8003），SQLite 上差异日志一例失败（表达式深度）；修复后五个库 20 例全部通过。
  - `CommandBatchesTests` 核对每条命令的行数与分段。
  - 本机五个库都配上环境变量：`Persistence.SqlSugar.Tests` 574 例 0 失败（45 例是 PostgreSQL 从库的门控跳过），`Architecture.Tests` 97 例通过；经 SqlSugar 仓储的 `Auditing.Database`、`Localization.Database`、`MultiTenancy.Database`、`Scheduling.Database`、`Security.Database`、`Cli`、`Workflow.Database` 的测试全部通过（全量并行时 SQL Server 与 MySQL 上有几例启动超时，单独重跑通过）。
  - Oracle 19c 及以前的 `IN` 列表上限只按文档与 SqlSugar 源码处理，本机与 CI 的 Oracle 23 不再有这个上限，测不到。
