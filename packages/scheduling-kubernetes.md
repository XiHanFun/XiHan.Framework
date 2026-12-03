来源：https://framework.docs.xihanfun.com/packages/scheduling-kubernetes

# XiHan.Framework.Scheduling.Kubernetes

`scheduling.leader@1` 的 Kubernetes Provider：用 `coordination.k8s.io/v1` 的 Lease 对象在 Pod 之间选出领导，直接调用 API Server，不依赖 Kubernetes 客户端库。适用于部署在 Kubernetes 上、只要求集群唯一的作业在一个 Pod 上运行的应用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Scheduling.Kubernetes` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `scheduling.leader@1`（`role: provider`）；依赖 `kernel.hosting@1` |
| 特性入口 | `KubernetesSchedulingFeature`（清单 ID `xihan.scheduling.kubernetes`） |
| 配置节 | `XiHan:Scheduling:Kubernetes`（清单 `contributes.config` 声明的也是这一节） |
| 依赖 | `XiHan.Framework.Scheduling.Abstractions`；无第三方依赖 |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概念

本包只提供领导选举，不提供作业存储。它与 `Scheduling.InMemory` 一起使用：作业调度仍由抽象包的引擎加内存作业存储承担，`KubernetesLeaderElection` 顶替进程内选举。内存存储不共享，引擎因此只让持有 Lease 的 Pod 按计划运行集群唯一（`RunOnEveryInstance = false`）的作业，其他 Pod 只运行本地作业、手动触发与入队的运行。

> 图：两个 Pod 经 API Server 争同一个 Lease：持有者每个轮询周期续约，正常停止时清空持有者，另一个 Pod 下一个周期接管

选举的规则：

- 获取：Lease 不存在就创建；持有者为空，或 `renewTime + leaseDurationSeconds` 已过，就接管并把 `leaseTransitions` 加一；否则返回 `SCHEDULING_CONFLICT_002`。并发竞争由 `resourceVersion` 裁决，409 也视为被占用。
- 续约写 `renewTime`，释放清空 `holderIdentity`。引擎每个轮询周期续约一次。
- 存活时间按秒向上取整写进 Lease（Kubernetes 只有整数秒），本地判断是否持有仍用精确值。
- API Server 不可达、超时（客户端超时 10 秒）或返回别的失败状态（如权限不够的 403；GET 的 404 转为创建、409 视为被占用）→ `SCHEDULING_UNAVAILABLE_002`。引擎把获取失败与被别人持有一样当作这个周期没抢到，下个周期重试。
- 获取、续约与释放的这类失败由本包记日志，带 Lease 名、错误码与原因（状态码与 API Server 的 Status 消息，或连接、超时异常的消息），不带令牌：同一个 Lease 同一原因第一次记 Warning，之后每轮记 Debug，原因变了再记 Warning；API Server 重新作答（成功，或答复 Lease 被别人持有）时记一条 Information。被别人持有是正常竞争，不记。排查办法见[常见问题](#所有-pod-都不是领导-集群唯一的作业不跑)。

### 与数据库选举的取舍

| | Kubernetes Lease | [Scheduling.Database](/packages/scheduling-database) |
| --- | --- | --- |
| 要准备的 | ServiceAccount 与 Lease 权限 | 关系库与五张表 |
| 只跑一份的范围 | 集群唯一的作业只在 Lease 持有者上 | 每条到期触发器被一个节点抢到，所有节点都干活 |
| 运行时作业、历史 | 各 Pod 的内存里 | 集群共享、持久 |
| 失联恢复 | 无（运行中的作业随 Pod 消失） | 有 |
| 离开 Kubernetes | 不能用 | 照常 |

选择建议：作业全写在代码里、只要「同一时刻只有一个 Pod 跑」，用本包最省事；需要运行时增删作业、共享历史、失联恢复或分角色部署时用数据库实现，它同时提供选举，不必再装配本包。

## 快速开始

```bash
dotnet add package XiHan.Framework.Scheduling.Kubernetes
```

示例应用 `framework/samples/KubernetesApp` 只在 Pod 内装配本包，本地运行时退回 Full 组合自带的进程内选举：

```csharp
using XiHan.Framework.Profiles.Full;
using XiHan.Framework.Scheduling.Kubernetes;

// API Server 的环境变量存在即运行在 Pod 里；本地运行退回 Full 组合自带的进程内选举
var inCluster = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST") is not null;
builder.AddXiHan(xihan =>
{
    xihan.UseFullProfile();
    if (inCluster)
    {
        xihan.UseFeature<KubernetesSchedulingFeature>();
    }
});
```

配置 Lease 名：

```json
{ "XiHan": { "Scheduling": { "Kubernetes": { "Lease": "orders-scheduler" } } } }
```

Pod 的 ServiceAccount 需要的最小权限：

```yaml
apiVersion: rbac.authorization.k8s.io/v1
kind: Role
metadata:
  name: orders-leader
rules:
  - apiGroups: ["coordination.k8s.io"]
    resources: ["leases"]
    resourceNames: [orders-scheduler]
    verbs: ["get", "update", "patch"]
  - apiGroups: ["coordination.k8s.io"]
    resources: ["leases"]
    verbs: ["create"]
```

`create` 不能按资源名限定，所以单独一条。`xihan pack` 把应用清单 `xihan.app.json` 里的 `leader.lease` 写进环境变量 `XiHan__Scheduling__Kubernetes__Lease`，并生成 ServiceAccount、只含该 Lease 的 Role 与 RoleBinding，见[部署与打包](/deployment/pack)。

确认当前 Pod 是否是领导（取自示例应用的 `/leader` 端点）：

```csharp
using XiHan.Framework.Scheduling.Abstractions.Leadership;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Kubernetes;

app.MapGet("/leader", (JobSchedulerEngine scheduler, ILeaderElection election) =>
    new LeaderView(election is KubernetesLeaderElection kubernetes ? kubernetes.Holder : Environment.MachineName, scheduler.IsLeader));

public sealed record LeaderView(string Holder, bool IsLeader);
```

对两个 Pod 各请求一次，只有 Lease 持有者返回 `IsLeader` 为真；`kubectl get lease orders-scheduler -o yaml` 能看到 `holderIdentity` 与 `leaseTransitions`。

## 详细用法

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Scheduling:Kubernetes:Lease` | DNS 标签 | `xihan-scheduler` | 调度器租约的 Lease 名 |
| `XiHan:Scheduling:Kubernetes:Namespace` | RFC 1123 标签 | 按 Pod 约定解析 | 命名空间：小写字母、数字与连字符，首尾是字母或数字，至多 63 个字符；空白视为没配，不合文法时启动失败（`ArgumentException`）；按 Pod 约定解析出的值不核对 |
| `XiHan:Scheduling:Kubernetes:Holder` | 字符串 | 按 Pod 约定解析 | 持有者标识，写进 Lease 的 `holderIdentity`；空白视为没配，有孤立的代理项时启动失败（`ArgumentException`）；按 Pod 约定解析出的值不核对 |
| `XiHan:Scheduling:Kubernetes:ApiServer` | 绝对 URI | 按 Pod 约定解析 | API Server 地址 |
| `XiHan:Scheduling:Kubernetes:TokenPath` | 路径 | `/var/run/secrets/kubernetes.io/serviceaccount/token` | ServiceAccount 令牌文件 |
| `XiHan:Scheduling:Kubernetes:CertificateAuthorityPath` | 路径 | `/var/run/secrets/kubernetes.io/serviceaccount/ca.crt` | CA 证书文件；存在时是 API Server 证书的唯一信任根，主机名与服务端认证用途照常校验 |

租约的存活时间与资源名是引擎选项 `XiHan:Scheduling:LeaseTimeToLiveSeconds`（缺省 30）与 `XiHan:Scheduling:LeaseResource`（缺省 `scheduling.jobs`），见 [Scheduling.Abstractions](/packages/scheduling-abstractions#配置)。`Lease` 不是 DNS 标签、`Namespace` 不是 RFC 1123 标签、`ApiServer` 不是绝对 URI 时启动抛 `ArgumentException`。

### 命名与解析

调度器的默认资源 `scheduling.jobs` 映射到配置的 Lease 名；其他资源（应用自己用 `ILeaderElection` 竞争的）映射到 `<Lease>-<资源>`，点与下划线换成连字符，超过 63 个字符时截到 63 个并去掉末尾的连字符。应用自己的资源也要在 Role 的 `resourceNames` 里加上对应的 Lease 名。

命名空间、持有者与 API Server 按 Pod 内的约定解析：

| 项 | 解析顺序 |
| --- | --- |
| 命名空间 | 配置 `Namespace` → ServiceAccount 挂载的 `namespace` 文件 → 环境变量 `POD_NAMESPACE` → `default` |
| 持有者 | 配置 `Holder` → 环境变量 `XIHAN_POD_NAME` → `HOSTNAME` → 机器名 |
| API Server | 配置 `ApiServer` → `KUBERNETES_SERVICE_HOST` / `KUBERNETES_SERVICE_PORT` → `https://kubernetes.default.svc` |

令牌每次请求都从挂载文件读取，跟得上投射令牌的轮换；CA 证书文件存在时作为唯一的信任根，不存在时用系统信任。

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `KubernetesSchedulingFeature` | 特性：注册选项、Lease 客户端与选举；被选中提供 `scheduling.leader` 时把 `ILeaderElection` 指向本包 |
| `KubernetesLeaderElection` | `ILeaderElection` 实现；`Holder` 是本实例的持有者标识 |
| `KubernetesSchedulingOptions` | 配置项；命名空间、持有者、API Server 地址与 Lease 名的推算规则见上文 |
| `Leases.KubernetesLeaseClient` | Lease 的 GET / POST / PUT 客户端；`CreateInCluster(options)` 按 Pod 约定创建，应用或测试可预先注册自己的实例替代它 |

### 行为与限制

- 只提供领导选举。运行时登记的作业、暂停状态与运行历史仍在各 Pod 的内存里，不在副本间共享，也没有失联恢复。
- 持有者 Pod 正常停止或开始排空时引擎释放租约，另一个 Pod 下一个轮询周期接管；Pod 被强制杀掉时，要等租约过期（缺省 30 秒）。
- Lease 存活时间以整秒写入，小于 1 秒的存活时间在 API Server 上按 1 秒处理。
- 与 `Scheduling.Database` 同时装配时，两个显式 Provider 都提供 `scheduling.leader`，需要用 `XiHan:Providers:scheduling.leader` 指定一个，规则见[能力包与清单](/startup/features)。
- 通过 `Scheduling.Conformance` 的 `LeaderElectionConformance`（以内存 API Server 桩验证），含应用生命周期用例：排空中的节点释放 Lease，另一个 Pod 在租约到期之前就接手。

## 进阶与大型项目

- **滚动发布**：新 Pod 就绪、旧 Pod 开始排空时，旧 Pod 释放 Lease，新 Pod 下一个周期接手；给 Pod 足够的 `terminationGracePeriodSeconds`，让进行中的作业有时间收尾。
- **持有者标识**：缺省取 Pod 名（`HOSTNAME`），同一时刻唯一；在 Pod 规格里用 Downward API 注入 `XIHAN_POD_NAME` 更明确。
- **API Server 压力**：每个 Pod 每个轮询周期至少一次 Lease 请求。副本多时可以把 `XiHan:Scheduling:PollIntervalSeconds` 调大一些。
- **运行时长的作业**：持有者 Pod 被驱逐时，运行中的作业随之消失且没有失联恢复；这类作业要写成幂等的，或者换数据库实现并打开 `RequestsRecovery`。
- **监控**：用示例里的 `/leader` 端点或 `kubectl get lease` 看谁是领导；`leaseTransitions` 频繁增长说明领导在 Pod 间来回切换，查 Pod 重启与 API Server 的可达性。

## 扩展与二次开发

- 测试或特殊网络环境下，可以在装配本包之前登记自己的 `KubernetesLeaseClient` 实例（比如指向本地的 API Server 桩），本包就用它。
- 基于别的协调服务的选举（etcd、Consul、ZooKeeper 等）照本包的结构实现 `ILeaderElection` 并跑 `LeaderElectionConformance`，见 [Scheduling.Abstractions](/packages/scheduling-abstractions#跑一致性套件)。

## 常见问题

### 所有 Pod 都不是领导，集群唯一的作业不跑

API Server 不可达、权限不够（403）时，引擎与 Lease 被别人持有一样当作这个周期没拿到，下个周期再试；健康项也照常是就绪。原因在本包的日志里，按下面的顺序查：

- 找 Warning `The API Server request to acquire Kubernetes lease '<Lease 名>' failed with 'SCHEDULING_UNAVAILABLE_002' (<原因>)`：原因是 `HTTP 403: …` 时看 Status 消息里缺的动词与资源名，是 `HTTP 401` 时查令牌挂载，是连接或 `HttpClient.Timeout` 的消息时查网络与 API Server 地址。同一原因持续时之后每轮只记 Debug，要看每一轮就把类别 `XiHan.Framework.Scheduling.Kubernetes.KubernetesLeaderElection` 的级别调到 Debug；续约与释放失败时操作写作 `renew`、`release`。
- 用快速开始里的 `/leader` 端点（`JobSchedulerEngine.IsLeader`）逐个 Pod 看，全为假即没有领导。
- 日志里找不到引擎的 `Acquired the leader lease for 'scheduling.jobs'` 与本包的 `Acquired Kubernetes lease '<Lease 名>' as '<持有者>'`；持有过又续约失败时有一条警告 `Lost the leader lease for 'scheduling.jobs'`。没有失败日志又一直拿不到，说明 Lease 被别的持有者占着。
- `kubectl get lease <Lease 名> -n <命名空间> -o yaml`：Lease 不存在说明连 `create` 都没成功；存在但 `holderIdentity` 是已经不在的 Pod、`renewTime` 停在很久以前，说明新 Pod 接管不了。
- `kubectl auth can-i get leases --as=system:serviceaccount:<命名空间>:<ServiceAccount> -n <命名空间>`（`create`、`update` 同样）核对权限：ServiceAccount 是否绑定了上面的 Role、Role 的 `resourceNames` 是否就是配置的 Lease 名、命名空间是否一致。

### 本地运行时报找不到 API Server

本地没有 Kubernetes，不要装配本包。照快速开始的写法，按 `KUBERNETES_SERVICE_HOST` 判断是否在 Pod 里，本地退回进程内选举。

### 装了本包，运行时登记的作业在别的 Pod 上看不到

本包只换领导选举，作业存储仍在各 Pod 的内存里。需要共享运行时作业与历史，换 [Scheduling.Database](/packages/scheduling-database)。

## 延伸阅读

- [作业与计划](/scheduling/jobs)、[集群与管理](/scheduling/cluster)
- [Scheduling.Abstractions](/packages/scheduling-abstractions)、[Scheduling.InMemory](/packages/scheduling-inmemory)、[Scheduling.Database](/packages/scheduling-database)
- [部署与打包](/deployment/pack)、[Kubernetes](/deployment/kubernetes)
- [Kubernetes 租约](https://kubernetes.io/zh-cn/docs/concepts/architecture/leases/)
- [使用 RBAC 鉴权](https://kubernetes.io/zh-cn/docs/reference/access-authn-authz/rbac/)
- 规范：RFC-0013《调度与领导选举》
