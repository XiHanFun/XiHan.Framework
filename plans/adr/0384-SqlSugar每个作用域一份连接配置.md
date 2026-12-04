# ADR-0384 SqlSugar 每个作用域一份连接配置

## 状态

已采纳。改动范围：
- `Persistence.SqlSugar`：方式一的作用域客户端不论配没配从库，默认连接与命名连接都用一份配置副本；`SqlSugarReplicaMonitor` 只把此刻能读的从库设到副本上，不再负责复制。
- 规范：RFC-0005「读写分离」里「每个作用域一份连接配置」一段改为对特性建的每个连接都成立，CHANGELOG 记 MINOR。
- 测试：`Persistence.SqlSugar.Tests` 加 `SqlSugarScopeConfigTests`（默认连接与命名连接各一例）。
- 文档：`persistence/sqlsugar.md`、`packages/persistence-sqlsugar.md`。

公开签名不变，`PublicAPI` 文件不动。

## 日期

2026-12-04

## 背景

BasicApp 的集成测试在 CI 上偶发 403：用户刚上传的聊天附件，紧接着发送时被判为不是本人上传的文件。库里那一行的 `created_by` 是空的。BasicApp 把当前主体挂在连接配置的 `AopEvents.DataExecuting` 上填创建人、修改人与删除人，上传与发送都经方式一的作用域客户端。

## 查明的事实

- **配置共用**：方式一在装配时按回调建一份默认连接的配置（命名连接各一份），没配从库时每个作用域的 `SqlSugarClient` 直接用它，所有作用域共用同一个 `ConnectionConfig`，也就共用同一个 `AopEvents`。配了从库时才经 `SqlSugarReplicaMonitor.ForScope` 用 `UtilMethods.CopyConfig` 复制，复制会新建 `AopEvents`。
- **SqlSugar 改共用的配置**：`SplitInsertable` 的同步与异步写入、`SplitTableUpdateByObjectProvider` 在每张分表上建内层构建器时先 `Context.Aop.DataExecuting = null`，建完再还原。`AopProvider.DataExecuting` 的 setter 写的是 `Context.CurrentConnectionConfig.AopEvents.DataExecuting`，正是那份共用的配置。`InsertableProvider` 建构建器时读同一处决定调不调回调。
- **后果**：一个作用域做分表写入的这段时间里，别的作用域建出的新增、更新、软删除不调回调。按代码推得（没有实测），两次置空交错时（A 取到回调后置空，B 取到空值后置空，A 还原，B 再「还原」成空），回调被永久清掉，直到进程重启。BasicApp 的审计日志按月分表、每秒批量刷写，正好与业务请求并发。
- **复现**（BasicApp，MySQL）：8 个用户各并发上传、发送 40 次，每轮 6 到 7 次落空；插桩显示落空的那几次插入时同一份配置上的 `DataExecuting` 为空，回调没被调用；关掉访问日志后两轮 0 次。
- **SqlSugar 自己的做法**：`SqlSugarScope` 给每个上下文的客户端 `CopyConfig` 一份配置，`CopyNew` 同样复制，可见配置本来就不该跨上下文共用。
- 从库路径早就因为读从库时临时改 `ConnectionString` 而按作用域复制（ADR-0118），没有这个问题。

## 备选

1. **方式一每个作用域都复制一份配置**：采纳。与从库路径、`SqlSugarScope` 一致；每个作用域多一次小对象分配（配置、`AopEvents`、`MoreSettings` 等），外部服务与缓存按引用沿用。
2. **在框架里给分表写入加锁、串行化**：否决。锁不住应用自己直接用客户端的分表写入，也挡不住 SqlSugar 别处的类似改动，还把无关请求排成一队。
3. **应用改用别的方式填审计字段（如在仓储或写入前手动填）**：否决。问题在框架共用配置，换个回调照样会被 SqlSugar 清掉；框架缺陷回框架修，应用不写兼容。

## 决策

1. `SqlSugarPersistenceFeature` 建作用域客户端时，默认连接与每个命名连接都取 `UtilMethods.CopyConfig` 的副本；配了从库的连接由 `SqlSugarReplicaMonitor.Route` 在副本上换成此刻能读的从库。分片连接的配置本来每个作用域现建，不变。
2. 方式二（应用自己注册客户端）由应用保证每个作用域一份配置，文档与特性的 XML 文档写明原因；框架不探测。
3. RFC-0005 按「修订」记：以前写的是没配从库时作用域共用那份配置。改的是同一进程里各作用域之间的隔离，对外行为与互通不变，照 ADR-0371 的先例记 MINOR。

## 影响

- **使用方**：方式一的应用挂在 `AopEvents` 上的回调在并发分表写入时不再落空；不用改代码。在某个作用域里改 `client.Aop.*` 只影响这个作用域，以前没配从库时会改到所有作用域（这本来就是 SqlSugar 不保证的用法）。
- **开销**：每个作用域多一次配置复制，与配了从库时相同。
- **测试**：`SqlSugarReplicaHealthTests` 原来断言没配从库时两个作用域拿到同一份配置，锁的正是这里改掉的行为，改为断言各是一份副本。
- **验证**（本机 Windows，Release）：
  - `SqlSugarScopeConfigTests` 让一个作用域的分表插入停在 SqlSugar 置空回调的那段时间里，另一个作用域建一条新增：改动前默认连接与命名连接两例都没调回调，改动后通过。
  - `Persistence.SqlSugar.Tests` 在 SQLite、PostgreSQL 与 MySQL 上全部通过；SQL Server、Oracle 与 PostgreSQL 从库没有环境，照常跳过。
  - 解决方案零警告构建；全量测试只有上面那一例失败，改写后所在项目重跑全部通过。

## 没有解决的

- SqlSugar 在共用配置上临时置空回调属于上游的设计，没有报上游；方式二的应用若在作用域之间共用配置，问题照旧存在。
