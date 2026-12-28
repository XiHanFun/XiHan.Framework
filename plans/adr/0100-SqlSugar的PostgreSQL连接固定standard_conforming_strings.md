# ADR-0100 SqlSugar 的 PostgreSQL 连接固定 standard_conforming_strings = on

## 状态

已采纳（`spec/rfcs/0005-persistence.md` 随之修订：Provider 表 SqlSugar 一行）。处理 ADR-0098「影响」里记下而没有处理的那一条（PostgreSQL `standard_conforming_strings = off` 下 SqlSugar 的多行写入失败）；不修订已有决定。

## 日期

2026-11-02

## 背景

第九批 m-sugar 在验证字符串按字面匹配时顺带发现：PostgreSQL 会话的 `standard_conforming_strings` 是 off 时，SqlSugar 一次写入多行、值里含反斜杠，生成的 SQL 不合法。本项按用户要求修掉它。

根因（SqlSugar 5.1.4.221 反编译核对）：SqlSugar 在若干路径上不绑定参数，而是把字符串值内联成 `'…'` 字面量，转义只做 `DbExtensions.ToSqlFilter`——把单引号写成两个（另有一个只在值里同时出现 `)` 与 `\''` 时才加倍反斜杠的启发式）。这只在 `standard_conforming_strings = on` 时正确；off 时普通字面量里的反斜杠是转义符。内联的路径：`PostgreSQLInsertBuilder` 的多行插入、`PostgreSQLUpdateBuilder` 的批量更新（`UPDATE … FROM (VALUES …)`）、按实体删除（`DeleteableProvider` 按主键 `IN (…)`，单个实体也是）、`Queryable.In(…)` / `Deleteable.In(…)`（`ToJoinSqlInVals`）、集合 `Contains`（`ContainsArray`）、`Storageable`。单行插入、单行更新、`UseParameter()` 的插入与更新、`Fastest` 的二进制 `COPY`、规约里的 `==` 与 `Contains` / `StartsWith` / `EndsWith`（ADR-0098）是参数，不受影响。

在 PostgreSQL 17 上实测（库级 `ALTER DATABASE … SET standard_conforming_strings = off`，值 `a\b`、`x\'y`、`tail\`、`line\n`、`tab\t`、`it's`、真换行、`\\`）：

- 值里有反斜杠后跟单引号：上面的内联路径全部报 42601（syntax error）。
- 没有的：**静默改值**——多行插入把 `a\b` 存成 `a` + 退格、`line\n` 存成换行、`\\` 存成一个反斜杠，主键随之变成另一个值；批量更新按改掉的主键匹配不到行、影响 0 行而不报错；`In`、集合 `Contains`、按实体删除静默漏掉这些行（5 个里只命中 1 个）。
- 仓储的 `AddRangeAsync`（多于一项时）、`UpdateRangeAsync`、`RemoveAsync` / `RemoveRangeAsync`、`FindManyAsync` 与批量方法的预查都走这些路径；规约里的集合 `Contains`（如工作流的 `CorrelationIds`）也是。

## 备选

1. **连接串的启动参数固定 on**（采纳）：Npgsql 的 `Options` 在建连时把 `-c standard_conforming_strings=on` 交给服务器，它优先于库、角色与配置文件里的缺省值，连接池复用时的重置（`DISCARD ALL`）也回到它；一处覆盖 SqlSugar 全部内联路径，也覆盖应用直接用客户端写的 `In`、批量写入，没有逐条命令的开销。
2. 每次打开连接执行 `SET standard_conforming_strings = on`：SqlSugar 在 `IsAutoCloseConnection` 下每条命令开关一次连接，多一次往返；会话 `SET` 还会被连接池的重置清掉。
3. 让这些路径都走参数：多行插入与批量更新有 `UseParameter()`，但按实体删除、`In`、`ContainsArray` 没有参数化的入口（SqlSugar 连 `Where("x in (@ids)", 数组)` 也是内联展开）；只改仓储的路径，应用直接用客户端的照样出错。
4. 改成 `E'…'` 字面量：要替换 SqlSugar 的插入、更新、删除构建器与 `ToSqlFilter`，没有扩展点。
5. 启动时查 `SHOW standard_conforming_strings`，off 即失败：不修复，只是把错误提前；设置还可能按角色或库各不相同，查一个连接不代表全部。

## 决策

- `SqlSugarConventions.Apply(config)` 在 `config.DbType == DbType.PostgreSQL` 时，对连接串与读写分离的从库连接串（`SlaveConnectionConfigs`）调内部类 `PostgreSqlStartupOptions.Enforce`：按 `DbConnectionStringBuilder`（`NpgsqlConnectionStringBuilder` 的基类，解析与引号规则相同，不必引用 Npgsql 的类型）解析，启动参数 `Options` 里没有 `standard_conforming_strings` 的就追加 ` -c standard_conforming_strings=on`（已有的启动参数保留）；已经写成 on（`on`、`1`、`true` / `yes` 的前缀，`-c name=value`、`-cname=value`、`--name=value` 三种写法）的原样不动；写成别的值是与 SqlSugar 冲突的显式配置，抛 `ArgumentException`（消息只说这个参数与它的值，不带连接串），方式一装配即失败——不静默改成 on。
- 方式一（特性按回调建客户端）在回调之后施加约定，默认连接、`shard` 连接、命名连接都带上；方式二由应用对每个连接配置调 `Apply`，要在调用之前设好数据库类型与连接串（之后再改的连接串不带这个参数）。
- 不加的：源自 PostgreSQL 的其他 `DbType`（人大金仓、openGauss、GaussDB、瀚高、Vastbase、PolarDB 等，驱动与 SqlSugar 构建器各不相同，没有验证）；运行时数据源（ADR-0078，不施加约定，是外部库）。
- 会话里自己执行 `SET standard_conforming_strings = off` 的不在支持之内（SqlSugar 的内联字面量随之出错）。
- 公开 API、错误码、消息键、配置键都不变；`Apply` 多了一种抛出（`ArgumentException`）。

## 理由

- SqlSugar 内联字面量的转义规则就是 on 的规则；让会话满足它的前提，比逐条路径绕开 SqlSugar 改动小，覆盖面却最全（含应用直接用客户端的代码）。
- 启动参数在建连时施加一次，没有逐条命令的开销；优先级高于库与角色的缺省值，正好覆盖「库或角色被设成 off」这种常见来源。
- 显式写成 off 时报错而不是覆盖：那是应用的明确意图，静默推翻会让应用自己的原生 SQL 换了语义而无人知晓。

## 影响

- 应用自己的连接（经同一个 `ConnectionConfig` 建出的全部连接：仓储、应用直接用客户端的查询与写入、`Ado` 的原生 SQL、`CopyNew` 的副本）都是 on。PostgreSQL 9.1 起缺省就是 on，没改过这个设置的库不变；库、角色或服务器设成 off 的，应用自己的原生 SQL 里普通字面量的反斜杠从转义符变成普通字符（要转义用 `E'…'`），这正是 PostgreSQL 的缺省语义。
- 连接串被重写：按 `DbConnectionStringBuilder` 重新序列化（实测键变成小写、含分号的值加双引号），Npgsql 解析结果相同；连接池按新的连接串分组。
- PgBouncer：按它的文档，1.20 起接受启动参数 `options` 里跟踪的参数，`standard_conforming_strings` 缺省就被跟踪；更早的版本拒绝 `options`，连接即失败——升级 PgBouncer，或在它的 `ignore_startup_parameters` 里加 `options`（那样这个参数被丢掉，会话取服务器的缺省值）。没有在 PgBouncer 上实测。
- 验证：新增 PostgreSQL 门控用例（库级 off：会话是 on 而不带约定的连接是 off；仓储的批量新增、按主键批量查找、规约里的集合 `Contains` 计数、批量更新、批量删除；客户端的多行插入、`In`、集合 `Contains`、批量更新、按实体删除），修复前 3 例全部失败（会话仍是 off；客户端多行插入报 42601；仓储调用以未处理异常结束），修复后通过；不连库的连接串用例 14 例（追加、保留已有参数、不重复、显式 on 不动、显式 off 拒绝且消息不带口令、从库、别的数据库与 PostgreSQL 系其他 `DbType` 不动）。把整个服务器设成 off（`ALTER SYSTEM`）重跑全部 PostgreSQL 门控用例：`Persistence.SqlSugar.Tests` 204 通过、41 跳过（其他库的门控）、0 失败，`Workflow.Database.Tests` 217 / 217。
- 其他数据库的同类核对（同一组值与路径，实测）：
  - SQLite、Oracle（Free 23）：全部路径正确（字面量里反斜杠不是转义符）。
  - MySQL 9.7 缺省模式：多行插入与批量更新正确（插入的字符串走参数，`ContainsArray` 自己加倍反斜杠），但 **`In(…)`、按实体删除（单个与批量）、`Deleteable.In(…)` 出错**——`ToJoinSqlInVals` 只加倍单引号，而 MySQL 缺省把反斜杠当转义符：值里有 `\'` 时报语法错误，没有的静默漏行。`NO_BACKSLASH_ESCAPES` 模式（连接串写了 `NoBackslashEscapes=true`）下反过来：这些路径正确，集合 `Contains` 因为加倍了反斜杠而漏行。MySqlConnector 没有建连时执行命令的选项，两种模式下 SqlSugar 各有一组路径不对，没有一个连接级设置能同时满足，本项没有处理（见待定）。框架自己的字符串主键（租户、调度、工作流定义）都是不含反斜杠与引号的受限标识符，不受影响；受影响的是应用里主键任意取值的字符串主键实体，以及对任意字符串用 `In` / 集合 `Contains` 的查询。
  - SQL Server 2022：字面量路径都正确；但 SqlSugar 的 CodeFirst 缺省把字符串列建成 `varchar`（`MoreSettings.SqlServerCodeFirstNvarchar` 缺省 false），缺省排序规则下中文与表情在所有写入路径（含参数化的单行插入）都存成 `?`——与字面量无关，本项没有处理（见待定）。
- 待定：
  1. MySQL 缺省模式下 `In` 与按主键删除的反斜杠：要么仓储对字符串主键改为自己绑定参数（普通、分表、差异日志三条删除路径都要改），要么等 SqlSugar 上游修 `ToJoinSqlInVals`。
  2. SQL Server 的 `varchar`：约定是否开 `SqlServerCodeFirstNvarchar`（已有的 `varchar` 列要迁移）。
  3. PostgreSQL 系其他 `DbType` 是否也加这个启动参数，要在真实库上验证。

> 修订（2026-11-02）：待定 1 已定——MySQL 上两个及以上值的 `In`、按实体删除（单个也是）与 `Deleteable.In` 在缺省 sql_mode 下对含反斜杠的值漏行或报语法错误，集合 `Contains` 在 `NO_BACKSLASH_ESCAPES` 下漏行，定为 SqlSugar 的上游缺陷：已报上游（[DotNetNext/SqlSugar#1460](https://github.com/DotNetNext/SqlSugar/issues/1460)，待上游修复），框架不在仓储里绕开。RFC-0005 的 SqlSugar 一行、本包 README 与 docs 包页写明受影响的路径与仓储方法、框架自己的受限标识符主键不受影响、应用的替代写法（主键不含反斜杠；缺省模式用集合 `Contains` 代替 `In`，`NO_BACKSLASH_ESCAPES` 下反过来；两种模式都对的逐个 `==` 与 `Deleteable<T>().Where(x => x.Id == id)`）。上游复现（只用 SqlSugar 与 MySqlConnector，`mysql:9.7` 两种模式实跑）见共享笔记 `o-upstream-mysql.md`。待定 2、3 不变。

> 修订（2026-12-28）：上一条修订里「框架不在仓储里绕开」作废，仓储对文本主键改为按参数传。原来当成漏行与语法错误，查明其实是 SQL 注入：
>
> - 只有一列主键时，SqlSugar 只把单引号写成两个（值里同时有 `)` 与 `\'`、且都不在开头，才另把反斜杠加倍）。MySQL 缺省 sql_mode 下，`FindManyAsync(["x\\", "); DELETE FROM t; -- "])` 删光整张表（MySqlConnector 一条命令可以带几条语句）；单独一个以 `\')` 开头的主键也能逃出引号，按实体删除一行即可中招。
> - 几列主键时，SqlSugar 按实体删除什么都不转义，五种数据库上主键里有一个单引号就改写了语句。
> - SQL Server 的字面量没有 `N` 前缀，汉字主键查不到，也就更新、删除不了；写入失败后按唯一键核对用的集合 `Contains` 同样，撞上唯一索引时报成未处理的异常。
>
> 改法：
>
> - 按主键取行、新增前的标识核对、加锁取回、分表的加锁重读、写入失败后的核对，文本主键自己写 `IN (…)`，一个值一个参数。分表实体的参数在合并各张表之后才挂上，各张表共用一份：由 SqlSugar 逐表复制的话，500 个主键跨六张表就超过 SQL Server 一次请求 2100 个参数的上限。
> - 物理删除仍按实体建出删除（`DataExecuting` 回调照常拿到要删的行），再把拼好的条件换成按参数传的；主键里只要有文本列就换，几列主键时比对全部主键列。普通、分表、差异日志三条路径合成一处。
> - 唯一键核对的文本列按参数传。
> - 整数、Guid 等主键拼成字面量没有歧义，照旧用 SqlSugar 的入口。
>
> 验证：`SqlSugarTextKeyTests` 在 SQLite、PostgreSQL、MySQL（缺省与 `NO_BACKSLASH_ESCAPES`）、SQL Server、Oracle 上跑同一组用例，改之前 MySQL 上整张表被删空、五种库上几列主键的删除都报语法错误，改之后全部通过。
>
> 仍然没有解决的：
>
> 1. 应用直接用客户端的 `In(…)`、`Deleteable(实体)`、`Deleteable.In(…)` 不经仓储，照旧受影响，等上游（DotNetNext/SqlSugar#1460）。
> 2. 规约里的集合 `Contains` 仍由 SqlSugar 拼字面量。`DbType.MySql` 上它自己加倍反斜杠，逃不出引号，但 `NO_BACKSLASH_ESCAPES` 下漏行，SQL Server 上漏掉汉字；下一条那种文本反斜杠被多写一个，各数据库上都对不上原值。`DbType` 是 MySqlConnector 等其他 MySQL 系的，按源码不加倍，没有实测。
> 3. 成批写入会改掉几种文本：见下一条修订，已改为按参数传。

> 修订（2026-12-28，成批写入）：仓储写入的文本也改为按参数传。上一条修订里「两行及以上、Oracle 的新增除外、只有一种文本」不全，查明范围是：
>
> - SqlSugar 把多行新增与按列表更新的文本拼成字面量。只有一行的列表更新也算，分表实体更新一个实体也算。SQLite、PostgreSQL、SQL Server、Oracle 都这样，MySQL 本来就按参数传。
> - 值里同时有 `'`、`)` 与 `\'`（`)` 与 `\'` 都不在开头，如 `x\')`）时，反斜杠全部多存一个。Oracle 新增时只有 `nvarchar2` 列不受影响，长文本、JSON 与 `varchar2` 列照样受影响。
> - Oracle 上文本里碰巧有 `@列名`，或 `:type`、`:date`、`:user` 这类 SqlSugar 当成关键字的参数名时被改写：`bob@name.com 12:type` 存成 `bob:Name.com 12:KWType_01`。
> - Oracle 新增时，文本里有 `{SugarSeq:=}` 的去掉这个标记后不加引号放进语句，是 SQL 注入（`nvarchar2` 列除外）。
> - SQLite 上文本里的空字符被换成 `\0` 两个字符，PostgreSQL 上一次更新多于 200 行时文本里的 `${0}` 被换成语句片段。这两条按源码判断，改之后的写法有用例。
>
> 改法：
>
> - 用 SqlSugar 的 `StaticConfig.CompleteInsertableFunc`、`CompleteUpdateableFunc` 两个扩展点，在语句拼出来之前给文本列换上写成参数的转换器（内部类型 `TextParameters`），由 `SqlSugarConventions.Apply` 安装，进程内一次。差异日志与分表走同一条路径。
> - 只管仓储自己发起的写入。应用直接用客户端的不变：行数不分段，换成参数会超过数据库的上限；对列表再用 `IgnoreColumns(true)`、`WhereColumns(…)` 时 SqlSugar 按列名找参数，换了名字就报错。仓储写入过程中执行的回调（SQL 日志、差异日志）里应用自己的写入同样不变。
> - 参数类型与原来的字面量对应：PostgreSQL 不标类型，`jsonb`、`uuid` 列照常能写；SQL Server 上声明为 `AnsiString` 的列按非 Unicode 传；Oracle 的 `nvarchar2`、`nclob` 列按国家字符集传。
> - 数字、Guid、日期、布尔拼成字面量没有歧义，照旧。
> - SQLite 每条命令的参数预算从 30000 降到 500（ADR-0371）：驱动执行每条语句都把命令的全部参数找一遍，参数越多每行越慢。
>
> 没有采用的：全局登记字符串转换器（查询读取也会经过它）；SqlSugar 的 `UseParameter()`（分表入口没有它，还要自己分页）；只对会走样的文本换参数（判断规则要跟着 SqlSugar 的内部实现走）。
>
> 验证：`SqlSugarTextWriteTests` 在 SQLite、PostgreSQL、MySQL（缺省与 `NO_BACKSLASH_ESCAPES`）、SQL Server、Oracle 上跑同一组用例，覆盖多行与单行、分表、差异日志、软删除、长文本、写满一段与各种列类型，并核对语句里不出现文本。改之前除 MySQL 外都失败，改之后全部通过。
>
> 代价：参数多，写入变慢。本机实测三千行、六个文本列的实体，SQLite 新增从约 40 毫秒到 130 毫秒、更新从约 100 毫秒到 310 毫秒，PostgreSQL 新增从约 80 毫秒到 110 毫秒、更新从约 100 毫秒到 140 毫秒，SQL Server 从约 0.4 秒到 1.2 秒，Oracle 新增不变、更新从约 2 秒到 3 秒。
>
> 仍然没有解决的：应用直接用客户端的 `Insertable(列表)`、`Updateable(列表)` 照旧拼字面量，受上面几条影响；要写任意文本就经仓储。

> 修订（2026-12-29，几列主键）：仓储对几列主键的实体不再用 SqlSugar 自己拼的主键条件。2026-12-28 的修订里「整数、Guid 等主键拼成字面量没有歧义，照旧用 SqlSugar 的入口」只对一列主键成立。
>
> 几列主键而没有文本列时，逐条实跑查明：
>
> - 按实体删除：`DateTime` 截到毫秒或整秒，`DateTimeOffset` 按当前区域的格式转成文本，都对不上，一行也没删却返回成功，MySQL 与 Oracle 上后者报日期格式错误。PostgreSQL 上 `Guid` 拼成 `character varying`，报 `operator does not exist`。
> - 更新单个实体：只要有一列主键带转换器（约定的 `DateTimeOffset` 列等），SqlSugar 就给每一列主键都找转换器，没有的那列抛 `NullReferenceException`。软删除走的也是更新。
> - `In(主键)` 只认一列主键，`FindManyAsync` 与全部批量方法都报「Only one primary key」。
> - 成批新增与更新：主键里的 `DateTime` 在 SQLite、MySQL、SQL Server 上只留到毫秒，更新找不到带微秒的行，不报错。这一条以前被上一条挡住，取行修好后才会碰到。
>
> 改法：
>
> - 物理删除：几列主键一律换成按参数比对全部主键列。条件逐行翻译再用 `OR` 接起来：整批行拼成一个表达式时层数太深，SqlSugar 翻译五百行，十分钟还没有完。
> - 更新单个实体：几列主键里有带转换器的，改成按条件更新，与差异日志用同一个实现。
> - 按主键取行：给 `In` 指明标识列。
> - 成批写入：主键里的 `DateTime` 与文本一样换上写成参数的转换器。
> - 更新前核对标识以外的主键列：与当前行不同时，批量更新的那一项返回 `PERSISTENCE_CONFLICT_001`，与更新单个实体一致。`DateTime` 到 100 纳秒而库里只到微秒（ADR-0231），差不到一微秒的算同一个值，换成库里的再写。不换时，Oracle 上新增后接着更新同一个实例，单个报并发冲突，批量一行也没更新到却返回成功。
> - 物理删除核对行数：行都已加锁取到，少删了就抛出异常。以前不核对，上面的删除才会悄悄失败。
>
> 验证：`SqlSugarCompositeKeyTests` 在 SQLite、PostgreSQL、MySQL（缺省与 `NO_BACKSLASH_ESCAPES`）、SQL Server、Oracle 上，对主键里带文本、时间、枚举、数字、日期与分表字段的实体各走一遍新增、查找、锁行读取、更新与删除，单个与超过一段的批量都有，另含软删除与差异日志。改之前全部失败，改之后全部通过。
>
> 仍然没有解决的：主键以外的 `DateTime` 列在成批写入时仍由 SqlSugar 拼成字面量，SQLite、MySQL、SQL Server 上只留到毫秒，与 ADR-0231 的微秒不符。
