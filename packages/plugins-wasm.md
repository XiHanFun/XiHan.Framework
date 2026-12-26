来源：https://framework.docs.xihanfun.com/packages/plugins-wasm

# XiHan.Framework.Plugins.Wasm

Wasm 插件宿主（`isolation: wasm`，Experimental）：用 wasmtime 在进程内沙箱里运行 WASI preview 1 reactor 模块，消息与进程外插件同为 `xihan.plugin.v1`，按 proto3 JSON 经导出函数与线性内存传递。适用于运行不可信代码，以及需要在管道阶段插入中间件的插件。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Plugins.Wasm` |
| 环层 | Ring 5（协议与插件） |
| 能力 | 提供 `plugins.wasm@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `WasmPluginsFeature`（`kind: capability`） |
| 配置节 | `XiHan:Plugins:Wasm` |
| 健康项 | 每个插件一个 `plugins.<清单 ID>` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Plugins.Protocol`、`XiHan.Framework.Messaging.Abstractions`、`XiHan.Framework.Localization.Abstractions`；`Wasmtime`（含各平台原生库） |
| AOT | 不兼容（wasmtime 原生绑定与 `Google.Protobuf` 都未声明 AOT 兼容） |
| 稳定性 | Experimental（ABI 只增不改，但不承诺同一大版本内不升 ABI 版本，规范 RFC-0018） |

## 概念

ABI、导出导入表与 Rust 写法见 [Wasm 插件](/plugins/wasm)，本页是宿主一侧的包参考。

特性在配置阶段按 `Directories` 发现插件：读 `xihan.manifest.json`，校验权限（`capability:` 与 `config:` / `binding:` 看 `Grants`，`fs.read:` / `fs.write:` 看 `Mounts`，`net.outbound:` 永不授予），编译 `entry` 指向的模块（`.wasm`；`.wat` 文本只为示例与测试），校验导出与导入表（ABI v1，`spec/plugin/wasm.md`），实例化并调用 `xihan_handshake`，核对清单。声明的操作登记为代理操作，清单 `contributes.permissions` 声明的权限码连同它们一次登记进 `PermissionRegistry`（ADR-0080），消息目录以清单 ID 为归属注册进本地化器（卸载时撤回，ADR-0252），订阅登记事件处理器，清单 `contributes.pipeline` 的每一项按 `<清单 ID>:<中间件名>` 插进对应阶段（不允许 `handle` 阶段）。启动阶段对 `onStartup` 的插件依次调用 `xihan_configure`、`xihan_start` 并开始健康轮询；懒激活的插件在握手后丢弃实例，首次调用时再实例化。

每个插件一个实例，调用串行，并发到达的调用排队，排队时间计入截止时间。沙箱的边界：

> 图：每个 Wasm 插件一个沙箱实例：资源上限由宿主配置，对外只有宿主映射的目录与三个受权限约束的导入，越界即陷阱并按崩溃重建

| 场景 | 选择 |
| --- | --- |
| 插件代码不受信任，需要内存、CPU 与文件系统边界 | 本包 |
| 插件要在 Authenticate、Tenant、Observe 等阶段插入逻辑（审计、租户拦截、补充 Baggage） | 本包：只有 Wasm 插件能贡献中间件 |
| 插件需要网络访问、流式操作或多实例并发 | ABI v1 不支持，用 [Plugins.OutOfProcess](./plugins-outofprocess) |
| 生产环境需要稳定的 ABI 承诺 | 先用 [Plugins.OutOfProcess](./plugins-outofprocess) |

## 快速开始

```bash
dotnet add package XiHan.Framework.Plugins.Wasm
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。

```csharp
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Plugins.Wasm;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Http;
using XiHan.Framework.Protocols.Http.Routing;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<WasmPluginsFeature>());

var app = builder.Build();
app.UseXiHan();
app.MapXiHanHealth();
app.MapXiHanOperations();
```

Windows 上宿主可执行项目要关闭 CET 兼容，原因见 [Wasm 插件](/plugins/wasm#windows-上关闭-cet-兼容)：

```xml
<PropertyGroup>
  <!-- wasmtime 的陷阱处理与 apphost 默认开启的 CET 影子栈冲突 -->
  <CETCompat>false</CETCompat>
</PropertyGroup>
```

`samples/EchoWasmPlugin` 是 Rust 写的完整示例（`wasm32-wasip1`、`cdylib`，只依赖 `serde_json` 与 `base64`），构建产物 `plugin/echo.wasm` 随仓库提交，测试与一致性套件直接加载它。把 `plugin/` 目录的内容放到 `Directories` 指向的目录、按下文授予权限即可运行。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `Directories` | 字符串数组 | 空 | 启动时装载的插件目录（含清单与模块文件）；相对路径相对当前目录 |
| `Grants:<清单 ID>` | 字符串数组 | 空授予 | 授予的 `capability:` 权限，以及清单要读的宿主配置节与绑定：`config:<配置节>`、`binding:<绑定名>`，没有授予即拒绝加载 |
| `Mounts:<清单 ID>:<客体路径>` | 字符串 | 空 | 客体路径映射到的宿主目录；清单的 `fs.read:` / `fs.write:` 只有映射了才算授予 |
| `MemoryLimitBytes` | 正整数 | 67108864（64 MiB） | 线性内存上限 |
| `MaxTableElements` | 正整数 | 100000 | 每个表的元素数上限；`MemoryLimitBytes` 只管线性内存，`table.grow` 超过它即增长失败（返回 -1），不占宿主内存（ADR-0186） |
| `StackLimitBytes` | 正整数 | 1048576（1 MiB） | Wasm 栈上限 |
| `EpochIntervalMilliseconds` | 正数 | 10 | epoch 递增间隔，即 CPU 截止的粒度 |
| `CallTimeoutSeconds` | 正数 | 30 | 生命周期调用（握手、配置、启动、停止、健康）与没有截止时间的调用的时限 |
| `MiddlewareTimeoutMilliseconds` | 正数 | 100 | 中间件钩子每次调用的时限，排队时间计入；并发高时调大 |
| `HealthIntervalSeconds` | 正数 | 10 | 健康轮询间隔 |
| `HealthFailures` | 正整数 | 3 | 连续多少次健康探测失败视为实例失效 |
| `RestartLimit` | 非负整数 | 5 | `RestartWindowSeconds` 内最多自动重建多少次；用完后插件停在 `Failed`，后台不再重试，调用也不再重建实例，直到卸载再加载 |
| `RestartWindowSeconds` | 正数 | 600 | 统计重建次数的时间窗 |
| `WorkDirectory` | 字符串 | 临时目录下的 `xihan-plugins-wasm-<用户名>` | 插件工作目录的根，每个插件一个子目录（Unix 上 0700），经 `Configure` 交给插件；缺省的根在 Unix 上必须是本用户私有的真实目录，否则启动插件失败（ADR-0207） |

```json
{
  "XiHan": {
    "Plugins": {
      "Wasm": {
        "Directories": [ "plugins/echo-wasm" ],
        "Grants": { "xihan.samples.echowasm": [ "capability:kernel.pipeline", "config:XiHan:Echo" ] },
        "Mounts": { "xihan.samples.echowasm": { "/data": "/var/lib/app/echo-wasm" } },
        "MemoryLimitBytes": 67108864,
        "MaxTableElements": 100000,
        "StackLimitBytes": 1048576,
        "CallTimeoutSeconds": 30,
        "MiddlewareTimeoutMilliseconds": 100,
        "RestartLimit": 5,
        "RestartWindowSeconds": 600
      }
    },
    "Echo": { "Greeting": "hello" }
  }
}
```

示例里的 `Mounts` 只在清单声明了 `fs.read:/data` 或 `fs.write:/data` 时才会用上。取值不合表中的类型与范围（时长不是正数、内存与栈上限、`MaxTableElements` 或 `HealthFailures` 不是正整数、`RestartLimit` 不是非负整数，含小数）时，`WasmPluginOptions.FromConfiguration` 以带配置键的 `ArgumentException` 拒绝启动，配置键与属性的取值范围一致。宿主另读 `XiHan:Localization:DefaultLocale`（握手时告诉插件的缺省区域），属于本地化领域，不在清单里（RFC-0002「配置节」）。

### 下发给插件的配置节与绑定

`xihan_configure` 的请求带插件的配置节、工作目录与清单声明并授予（`binding:<绑定名>`）的资源绑定。绑定与内核按同一套来源解析（ADR-0268）：先读 Service Binding 目录（`SERVICE_BINDING_ROOT`，或应用经 `UseServiceBindingRoot` 指定的目录），再读 `XiHan:Bindings:<名字>`，同名时配置整体覆盖目录。每次配置插件时解析一遍，重建实例或运行期加载的插件拿到的是那一刻的值。下发名字、清单声明的类型、主值与全部属性（ADR-0285），只有属性、没有主值的绑定照常下发、主值为空。

下发之前的核对与进程外宿主相同（配置节的孤立代理项、必需绑定、类型、属性名与大小、整个请求按 protobuf 二进制编码不超过 2097152 字节，写进客体内存的是更长的 proto3 JSON，核对仍按二进制的大小），细则见 [Plugins.OutOfProcess](./plugins-outofprocess#下发给插件的配置节与绑定) 与[资源绑定](/configuration/bindings#下发给插件的绑定)。不合时这一次配置失败（`PLUGINS_UNEXPECTED_001`，`phase` 为 `configure`），宿主记一条 Error。

配置失败的插件是 `Failed`，按 1 秒起翻倍、上限 60 秒的退避在后台重建实例，计入 `RestartLimit`：启动 `onStartup` 的插件、运行期加载的插件启动阶段失败（组装 `Configure` 请求、`xihan_configure`、`xihan_start`），以及崩溃之后重建时的配置失败都如此；运行期 `LoadAsync` 的这类失败照样返回给调用方。退避期间的调用与投递是 `PLUGINS_UNAVAILABLE_001`，不绕过退避提前重建，改正配置之后在下一次退避结束时恢复（ADR-0260、ADR-0325、ADR-0337）。发现阶段（实例化与握手）失败的不重试，懒激活插件首次调用时的失败由下一次调用再试。

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `WasmPluginsFeature` | 特性入口，能力常量 `Capability`（`plugins.wasm`） |
| `WasmPluginHost` | 宿主：实现 `IPluginHost`、`IHealthContributor`、`IAsyncDisposable`；`FindStatus(manifestId)` 查找诊断快照（未加载时无值）；构造的可选参数 `serviceBindingRoot` 是下发给插件的绑定的 Service Binding 根目录（经特性装配时取 `FeatureContext.ServiceBindingRoot`，不传取环境变量）；常量 `HealthPrefix`（`plugins.`） |
| `WasmPluginStatus` | 诊断快照：`Status`、`AbiVersion`、`ProtocolVersion`、`Restarts`（崩溃或启动阶段失败后自动重建实例的累计次数，ADR-0337）、`Lazy` |
| `WasmPluginOptions` | 选项与 `FromConfiguration`、`GrantsFor`、`MountsFor`、`ResolveWorkDirectory` |
| `AddWasmPluginSubscription` | `IServiceCollection` 扩展：在配置阶段为运行期才加载的插件预先订阅（主题，方式） |

查看插件状态：

```csharp
using XiHan.Framework.Plugins.Wasm;

static string Describe(WasmPluginHost host, string manifestId)
    => host.FindStatus(manifestId).TryGetValue(out var status)
        ? $"{status.Status.State} abi={status.AbiVersion} restarts={status.Restarts}"
        : "not loaded";
```

### 回调与发布

导入 `xihan.invoke` / `xihan.publish` 以插件身份经宿主完整管道执行，所需权限（`capability:kernel.pipeline` / `capability:messaging.queue`）须在清单声明且已授予（授予多于声明的部分不生效），未声明或未授予不陷阱，返回 `PLUGINS_DENIED_002` 的失败状态。

- 只能带当前调用的租户（ADR-0195）；`xihan.publish` 按请求元数据建回调上下文、在其中发布，信封缺的租户、主体与关联 ID 由发布器补齐，元数据的租户越界即整批不发布（ADR-0237）。
- 受当前调用的截止时间与取消约束：`xihan.invoke` 新调用的截止时间取请求元数据与当前调用中较早者，`xihan.publish` 随当前调用取消，到期返回 `KERNEL_TIMEOUT_001`；嵌套深度上限 8。
- 回调期间管道再次进入同一插件（它自己的中间件、操作或订阅）时，在同一线程上、导入函数返回前同步再入，受外层调用的截止时间约束。
- 信封 `time` 是空串或带秒与偏移的 RFC 3339 时刻（如 `2026-11-25T03:25:00Z`），读成 UTC；不合文法的那一项以 `MESSAGING_VALIDATION_002` + `messaging.envelope.invalid_time` 不发布，其余各项照常。`dataSchema` 两个方向都原样传递，空串或省略表示没有（ADR-0305）。
- 宿主交回的错误带的细节严格写出：字符串有孤立的代理项或写出的文本没过 JSON 文本的共同检查时，这个错误不带细节、其余照写（ADR-0320）；文案里的孤立代理项各换成一个 U+FFFD 写出，中间件 `after` 阶段收到的 `outcome` 同样（ADR-0339）。

每次调用插件的操作、向插件投递事件各记一条 `xihan.plugin.invoke` Span（ADR-0269）：种类 Client，是内核 `xihan.invoke` 的子 Span，带 `xihan.plugin.id`，操作调用另带 `xihan.operation`，失败时状态为 Error；没有监听器时不开 Span。

### 中间件

- 中间件只看得到元数据、操作 ID 与结果，看不到载荷；before 的 `CONTINUE` 可改写已登记的 Baggage（`xihan.principal` 与 `xihan.tenant` 除外），after 只观察；before 短路却没给失败结果按 `KERNEL_VALIDATION_001` 处理。
- 中间件以 `<清单 ID>:<middleware>` 为名登记在所在阶段末尾，清单的 `before` / `after` 按 RFC-0004 参与排序：先按本插件的中间件名解析，否则作为管道里的中间件名（另一个插件的 `<清单 ID>:<middleware>` 或只登记一次的宿主中间件类型全名）；目标未登记、有歧义或跨阶段为 `KERNEL_PIPELINE_003`，成环为 `KERNEL_PIPELINE_001`。
- 运行期加载时中间件经 `PipelineBuilder.UseOwned` 成组登记并立即核对次序约束，卸载时经 `PipelineBuilder.RemoveOwnedBy` 按清单 ID 撤出管道。

### 事件订阅

与进程外插件相同：握手的 `Subscription.mode` 为空或 `competing` 是竞争消费，`broadcast` 是广播（每个宿主实例都交给自己的插件实例）；宿主只把投递交给以同一方式订阅了主题的插件，`mode` 不合法或同一（主题，类型）以两种方式各声明一次是 `PLUGINS_VALIDATION_004`。运行期才加载的插件同样只收到宿主已经订阅了的（主题，方式），应用在配置阶段以 `services.AddWasmPluginSubscription(topic[, mode])` 预先订阅，没订阅的登记时记警告；状态带上握手声明的订阅（ADR-0363）。

### 失败与重建

| 情形 | 结果 |
| --- | --- |
| 模块不是 reactor、`xihan_abi_version` 不是 1、缺必需导出、签名不符、导入了宿主不提供的函数 | 加载失败 `PLUGINS_VALIDATION_005` |
| 声明了流式操作 | 握手失败 `PLUGINS_VALIDATION_004` |
| 未声明的操作 | 插件返回 `KERNEL_NOTFOUND_001` 的失败状态 |
| 陷阱、导出返回 `0` | 插件 `Failed`（`PLUGINS_UNEXPECTED_002`，细节 `trap` 只写陷阱种类或异常类型，陷阱原文进日志），按 1 秒起翻倍、上限 60 秒退避重建实例 |
| 调用执行中超过截止时间 | 调用方得到 `KERNEL_TIMEOUT_001`，实例按崩溃重建 |
| 排队时就到了截止时间 | 不进插件，调用方得到 `KERNEL_TIMEOUT_001`，实例不重建（ADR-0401） |
| 启动阶段失败（组装 `Configure` 请求、`xihan_configure`、`xihan_start`） | 插件 `Failed`，按退避重建实例、计入 `RestartLimit`，运行期加载的失败照样返回给调用方；退避期间的调用与投递是 `PLUGINS_UNAVAILABLE_001`（ADR-0337） |
| 重建次数在 `RestartWindowSeconds` 内达到 `RestartLimit` | 停在 `Failed`，后台不再重试；之后的调用与投递是 `PLUGINS_UNAVAILABLE_001`、不再重建实例，直到卸载再加载 |
| 导出的响应不是合法的 JSON 消息（严格的 UTF-8，非法字节序列也算），或整条没过 JSON 文本的共同检查（孤立代理项的转义、任何一层的重复成员、超过 64 层，未知字段里的也算，ADR-0345） | 调用以 `PLUGINS_UNEXPECTED_001` 失败（`reason` 为 `the response is not a valid JSON message`），实例按崩溃重建；中间件钩子的响应同此，失败即关闭 |
| 成功应答的 `payload` 不为空却过不了 JSON 文本的共同检查 | 调用以 `PLUGINS_UNEXPECTED_001` 失败（`reason` 为 `the response payload is not valid JSON text at '<路径>'`），载荷不交给调用方；实例不重建、仍是 `Ready`（ADR-0315）。`payload` 为空表示没有响应体，不做这道检查（ADR-0318） |
| 导入 `invoke`、`publish` 的请求不是合法的 JSON 消息 | 以 `PLUGINS_VALIDATION_005`（`plugins.module.invalid`）应答，回调不陷阱，实例不变 |
| 上下文的已登记 Baggage（只有幂等键可能）有孤立的代理项 | 这次调用、投递或中间件钩子不交给插件，以 `PLUGINS_UNEXPECTED_001` 结束（`phase` 为操作 ID、`event` 或中间件名），不取实例，中间件随之关闭调用（ADR-0334） |
| 回调嵌套超过 8 层、客体内存分配失败 | `PLUGINS_UNAVAILABLE_002` |
| 中间件钩子陷阱、返回 `0` 或超时 | 失败即关闭，码与操作调用相同：陷阱与返回 `0` 是 `PLUGINS_UNEXPECTED_002`（`plugins.module.trapped`），超时是 `KERNEL_TIMEOUT_001`；插件按崩溃重建（ADR-0355），排队时就超时的不重建 |
| 清单声明的权限码与已登记的重复、声明的操作与已有操作重名、`permission` 无从解析或 `policy` 不存在 | 配置阶段发现的启动失败（`KERNEL_SECURITY_001` / `KERNEL_OPERATION_001` / `KERNEL_VALIDATION_005`；`policy` 不存在在授权能力启动时报 `SECURITY_VALIDATION_004`）；运行期 `LoadAsync` 返回失败，一个权限码与代理操作都不留下 |
| 清单 `contributes.permissions` 不合权限码文法或有重复 | 清单读不出，按发现时被拒（`PLUGINS_VALIDATION_001`） |
| 发现时清单不合法、权限未授予或映射、模块文件不存在 | 不实例化，插件以 `Failed` 登记（可 `FindStatus`、健康条目 `plugins.<清单 ID>`，清单读不出来时为 `plugins.<目录名>`），宿主启动时记错误日志，不重试 |
| Windows 进程强制用户态影子栈 | 创建 `WasmPluginHost` 时抛出 `FrameworkException`（`PLUGINS_UNAVAILABLE_003`） |

每个插件是健康条目 `plugins.<清单 ID>`，`Failed` / `Degraded` 让应用进入 `Degraded`。

### 运行期加载与卸载

| 操作 | 结果 |
| --- | --- |
| `LoadAsync` 含 `contributes.pipeline` 的插件 | 中间件与消息目录、代理操作、声明的权限码一次登记、全进或全不进（ADR-0088、ADR-0252）；次序约束在加载时核对，目标未登记、有歧义、跨阶段（`KERNEL_PIPELINE_003`）或成环（`KERNEL_PIPELINE_001`）时返回该错误，插件不登记、管道不变 |
| `UnloadAsync` | 先按归属撤回插件贡献的中间件、代理操作、声明的权限码与消息目录，再停止实例、等在途调用离开后释放（ADR-0085、ADR-0088、ADR-0252）：之后开始的调用不经过它的中间件、调用它的操作返回 `KERNEL_NOTFOUND_001`；在途调用照常完成或以 `PLUGINS_UNAVAILABLE_001` 结束；同一插件可以直接再加载，中间件按同样的排序规则就位，不用重启宿主 |
| 卸载的插件的中间件被别的中间件以次序约束引用 | 卸载被拒（`KERNEL_PIPELINE_003`），什么都不撤，插件照常服务；先撤回引用方 |

本包不支持组件模型 / WIT、流式操作、多实例并发与 `net.outbound`。

## 进阶与大型项目

- **资源配额**：沙箱上限是整个宿主的设置，对所有 Wasm 插件生效。按最重的插件定 `MemoryLimitBytes`，`CallTimeoutSeconds` 只是没有截止时间的调用的兜底，业务调用的截止时间由调用方给出；`EpochIntervalMilliseconds` 越小截止越准、开销越大，一般不用改。
- **中间件的代价**：每个 Wasm 中间件在它所在阶段对每次调用都执行两次（before、after），并与这个插件的操作共用一个串行实例。只把轻量的元数据判断放进中间件；`MiddlewareTimeoutMilliseconds` 把排队时间也算在内，按「并发调用数 × 单次耗时」留足余量。
- **最小权限**：`Mounts` 只映射专用目录，能只读就让清单写 `fs.read:`；`config:` 只授予插件专用的配置节。不可信插件的 `capability:` 授予要逐项审批。
- **版本治理**：模块与清单一起发布、一起换；换版本走 `UnloadAsync` 再 `LoadAsync`，有别的中间件以次序约束引用它时先撤回引用方。
- **观测**：`FindStatus` 的 `Restarts` 持续增长说明插件反复陷阱或超时，陷阱原文在日志里（来源 `plugins.<清单 ID>`）。

## 扩展与二次开发

- **写插件**：任何能产出 WASI preview 1 reactor 模块的语言都可以，按 [Wasm 插件](/plugins/wasm#abi-v1-核心模块、线性内存与-json) 的导出与导入表实现；规范与多语言实现的关系见[语言中立规范与多语言 SDK](/concepts/language-neutral)。
- **一致性**：测试项目继承 `Plugins.Conformance` 的 `WasmPluginConformance`，见 [Conformance](./conformance#plugins)。

## 常见问题

### 加载报 `PLUGINS_DENIED_001`

清单声明的 `capability:` 权限、要读的配置节（`config:`）与绑定（`binding:`）都要在 `Grants:<清单 ID>` 里授予；`fs.read:` / `fs.write:` 要在 `Mounts:<清单 ID>` 里映射；`net.outbound:` 永远不授予，声明了就加载不了。

### 插件反复因内存陷阱而重建

线性内存的增长受 `MemoryLimitBytes` 约束，超过时 `memory.grow` 失败或陷阱，实例按崩溃重建；表的增长另受 `MaxTableElements` 约束。语言运行时一次可能申请较大的块，按模块的实际峰值调高上限，或在模块里控制分配。

### 健康详情里插件一直是 `Failed`，`Restarts` 停着不动

窗口内的重建次数用完了：后台不再重试，调用得到 `PLUGINS_UNAVAILABLE_001`，也不再重建实例。看日志里最后一次失败的原因，改正后 `UnloadAsync` 再 `LoadAsync`，重新加载的插件从零开始计重建次数。

## 延伸阅读

- 相关章节：[Wasm 插件](/plugins/wasm)、[隔离级别与清单](/plugins/overview)、[执行管道](/startup/pipeline)
- 包参考：[Plugins.Protocol](./plugins-protocol)、[Plugins.OutOfProcess](./plugins-outofprocess)、[Conformance](./conformance#plugins)
- 规范：RFC-0018《Wasm 插件 ABI》
- 官方文档：[Wasmtime](https://docs.wasmtime.dev/)、[WASI](https://wasi.dev/)
