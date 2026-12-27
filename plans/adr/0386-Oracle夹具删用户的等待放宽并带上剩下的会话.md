# ADR-0386 Oracle 测试夹具删用户前最多等 30 秒，仍连着时报错带上剩下的会话

## 状态

已采纳。只改测试夹具：`Persistence.SqlSugar.Tests` 的 `OracleTestServer` 与 `OracleSchema`，以及 `Workflow.Database.Tests` 的 `OracleSchema`。框架的包、公开面、错误码、消息键、配置键与规范都不变。

修订 ADR-0352 备选 2（「把等待上限从 10 秒调大」）的否决：当时否决是因为清池之后驱动一直在补建连接，等多久都没有上限。先锁账户之后补建的连接登录不进来，这个理由不再成立。

备选 4 的否决与决策 1、2 由 ADR-0405 修订：`DROP USER` 报 `ORA-01940` 时在 30 秒内结束会话再删，不再先等会话从 `v$session` 里消失。

## 日期

2026-12-09

## 背景

v5.1.1 发布后，dev 上 `build: 包验证以 5.1.1 为基线`（f700fe3ba）的 CI run 48288181710 里，oracle rest 分片有 1 条失败：`OracleSchemaConformanceTests.NamedDataSource_ReadsTheSameSchema` 用时 17.6 秒，在 `OracleSchema.Dispose` 的 `DROP USER` 报 `ORA-01940`（用户还连着）。也就是锁账户、清池之后，`EndSessions` 等满了 10 秒，会话还在。重跑失败的作业后通过。

ADR-0350 第一次在 CI 上遇到 `ORA-01940` 的正是这条用例；ADR-0352 之后连续三次 CI 全绿，这是先锁账户之后的第一次。

## 查明的事实

- **本机复现不出来**：复现时照 ADR-0350 的做法，用临时 `gvenzl/oracle-free:23-slim`，在 Linux 容器里跑 Windows 上构建的测试程序集，并在 `EndSessions` 里临时记录 `v$session`（没有提交）。下面三组条件都没有失败，每个临时用户在锁账户、清池之后都没剩会话，不用杀：
  - 测试容器 `--cpus 4`，整个 `Persistence.SqlSugar.Tests` 跑三次；
  - Oracle 与测试容器钉在同样的 4 个核上（`--cpuset-cpus 0-3`，接近 CI 上两者抢同一台 4 vCPU 机器），跑三次；
  - 同样钉核，`Workflow.Database.Tests`（照 rest 分片排除引擎与任务两个 Oracle 类）同时跑，两次。

  本机没有带覆盖率：直接运行程序集走的是 xUnit 原生运行器，不认 MTP 的 `--coverage`。
- **借出未还的连接不是解释**：做了一个临时探针，以临时用户开着 1 个或 4 个连接不还，然后锁账户、清池、结束会话。
  - 用 `KILL SESSION … IMMEDIATE`：0～146 ms 从 `v$session` 消失；
  - 用 `DISCONNECT SESSION … IMMEDIATE`：反而要 2.8～3.1 秒；
  - 两种方式结束之后，`DROP USER` 都成功。
- **CI 上剩下的是哪类会话，看不到**：失败只报出裸的 `ORA-01940`。ADR-0352 本机测过：正在登录时被杀的会话要约 3 秒才消失；CI 上 Oracle 与两个测试进程（还带覆盖率）抢 4 个 vCPU，同样的清理拖过 10 秒是可能的，但没有直接观测。
- **账户锁住之后，要等的时间有上界**：锁住之后不再有新会话登录，剩下的是一批固定的会话（锁之前已建好的，或已在登录的），要等的只是 Oracle 清掉它们的时间。

## 备选

1. **等待上限放到 30 秒，等满仍连着时报错带上剩下的会话**：采纳。只在会话没消失时多等；再出现时看得出是哪类会话。
2. **只加诊断、不放宽上限**：否决。下次失败看得出原因，但偶发照旧。
3. **改用 `DISCONNECT SESSION`**：否决。探针里它比 `KILL SESSION` 慢。
4. **删用户遇到 `ORA-01940` 就再试**：否决。理由同 ADR-0350 备选 6：看不出在等哪个会话。等待放在 `EndSessions` 里，失败时由诊断说明。
5. **等满就把用户留下、以后再删**：否决。理由同 ADR-0352 备选 4。

## 决策

1. 两个 Oracle 夹具删用户前等会话消失的上限 `_sessionWait` 从 10 秒改为 30 秒。轮询间隔（100 ms）、只结束没标成 `KILLED` 的会话，以及放过 `ORA-00030` / `ORA-00031`，都不变。
2. 删用户改经 `DropUser`：
   - `DROP USER` 报 `ORA-01940` 时，另查一次 `v$session`，抛出 `InvalidOperationException`，内部异常是原来的 `OracleException`。
   - 消息为 `Dropping the Oracle test user '<用户>' failed because sessions were still connected after waiting up to 30 seconds: <会话>.`。每个会话一段，依次是 `sid,serial#`、状态、服务器类型、登录时刻、等待事件、客户端程序、最后执行的语句（前 60 个字符）。
   - 再查时已经没有会话的，写 `none were left when queried again`。
3. `Persistence.SqlSugar.Tests` 加门控用例 `OracleTestServerDropTests`：以临时用户开着一个连接、不结束会话就调 `DropUser`，断言抛出的异常带 ORA-01940 的内部异常，消息里有用户名、这个会话的 `sid` 与它最后执行的语句。`Workflow.Database.Tests` 的夹具是同一处理的副本，不另写用例。

## 影响

- **范围**：只改测试夹具，不改 Provider。
- **CI 时长**：只在会话没消失时多等，最多多 20 秒；平时释放不变（本机每个用户在清池之后都没剩会话）。
- **验证**：
  - `OracleTestServerDropTests` 在本机 Linux 容器、临时 Oracle 上通过。看过一次实际消息，带出了 `INACTIVE DEDICATED`、`SQL*Net message from client`、客户端程序名与 `SELECT SYS_CONTEXT(…)`。
  - 在同样的临时 Oracle 上，两个程序集各限 4 个 CPU 同时跑：`Persistence.SqlSugar.Tests` 578 条 0 失败（63 秒），`Workflow.Database.Tests` 550 条 0 失败（840 秒），跳过的是别的数据库的门控用例。架构测试 97 条通过。
  - 本机复现不出原来的失败，30 秒够不够只能在 CI 上看。

## 没有解决的

- CI 上剩下的是哪类会话没有查明。再出现时，异常消息会列出这些会话，据此再定修法。（再出现时一个会话都没列出，查明是登录到一半的连接，见 ADR-0405）
