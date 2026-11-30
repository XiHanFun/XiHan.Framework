# ADR-0364 SqlSugar 的 PostgreSQL 连接固定会话时区 UTC

## 状态

已采纳（`spec/rfcs/0005-persistence.md` 随之修订：Provider 表 SqlSugar 一行）。补 ADR-0037 的写入一侧，与 ADR-0100 用同一处连接串约定；不修订已有决定。

## 日期

2026-11-30

## 背景

BasicApp 的使用者在线上报模仿登录失败：开始模仿的接口成功，随后的每次调用都是 403，前端被踢回登录页；本机开发一切正常。线上的 PostgreSQL 原生装在系统时区为 `Asia/Shanghai` 的服务器上，库的缺省 `timezone` 随之是 `Asia/Shanghai`；本机与 CI 的库都是 UTC 的容器。线上库里各表最新写入的时刻都比真实时间早 8 小时，30 分钟的模仿会话一建出就已过期，会话门禁判它失效。

根因（SqlSugar 5.1.4.221 反编译与实测核对）：

- 约定的 `DateTimeOffsetConverter`（ADR-0037）把 `DateTimeOffset` 写成 UTC 的 `DateTime`、参数类型 `DbType.DateTime`。SqlSugar 的 PostgreSQL 提供器打开 Npgsql 的 legacy 时间戳模式，这个模式下 `DbType.DateTime` 是不带时区的 `timestamp` 参数。
- 列是 `timestamptz`，服务器把 `timestamp` 换算成 `timestamptz` 时按会话的 `TimeZone` 解释：会话是 `Asia/Shanghai` 时，UTC 的 06:50 被当成东八区的 06:50，存下的是 UTC 22:50（前一天）。批量更新的 `CAST(@p AS timestamptz)` 同样如此。
- 读取不经会话时区（二进制协议传 UTC 微秒，转换器按 Kind 还原），读回的时刻就比写入的早 8 小时。SQL 里同为参数的比较两边偏得一样，只有内存里的比较暴露：会话门禁拿读回的过期时间与时钟比，7 天的普通会话看不出来，30 分钟的模仿会话立即失效；验证码、登录锁定、两因素票据、密码重置令牌这类短窗口同样受影响，审计与登录日志的时间整体早 8 小时。
- 会话时区缺省取服务器的 `timezone`，`initdb` 按系统时区写入；`PGTZ` 环境变量与库、角色上的设置也会改它。框架此前不管它。
- BasicApp 的上一代（框架 3.x）没有这个问题：那时 `DateTimeOffset` 列不挂转换器，SqlSugar 缺省按 `DbType.DateTimeOffset` 传参，Npgsql 当带偏移的 `timestamptz` 写入，服务器不再换算。探针实测，会话 `Asia/Shanghai` 下缺省写法偏差 0、转换器写法偏差 −8 小时；会话 UTC 下两者都是 0。

## 备选

1. **连接串固定会话时区为 UTC**（采纳）：框架里的时刻一律是 UTC，会话也是 UTC，不带时区的值在库里按 UTC 解释与写入时的含义一致。一处覆盖全部路径：转换器的参数、批量更新的 `CAST`、应用直接用客户端写的 `DateTime` 参数与不带偏移的字面量，以及按会话时区计算的 `now()::date`、`extract`、`to_char`。
2. 给 PostgreSQL 单独一个转换器，参数按 `timestamptz` 传：只修经过转换器的路径，应用自己的 `DateTime` 参数、字面量与按会话时区的函数仍随服务器缺省；时刻的口径又多一种按库区分的转换器。
3. 关掉 Npgsql 的 legacy 时间戳模式：它是 SqlSugar 在提供器静态构造里打开的进程级开关，关掉后 `DateTime` 列（`timestamp`）不能再写 `Kind = Utc` 的值，`DateTime.MaxValue` 等无穷值的换算也变，连带改动应用自己对 Npgsql 的用法，面太大。
4. 只在文档里要求部署把服务器或库的时区设成 UTC：结果依赖部署环境，这次正是这样出的错。

## 决策

- `PostgreSqlStartupOptions.Enforce`（ADR-0100 的同一处，`SqlSugarConventions.Apply` 对 PostgreSQL 的连接串与读写分离的从库连接串调用）在连接串里写 Npgsql 的 `Timezone=UTC`：没写时加上；已写成 `UTC` 或 `Etc/UTC`（不区分大小写）的不动；都不用改时原样返回连接串。
- 用 `Timezone` 键而不是在 `Options` 里写 `-c TimeZone=UTC`：Npgsql 没写这个键时取 `PGTZ` 环境变量作为启动参数 `TimeZone` 发出，启动包里的独立参数在 `options` 之后施加，会盖过 `options` 里的设置；写了键就不再取 `PGTZ`。
- 连接串的 `Timezone`，或 `Options` 里的 `-c TimeZone=…` / `--timezone=…`，写成 UTC 以外的时区（含 `GMT`、`Zulu` 这类零偏移的别名）是与约定冲突的显式配置，抛 `ArgumentException`，消息只带这个设置与它的值、不带连接串；方式一装配即失败。
- 覆盖范围与 ADR-0100 相同：方式一的默认、`shard` 与命名连接，方式二由应用对每个连接配置调 `Apply`；源自 PostgreSQL 的其他 `DbType` 与运行时数据源（ADR-0078）不加。
- 其他数据库不加设置：MySQL `datetime(6)`、SQL Server `datetime2` / `datetimeoffset`、Oracle `timestamp`、SQLite 文本都不带时区，存取不经会话时区换算，框架也不在 SQL 里取数据库的当前时间。
- 公开 API、错误码、消息键、配置键都不变；`Apply` 多了一种抛出。

## 理由

- 时刻一律 UTC 是框架的口径（RFC-0005 的 UTC 往返），会话时区是这条链上唯一随环境变化的一环；把它固定下来，比在转换器里按库区分参数类型覆盖得全，也不增加转换器。
- 启动参数在建连时施加一次，没有逐条命令的开销；优先于库、角色与配置文件的缺省值，连接池复用时的重置也回到它。
- 显式写成别的时区时报错而不是覆盖：那是应用的明确意图，静默推翻会让应用自己的原生 SQL 换了语义而无人知晓。

## 影响

- 经这个配置的全部连接 `SHOW TimeZone` 是 UTC：应用原生 SQL 里的 `now()::date`、`date_trunc`、`extract`、`to_char` 按 UTC 计算，要按某个时区切日的写 `AT TIME ZONE`；与 MySQL、SQL Server 上存 UTC 日期时间时的结果一致。
- 已经在非 UTC 会话下写入的值不会被更正：那些时刻早了当时会话时区的偏移，由应用自己评估。
- 连接串被重写（按 `DbConnectionStringBuilder` 重新序列化，键变成小写），Npgsql 解析结果相同；连接池按新的连接串分组。
- PgBouncer：`TimeZone` 是它缺省跟踪的启动参数，没有在 PgBouncer 上实测。
- 验证：
  - 新增门控 `PostgresSessionTimeZoneConformanceTests`：临时库 `ALTER DATABASE … SET TimeZone = 'Asia/Shanghai'`，在上面跑整套仓储一致性套件，并核对约定的连接是 UTC、不带约定的连接是 `Asia/Shanghai`。修复前 8 例失败（审计时间、软删除、批量新增 / 更新 / 删除等 7 例与会话时区 1 例），修复后 37 例通过。
  - 连接串用例新增 8 例（保留显式 UTC 的三种写法；拒绝 `Timezone` 与 `Options` 里五种非 UTC 写法，消息不带口令），原有用例补核对 `Timezone`（含从库）。
  - `Persistence.SqlSugar.Tests` 510 例 0 失败（168 例是其他库的门控跳过），`Architecture.Tests` 97 例通过。
  - BasicApp 按本修复的框架源码快照构建，对缺省时区为 `Asia/Shanghai` 的 PostgreSQL（容器 `-c timezone=Asia/Shanghai`）跑模仿登录用例：修复前 4 例全部 403，修复后全部通过；登录、锁定、验证码、两因素、通行密钥、OAuth、会话等 15 个测试类共 40 例，修复前 5 例失败（错密锁定两例、OAuth 授权码与签名密钥轮换两例、强制改密一例），修复后全部通过。`Workflow.Database.Tests` 在同一台库上 548 例 0 失败（210 例其他库的门控跳过）。
