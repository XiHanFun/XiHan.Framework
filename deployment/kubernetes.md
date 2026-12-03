来源：https://framework.docs.xihanfun.com/deployment/kubernetes

# Kubernetes

这一页讲 `xihan pack` 生成的 Kustomize 产物部署到集群之后，探针、有序停机、ConfigMap 热更新与 Lease 领导选举怎样与框架的生命周期对上，以及怎样在本机的 kind 集群上逐项验证。读完你能把一个多副本应用部署到 Kubernetes，知道每一项由哪个设置决定、出了问题从哪里查。前置知识是[应用清单与 xihan pack](/deployment/pack)与[生命周期与健康](/startup/lifecycle)。

## 概念

Kubernetes 管理容器靠几条约定：探针告诉它容器是否启动完、能不能接流量、要不要重启；删除 Pod 时先发 SIGTERM，宽限期满还没退出就强杀；配置以 ConfigMap 挂成文件；多个副本之间用 Lease 对象协调由谁做集群里唯一的事。应用不按这些约定实现，表现就是滚动更新时请求失败、停机时作业被打断、改配置要重启、多个副本把同一个定时作业各跑一遍。

框架里每条约定都有对应的能力，`xihan pack` 生成的产物把两边接好：

| Kubernetes 的约定 | 框架里对应的能力 | 生成的产物里 |
| --- | --- | --- |
| startup、readiness、liveness 探针 | `MapXiHanHealth()` 映射的三个端点，按内核状态回答 | 三个 `httpGet` 探针 |
| SIGTERM 与宽限期 | 内核在宿主停止阶段按逆拓扑序停止特性，每个特性限时 `StopTimeoutSeconds` | 环境变量 `XiHan__Kernel__StopTimeoutSeconds` 与 `terminationGracePeriodSeconds` |
| ConfigMap 挂载 | `XIHAN_CONFIG_PATH` 指向的目录作为可重载的配置源 | ConfigMap、只读卷与两个环境变量 |
| Lease | `Scheduling.Kubernetes` 以 Lease 实现调度器的领导选举 | ServiceAccount、Role、RoleBinding 与三个环境变量 |

部署之后的拓扑：

> 图：xihan pack 生成的 Kustomize 产物部署后的拓扑：Service 只把流量送给就绪的 Pod，配置与绑定以只读卷挂入，Lease 保证集群唯一的作业只在一个 Pod 上运行，外部资源由托管服务提供

Kustomize 产物只部署应用自己。数据库、缓存、消息代理由集群里的托管服务或 Operator 提供，应用经绑定 Secret 连接（[资源绑定](/deployment/pack#资源绑定)）；集群外的服务同样经绑定给出地址与凭据。

## 快速开始

仓库示例 `framework/samples/KubernetesApp` 演示全部四项。它的 `deploy/` 是 `xihan pack` 从 `xihan.app.json` 生成并提交的产物，清单全文见[清单字段](/deployment/pack#清单字段)。

### 示例的 Program.cs

与部署有关的部分：

```csharp
using XiHan.Framework.Scheduling.Abstractions.Leadership;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Kubernetes;

// 在 Pod 里（API Server 的环境变量存在）用 Lease 做领导选举；本地运行退回 Full 组合自带的进程内选举
var inCluster = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST") is not null;

// AddXiHan 先装载 XIHAN_CONFIG_PATH（ConfigMap 挂载点）里的 JSON 文件并监听变化
builder.AddXiHan(xihan =>
{
    xihan.UseFullProfile().UseFeature<HeartbeatFeature>();
    if (inCluster)
    {
        xihan.UseFeature<KubernetesSchedulingFeature>();
    }
});

var app = builder.Build();

app.UseXiHan();
app.MapXiHanHealth();        // /health/startup、/health/ready、/health/live：Deployment 的三个探针
app.MapXiHanOperations();

// ConfigMap 热更新：改掉挂载文件里的 Sample:Banner，IOptionsMonitor 跟着变，无需重启
app.MapGet("/config", (IOptionsMonitor<BannerOptions> banner, IConfiguration configuration) =>
    new ConfigView(banner.CurrentValue.Banner, configuration["XiHan:Kernel:StopTimeoutSeconds"], Environment.GetEnvironmentVariable(ConfigurationDirectory.Variable)));

// 领导选举：只有持有 Lease 的 Pod 按计划运行心跳作业，Ticks 只在领导上增长
app.MapGet("/leader", (JobSchedulerEngine scheduler, ILeaderElection election, HeartbeatCounter counter) =>
    new LeaderView(election is KubernetesLeaderElection kubernetes ? kubernetes.Holder : Environment.MachineName, election.GetType().Name, scheduler.IsLeader, counter.Ticks));

app.Run();
```

`ConfigView(Banner, StopTimeoutSeconds, ConfigPath)` 与 `LeaderView(Holder, Election, IsLeader, Ticks)` 是示例 `Endpoints/` 目录里的记录类型。`HeartbeatFeature` 是一个依赖 `scheduling.jobs` 能力的能力包，在 `Configure` 里登记一个每 10 秒一次的作业：

```csharp
context.Services.AddJob<HeartbeatJob>(new JobName("heartbeat"), JobSchedule.Every(TimeSpan.FromSeconds(10)));
```

作业缺省只在领导上运行（[作业与计划](/scheduling/jobs)），所以两个 Pod 里只有持有 Lease 的那个 `ticks` 增长。先在本机确认端点（在仓库根执行）：

```bash
dotnet run --project framework/samples/KubernetesApp
curl -s localhost:5100/config   # banner 来自 appsettings.json，configPath 为 null
curl -s localhost:5100/leader   # election 为 InMemoryLeaderElection，isLeader 为 true，ticks 每 10 秒加一
```

### 部署到 kind

需要 Docker、kind 与 kubectl，并已用 `kind create cluster` 建好集群。`<tag>` 取 `xihan.app.json` 的 `image.tag`。

1. 改了 `xihan.app.json` 时先重新生成产物（在仓库根执行）：

   ```bash
   dotnet run --project framework/src/XiHan.Framework.Cli -- pack --manifest framework/samples/KubernetesApp/xihan.app.json
   ```

2. 构建镜像并载入 kind。清单的 `build.context` 是 `framework/`，所以在 `framework/` 下构建：

   ```bash
   cd framework
   docker build -f samples/KubernetesApp/deploy/Dockerfile -t ghcr.io/xihanfun/kubernetes-app:<tag> .
   kind load docker-image ghcr.io/xihanfun/kubernetes-app:<tag>
   ```

3. 部署并等两个副本就绪：

   ```bash
   kubectl apply -k samples/KubernetesApp/deploy/kustomize
   kubectl rollout status deployment/kubernetes-app
   kubectl get pods -l app.kubernetes.io/name=kubernetes-app
   ```

4. 运行镜像是 chiseled 镜像，没有 shell 与 `curl`，在本机转发端口再请求。`service/` 只会转到其中一个 Pod，看选举要对两个 Pod 分别转发：

   ```bash
   kubectl port-forward pod/<pod> 8080:8080
   curl -s localhost:8080/config   # banner 是 "Hello from the ConfigMap"，stopTimeoutSeconds 为 "25"，configPath 为 "/etc/xihan"
   curl -s localhost:8080/leader   # holder 是 Pod 名，election 为 KubernetesLeaderElection
   ```

5. 逐项验证：

   | 项 | 做法 | 预期 |
   | --- | --- | --- |
   | 探针 | `kubectl describe pod <pod>` | startup `/health/startup`（`failureThreshold: 6`）、readiness `/health/ready`、liveness `/health/live`，端口都是 `http` |
   | 领导选举 | `kubectl get lease kubernetes-app-scheduler -o yaml`，对两个 Pod 各请求 `/leader` | `holderIdentity` 是其中一个 Pod 名；只有它 `isLeader: true` 且 `ticks` 增长；它的日志里有 `Acquired Kubernetes lease 'kubernetes-app-scheduler' as '<pod>'.` |
   | 有序停机 | `kubectl logs -f <持有者 Pod>`，另开终端 `kubectl delete pod <持有者 Pod>` | 日志里出现 `Released the leader lease for 'scheduling.jobs'.`，进程在 30 秒内自己退出；另一个 Pod 一两秒内接管，`leaseTransitions` 加一 |
   | 热更新 | `kubectl edit configmap kubernetes-app-config`，改 `Sample.Banner` | 一分钟上下 `/config` 返回新横幅，`kubectl get pods` 的 `RESTARTS` 不变 |

## 详细用法

### 探针

`app.MapXiHanHealth()` 映射三个端点，条件满足返回 200，否则 503。它们不经过内核管道，不需要认证；在没有 `http` 角色的节点上照常映射，后台 Pod 一样能被探测。

| 端点 | 返回 200 的条件 | 对应探针 | 生成的阈值 |
| --- | --- | --- | --- |
| `/health/startup` | 每个特性的状态都不早于 `Started`（启动流程已走到每个特性，含失败的） | startupProbe | `failureThreshold` = ⌈`probes.startupSeconds` ÷ `probes.periodSeconds`⌉，示例为 6 |
| `/health/ready` | 应用处于 `Ready` 或 `Degraded` | readinessProbe | `failureThreshold: 3` |
| `/health/live` | 应用不是 `Failed` | livenessProbe | `failureThreshold: 3` |

三个探针的 `periodSeconds`、`timeoutSeconds` 取清单的 `probes`，探测的都是容器端口 `http`。

- **startup**：通过之前 kubelet 不执行另外两个探针，所以启动慢的应用不会被 liveness 误杀。启动总时长要覆盖全部特性的启动，单个特性慢时同时调大内核的 `XiHan:Kernel:StartTimeoutSeconds`（[内核选项](/startup/lifecycle#内核选项)）。
- **readiness**：决定 Pod 是否在 Service 的端点里。`Degraded` 也算就绪：一个外部依赖抖动只把应用压成 `Degraded`，不会把全部 Pod 一起摘出 Service。要区分 `Ready` 与 `Degraded`，读 `/health/details`（`MapXiHanHealthDetails()`，经内核管道，不要匿名开放）。
- **liveness**：只有应用整体为 `Failed` 才失败，kubelet 随后重启容器。单个特性失败时应用整体是什么状态，由内核的 `FailurePolicy` 决定（[生命周期与健康](/startup/lifecycle#探针端点)）。

探针本身的含义与参数见 Kubernetes 文档的[配置存活、就绪和启动探针](https://kubernetes.io/zh-cn/docs/tasks/configure-pod-container/configure-liveness-readiness-startup-probes/)。

### 有序停机

删除 Pod（滚动更新、缩容、节点排空都会删除）时的完整顺序：

> 图：删除 Pod 时的有序停机：Kestrel 与普通宿主服务先停，内核再按与启动相反的顺序逐个让特性收尾，应用一离开服务状态，调度引擎就释放 Lease；kubelet 在 graceSeconds + 5 秒后才会强杀

kubelet 向容器发 SIGTERM，同时控制面把 Pod 从 Service 的端点里摘除。.NET 通用主机收到 SIGTERM 后停止应用：先调用各宿主服务的 `StopAsync`（Kestrel 停止接收新连接，等在途请求走完），全部返回之后进入 `StoppedAsync` 阶段，内核在这里按逆拓扑序停止特性。依赖者先停、被依赖者后停，每个特性进入 `Draining`、调用 `StopAsync`，成功后进入 `Stopped`；一个特性超时或失败不影响其余特性继续停止。顺序与状态的完整规则见[生命周期与健康](/startup/lifecycle#停机与编排器)，Kubernetes 一侧的流程见 [Pod 的终止](https://kubernetes.io/zh-cn/docs/concepts/workloads/pods/pod-lifecycle/#pod-termination)。

有三个期限同时起作用：

| 期限 | 由谁设置 | 约束什么 |
| --- | --- | --- |
| `XiHan:Kernel:StopTimeoutSeconds` | 清单的 `shutdown.graceSeconds`，以环境变量写进 Dockerfile 与 Deployment | 每个特性 `StopAsync` 各自的上限，超时记 `KERNEL_HOSTING_003` |
| `HostOptions.ShutdownTimeout` | 应用代码；框架不设置，.NET 的缺省是 30 秒 | 整个停止过程，含宿主服务与全部特性；到期后还没停完的特性立即收到取消 |
| `terminationGracePeriodSeconds` | `graceSeconds + 5` | 从发出 SIGTERM 起算，到期仍未退出就 SIGKILL |

- `StopTimeoutSeconds` 是每个特性各自的上限，不是总和的上限；特性多、每个都慢时，总时长由宿主的 `ShutdownTimeout` 截住。
- `graceSeconds` 大于 30 时，宿主仍在 30 秒处收尾，多给的宽限用不上。这时在代码里把宿主的期限设成同一个值：

  ```csharp
  // 与清单的 shutdown.graceSeconds 一致
  builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(60));
  ```

- 调度引擎的作业：应用一离开服务状态（第一个特性进入 `Draining`），引擎下一个轮询周期就释放 Lease，让另一个 Pod 尽早接手；轮到调度特性停止时，等进行中的作业结束，停止令牌触发后取消它们并再等一次收尾，这一次不受令牌约束。所以长作业要响应取消令牌，否则只能等 kubelet 的 SIGKILL。
- 进程外插件的停止宽限没有单独配置时，也取 `StopTimeoutSeconds`（[进程外插件](/plugins/out-of-process)）。

#### 摘流量与 preStop

SIGTERM 与摘除端点同时开始，各节点的转发规则更新有先后，Kestrel 停止接收之后的短时间里仍可能有新连接到达而被拒绝。需要零丢请求时，在 overlay 里给容器加 preStop 等待，让端点先摘干净再发 SIGTERM。chiseled 镜像里没有 `sleep` 命令，`exec` 形式的 preStop 跑不起来，要用 Kubernetes 的 `sleep` 动作（集群需要支持它，见[容器生命周期回调](https://kubernetes.io/zh-cn/docs/concepts/containers/container-lifecycle-hooks/)）。preStop 的时间算在宽限期里，`terminationGracePeriodSeconds` 要一并加上：

```yaml
# deploy/overlays/production/kustomization.yaml 的 patches 里
- target:
    kind: Deployment
    name: orders
  patch: |-
    - op: add
      path: /spec/template/spec/containers/0/lifecycle
      value:
        preStop:
          sleep:
            seconds: 5
    - op: replace
      path: /spec/template/spec/terminationGracePeriodSeconds
      value: 40
```

示例里 `orders` 的 `graceSeconds` 是缺省的 30，生成的宽限是 35，加上 5 秒等待后改成 40。overlay 的写法见[按环境叠加差异](/deployment/pack#按环境叠加差异)。

### ConfigMap 热更新

清单的 `config.files` 把列出的文件做成 ConfigMap `<name>-config`，只读挂到 `config.mountPath`（缺省 `/etc/xihan`），并在 Deployment 里设两个环境变量：

| 环境变量 | 值 | 作用 |
| --- | --- | --- |
| `XIHAN_CONFIG_PATH` | 挂载点 | `AddXiHan` 把目录顶层的 `*.json` 作为可重载的配置源，插在 `appsettings.{环境}.json` 之后 |
| `DOTNET_USE_POLLING_FILE_WATCHER` | `1` | 改用轮询式文件监视。kubelet 更新 ConfigMap 卷时原子地切换目录里的符号链接，事件式监视收不到这种变化 |

改了 ConfigMap 之后的链路：kubelet 把新内容同步进卷（同步周期加缓存传播，一般在一分钟上下），文件监视发现变化，`IConfiguration` 重载，`IOptionsMonitor<T>` 重新绑定。几条边界：

- 只有读 `IConfiguration` 或 `IOptionsMonitor<T>` 的代码会跟着变。框架包的选项与资源绑定在装配时已经读完，改挂载文件里的 `XiHan:*` 键要滚动重启才生效。
- 环境变量的优先级高于挂载文件。`XiHan__Kernel__StopTimeoutSeconds` 以环境变量设置，ConfigMap 里的同名键改不动它。
- 文件列表在启动时确定，往 ConfigMap 里加一个新文件要重启 Pod 才装载。
- 生成的 Deployment 挂的是整个目录。自己改成 `subPath` 挂单个文件时，这个文件收不到更新（见 Kubernetes 文档的 [ConfigMap](https://kubernetes.io/zh-cn/docs/concepts/configuration/configmap/)）。
- 要整体滚动到新配置，`kubectl rollout restart deployment/<name>`。

文件的装载顺序、与 appsettings 的优先级以及本机模拟挂载的做法见[配置目录与热更新](/configuration/config-directory)。

### Lease 领导选举

调度引擎的作业存储不共享（Full 组合的内存存储）时，按计划触发的作业只在领导上运行。每个 Pod 各自用进程内选举就各自是领导，同一个作业会跑多遍；装配 `KubernetesSchedulingFeature`（[Scheduling.Kubernetes](/packages/scheduling-kubernetes)）后，领导由一个 Lease 对象决定，它直接调用 API Server、不依赖客户端库。

清单写了 `leader.lease` 时，生成的产物里有：

| 产物 | 内容 |
| --- | --- |
| ServiceAccount `<name>` | Deployment 以 `serviceAccountName` 引用 |
| Role `<name>-leader` 与 RoleBinding | `coordination.k8s.io` 的 `leases`：对 `leader.lease` 这一个名字 `get`、`update`、`patch`，另加不限名字的 `create`（Kubernetes 的 RBAC 不能按名字限制 `create`） |
| 环境变量 `XiHan__Scheduling__Kubernetes__Lease` | `leader.lease` |
| 环境变量 `XIHAN_POD_NAME` | Pod 的 `metadata.name`，作为持有者标识 |
| 环境变量 `POD_NAMESPACE` | Pod 的 `metadata.namespace` |

选举的过程：每个轮询周期（`XiHan:Scheduling:PollIntervalSeconds`，缺省 1 秒），处于服务状态且有 `worker` 角色的 Pod 各做一次：

- 持有者带上次写入的 `resourceVersion` 续约，写入 `renewTime`；期间被别人接管会因版本过期得到 409，随即放弃领导。
- 其他 Pod 读 Lease：不存在就创建，创建成功的就是领导；`holderIdentity` 为空，或 `renewTime` 加 `leaseDurationSeconds` 已过，就带版本接管，`leaseTransitions` 加一。几个 Pod 同时接管时只有一个写入成功。
- `leaseDurationSeconds` 取引擎的 `XiHan:Scheduling:LeaseTimeToLiveSeconds`（缺省 30 秒）。
- 释放时清空 `holderIdentity`，其他 Pod 下一个周期就能接管。

接管要多久：

| 情形 | 接管时间 |
| --- | --- |
| 持有者正常停止（删除 Pod、滚动更新、缩容） | 持有者进入排空后的下一个周期释放，另一个 Pod 再下一个周期接管，约两个轮询周期 |
| 持有者被强杀、所在节点失联 | 租约到期后的下一个轮询周期，最长约 `LeaseTimeToLiveSeconds` 加一个轮询周期 |
| API Server 短暂不可达 | 持有者续约失败即放弃领导，期间没有领导、计划作业暂停；恢复后持有者自己的旧租约也要等到期，最多再等一个 `LeaseTimeToLiveSeconds` |

持有者与命名空间按 Pod 内的约定解析：

| 项 | 解析顺序 |
| --- | --- |
| 持有者 | 配置 `XiHan:Scheduling:Kubernetes:Holder` → 环境变量 `XIHAN_POD_NAME` → `HOSTNAME` → 机器名 |
| 命名空间 | 配置 `XiHan:Scheduling:Kubernetes:Namespace` → ServiceAccount 挂载的 `namespace` 文件 → 环境变量 `POD_NAMESPACE` → `default` |

全部配置键、API Server 地址与令牌的解析见 [Scheduling.Kubernetes](/packages/scheduling-kubernetes#配置)。两点要留意：

- **Lease 名与 Role**：调度器的默认资源 `scheduling.jobs` 用的就是 `leader.lease`。改了 `XiHan:Scheduling:LeaseResource`，或应用自己用 `ILeaderElection` 竞争别的资源时，Lease 名是 `<Lease>-<资源>`（点与下划线换成连字符），生成的 Role 不含这个名字，要在 overlay 里给 Role 的 `resourceNames` 补上，否则 API Server 返回 403。
- **只换选举，不换存储**：运行时登记的作业、暂停状态与运行历史仍在各 Pod 的内存里，持有者 Pod 消失时它正在跑的作业也没有失联恢复。需要跨副本共享作业并恢复失联节点的作业，换 `Scheduling.Database`（[集群与管理](/scheduling/cluster#领导选举)）。

Lease 对象本身见 Kubernetes 文档的[租约](https://kubernetes.io/zh-cn/docs/concepts/architecture/leases/)。

### 多副本的其他事项

- **消息代理的实例标识**：广播订阅的队列或消费组名带实例标识，缺省每次启动生成；要固定就用下行 API 把 Pod 名设进 `XiHan__Messaging__InstanceId`，不要写进副本共用的 ConfigMap（[消息代理](/deployment/pack#消息代理)）。
- **绑定 Secret**：按 `bindings.example.yaml` 创建，挂到 `/bindings/<绑定名>`，连接串与凭据不进镜像与 ConfigMap（[资源绑定](/configuration/bindings)）。
- **HPA 与 PDB**：清单有 `scaling` 时生成 HPA，按 CPU 利用率伸缩，利用率相对 `resources.requests.cpu` 计算，要写 CPU 请求（见 Kubernetes 文档的 [Pod 水平自动扩缩](https://kubernetes.io/zh-cn/docs/concepts/workloads/autoscaling/horizontal-pod-autoscale/)）；副本数大于 1 时生成 `minAvailable: 1` 的 PDB，节点维护时至少留一个可用副本。
- **只读根文件系统**：生成的容器只有 emptyDir 挂的 `/tmp` 可写。默认实现里写文件的 Provider（如 `ObjectStorage.FileSystem`）要把根目录指到 `/tmp` 之下，或另挂持久卷；示例的 ConfigMap 就把 `XiHan:ObjectStorage:FileSystem:RootPath` 设为 `/tmp/xihan-blobs`。emptyDir 随 Pod 删除，要长期保存的数据放进对象存储或持久卷。

## 进阶与大型项目

### 小项目

- 一个 Deployment、两个副本就够：PDB 生效，滚动更新与节点维护时不断流；单副本没有 PDB，节点排空时会停服。
- 内存调度存储加 Lease 选举，代码登记的定时作业不重复运行；不需要运行时增删作业与失联恢复时，不必引入数据库调度。
- 只把各环境相同的非敏感配置放进 ConfigMap，凭据放绑定 Secret。
- 本机用 kind 跑一遍上面的验证表，再推到正式集群：把镜像推到集群能拉取的注册表，`kind load docker-image` 换成 `docker push`。

### 接口与后台分开部署

接口与后台负载不同、要各自扩容时，用同一份清单、同一个镜像，部署成两个 Deployment，各自声明节点角色（`XiHan:Hosting:Roles`，见[按节点角色启动](/startup/lifecycle#按节点角色启动)）：

- `http` 节点映射协议端点，不消费消息、不跑计划作业、不推进工作流的到期书签，发件箱照常投递。
- `worker` 节点不映射协议端点、只留探针，只有它参与调度引擎的选举。

两个 overlay 各引用生成的 `kustomize/`，用 `nameSuffix` 区分资源名，用带 `includeSelectors` 的标签区分 Pod，Service、PDB 与 HPA 才不会选中对方的 Pod：

```text
deploy/
├─ kustomize/                       # xihan pack 生成，不改
└─ overlays/
   ├─ api/kustomization.yaml
   └─ worker/kustomization.yaml
```

```yaml
# deploy/overlays/worker/kustomization.yaml
apiVersion: kustomize.config.k8s.io/v1beta1
kind: Kustomization
namespace: orders-prod
resources:
  - ../../kustomize
nameSuffix: -worker
labels:
  - pairs:
      xihan.role: worker
    includeSelectors: true
patches:
  - target:
      kind: Deployment
    patch: |-
      - op: add
        path: /spec/template/spec/containers/0/env/-
        value:
          name: XiHan__Hosting__Roles__0
          value: worker
```

`api` 的 overlay 照写，`nameSuffix` 换成 `-api`、标签值换成 `api`、角色换成 `http`。Kustomize 会把 ConfigMap、ServiceAccount、Role 与 HPA 的引用一起改名；绑定 Secret 不在生成的资源里，名字保持不变，两个 Deployment 共用。Lease 名来自环境变量，两边相同，只有 `worker` 的 Pod 会去竞争。`worker` 的 Service 用不上，留着无害。

::: warning 分角色部署要用共享的实现
内存实现只在本进程里投递消息、运行作业与推进工作流。分角色以后，接口 Pod 发布的消息、经接口登记的运行时作业都到不了后台 Pod。消息、调度与工作流要换成 Redis、RabbitMQ、Kafka、数据库调度与数据库工作流这类共享的实现（[集群与管理](/scheduling/cluster#接口节点与后台节点)）。
:::

### 多环境与 CI

- 环境差异全放在 overlay 里：命名空间、副本数、镜像标签（`images.newTag`）、preStop 与宽限期；生成的 `kustomize/` 不手改，改清单后重新 `pack`（[按环境叠加差异](/deployment/pack#按环境叠加差异)）。
- CI 里重新生成产物并 `git diff --exit-code`，保证提交的产物与清单一致（[在 CI 里打包](/deployment/pack#在-ci-里打包)）。
- 部署后用 `kubectl rollout status` 等就绪；startupProbe 的总时长决定了它最多等多久判失败。

### 监控

- **领导**：`kubectl get lease <名字> -o yaml` 看 `holderIdentity` 与 `leaseTransitions`；`leaseTransitions` 频繁增长说明领导在 Pod 间来回切换，查 Pod 重启与 API Server 的可达性。
- **API Server 压力**：每个参与选举的 Pod 每个轮询周期至少一次 Lease 请求。副本多时把接口与后台分开，只有后台 Pod 参与；仍嫌多时调大 `XiHan:Scheduling:PollIntervalSeconds`，代价是计划作业触发的粒度变粗。
- **状态与指标**：对 readiness 失败、容器重启与 `/health/details` 里的 `Failed` 特性报警；内核的追踪、指标与日志怎样导出见[日志与可观测性](/common/observability)，三类信号与探针设计的基础概念见[基础概念：可观测性](/concepts/observability)。

## 常见问题

### 两个 Pod 都在跑同一个定时作业

集群里没有装配 `KubernetesSchedulingFeature`，两个 Pod 各用进程内选举、各自都是领导。确认程序在 Pod 里装配了它（示例按 `KUBERNETES_SERVICE_HOST` 判断），Deployment 里有 `XiHan__Scheduling__Kubernetes__Lease`，`kubectl get lease` 能看到持有者。

### 没有 Pod 成为领导

获取 Lease 失败（403、API Server 不可达、超时）时引擎下一个周期再试，原因记在日志里：`The API Server request to acquire Kubernetes lease '<名字>' failed with 'SCHEDULING_UNAVAILABLE_002' (<原因>)`，同一原因只在第一次记 Warning，之后每轮记 Debug。持有者的日志里应当有 `Acquired Kubernetes lease …`。按顺序查：

1. 日志里的原因：`HTTP 403: …` 是权限不够，`HTTP 401` 是令牌没挂上，连接或 `HttpClient.Timeout` 的消息是网络或 API Server 地址的问题。
2. `kubectl get lease <名字>` 是否存在；不存在多半是 `create` 被拒或命名空间不对。
3. ServiceAccount 有没有权限：`kubectl auth can-i update leases.coordination.k8s.io/<名字> --as=system:serviceaccount:<命名空间>:<服务账号> -n <命名空间>`。
4. 改过 `XiHan:Scheduling:LeaseResource` 时，Lease 名是 `<Lease>-<资源>`，Role 的 `resourceNames` 要补上。
5. Pod 有没有 `worker` 角色；没有的节点从不参与选举，也不会有上面的失败日志。

### 持有者 Pod 被强杀后多久接管

等租约过期：`XiHan:Scheduling:LeaseTimeToLiveSeconds`（缺省 30 秒，示例 15 秒）加一个轮询周期。正常删除 Pod 时持有者在排空开始后就释放 Lease，另一个 Pod 一两个轮询周期内接管。

### 删除 Pod 时日志里有 KERNEL_HOSTING_003

某个特性的 `StopAsync` 超过了 `StopTimeoutSeconds`，内核记下后继续停止其余特性。查是哪个特性：在途调用太长就调大 `shutdown.graceSeconds` 后重新 `pack`，超过 30 秒时一并调大 `HostOptions.ShutdownTimeout`；作业不响应取消就修作业。

### 改了 ConfigMap，端点一直返回旧值

依次查：Deployment 里有没有 `DOTNET_USE_POLLING_FILE_WATCHER=1`；读值的代码用的是不是 `IOptionsMonitor<T>` 或 `IConfiguration`；这个键是否被环境变量覆盖；改的是不是框架包的 `XiHan:*` 键（装配时已读完，要重启）；是否等够了 kubelet 的同步时间。详见[配置目录与热更新](/configuration/config-directory#改了-configmap-端点一直返回旧值)。

### 能不能不用 kind

可以，任何集群都一样，kind 只是本机验证成本最低的方式。换集群时镜像要推到集群能拉取的注册表，`kind load docker-image` 换成 `docker push`。

## 延伸阅读

- 站内：[应用清单与 xihan pack](/deployment/pack)、[生命周期与健康](/startup/lifecycle)、[配置目录与热更新](/configuration/config-directory)、[作业与计划](/scheduling/jobs)、[集群与管理](/scheduling/cluster)、[日志与可观测性](/common/observability)、[基础概念：可观测性](/concepts/observability)
- 包参考：[Scheduling.Kubernetes](/packages/scheduling-kubernetes)、[Profiles.Full](/packages/profiles-full)、[Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Cli](/packages/cli)
- 规范：RFC-0016《应用清单与打包》
- 官方文档：[配置存活、就绪和启动探针](https://kubernetes.io/zh-cn/docs/tasks/configure-pod-container/configure-liveness-readiness-startup-probes/)、[Pod 的终止](https://kubernetes.io/zh-cn/docs/concepts/workloads/pods/pod-lifecycle/#pod-termination)、[容器生命周期回调](https://kubernetes.io/zh-cn/docs/concepts/containers/container-lifecycle-hooks/)、[租约](https://kubernetes.io/zh-cn/docs/concepts/architecture/leases/)、[Pod 水平自动扩缩](https://kubernetes.io/zh-cn/docs/concepts/workloads/autoscaling/horizontal-pod-autoscale/)、[.NET 通用主机](https://learn.microsoft.com/zh-cn/dotnet/core/extensions/generic-host)
