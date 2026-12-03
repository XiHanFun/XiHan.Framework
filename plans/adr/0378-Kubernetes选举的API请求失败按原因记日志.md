# ADR-0378 Kubernetes 选举的 API 请求失败按原因记日志

## 状态

已采纳。改动范围：
- `Scheduling.Kubernetes`：新增内部类型 `Leases.LeaseFailureLog`；`KubernetesLeaderElection` 的获取、`KubernetesLeaderLease` 的续约与释放把结果报给它。
- 文档：`packages/scheduling-kubernetes.md`、`scheduling/cluster.md`、`deployment/kubernetes.md`。

错误码、消息键、错误详情与公开签名都不变，`PublicAPI` 文件不动。规范不涉及：RFC-0013 只规定领导选举的返回值，不规定日志。

## 日期

2026-12-03

## 背景

Kubernetes 上部署的应用，ServiceAccount 的 RBAC 不够（403）、API Server 不可达或请求超时时，所有 Pod 都抢不到 Lease，集群唯一的作业不跑。运维在日志里看不到任何原因，健康项也照常是就绪，只能逐个 Pod 查 `IsLeader`、用 `kubectl auth can-i` 猜。文档把这写成了现状限制，排查步骤以「日志里找不到 `Acquired …`」开头。

## 查明的事实

- **失败的去向**：`KubernetesLeaseClient` 把连接失败、`HttpClient.Timeout` 到期（调用方没有取消时）与非 2xx 状态都翻译成 `SCHEDULING_UNAVAILABLE_002`，`reason` 是 `HTTP <状态码>: <Status 消息>` 或异常消息；409 与 PUT 的 404 是 `SCHEDULING_CONFLICT_002`。`KubernetesLeaderElection` 原样返回，不记日志。
- **引擎**：`JobSchedulerEngine.EnsureLeadershipAsync` 只记「取得」与「失去」，获取失败与被别人持有一样当作这个周期没抢到。释放处的注释写明「释放失败由 Provider 记日志」，`Scheduling.Database` 照做了（`LogReleaseFailed`），本包没有。
- **轮询频率**：引擎每个轮询周期（缺省 1 秒）续约或获取一次，持续失败时每轮一条 Warning 会淹没日志。
- **先例**：ADR-0115 决策 2 定了周期性操作的写法：同一种失败第一次记 Warning，之后记 Debug。`SqlSugarReplicaMonitor`、`PeriodicHealthContributor`、向量库探针都这样做，恢复时记 Information。
- **凭据**：Bearer 令牌只在请求头里。`reason` 来自 API Server 的 Status 消息（403 时带 ServiceAccount 的用户名，不带令牌）或连接异常的消息（带主机与端口），日志可以照写。
- **复现**：三个新用例在改动前都失败（`Assert.Single` 找不到 Warning）：
  - `LeaseFailureLoggingTests.AcquireFailures_AreLoggedOncePerReason_AndRecoveryIsLogged`
  - `LeaseFailureLoggingTests.Timeouts_AreLoggedLikeOtherFailures`
  - `LeaseFailureLoggingTests.RenewAndReleaseFailures_AreLogged_AndAnAnswerThatTheLeaseIsHeldEndsTheFailure`

## 备选

1. **本包按 Lease 名与原因去重记日志**：采纳。获取、续约、释放三处都走 API Server，同一个记录器能看到它们的先后，原因也在本包手里。应用自己用 `ILeaderElection` 竞争的资源同样有日志。
2. **在引擎里对获取失败记日志**：否决。引擎只竞争 `LeaseResource` 一个资源，应用自己的资源没有日志；引擎拿到的只是错误，分不出哪些原因是同一种；续约与释放的失败也照样漏掉。
3. **每次失败都记 Warning**：否决。轮询周期 1 秒，API Server 宕一分钟就是六十条 Warning，与 ADR-0115 的约定相反。
4. **只按错误码去重**：否决。错误码都是 `SCHEDULING_UNAVAILABLE_002`，403 换成连不上时不会再记 Warning，运维看不到原因变了。
5. **在 `KubernetesLeaseClient` 里记**：否决。它的公开构造不带 `ILoggerFactory`，加参数会破坏预先注册客户端的写法；它也不知道这次请求是获取、续约还是释放。

## 决策

1. 每个 `KubernetesLeaderElection` 带一个 `LeaseFailureLog`，它取得的租约共用。获取、续约与释放的结果都报给它，按 Lease 名记录：
   - 失败（`SCHEDULING_CONFLICT_002` 之外的错误）：这个 Lease 没记着原因，或原因与记着的不同，记 Warning 并记下原因；原因相同记 Debug。
   - 成功或 `SCHEDULING_CONFLICT_002`：API Server 照常作答了。这个 Lease 记着原因时删掉并记一条 Information。被别人持有是正常竞争，本身不记。
2. 日志带操作（`acquire`、`renew`、`release`）、Lease 名、错误码与 `reason`，不带令牌。模板：
   - Warning：`The API Server request to {Operation} Kubernetes lease '{Lease}' failed with '{ErrorCode}' ({Reason}); repeats of this failure are logged at Debug level until the API Server answers again.`
   - Debug：`The API Server request to {Operation} Kubernetes lease '{Lease}' still fails with '{ErrorCode}' ({Reason}).`
   - Information：`The API Server answers requests for Kubernetes lease '{Lease}' again.`
3. 只记正在失败的 Lease，最多 64 个。表满时新的 Lease 不记原因，每次失败都记 Warning，也就没有恢复日志；已记着的照常去重，恢复一个腾出一个位置。
4. 去重按 `reason` 的原文比较。API Server 的 Status 消息与连接、超时异常的消息对同一原因是固定的。
5. 取消照旧：调用方取消时 `OperationCanceledException` 照常抛出，不报给日志。

## 影响

- **运维**：403、401、不可达、超时第一次出现时有一条 Warning，原因写在日志里；恢复时有一条 Information。要看每一轮，把类别 `XiHan.Framework.Scheduling.Kubernetes.KubernetesLeaderElection` 调到 Debug。
- **日志量**：一个 Lease 持续以同一原因失败时，每轮一条 Debug；缺省的 Information 级别下看不到。
- **内存**：每个选举实例最多记 64 个 Lease 名与原因。
- **验证**（本机 Windows，Release）：
  - 三个新用例在改动前失败、改动后通过；`FailingLeases_AreTrackedUpToTheCapacity` 守住上限。
  - `Scheduling.Kubernetes` 与测试项目零警告构建，测试项目全部通过，含 `LeaderElectionConformance`；架构测试通过。

## 没有解决的

- `Scheduling.Database` 的获取失败仍不由选举记日志。数据库不可达时引擎的心跳等存储操作会记 `Job store operation … failed`，原因仍然看得到，这次不改。
- 健康项仍然不反映「抢不到 Lease」：抢不到既可能是被别人持有，也可能是故障，单个 Pod 判断不了集群里有没有领导。
- 原因按原文比较：消息里带变化内容（比如请求 ID）的代理或网关会让每轮都记 Warning。目前没有见到这样的 API Server 前置。
