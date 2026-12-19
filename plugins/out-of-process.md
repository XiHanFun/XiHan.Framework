来源：https://framework.docs.xihanfun.com/plugins/out-of-process

# 进程外插件

进程外插件是宿主启动的子进程，经本机 gRPC 按协议 `xihan.plugin.v1` 与宿主通信。这一页讲协议的组成、握手与生命周期、插件声明的操作如何成为宿主的代理操作并经完整管道执行、事件投递、回调与失败降级，然后用 Go SDK 写一个能跑的插件，最后讲远程 Provider。读完你能写一个任意语言的插件并接进 .NET 宿主。前置知识是[隔离级别与清单](/plugins/overview)。

## 概念

进程内扩展与宿主同生共死：一个未处理异常让整个应用退出，依赖冲突在加载时才暴露，而且只能用 .NET 写。把插件放进独立进程后，崩溃只影响插件本身，宿主按退避重启它；插件带自己的依赖；只要有 protobuf、gRPC 与 JSON 的语言都能实现。框架把这套约定写成规范 RFC-0017，.NET 宿主 `Plugins.OutOfProcess` 与各语言 SDK 是它的实现，一致性套件保证不同语言的插件行为一致。

代价也要清楚：每次调用是一次跨进程 RPC；宿主不做操作系统级沙箱，插件能做的事等同于运行它的系统账户。要运行不可信代码，或在管道阶段插入中间件，用 [Wasm 插件](/plugins/wasm)。

### 协议 xihan.plugin.v1

协议定义在规范仓库的 `plugin/plugin.proto`，分两个服务：

| 服务 | 方法 | 用途 |
| --- | --- | --- |
| `Plugin`（宿主调插件） | `Handshake` | 协商协议版本、核对原语层大版本与清单，交换操作声明（契约与 JSON Schema）、订阅与消息目录 |
| | `Configure` / `Start` / `Stop` | 生命周期；`Configure` 下发清单声明的配置节与绑定（名字、类型、主值与属性） |
| | `Health` / `WatchHealth` | 健康轮询与推送 |
| | `Invoke` / `InvokeStream` | 调用插件声明的操作；.NET 宿主不发布流式操作 |
| | `HandleEvent` | 投递插件订阅的消息 |
| `Host`（插件调宿主） | `Invoke` / `Publish` | 回调：以插件身份调用宿主操作、发布消息 |

业务载荷是 JSON，上下文按 RFC-0003 平铺为元数据（`traceparent`、截止时间、只含已登记 `xihan.*` 键的 Baggage）。.NET 侧的协议常量（环境变量名、元数据键、`PLUGINS_*` 错误码）在 [Plugins.Protocol](/packages/plugins-protocol) 包里，应用通常不直接引用。

一个插件从启动到服务的完整往来：

> 图：进程外插件从启动到服务：宿主带会话令牌起进程，读 stdout 的握手行后连上去握手、配置、启动；之后调用、投递与回调都带同一个令牌

## 快速开始

用 [framework-sdk-go](https://github.com/XiHanFun/framework-sdk-go) 写一个回声插件。SDK 的 `plugin.Serve` 包掉协议的全部机械部分：读环境变量、监听、写握手行、实现服务端、生命周期与健康推送、事件投递、宿主回调客户端和 stderr 结构化日志。其他语言的写法见[多语言 SDK](#扩展与二次开发)。

### 写清单

`xihan.manifest.json` 不写 `contributes.pipeline`：只有 Wasm 插件能贡献中间件，SDK 读到非空即报错不启动，宿主也以 `PLUGINS_VALIDATION_001` 拒绝。

```json
{
  "$schema": "https://spec.xihanfun.com/manifest/v1.json",
  "id": "xihan.contoso.echo",
  "package": "contoso/echo",
  "version": "1.0.0",
  "primitives": "1",
  "stability": "experimental",
  "kind": "plugin",
  "isolation": "out-of-process",
  "requires": [ { "id": "kernel.plugins", "version": "1" } ],
  "contributes": { "operations": [ "echoes.create" ] },
  "activation": [ "onStartup" ],
  "entry": "echo"
}
```

### 写入口

用 `operation.Add` 登记操作，用 `plugin.LoadCatalog` 加载消息目录（目录 `Localization/` 下一种区域一个 JSON 文件，至少要有 `en-US.json`），交给 `plugin.Serve`：

```go
package main

import (
	"context"
	"embed"
	"log"

	"github.com/xihanfun/framework-sdk-go/invocation"
	"github.com/xihanfun/framework-sdk-go/operation"
	"github.com/xihanfun/framework-sdk-go/plugin"
	"github.com/xihanfun/framework-sdk-go/primitives"
)

// 握手时原样发送，所以构建产物目录里的 xihan.manifest.json 必须是同一份
//
//go:embed xihan.manifest.json
var manifest []byte

//go:embed Localization
var localization embed.FS

type CreateRequest struct {
	Text string `json:"text"`
}

type CreateResponse struct {
	Text   string `json:"text"`
	Tenant string `json:"tenant,omitempty"`
}

// 回声文本并附上下文里的租户；租户、主体、关联 ID 都来自宿主传来的 Baggage
func create(ctx *invocation.Context, request CreateRequest) primitives.Result[CreateResponse] {
	return primitives.Ok(CreateResponse{Text: request.Text, Tenant: ctx.Tenant()})
}

func main() {
	catalog, err := plugin.LoadCatalog("echo", localization, "Localization")
	if err != nil {
		log.Fatal(err)
	}

	registry := operation.NewRegistry()
	contract := operation.Contract{ID: "echoes.create", Stability: primitives.Experimental, Expose: []string{operation.ExposeHTTP}}
	if err := operation.Add(registry, contract, operation.HandlerFunc[CreateRequest, CreateResponse](create), nil, ""); err != nil {
		log.Fatal(err)
	}

	// 日志只能走 stderr：stdout 留给握手行
	if err := plugin.Serve(context.Background(), plugin.Options{Manifest: manifest, Operations: registry, Catalogs: []plugin.Catalog{catalog}}); err != nil {
		log.Fatal(err)
	}
}
```

### 构建并验证

构建、把清单放进产物目录，再用规范仓库的黑盒运行器验证协议一致性（[一致性套件与门禁](/testing/conformance)），`<规范标签>` 换成[规范的标签](https://github.com/XiHanFun/framework-spec/tags)：

```bash
go build -o bin/echo .
cp xihan.manifest.json bin/
go install github.com/xihanfun/framework-spec/conformance/cmd/xihan-conformance@<规范标签>
xihan-conformance plugin --dir bin --sample 'echoes.create={"text":"hi"}'
```

### 接进宿主

宿主装配 `OutOfProcessPluginsFeature`（写法见[隔离级别与清单](/plugins/overview#快速开始)），在 `XiHan:Plugins:OutOfProcess:Directories` 里指向 `bin`。启动后 `POST /echoes` 带 `{"text":"hi"}` 得到带租户的回声，健康详情端点 `/health/details` 里出现 `plugins.xihan.contoso.echo`。

更完整的写法见 SDK 的 `examples/echo`（仓库里的 `samples/EchoGoPlugin` 就是它在 .NET 宿主里的端到端运行）：订阅、生命周期回调与健康项经 `plugin.Options` 的 `Subscriptions`、`Hooks`、`Catalogs` 接入；`Hooks.Configure` 里用 `configuration.Decode(&settings)` 读清单声明的配置节；操作里用 `plugin.HostOf(ctx)` 取回调客户端；业务失败返回 `primitives.Fail`，文案只带消息键。

## 详细用法

### 握手与生命周期

宿主只继承必要的环境变量（`PATH`、用户与临时目录、区域与时区、Windows 的系统目录变量、`DOTNET_*`，以及 Go 运行时的 `GOMAXPROCS`、`GOGC`、`GOMEMLIMIT`、`GODEBUG`、`GOTRACEBACK`；不按 `GO` 前缀继承，`GOOGLE_*` 凭据不交给插件，ADR-0208），再追加下表的变量启动进程，工作目录是插件目录：

| 环境变量 | 含义 |
| --- | --- |
| `XIHAN_PLUGIN_PROTOCOL_VERSIONS` | 宿主支持的协议版本，逗号分隔、升序，当前为 `1` |
| `XIHAN_PLUGIN_PRIMITIVES` | 宿主的原语层大版本 |
| `XIHAN_PLUGIN_SESSION` | 本次启动的会话令牌：宿主调用插件时、插件回调宿主时都放在元数据 `xihan-plugin-session` |
| `XIHAN_PLUGIN_HOST_ADDRESS` | 宿主回调端点，一个或多个、按宿主的偏好排序、以 `;` 分隔：`<network> <address>[;<network> <address>]…`。.NET 宿主在 Windows 上给命名管道加回环 TCP，其他系统给 Unix 域套接字加回环 TCP（临时目录的路径含空白或 `;` 时只有回环 TCP）；插件取第一个自己的 gRPC 库能连的 |
| `XIHAN_PLUGIN_INSTANCE` | 实例 ID |
| `XIHAN_PLUGIN_LOCALE` | 宿主默认区域 |

插件启动 gRPC 服务端后向 stdout 写一行握手行 `xihan-plugin/1 <network> <address>`，宿主连上后调用 `Handshake`：取双方都支持的最高协议版本（没有交集时插件以 gRPC `FailedPrecondition` 拒绝），核对原语层大版本，比对清单，交换声明。stdin 在插件停止前保持打开，插件必须在 stdin 关闭时自行退出；stderr 是插件日志，宿主逐行转成来源 `plugins.<清单 ID>` 的日志，以 `{` 开头的 JSON 行按结构化日志处理。stdout 与 stderr 的一行最多 16384 个字符，超过的部分被丢弃。

::: details 握手行的文法与回调端点的细则
- `network` 为 `unix`、`tcp` 或 `npipe`；地址是一个或多个非空白字符，空白与 .NET 正则的 `\s` 相同，路径里的中文用户名可以出现。
- `tcp` 只能是写法固定的回环地址：`127.0.0.0/8` 的点分十进制且不带前导零，或 `[::1]`，端口 1–65535、不带前导零，`127.1`、`0177.0.0.1` 都不合法。
- `HandshakeRequest.host_endpoint` 是端点列表的第一项，只供诊断，插件选回调端点以环境变量为准。
- 环境变量缺失、不合法或没有一项能连时插件照常服务，启动时在 stderr 记一条警告，每次回调都以 `PLUGINS_UNAVAILABLE_001` + `plugins.host.unavailable`（`reason` 为 `no supported callback endpoint`）失败、不发请求。
:::

生命周期状态与原语层的 `LifecycleState` 一致：

| 状态 | 进入时机 |
| --- | --- |
| `Declared` | 宿主读到清单 |
| `Resolved` | 握手成功，声明与清单一致 |
| `Configured` | `Configure` 成功 |
| `Ready` | `Start` 成功；之后按健康推送或轮询更新 |
| `Degraded` | 插件自报 `Degraded`，或任一健康项为 Degraded / Unhealthy |
| `Draining` | 宿主已发 `Stop`，等待插件完成在途调用 |
| `Stopped` | 正常停止 |
| `Failed` | 握手、配置、启动失败，进程异常退出，健康自报 `Failed`，停止超时被终止 |

时限与重启的缺省值：

| 环节 | 缺省 | 配置键（`XiHan:Plugins:OutOfProcess`） |
| --- | --- | --- |
| 握手（读到握手行并完成 `Handshake`） | 10 秒，超时 `PLUGINS_TIMEOUT_001` | `HandshakeTimeoutSeconds` |
| `Configure` 与 `Start` 各自 | 30 秒 | `StartTimeoutSeconds` |
| 健康 | 先订阅 `WatchHealth` 推送，断开后每 10 秒一次 `Health`；连续 3 次失败视为失效 | `HealthIntervalSeconds`、`HealthFailures` |
| 崩溃后重启 | 1 秒起翻倍、上限 60 秒的退避 | — |
| 重启上限 | 10 分钟窗口内 5 次；用完后插件停在 `Failed`，后台不再重试，调用也不再拉起进程，直到卸载再加载 | `RestartLimit`、`RestartWindowSeconds` |
| 停止宽限 | 取 `XiHan:Kernel:StopTimeoutSeconds`（缺省 30 秒） | `StopGraceSeconds` |

停止时宿主发 `Stop`（带宽限秒数与原因 `shutdown` / `unload` / `restart`），在宽限内等进程退出；超时先发终止信号（关闭 stdin，Unix 上同时发 SIGTERM），5 秒内仍未退出才终止整个进程树，两种结局都记为 `Failed`（`PLUGINS_TIMEOUT_001`）。宿主停止时按与登记相反的顺序停止插件；应用启动失败时，已经启动的插件同样先停掉，再报告失败。重启后是新进程、新会话令牌、重新握手，声明必须与首次一致，否则 `PLUGINS_VALIDATION_004`。插件失败只让应用进入 `Degraded`，宿主不退出。

### 插件一侧的规则

不管用哪个 SDK 还是直接手写 gRPC 服务端（`samples/EchoPlugin`），插件对宿主调用的处理都按规范的同一套规则（`plugin/lifecycle.md` §7、`plugin/invocation.md` §1、§4，ADR-0237），黑盒套件逐条核对。用 SDK 时这些都由运行时做好，手写服务端时逐条照做：

- **调用次序**：`Handshake` 只在 `Declared`、`Configure` 只在 `Resolved`、`Start` 只在 `Configured` 时接受，`Stop` 在 `Declared`、`Draining`、`Stopped` 之外都接受；其余组合（重复握手、没握手就配置、配置两次、没配置就启动、启动两次、没握手就停止、停止中再停止）以 gRPC `FailedPrecondition` 拒绝、什么都不做。会话令牌先于次序核对，元数据里必须恰好一个 `xihan-plugin-session` 值，按常数时间比较。
- **配置**：`configuration` 为空等同 `{}`；不是 JSON 对象（或通不过共同的 JSON 读取检查）时插件进入 `Failed`，`ConfigureResponse.status` 是 `PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`phase` 为 `configure`）。`bindings` 里每个绑定带 `name`、`type`、主值 `value` 与属性表 `properties`：属性名区分大小写、原样交给作者，没有属性时是空表，只给了属性的绑定 `value` 为空，`type` 总是清单声明的类型；清单标为必需的绑定一定在请求里，没有它宿主不会发 `Configure`。SDK 不把主值与属性值写进日志、错误与诊断输出。gRPC 服务端的接收上限不得小于 4194304 字节（各 gRPC 库的缺省值），宿主保证 `ConfigureRequest` 不超过 2097152 字节。
- **就绪与健康**：启动回调成功后立即求一次健康，按结果进入 `Ready`、`Degraded` 或 `Failed` 再应答 `Start`（健康回调报其他状态的按 `Ready`，抛出的按 `Degraded`）；只有 `Ready` 与 `Degraded` 可服务。`Start` 之前的 `Health` 报本地状态（`Declared`、`Resolved`、`Configured`），没有健康项。可服务期间每次 `Health` 都求一次健康回调，报 `Ready`、`Degraded`、`Failed` 的照办、报其他状态的不改变状态；回调抛出时这一次是 `Degraded`（`error` 为 `plugins.process.failed`，`phase` 为 `health`，没有健康项），状态也迁到 `Degraded`。健康项名不在清单 `contributes.health` 里的丢掉；静态声明的健康项名在启动前就核对。
- **调用与投递**：`Invoke` 先看操作是否声明（否则 gRPC `Unimplemented`），再看是否可服务（否则 `PLUGINS_UNAVAILABLE_001` + `plugins.process.unavailable`）。`HandleEvent` 没有信封、`mode` 不是空、`competing`、`broadcast`，或信封的 `time` 不是空串却读不出（SDK 按 RFC-0003 规则 8 读成该语言的时间类型）时为 gRPC `InvalidArgument`；找不到（主题，方式，类型）的订阅为 `KERNEL_NOTFOUND_001` + `plugins.event.unsubscribed`；匹配多个订阅时按声明顺序依次交给处理器，第一个失败即为结果。`InvokeStream` 在流式契约之前一律不实现：第一帧不是 `start` 为 `InvalidArgument`，是 `start` 为 `Unimplemented`。
- **错误的写出**：带消息键的错误 `text` 留空，由宿主按目录翻译成调用方的语言；运行时自己的消息键（`plugins.process.*`、`plugins.event.unsubscribed`、`plugins.host.unavailable`、`plugins.callback.*`）由宿主的目录提供，SDK 不随握手发送。
- **停止与收尾**：启动回调没成功过时 `Stop` 不调停止回调、应答后以退出码 0 退出；启动过的进入 `Draining`、等在途调用最长到宽限期（`0` 按 5 秒）再调停止回调。stdin 读到结尾与 SIGTERM 都是收尾请求：立即取消在途调用，最多 3 秒后以退出码 0 退出。

::: details 写出应答与错误文案的编码规则
- **写出应答**：应答写不出时 `Status.error` 为 `KERNEL_UNEXPECTED_001` + `kernel.invocation.unhandled_exception`（没有参数、不带 `inner`），`payload` 为空，在插件一侧本地失败（`plugin/invocation.md` §1，RFC-0011 规则 10）。类型化的响应由 SDK 的调用器写成 JSON：字符串（成员名与值，含字典的键）有孤立的代理项，或在以字节存放字符串的语言（Go、PHP）里不是合法的 UTF-8，即写不出，与浮点成员是 NaN 相同；不写成 U+FFFD，也不写成 `\ud800` 这样的转义交给宿主（ADR-0318）。写出的整段文本还要过 JSON 文本的共同检查：嵌套超过 64 层（原样嵌进去的 JSON 文本也算，层数从响应的根算起）或任何一层有重复的成员名，同样在插件一侧写不出，不交给宿主去拒绝；写完之后核对或边写边核对由各 SDK 自定。Python 的 `str` 里任何代理项码点（U+D800–U+DFFF）都写不出，成对的两个也一样（ADR-0319）。处理器以字符串交回的应答载荷，写进 `InvokeResponse.payload` 之前严格编码成 UTF-8，编码不成同样写不出（ADR-0315）。以字节交回的应答原样写出，由宿主核对，见下文「代理操作经完整管道」。
- **自由文本错误的文案**：`text`（含内部错误的）里编不成合法 UTF-8 的部分按 Unicode 的「最大子部分」换成 U+FFFD 写出，`code`、`message_key`、`details` 与 `inner` 照写，不因文案让整个应答、回调或发布写不出，也不换成 `?`（`plugin/invocation.md` §3，ADR-0339）：以 UTF-16 存放字符串的语言（Java、TypeScript）每个孤立的代理项换一个；Python 的 `str` 里每个代理项码点换一个，成对的两个也各换一个；以字节存放字符串的语言（Go、PHP）从不能解码的位置起，能成为合法 UTF-8 序列开头的最长前缀换一个、不能的一个字节换一个（与 PHP 设了 `mb_substitute_character(0xFFFD)` 的 `mb_scrub` 相同，Go 的 `strings.ToValidUTF8` 与 `for range` 都不是）；Rust 的 `String` 总是合法的 UTF-8，不用替换。这条替换有共同向量 `plugin/error-text-writing.json`（`plugin` 档）：UTF-16 码元、码点、字节三组输入与替换之后的期望值，各语言回放与自己存放字符串的方式相同的那一组（ADR-0346）。
- **回调客户端**：发出之前依次核对：有没有可用的回调端点（没有为 `plugins.host.unavailable`）、权限（清单声明且已授予，否则 `plugins.callback.denied`）、上下文的租户（否则 `plugins.callback.tenant_denied`）；回调上下文的截止时间已过或已被取消时也不发请求，结果分别按 `DeadlineExceeded` 与「调用方已取消的 `Cancelled`」映射。接着核对写进 `metadata.baggage` 的值（上下文里已登记的键，实际只有幂等键可能出问题），有孤立的代理项即不发请求（以字节存放字符串的语言里是不合法的 UTF-8，Python 的 `str` 里任何代理项码点都算，Rust 不用核对），结果是 `PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`phase` 为操作 ID，`Host.Publish` 为 `publish`；`reason` 为 `baggage '<键>' has a lone surrogate and cannot be encoded as UTF-8`），`Host.Publish` 的每一项都是这个错误（§5，ADR-0347）。`Host.Invoke` 的载荷以字符串给出时最后还要严格编码成 UTF-8，有孤立的代理项即不发请求，结果是 `KERNEL_VALIDATION_001` + `kernel.operation.invalid_payload`（`id` 为操作 ID，`reason` 为 `$`），与宿主读到不是 JSON 的载荷相同（ADR-0312）。以字节给出的载荷原样发出，由宿主核对；六个 SDK 里收字符串载荷的是 TypeScript 的 `Host.invoke` 与 Java 的 `OperationRequest.of(String, String)`。`Host.Publish` 的信封 `data` 以字符串给出时同样严格编码：编码不成的那一项不发出，结果是 `MESSAGING_VALIDATION_002` + `messaging.envelope.invalid`（`reason` 为 `the data has a lone surrogate and cannot be encoded as UTF-8`）；这一步排在整批的核对之后，其余各项照常组成一次请求发出、结果放回各自的位置，每一项都编码不成时不发请求（ADR-0315）。gRPC 库按截止时间在本端中止调用时报的状态（如 tonic 的 `Cancelled: Timeout expired`）按 `DeadlineExceeded`，映射之外不按时钟或令牌改写结果。
:::

### 代理操作经完整管道

握手声明的每个操作在宿主的 `OperationRegistry` 里登记为代理操作，归属是插件清单 ID，契约（`stability`、`expose`、权限码或策略）与 Schema 取自声明。代理操作和本地[操作契约](/web/operations)没有区别：协议适配器按 `expose` 发布，调用经宿主完整[管道](/startup/pipeline)，Authorize 阶段按契约判定，Handle 阶段把 JSON 载荷与上下文发给插件。

上下文平铺为元数据：`traceparent` / `tracestate`、截止时间（同时设为 gRPC 调用的截止时间）、只含已登记 `xihan.*` 键的 Baggage；`Items` 与服务不传播。Baggage 里的 `xihan.tenant` 是这次调用的租户，`xihan.principal` 是这次调用的主体：认证过时取主体 ID，否则原样传递调用携带的值，插件据此知道调用方是谁；它只是 ID、不是凭据，插件回调宿主时仍以自己的身份执行（ADR-0362）。

宿主为每次调用插件的操作与每次事件投递记一条 Span `xihan.plugin.invoke`（种类 Client，是这次调用的 `xihan.invoke` 的子 Span，标签 `xihan.plugin.id`，操作调用另带 `xihan.operation`），写给插件的 `traceparent` 以它为父级，插件一侧的 Span 与回调都挂在它下面，见[日志与可观测性](/common/observability#内核发出什么)。插件返回的业务失败原样成为调用结果，宿主用握手时拿到的消息目录翻译消息键（[全球化和本地化](/common/localization)）。

传输层失败按下表映射：

| 插件侧 | 宿主错误码 |
| --- | --- |
| 插件未就绪、正在停止、进程已退出或不可达；进行中的调用被插件停机切断 | `PLUGINS_UNAVAILABLE_001` |
| 截止时间到（宿主的 `DeadlineMiddleware` 按截止令牌一律改报超时，见[弹性与限流](/common/resilience)） | `KERNEL_TIMEOUT_001` |
| 截止时间到达之前调用方取消 | `KERNEL_CANCELLED_001` |
| 插件未实现该操作（gRPC `Unimplemented`） | `KERNEL_NOTFOUND_001` |
| 载荷或帧序不合法（gRPC `InvalidArgument`） | `KERNEL_VALIDATION_001` |
| 其他 gRPC 失败 | `PLUGINS_UNEXPECTED_001` |

::: details 宿主怎样核对插件写来的内容
- **元数据的编码**：写元数据之前宿主核对已登记的 Baggage 值（调用操作与投递事件都核对）：有孤立的代理项即这一次不交给插件，以 `PLUGINS_UNEXPECTED_001` + `plugins.process.failed` 结束（`phase` 为操作 ID 或 `event`，`reason` 为 `baggage '<键>' has a lone surrogate and cannot be encoded as UTF-8`），插件照常服务、不计入重启（`plugin/invocation.md` §2，ADR-0334）。上下文里只有幂等键可能带着这样的值，而且只能来自进程内的代码（`App.CreateContext` 的选项、`WithBaggage`）；有 Idempotency 阶段的宿主先在那里以 `CACHING_VALIDATION_001` 拒绝。
- **读入插件写来的 `Error`**（宿主读插件、插件读宿主同一规则，ADR-0237）：错误码不合文法的整个换成 `PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`phase` 一律为 `invoke`，插件给的 `inner` 丢掉）；带消息键的错误不取 `text`；`details` 为空、只有空白、是空对象、文本里有孤立的代理项（ADR-0301）、通不过共同的 JSON 读取检查、不是对象，或任何一层有读成双精度会溢出的数时当作没有细节；`ok` 为假却没有 `error`（或整个 `status` 缺失）是 `plugins.process.failed`。
- **成功应答的载荷**：不为空时宿主先过 JSON 文本的共同检查（语法、64 层、合法的 UTF-8 与 Unicode、任何一层的重复成员）再交给协议适配器（ADR-0315）。没过即这次调用失败，载荷不交给调用方：`PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`phase` 为操作 ID，`reason` 为 `the response payload is not valid JSON text at '<路径>'`，语法错误的路径是 `$`，重复成员是第一处重复的路径），Span 状态是 Error。这是插件写来的内容不合规：进程照常服务，不按崩溃处理、不计入重启次数；错误的 KIND 是 `UNEXPECTED`，操作开了熔断时计入失败。空的载荷表示没有响应体，不做这道检查，原样交回；开了幂等的调用记下没有响应体、回放出同样的空载荷（ADR-0318）。只有空白的载荷不为空，照样检查。幂等回放还原记录的应答时做同一道检查，没过即解码失败（`CACHING_CONFLICT_003`）。按 SDK 写的插件交回的都是合法的 JSON；手写的插件要保证应答是合法的 JSON 文本。
:::

### 事件投递

握手里的每个订阅让宿主按它的 `mode` 向消息代理订阅该主题：空或 `competing` 是竞争消费（订阅了主题的宿主实例里只有一个把消息交给插件），`broadcast` 是广播（每个在线的宿主实例都交给自己的插件，见[发布与订阅](/messaging/pubsub)）；`mode` 不合法或同一（主题，类型）以两种方式各声明一次是 `PLUGINS_VALIDATION_004`。

- 订阅在配置阶段建立：运行期才 `LoadAsync` 的插件，宿主只投递已经订阅了的（主题，方式），应用要在配置阶段以 `services.AddOutOfProcessPluginSubscription("orders.events")`（或带 `SubscriptionMode` 的重载）预先订阅，没订阅的登记时记警告（ADR-0363）。
- 消息到达时派发器开新作用域、经完整管道，在 Handle 阶段把信封（CloudEvents 属性平铺，`attempt` 从 1 起）发给插件；订阅写了消息类型时只投递类型相同的消息。
- 投递带这次的订阅方式 `mode`，插件按（主题，方式）找处理器再看类型：同一主题的不同类型可以各用一种方式，一条消息以两种方式各到一次时，各交给自己方式的处理器。
- 投递至少一次，插件处理器必须幂等，可用 Baggage 里的 `xihan.idempotency-key` 或信封 `id` 去重；插件返回失败或不可用时由代理按自己的重试与死信策略处理，宿主不缓冲消息。宿主要装配一个消息代理，Standard 组合已带内存默认实现。

### 回调：Host.Invoke 与 Host.Publish

插件可以反过来调用宿主：

| 回调 | RPC | 权限（须在清单声明且已授予） | 语义 |
| --- | --- | --- | --- |
| 调用操作 | `Host.Invoke` | `capability:kernel.pipeline` | 以新的调用经宿主完整管道执行操作，未登记的操作为 `KERNEL_NOTFOUND_001` |
| 发布消息 | `Host.Publish` | `capability:messaging.queue` | 以元数据建调用上下文（主体同样是插件），按主题分组批量经宿主消息发布器发布，逐项返回结果 |

- **身份**：回调以插件身份执行（主体 ID 是清单 ID、认证方案 `Plugin`），元数据里的 `xihan.principal` 被忽略，其余已登记的 Baggage 照常采用。Authorize 阶段按目标操作的契约判定，所以插件主体还要在[授权与权限](/security/authorization)里被授予相应权限码。
- **租户**：回调与发布只能带宿主交给插件的租户：宿主调用插件时元数据里的 `xihan.tenant` 是这次调用的租户（Tenant 阶段裁定过时取裁定结果），回调元数据的 `xihan.tenant` 与发布信封的 `xihantenant` 必须是宿主此刻交给该插件处理的某个调用的租户，否则为 `PLUGINS_DENIED_002`（`Host.Publish` 的元数据越界时整批不发布）；不带租户的回调是无租户调用（ADR-0195）。插件并发处理多个租户的调用时，回调可以带其中任何一个；原样转发收到的元数据即可。
- **会话令牌**：回调必须恰好带一个 `xihan-plugin-session` 元数据值，令牌缺失、不匹配或带了两个值为 gRPC `Unauthenticated`（`PLUGINS_DENIED_002`）；令牌只对本次进程有效，宿主的各个回调端点认同一套令牌；宿主按令牌的 SHA-256 找会话、再与签发的令牌做常数时间比较（ADR-0325）。反方向同样：宿主调用插件的每一次 RPC（含 `Handshake`）都带这个令牌，插件必须按常数时间比较校验，本机别的进程连上插件端点也冒充不了宿主（ADR-0202；.NET 写法见 `samples/EchoPlugin/SessionGuard.cs`，各语言 SDK 的插件运行时都已内置这项校验）。
- **权限**：未声明或未授予为 gRPC `PermissionDenied`，尾部元数据 `xihan-error-code: PLUGINS_DENIED_002`。
- **截止时间**：回调的截止时间取元数据 `deadline`（按规范的文法严格读，读不出当作没有）与 gRPC 调用自身截止时间中较早的一个；`deadline` 不为空而读不出时回调照常执行，宿主记一条带插件清单 ID 与原文长度的 Warning（不带原文，插件回调这一类 1 分钟最多一条）。

::: details 端点的访问控制与发布的逐项核对
- 两端的 Unix 域套接字都放在新建的私有目录里（`0700`，名字随机，已存在即不用），套接字文件 `0600`；宿主的命名管道只允许当前用户并拒绝远程客户端；插件的命名管道应同样如此，运行时给不了访问控制表或拒绝远程客户端的标志时（Node 的 libuv 两样都给不了，不用 unsafe 的 Rust 只能拒绝远程客户端）用系统缺省的安全描述符，其他用户只能以只读打开、发不出请求，需要只接受本机连接的改用回环 TCP；TCP 只绑定回环地址，那里的隔离只靠令牌。
- `Host.Publish` 逐项依次核对发布器（没有时 `PLUGINS_UNAVAILABLE_001`）、主题、信封的 `xihantenant` 与转换；信封缺的租户、主体、关联 ID、区域与追踪由发布器从上下文补齐，与进程内的发布一致。
- 信封的 `time` 是空串（没有时间）或带秒与偏移的 RFC 3339 时刻（`2026-11-25T03:25:00Z`、`2026-11-25T11:25:00.123+08:00`，读成 UTC），不合文法的那一项以 `MESSAGING_VALIDATION_002` + `messaging.envelope.invalid_time`（参数 `time` 是原文）不发布。
- `data_schema`（字段 11）是信封的 `dataschema`，发布与投递两个方向都原样传递，空串表示没有，只有空白的那一项以 `messaging.envelope.invalid` 不发布；宿主不认识这个字段时按 proto3 规则忽略它，丢掉 `dataschema`、其余照常。
- 宿主交回给插件的错误（回调与发布的结果）带的细节严格写出：细节里的字符串有孤立的代理项，或写出的文本没过 JSON 文本的共同检查（嵌套过深、重复成员），这个错误不带细节，错误码、消息键与 `inner` 照写（ADR-0320）。自由文本错误的文案（`text`）里的孤立代理项各换成一个 U+FFFD 照写，进程内的 `Error` 与日志里仍是原文（ADR-0339）。
:::

### 失败降级

插件故障的结果是降级而不是退出：每个插件是一个健康条目 `plugins.<清单 ID>`，`Failed` 或 `Degraded` 只把应用压成 `Degraded`，`/health/ready` 仍按宿主自己的就绪规则应答（[生命周期与健康](/startup/lifecycle)）。

| 故障 | 插件状态 | 调用方看到 |
| --- | --- | --- |
| 进程异常退出 | `Failed`（`PLUGINS_UNEXPECTED_002`），按退避重启 | 在途调用与退避期间的调用 `PLUGINS_UNAVAILABLE_001` |
| 调用超过截止时间 | 不变 | `KERNEL_TIMEOUT_001` |
| 交回的应答载荷不是合法的 JSON 文本 | 不变，不重启 | 这次调用 `PLUGINS_UNEXPECTED_001` |
| 健康探测连续失败 | 进程被终止，按崩溃处理 | 重启前 `PLUGINS_UNAVAILABLE_001` |
| 重启次数在窗口内用完 | 停在 `Failed`，后台不再重试，调用也不再拉起进程 | `PLUGINS_UNAVAILABLE_001`（`state` 为 `Failed`），直到卸载再加载 |

`OutOfProcessPluginHost.FindStatus(清单 ID)` 返回诊断快照 `Maybe<OutOfProcessPluginStatus>`（未加载时无值）：状态、进程 ID、协议版本、重启次数、是否懒激活。重启次数用完的插件改正之后不会自己起来：`UnloadAsync` 再 `LoadAsync`，重新加载的插件从零开始计重启次数。

### 配置节

配置节 `XiHan:Plugins:OutOfProcess`（`OutOfProcessPluginOptions.ConfigurationSection`）里最常用的是两项：`Directories` 列出启动时装载的插件目录（一个目录一个插件，相对路径相对当前目录），`Grants:<清单 ID>` 授予该插件的权限，清单声明的权限必须全部授予才能加载，清单要读的宿主配置节与绑定也在这里授予（`config:<配置节>`、`binding:<绑定名>`）。握手与启停时限、健康轮询、重启上限与工作目录等其余键见[包参考](/packages/plugins-outofprocess#配置)。取值不合类型与范围时，`OutOfProcessPluginOptions.FromConfiguration` 以带配置键的 `ArgumentException` 拒绝启动。

插件自己的配置节由插件清单 `contributes.config.section` 决定，宿主在 `Configure` 时把它序列化为 JSON 对象下发；清单声明并授予的资源绑定随同一个请求下发，来源与宿主自己的特性相同（Service Binding 目录与 `XiHan:Bindings`），每次配置插件时重新解析。下发之前宿主按清单核对，不合时这个插件配置失败、进入 `Failed` 并按重启策略重试，宿主照常启动；运营方改正配置之后，插件在下一次重试时自己起来。

::: details 配置失败的情形与 reason
- 配置节的键或值里有孤立的代理项：不发 `Configure`，`PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`phase` 为 `configure`，`reason` 为 `the configuration has a lone surrogate and cannot be encoded as UTF-8`，不带键与值）；这一步排在绑定的核对之前（`plugin/lifecycle.md` §2，ADR-0315）。
- 必需（`required` 缺省 `true`）的绑定没给或只给了类型、来源声明的类型与清单不同、属性名或大小不合下发的上限。
- 主值或属性值有孤立的代理项（`reason` 为 `binding '<绑定名>' has a lone surrogate and cannot be encoded as UTF-8`，不带属性名与值，ADR-0321）。
- 绑定目录多于 128 个文件（`reason` 为 `binding '<绑定名>' has more than 128 files`）。
- 整个请求按 protobuf 编码超过 2 MiB。

只挂属性文件、没有主值的绑定照常下发、主值为空；可以没有的绑定在清单写 `"required": false`。规则与 `reason` 见[资源绑定](/configuration/bindings#下发给插件的绑定)。
:::

## 远程 Provider

子系统能力也可以由进程外插件提供（规范 RFC-0019）：宿主侧的 [Caching.Remote](/packages/caching-remote) 适配器声明 `caching.distributed@1`，插件只实现规范规定的操作集 `cache-entries.*`（单条与批量的读、写、不存在才写、删），适配器把它接成 `ICacheStore`、共享缓存、分布式锁与幂等中间件，和 Redis Provider 一样参与装配。Go 写的 `samples/CacheGoPlugin` 是现成实现：

```csharp
using XiHan.Framework.Caching.Remote;
using XiHan.Framework.Plugins.OutOfProcess;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OutOfProcessPluginsFeature>()
    .UseFeature<RemoteCachingFeature>());
```

```json
{
  "XiHan": {
    "Plugins": {
      "OutOfProcess": {
        "Directories": [ "plugins/cache-go" ],
        "Grants": { "xihan.samples.cache-go": [ "config:XiHan:Cache" ] }
      }
    },
    "Caching": { "Remote": { "TimeoutMilliseconds": 5000 } }
  }
}
```

插件清单的 `contributes.config.section` 是 `XiHan:Cache`，宿主要授予 `config:XiHan:Cache` 才下发这个配置节，没授予时以 `PLUGINS_DENIED_001` 拒绝加载。适配器每次调用带超时，插件不可达映射为统一的不可用错误；「适配器 + 插件」整体通过与 Redis 相同的缓存一致性套件。用别的语言写 Provider 都走这条路，见[写一个 Provider](/extending/provider)。

## 进阶与大型项目

- **部署形态**：插件目录随宿主一起发布（镜像里的固定路径），`Directories` 用绝对路径或相对工作目录的固定路径；插件的可执行文件要与宿主的操作系统和架构一致。
- **资源**：宿主不限制插件进程的内存与 CPU。容器部署时宿主与插件进程共享容器的资源限制；需要单独约束插件时用操作系统的手段（cgroup、Job Object）或把插件做成远程 Provider 放到单独的服务里。
- **调用开销**：每次调用是一次本机 RPC 加两次 JSON 编解码。高频的小操作放在宿主进程里，插件承载粒度更大的工作；需要批量时设计批量操作（规范的 `cache-entries.*` 就有 `get-many` / `set-many` / `remove-many`）。
- **最小权限**：只授予清单声明且需要的权限；插件主体只授予它要回调的那些操作的权限码。宿主进程用权限受限的系统账户运行，插件随之受限。
- **版本**：重启后的握手声明必须与首次一致，换插件版本要 `UnloadAsync` 再 `LoadAsync`（见[隔离级别与清单](/plugins/overview#版本治理)）。
- **观测**：插件的 stderr 进宿主日志（来源 `plugins.<清单 ID>`），每次调用一条 `xihan.plugin.invoke` Span，插件一侧用 SDK 时 Span 自动挂在它下面；重启次数在 `FindStatus` 的快照与宿主日志里。

## 扩展与二次开发

- **多语言 SDK**：[Go](/sdks/go)、[TypeScript](/sdks/typescript)、[Rust](/sdks/rust)、[Java](/sdks/java)、[Python](/sdks/python)、[PHP](/sdks/php)，都实现了上面「插件一侧的规则」，并内置会话令牌校验。规范、SDK 与 .NET 宿主的关系见[语言中立规范与多语言 SDK](/concepts/language-neutral)。
- **用 .NET 写**：不引用任何 XiHan 包，只需 protobuf 与 gRPC 从 `plugin.proto` 生成桩，自己实现上面的规则，见 `samples/EchoPlugin`（含会话令牌校验 `SessionGuard.cs`）。
- **没有 SDK 的语言**：照规范仓库的 `plugin/handshake.md`、`plugin/lifecycle.md`、`plugin/invocation.md` 实现服务端，用 `xihan-conformance plugin` 逐条核对。
- **.NET 里的一致性测试**：测试项目继承 `Plugins.Conformance` 的 `PluginProtocolConformance`，指向插件目录，按需给出 `SampleRequests`、`ExcludedOperations`，见[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 插件进程起来了，宿主却报握手超时

宿主要在 `HandshakeTimeoutSeconds` 内读到 stdout 的握手行并完成 `Handshake`。stdout 与 stderr 的一行最多 16384 个字符，超过的部分被丢弃，握手行超过即握手失败（ADR-0185）。常见原因：日志写到了 stdout（只能走 stderr）、`tcp` 地址不是回环地址、握手发回的清单与目录里的文件不一致。`xihan-conformance plugin --dir <目录>` 的 `handshake` 用例能直接定位。

### 重启后握手报 `PLUGINS_VALIDATION_004`

重启后的握手声明（操作、订阅、健康项）必须与首次一致。插件目录里的文件在运行中被换成了新版本时就会这样：换版本要先 `UnloadAsync`，再 `LoadAsync`。

### 回调报 `Unauthenticated`

回调没带会话令牌，或带了两个值。令牌在环境变量 `XIHAN_PLUGIN_SESSION` 里，每次回调放进元数据 `xihan-plugin-session`；用 SDK 时由运行时处理，手写时检查 gRPC 客户端的元数据拦截器。

### 插件的操作能不能像本地操作一样出现在 OpenAPI 与 MCP 里

能。HTTP 路由、OpenAPI 文档与 MCP tool 跟随操作登记表（ADR-0251），配置阶段发现的与运行期 `LoadAsync` 的插件一样：登记之后就有路由、进文档、是 tool，卸载之后随之消失（[规范化接口文档](/web/openapi)、[MCP](/protocols/mcp)）。要给插件单独一份分组文档，应用登记一个 `IOpenApiGroupSource`，按插件的清单 ID 给出分组。gRPC 方法与 AI 工具目录只在启动时建成，运行期加载的插件不在其中。

## 延伸阅读

- 包参考：[Plugins.OutOfProcess](/packages/plugins-outofprocess)、[Plugins.Protocol](/packages/plugins-protocol)、[Caching.Remote](/packages/caching-remote)、[Conformance](/packages/conformance)
- 相关章节：[隔离级别与清单](/plugins/overview)、[操作契约](/web/operations)、[发布与订阅](/messaging/pubsub)、[授权与权限](/security/authorization)、[一致性套件与门禁](/testing/conformance)
- 规范：RFC-0017《进程外插件协议》、RFC-0019《远程 Provider》；Go SDK [framework-sdk-go](https://github.com/XiHanFun/framework-sdk-go)
- 官方文档：[gRPC](https://grpc.io/docs/)、[Protocol Buffers 的 JSON 映射](https://protobuf.dev/programming-guides/json/)
- 下一步：[Wasm 插件](/plugins/wasm)讲沙箱、ABI 与插件贡献中间件
