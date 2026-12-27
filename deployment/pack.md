来源：https://framework.docs.xihanfun.com/deployment/pack

# 应用清单与 xihan pack

这一页讲怎样用应用清单 `xihan.app.json` 描述一个可部署的应用，再用 `xihan pack` 生成 Dockerfile、Kustomize、Compose 与 Aspire 产物；读完你能从一份清单得到能构建镜像、能在单机联调、能部署到 Kubernetes 的全套文件，并知道每个字段落到了哪里。

## 概念

部署一个应用要写 Dockerfile、Deployment、Service、ConfigMap、探针、停机宽限、HPA、RBAC，本地联调还要 Compose 或 Aspire 配置。这些文件里的端口、超时、挂载路径互相引用，手写容易漂移：Deployment 的 `terminationGracePeriodSeconds` 比内核的停机宽限短，kubelet 就会在收尾前强杀进程；ConfigMap 挂了却没开轮询监视，配置永远不会热更新。框架把这些信息收进一份应用清单（规范 RFC-0016），`xihan pack` 只读这份清单，每次整份重新生成产物，生成的文件不手改。

应用清单与能力包的清单 `xihan.manifest.json` 是两回事：后者描述一个包提供与依赖什么能力，前者描述一个可部署的应用。

> 图：xihan pack 只读一份应用清单与它引用的文件，写出四组产物；带条件的文件只在清单写了对应字段时生成

| 产物 | 用来做什么 | 什么时候选 |
| --- | --- | --- |
| Dockerfile | 构建应用镜像 | 总是需要；部署到 Kubernetes 之外的容器平台时只用它 |
| Kustomize | 部署到 Kubernetes：Deployment、Service、ConfigMap、HPA、PDB、RBAC | 生产与测试集群 |
| Compose | 在一台机器上连同数据库、缓存、消息代理一起起来 | 本地联调、演示、小项目的单机部署 |
| Aspire | 把应用与依赖资源登记进 .NET Aspire AppHost | 已经用 Aspire 编排本地开发环境 |

`--only` 可以只生成其中几种。依赖服务只出现在 Compose 与 Aspire 里；Kustomize 只部署应用自己，数据库、缓存等由集群里的托管服务或 Operator 提供，应用经绑定 Secret 连接。

## 快速开始

在项目旁写一份最小清单，只给必填项、一个数据库绑定与一个要挂载的配置文件：

```json
{
  "$schema": "https://spec.xihanfun.com/packaging/app.v1.json",
  "name": "orders",
  "project": "Orders.csproj",
  "bindings": { "db": { "type": "connection:relational" } },
  "config": { "files": ["appsettings.Production.json"] }
}
```

安装工具后在清单所在目录生成产物：

```bash
dotnet tool install --global XiHan.Framework.Cli
xihan pack
```

```text
Dockerfile
Dockerfile.dockerignore
kustomize/deployment.yaml
kustomize/service.yaml
kustomize/configmap.yaml
kustomize/bindings.example.yaml
kustomize/kustomization.yaml
compose.yaml
aspire/XiHanAppHost.g.cs
已写出 9 个文件到 '/src/orders/deploy'。
```

接下来按场景选一条：

```bash
# 单机联调：连同 PostgreSQL 一起起来
docker compose -f deploy/compose.yaml up --build

# 部署到集群：先按 bindings.example.yaml 建好绑定 Secret，再应用
docker build -f deploy/Dockerfile -t orders:latest .
kubectl apply -k deploy/kustomize
```

不安装工具也可以按版本运行：`dnx XiHan.Framework.Cli@<版本> --yes -- pack`。命令的选项、输出与错误码见 [Cli 包](/packages/cli#pack)。

## 详细用法

### 清单字段

仓库示例 `framework/samples/KubernetesApp/xihan.app.json` 用到了绝大多数字段：

```json
{
  "$schema": "https://spec.xihanfun.com/packaging/app.v1.json",
  "name": "kubernetes-app",
  "project": "KubernetesApp.csproj",
  "profile": "full",
  "build": { "context": "../.." },
  "image": { "repository": "ghcr.io/xihanfun/kubernetes-app", "tag": "<版本>" },
  "ports": { "http": 8080, "grpc": 8081 },
  "config": { "files": ["appsettings.Production.json"] },
  "probes": { "startupSeconds": 60, "periodSeconds": 10, "timeoutSeconds": 2 },
  "shutdown": { "graceSeconds": 25 },
  "resources": { "requests": { "cpu": "100m", "memory": "128Mi" }, "limits": { "cpu": "500m", "memory": "256Mi" } },
  "replicas": 2,
  "scaling": { "min": 2, "max": 4, "cpuPercent": 70 },
  "leader": { "lease": "kubernetes-app-scheduler" },
  "environment": { "ASPNETCORE_ENVIRONMENT": "Production" }
}
```

| 字段 | 类型 | 必填 | 缺省 | 约束与作用 |
| --- | --- | --- | --- | --- |
| `name` | 字符串 | 是 | — | DNS 标签 `^[a-z]([a-z0-9-]{0,61}[a-z0-9])?$`；也是镜像仓库、Kubernetes 资源名与 Compose 项目名的缺省 |
| `project` | 路径 | 是 | — | 相对清单所在目录的项目文件，必须存在；决定 Dockerfile 发布哪个项目、入口程序集名与 Aspire 的 `Projects.<程序集名>` |
| `profile` | `minimal` / `standard` / `full` | 否 | `standard` | 只写进标签 `xihan.profile`，不决定装配哪些包，装配仍在 `Program.cs` 里 |
| `build.context` | 路径 | 否 | `.` | Docker 构建上下文，相对清单所在目录，必须存在；要包含项目引用的全部源码 |
| `image.repository` | 字符串 | 否 | `name` | 镜像仓库，可带注册表前缀；不能是空白 |
| `image.tag` | 字符串 | 否 | `latest` | 镜像标签，也写进标签 `app.kubernetes.io/version`（[不合标签值要求时改写](#kustomize)）；不能是空白 |
| `image.aot` | 布尔 | 否 | `false` | 以 Native AOT 发布，见 [Native AOT 发布](#native-aot-发布) |
| `ports.http` | 整数 | 否 | `8080` | 1–65535 |
| `ports.grpc` | 整数 | 否 | — | 1–65535，不等于 `ports.http`；有值时多一个 HTTP/2 明文端点 |
| `bindings.<绑定名>.type` | 枚举 | 有绑定时是 | — | `connection:relational`、`cache:distributed`、`queue`、`blob`、`stream`、`configuration:remote`；绑定名 `^[a-z][a-z0-9-]*$` |
| `bindings.<绑定名>.secret` | 字符串 | 否 | `<name>-<绑定名>` | Kubernetes Secret 名，DNS 标签 |
| `config.mountPath` | 路径 | 否 | `/etc/xihan` | ConfigMap 在容器里的挂载点，绝对路径 |
| `config.files` | 文件名数组 | 否 | `[]` | 相对清单目录的文件名，不带目录分隔符；文件存在时内容进 ConfigMap，不存在时写 `{}` |
| `probes.startupSeconds` | 整数 | 否 | `60` | 启动期上限，不小于 `periodSeconds` |
| `probes.periodSeconds` | 整数 | 否 | `10` | 探测间隔，至少 1 |
| `probes.timeoutSeconds` | 整数 | 否 | `2` | 单次探测超时，至少 1 |
| `shutdown.graceSeconds` | 整数 | 否 | `30` | 内核停机宽限，至少 1 |
| `resources.requests` / `limits` | 对象 | 否 | — | `cpu`、`memory`，Kubernetes 数量写法（`500m`、`512Mi`） |
| `replicas` | 整数 | 否 | `1` | 至少 1；写了 `scaling` 时不用它 |
| `scaling.min` / `max` / `cpuPercent` | 整数 | 否 | — / — / `70` | `min` 至少 1，`max` 不小于 `min`，`cpuPercent` 1–100；有值时生成 HPA |
| `leader.lease` | 字符串 | 否 | — | Lease 名，DNS 标签；有值时生成 Lease 的 RBAC 与选举用的环境变量 |
| `environment` | 键值对 | 否 | `{}` | 额外的环境变量，键 `^[A-Za-z_][A-Za-z0-9_]*$` |

写法与校验：

- 清单可以带注释与尾逗号，属性名不区分大小写。
- Schema（`https://spec.xihanfun.com/packaging/app.v1.json`）不允许未知属性，编辑器据此提示拼写错误；`xihan pack` 读取时会忽略不认识的属性，`$schema` 就是这样被忽略的。所以拼错的字段（如 `replica`）在工具里不报错，只是不生效，写清单时开着 Schema 校验。
- Schema 表达不了、由 `pack` 读取时核对的约束：项目文件与构建上下文存在、`ports.grpc` 不等于 `ports.http`（没写 `http` 时与 `8080` 比）、`probes.startupSeconds` 不小于 `periodSeconds`（没写的一边取缺省值）、`scaling.max` 不小于 `scaling.min`。
- 不合法时以 `CLI_VALIDATION_001` 失败（退出码 2），`detail` 一次列出全部问题；清单不存在为 `CLI_NOTFOUND_001`（退出码 3）。`config.files` 里带值的凭据不在读清单时核对，只在选了 Kustomize 产物时扫描，以 `CLI_VALIDATION_007` 失败，见[凭据不进 ConfigMap](#凭据不进-configmap)。

### Dockerfile

生成 `Dockerfile` 与同目录的 `Dockerfile.dockerignore`（BuildKit 按 Dockerfile 的名字找同名忽略文件，忽略 `**/bin/`、`**/obj/`、`**/deploy/`、`.git/`）。构建要用 BuildKit，Dockerfile 首行是 `# syntax=docker/dockerfile:1`。示例生成的 Dockerfile 主干（内联的就绪探针源码略去，镜像标签以 `<版本>` 代替）：

```dockerfile
# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:<版本> AS build
ARG TARGETARCH
# （就绪探针：内联源码与 dotnet publish 略）
WORKDIR /src
COPY . .
RUN dotnet publish "samples/KubernetesApp/KubernetesApp.csproj" --configuration Release --arch $TARGETARCH --output /app/publish --self-contained false

FROM mcr.microsoft.com/dotnet/aspnet:<版本>-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app/publish .
COPY --from=build /xihan/healthprobe-src/publish /xihan/healthprobe
ENV Kestrel__Endpoints__Http__Url=http://0.0.0.0:8080
ENV Kestrel__Endpoints__Grpc__Url=http://0.0.0.0:8081 Kestrel__Endpoints__Grpc__Protocols=Http2
ENV XiHan__Kernel__StopTimeoutSeconds=25
EXPOSE 8080 8081
USER $APP_UID
ENTRYPOINT ["dotnet", "KubernetesApp.dll"]
```

| 清单字段 | Dockerfile 里 |
| --- | --- |
| `project`、`build.context` | `dotnet publish "<项目相对构建上下文的路径>"`；入口 `dotnet <程序集名>.dll` |
| `ports.http` | `ENV Kestrel__Endpoints__Http__Url=http://0.0.0.0:<端口>`、`EXPOSE` |
| `ports.grpc` | `ENV Kestrel__Endpoints__Grpc__Url=…` 与 `Kestrel__Endpoints__Grpc__Protocols=Http2`、`EXPOSE` |
| `shutdown.graceSeconds` | `ENV XiHan__Kernel__StopTimeoutSeconds=<秒>` |
| `image.aot` | 构建阶段装 `clang` 与 `zlib1g-dev`，`--self-contained true -p:PublishAot=true`，运行镜像换成 `runtime-deps` 的 chiseled 镜像，入口是原生可执行文件 |

运行阶段用 chiseled 镜像（没有 shell、包管理器、`curl` 与 `wget`），以 `USER $APP_UID` 非 root 运行；`--arch $TARGETARCH` 让 `docker buildx build --platform` 构建多架构镜像。镜像里探测不了 `/health/ready`，所以构建阶段从内联源码编译一个就绪探针放进 `/xihan/healthprobe`，供 Compose 的 healthcheck 使用：用法 `XiHanHealthProbe <端口> <路径>`，向 `127.0.0.1` 发一次 HTTP/1.1 `GET`，2xx 退出 0，其他状态、连接失败或 10 秒无应答退出 1，参数不合法退出 2。Kubernetes 用 `httpGet` 探针，不用它。

### Kustomize

生成在 `kustomize/` 下：

| 文件 | 生成条件 | 内容 |
| --- | --- | --- |
| `deployment.yaml` | 总是 | 见下表 |
| `service.yaml` | 总是 | `ClusterIP`，端口 `http`（及 `grpc`）指向容器同名端口 |
| `configmap.yaml` | `config.files` 非空 | ConfigMap `<name>-config`，每个文件一个键，键就是文件名（见下文） |
| `hpa.yaml` | 写了 `scaling` | `autoscaling/v2`，按 CPU 平均利用率 `cpuPercent` 在 `min`–`max` 之间伸缩 |
| `pdb.yaml` | 副本数大于 1（有 `scaling` 时看 `min`） | PodDisruptionBudget，`minAvailable: 1` |
| `rbac.yaml` | 写了 `leader` | ServiceAccount `<name>`；Role `<name>-leader`：`coordination.k8s.io` 的 `leases`，对 `leader.lease` 这个名字 `get`、`update`，另加不限名字的 `create`；RoleBinding |
| `bindings.example.yaml` | 写了 `bindings` | 每个绑定一个 Secret 样板，不进 `kustomization.yaml` |
| `kustomization.yaml` | 总是 | 上面除样板外的文件，加 `images`（`name` 为镜像仓库，`newTag` 为 `image.tag`）；不设命名空间 |

Deployment 里各字段的落点：

| 清单字段 | Deployment 里 |
| --- | --- |
| `name`、`image.tag`、`profile` | 名字与标签 `app.kubernetes.io/name`、`app.kubernetes.io/version`、`xihan.profile`；容器名 `app` |
| `replicas` / `scaling.min` | `spec.replicas` |
| `ports` | 容器端口 `http`、`grpc` |
| `probes` | 三个 `httpGet` 探针，端口 `http`：startup `/health/startup`（`failureThreshold` = ⌈`startupSeconds` ÷ `periodSeconds`⌉）、readiness `/health/ready` 与 liveness `/health/live`（`failureThreshold: 3`），`periodSeconds`、`timeoutSeconds` 取清单 |
| `shutdown.graceSeconds` | 环境变量 `XiHan__Kernel__StopTimeoutSeconds`；`terminationGracePeriodSeconds` = `graceSeconds + 5` |
| `bindings` | 环境变量 `SERVICE_BINDING_ROOT=/bindings`；每个绑定的 Secret 只读挂到 `/bindings/<绑定名>` |
| `config` | 环境变量 `XIHAN_CONFIG_PATH=<mountPath>` 与 `DOTNET_USE_POLLING_FILE_WATCHER=1`；ConfigMap 只读挂到 `mountPath` |
| `leader.lease` | `serviceAccountName`；环境变量 `XiHan__Scheduling__Kubernetes__Lease`、`XIHAN_POD_NAME`（`metadata.name`）、`POD_NAMESPACE`（`metadata.namespace`） |
| `resources` | 容器 `resources` |
| `environment` | 追加在上述环境变量之后，按键名排序 |

Kubernetes 的名字不许以 `-` 结尾，卷名最长 63 个字符，Secret 名最长 253 个，清单没有这些限制。卷名 `binding-<绑定名>` 或缺省的 Secret 名 `<name>-<绑定名>` 不合要求时换一个：去掉结尾的 `-`，超长的截短，与别的名字重复时加 `-2`。例如应用 `orders` 的绑定 `db-`，Secret 叫 `orders-db`，仍挂到 `/bindings/db-`。`bindings.example.yaml` 里是同样的名字，照它创建即可。

标签值最长 63 个字符，只许字母、数字与 `-`、`_`、`.`，首尾要是字母或数字。`image.tag` 不合要求时（长分支名加完整提交号、带 `@sha256:` 摘要等），只改写标签 `app.kubernetes.io/version`：不许的字符换成 `-`，超长的从末尾截短，首尾的符号去掉。拉取镜像仍用完整的 `image.tag`，选择器不用这个标签。

ConfigMap 的键只许字母、数字与 `-`、`_`、`.`，最长 253 个字符。`config.files` 里有文件名不合要求（带空格、中文等）时，它的键把不许的字符换成 `-`，重复时加 `-2`；Deployment 用 `items` 把每个键映射回原来的文件名，容器里的文件名与覆盖次序不变。例如 `app settings.json` 的键是 `app-settings.json`，挂载出来仍是 `app settings.json`。用 overlay 往这个 ConfigMap 加键时，要同样加进 `items` 才会挂载。

安全基线固定写入：Pod `runAsNonRoot: true`、`seccompProfile: RuntimeDefault`；容器 `allowPrivilegeEscalation: false`、`readOnlyRootFilesystem: true`、丢弃全部能力；只有 emptyDir 挂的 `/tmp` 可写。探针、停机、热更新与 Lease 在集群里的行为见 [Kubernetes](/deployment/kubernetes)。

::: tip 有 scaling 时给 CPU 请求
HPA 按 CPU 利用率伸缩，利用率是相对 `resources.requests.cpu` 计算的。写了 `scaling` 而没写 CPU 请求，HPA 算不出利用率，不会伸缩。
:::

### Compose

生成一份 `compose.yaml`，项目名是 `name`：

| 清单字段 | Compose 里 |
| --- | --- |
| `build.context`、Dockerfile 位置 | 服务 `app` 的 `build.context` 与 `build.dockerfile`（都换算成相对 `compose.yaml` 所在目录的路径） |
| `image` | `image: <仓库>:<标签>` |
| `ports` | `"<http>:<http>"`（及 gRPC 端口）映射到宿主机 |
| `shutdown.graceSeconds` | `stop_grace_period`；内核停机宽限由镜像里的 `ENV` 给出 |
| `probes` | `healthcheck`：执行镜像里的就绪探针请求 `/health/ready`，`interval`、`timeout`、`start_period` 取 `periodSeconds`、`timeoutSeconds`、`startupSeconds` |
| `bindings` | 每个绑定一个依赖服务；应用的 `environment` 注入 `XiHan__Bindings__<绑定名>__type` 与 `__value`；`depends_on` 等依赖服务健康（`service_healthy`）后才启动应用 |
| `environment` | 追加到应用的 `environment` |

`config.files` 不挂进 Compose：容器里的应用读镜像里随发布带上的 appsettings 文件。依赖服务按绑定类型生成：

| 绑定类型 | 依赖服务 | 注入的 `value` | 健康检查 |
| --- | --- | --- | --- |
| `connection:relational` | PostgreSQL，库名为 `name`，账号口令 `xihan` / `xihan`，数据卷 `<绑定名>-data` | `Host=<绑定名>;Port=5432;Database=<name>;Username=xihan;Password=xihan` | `pg_isready` |
| `cache:distributed` | Redis | `<绑定名>:6379` | `redis-cli ping` |
| `queue` | RabbitMQ | `amqp://guest:guest@<绑定名>:5672` | `rabbitmq-diagnostics -q ping` |
| `blob` | RustFS（S3 兼容），数据卷 `<绑定名>-data` | `http://<绑定名>:9000` | `/health` |
| `stream` | Kafka 单节点（KRaft） | `<绑定名>:9092` | `kafka-broker-api-versions.sh`，`start_period` 30 秒 |
| `configuration:remote` | Nacos 单机模式，鉴权全关，数据卷 `<绑定名>-data` | `http://<绑定名>:8848` | 就绪接口，`start_period` 60 秒 |

- 依赖服务的镜像与标签由工具版本决定，不在清单里配置；具体用的是哪个镜像，看生成的 `compose.yaml`。
- `blob` 的凭据不在主值里：RustFS 以固定的开发账号启动，同一对值以绑定属性 `XiHan__Bindings__<绑定名>__accessKey` / `__secretKey` 注入，覆盖 S3 配置节里的同名键。其余类型的凭据已在主值里，或依赖服务没开认证。
- 这些账号口令都是本地联调用的固定值，不要用在对外的环境。
- 依赖服务都不映射宿主机端口；要从宿主机连数据库等，加一份 override 文件，见[按环境叠加差异](#按环境叠加差异)。
- RustFS 不会自动建桶：开 `XiHan:ObjectStorage:S3:EnsureBuckets` 或先自己建桶，并配好 `XiHan:ObjectStorage:S3:HealthBucket`（[ObjectStorage.S3](/packages/objectstorage-s3)）。

### Aspire

生成 `aspire/XiHanAppHost.g.cs`：一个静态类 `XiHanAppHost`，带扩展方法 `Add<名字>(this IDistributedApplicationBuilder builder)`（名字是 `name` 转成 PascalCase，如 `AddKubernetesApp`），返回应用的 `IResourceBuilder<ProjectResource>`。把文件放进 AppHost 项目，让 AppHost 引用应用项目，在 AppHost 的 `Program.cs` 里调用这个方法。

| 清单字段 | Aspire 里 |
| --- | --- |
| `project`、`name` | `AddProject<Projects.<程序集名>>("<name>")` |
| `ports` | `WithHttpEndpoint(port: <http>, name: "http")`；gRPC 为 `WithEndpoint(port: <grpc>, scheme: "http", name: "grpc")` |
| `replicas` / `scaling.min` | 大于 1 时 `WithReplicas(<数量>)` |
| `bindings` | 按类型加资源，并 `WithEnvironment` 注入 `XiHan__Bindings__<绑定名>__type` / `__value` |
| `environment` | `WithEnvironment` |

| 绑定类型 | Aspire 资源 | 注入的主值 |
| --- | --- | --- |
| `connection:relational` | `AddPostgres("<绑定名>").AddDatabase("<绑定名>-database", "<name>")`，并 `WithReference` | 资源的连接串 |
| `cache:distributed` | `AddRedis("<绑定名>")`，并 `WithReference` | 资源的连接串 |
| `queue` | `AddRabbitMQ("<绑定名>")`，并 `WithReference` | 资源的连接串 |
| `stream` | `AddKafka("<绑定名>")`，并 `WithReference` | 资源的连接串 |
| `blob` | `AddContainer` 起 RustFS，`WithHttpEndpoint(9000, name: "api")`，凭据同 Compose | `GetEndpoint("api")` |
| `configuration:remote` | `AddContainer` 起 Nacos，鉴权同 Compose，`WithHttpEndpoint(8848, name: "http")` | `GetEndpoint("http")` |

AppHost 里的资源名不能重复：绑定与应用同名，或 `<绑定名>-database` 已被占用时，这个资源名后面加 `-2`。

Aspire 的资源名不许有连续的 `-`、不许以 `-` 结尾，最长 64 个字符，清单没有这些限制。这样的名字只在 AppHost 里换一个：连续的 `-` 并成一个，结尾的去掉，超长的截短（`connection:relational`、`cache:distributed`、`queue` 的绑定名超过 55 个字符就截，因为 Aspire 还要给它们建 `<资源名>-password` 参数），与别的名字重复时同样加 `-2`。例如绑定 `db--main` 的资源叫 `db-main`。注入应用的 `XiHan__Bindings__<绑定名>__…` 仍按清单里的绑定名。

文件头注释列出 AppHost 需要的 Aspire 集成包（`Aspire.Hosting.PostgreSQL`、`Aspire.Hosting.Redis`、`Aspire.Hosting.RabbitMQ`、`Aspire.Hosting.Kafka` 中用到的那些）。探针、停机宽限与配置挂载不进 Aspire 产物。

### 资源绑定

清单里的 `bindings` 描述应用要连哪些外部资源。同一个绑定名在不同环境里来源不同，应用代码不变：

> 图：同一个绑定名在两类环境里来源不同：Kubernetes 读挂载的 Secret 目录，Compose 与 Aspire 读环境变量；内核统一解析成绑定值交给 Provider，应用代码不变

内核先读 `SERVICE_BINDING_ROOT` 下的绑定目录，再读配置节 `XiHan:Bindings:<绑定名>`，同名时配置整体覆盖目录来源（[资源绑定](/configuration/bindings#绑定的来源与优先级)）。Provider 按自己清单里声明的绑定名取值，所以清单里的绑定名要写成 Provider 读取的名字：

| 绑定名 | 类型 | 读取它的 Provider |
| --- | --- | --- |
| `db` | `connection:relational` | 持久化 Provider（EF Core、SqlSugar） |
| `cache` | `cache:distributed` | `Caching.Redis` |
| `queue` | `queue` | `Messaging.RabbitMQ` |
| `queue` | `cache:distributed` | `Messaging.Redis`（依赖服务是 Redis） |
| `objectstorage` | `blob` | `ObjectStorage.S3` |
| `stream` | `stream` | `Messaging.Kafka` |
| `nacos` | `configuration:remote` | `Configuration.Nacos` |

`bindings.example.yaml` 是 Secret 的样板：每个绑定写 `type` 与 `uri`，再以注释列出这种类型可以单独给出的凭据键，写进 Secret 就覆盖应用配置节里的同类键，凭据可以不放进连接串：

| 类型 | 可单独给出的凭据键 |
| --- | --- |
| `cache:distributed`、`queue`、`configuration:remote` | `username`、`password` |
| `blob` | `accessKey`、`secretKey`、`sessionToken` |
| `stream` | `security.protocol`、`sasl.mechanism`、`sasl.username`、`sasl.password` |
| `connection:relational` | 无，凭据在连接串里 |

真实的 Secret 由部署方另行创建，不进仓库，例如：

```bash
kubectl create secret generic orders-db \
  --from-literal=type=connection:relational \
  --from-literal=uri='Host=pg.internal;Database=orders;Username=orders;Password=…'
```

### 凭据不进 ConfigMap

ConfigMap 不加密、能读它的人多。选了 Kustomize 产物时，`pack` 先扫描 `config.files` 里的每个 JSON 文件：键名以 `Password`、`Passphrase`、`Secret`、`SecretKey`、`AccessKey`、`AccessKeyId`、`ApiKey`、`PrivateKey`、`ConnectionString(s)`、`Credential(s)` 结尾，或整个键名是 `Token`、`AccessToken`、`RefreshToken`、`BearerToken`、`SessionToken`（不区分大小写），且带非空值时（凭据键下面整棵子树里有一个非空值就算），以 `CLI_VALIDATION_007` 失败（退出码 2）：`detail` 列出文件与键路径（如 `XiHan:Security:ApiKey`），不带值，也不写任何文件。

- 把凭据放进绑定 Secret 或环境变量，配置文件里留空字符串或 `null`。
- 只生成 Dockerfile、Compose 或 Aspire 时不扫描；不是合法 JSON 的文件不扫描。

### 消息代理

多副本部署接 RabbitMQ、Kafka 或 Redis 时要定下实例标识，用 Kafka 的还要定下主题（[发布与订阅](/messaging/pubsub)、[队列与流](/messaging/streams)）：

- **实例标识**：广播订阅给每个实例一个独占的队列（RabbitMQ）或消费组（Kafka、Redis），名字里带实例标识，缺省每次启动生成。要在代理的管理界面里认出实例，可以配 `XiHan:Messaging:InstanceId`，但每个同时在线的副本必须不同；Kubernetes 里用下行 API 把 Pod 名设进去，不要写在副本共用的配置文件里：

  ```yaml
  env:
    - name: XiHan__Messaging__InstanceId
      valueFrom:
        fieldRef:
          fieldPath: metadata.name
  ```

- **Kafka 主题**：框架不建主题。Compose 里的单节点 Kafka 会按需自动建；生产集群关掉自动建主题时，要预先建好应用的主题、死信主题以及框架自己发布的事件主题，清单见 [Messaging.Kafka](/packages/messaging-kafka)。

### Native AOT 发布

内核与原语层零反射，序列化走源生成，标为 AOT 兼容的包可以随应用以 Native AOT 发布；不兼容的包在各自包页的信息表里标明，选型见[序列化与 Native AOT](/common/serialization)。`framework/samples/SimpleApp` 是 AOT 冒烟示例，项目文件里的写法：

```xml
<!-- 最小 API 的端点委托在编译期生成 -->
<EnableRequestDelegateGenerator>true</EnableRequestDelegateGenerator>
<!-- 写在项目里而不是命令行：命令行的全局属性会传给分析器与生成器项目，报 NETSDK1207 -->
<PublishAot>true</PublishAot>
```

容器里以 AOT 运行时，在清单里设 `"image": { "aot": true }`：构建阶段先装 `clang` 与 `zlib1g-dev`，以 `--self-contained true -p:PublishAot=true` 发布，运行镜像换成 chiseled 的 `runtime-deps`，入口是原生可执行文件；就绪探针也以 Native AOT 发布，Compose 直接执行 `/xihan/healthprobe/XiHanHealthProbe`。

## 进阶与大型项目

### 小项目：单机 Compose

一台云主机就能跑的应用，Compose 产物就够用：

1. 清单里写全绑定，`xihan pack --only dockerfile,compose`。
2. `docker compose -f deploy/compose.yaml up -d --build` 起应用与依赖服务；依赖服务的数据在命名数据卷里，重建容器不丢。
3. 生成的账号口令是联调用的固定值，对外提供服务前用 override 文件换掉依赖服务的口令与应用注入的连接串，并只暴露应用端口。

### 在 CI 里打包

- 固定工具版本：用本地工具清单（`dotnet new tool-manifest`、`dotnet tool install XiHan.Framework.Cli`，CI 里 `dotnet tool restore`），或 `dnx XiHan.Framework.Cli@<版本> --yes -- pack`。
- 产物提交进仓库，CI 里重新生成并比较，有差异即失败，保证仓库里的 `deploy/` 与清单一致：

  ```bash
  dotnet tool restore
  dotnet xihan pack --manifest src/Orders/xihan.app.json
  git diff --exit-code -- src/Orders/deploy
  ```

- 镜像标签由 CI 决定时，不必每次改清单：构建时 `docker build -t <仓库>:<CI 标签>`，部署时在 overlay 里改 `images.newTag`（见下一节）。
- 多架构镜像：`docker buildx build --platform linux/amd64,linux/arm64 -f deploy/Dockerfile .`，Dockerfile 已按 `TARGETARCH` 发布。

### 按环境叠加差异

生成的文件不手改，环境差异叠在上面。Kubernetes 用 Kustomize overlay 引用生成的 `kustomize/` 作为 base：

```text
deploy/
├─ kustomize/              # xihan pack 生成，不改
└─ overlays/
   ├─ staging/kustomization.yaml
   └─ production/kustomization.yaml
```

```yaml
# deploy/overlays/production/kustomization.yaml
apiVersion: kustomize.config.k8s.io/v1beta1
kind: Kustomization
namespace: orders-prod
resources:
  - ../../kustomize
images:
  - name: registry.example.com/orders
    newTag: "<镜像标签>"
patches:
  - target:
      kind: Deployment
      name: orders
    patch: |-
      - op: replace
        path: /spec/replicas
        value: 4
      - op: add
        path: /spec/template/spec/containers/0/env/-
        value:
          name: XiHan__Messaging__InstanceId
          valueFrom:
            fieldRef:
              fieldPath: metadata.name
```

`kubectl apply -k deploy/overlays/production` 部署。`pack` 只覆盖自己生成的文件，不动 `overlays/`。各环境不同的值放环境变量或绑定 Secret，ConfigMap 里放各环境相同的部分；overlay 的 `images.newTag` 不会改标签 `app.kubernetes.io/version`，需要一致时在 overlay 里一并改，或让 `image.tag` 与发布版本同步后重新 `pack`。

Compose 用 override 文件：

```yaml
# deploy/compose.override.yaml
services:
  db:
    ports:
      - "5432:5432"
```

```bash
docker compose -f deploy/compose.yaml -f deploy/compose.override.yaml up
```

### 多节点角色

接口与后台分开扩容时，用同一份清单、同一个镜像，在两个 overlay 里分别设置角色与副本数，做法见 [Kubernetes](/deployment/kubernetes#接口与后台分开部署)。

## 常见问题

### 改了清单之后要手改 deploy/ 里的文件吗

不要。重新执行 `xihan pack`，产物整份覆盖；差异叠在 overlay 或 override 文件里。注意 `pack` 不删除输出目录里的旧文件：去掉 `scaling`、`leader` 或绑定后，旧的 `hpa.yaml`、`rbac.yaml`、`bindings.example.yaml` 还留着（新的 `kustomization.yaml` 不引用它们），自己删掉即可。

### 应用在 Compose 里读得到连接串，在集群里读不到

检查三件事：绑定名是否与 Provider 读取的名字一致（`db`、`cache`、`queue`、`objectstorage`、`stream`、`nacos`）；Secret 是否已创建且名字与 `bindings.<绑定名>.secret`（缺省 `<name>-<绑定名>`，以 `deployment.yaml` 里的 `secretName` 为准）一致、带 `type` 与 `uri` 两个键；Pod 里是否有 `SERVICE_BINDING_ROOT=/bindings` 与对应的挂载。

### pack 报 CLI_VALIDATION_007

`config.files` 里有带值的凭据键，`detail` 列出了文件与键路径。把值挪进绑定 Secret 或环境变量，文件里留空；只生成 Compose 等不进 ConfigMap 的产物时不会报。

### 写错的字段没有报错

工具忽略不认识的属性。打开编辑器的 JSON Schema 校验（清单里的 `$schema` 指向它），拼写错误会被标出。

### `image.aot` 为真却构建失败

应用引用了不兼容 AOT 的包，或代码里还有反射序列化。先在本机 `dotnet publish` 看 AOT 分析警告，按[序列化与 Native AOT](/common/serialization)排除。

## 延伸阅读

- 站内：[Kubernetes](/deployment/kubernetes)、[资源绑定](/configuration/bindings)、[配置目录与热更新](/configuration/config-directory)、[生命周期与健康](/startup/lifecycle)、[序列化与 Native AOT](/common/serialization)、[Cli 包](/packages/cli)、[xihan 工具](/agents/cli)
- 规范：RFC-0016《应用清单与打包》
- 官方文档：[使用 Kustomize 对 Kubernetes 对象进行声明式管理](https://kubernetes.io/zh-cn/docs/tasks/manage-kubernetes-objects/kustomization/)、[Docker Compose](https://docs.docker.com/compose/)、[.NET Aspire 概述](https://learn.microsoft.com/zh-cn/dotnet/aspire/get-started/aspire-overview)、[Native AOT 部署](https://learn.microsoft.com/zh-cn/dotnet/core/deploying/native-aot/)
