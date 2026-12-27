来源：https://framework.docs.xihanfun.com/sdks/rust

# Rust SDK

用 Rust 写由 .NET 宿主启动的进程外插件，或在 Rust 服务里用同一套原语、清单、管道与操作契约。读完这一页你能写出一个通过黑盒核对的 Rust 插件，并知道它与宿主共用哪些规则、Rust 的写法差在哪里。

## 概念

[framework-sdk-rust](https://github.com/XiHanFun/framework-sdk-rust) 是 [XiHan Spec](/appendix/spec) 的 Rust 实现。规范以 submodule 放在 SDK 仓库的 `spec/`，SDK 回放规范的一致性向量、示例插件通过黑盒核对 `xihan plugin verify`，规范写死的行为与 .NET 参考实现（[XiHan.Framework](https://github.com/XiHanFun/XiHan.Framework)）相同；API 按 Rust 的习惯写。「一份语言中立的规范、多个实现」这件事本身见[语言中立规范与多语言 SDK](/concepts/language-neutral)。

> 图：Rust SDK 的模块自上而下分层，每层标出它实现的 RFC；插件运行时经 xihan.plugin.v1 与 .NET 宿主通信

| 适合 | 不适合 |
| --- | --- |
| 用 Rust 写插件，给 .NET 宿主提供操作、订阅事件、回调宿主的操作与消息 | 在 Rust 里跑一个完整的宿主：能力求解、协议适配器与各子系统只在 .NET 里 |
| 把已有的 Rust 库（解析、加密、计算密集的逻辑）包成宿主能调用的操作 | 远程 Provider 的插件侧（如 `caching.distributed@1`）：目前只有 Go SDK 提供 |
| 在不带异步运行时的 Rust 程序里沿用同一套 `Error`、错误码、消息键与线上编码 | 流式操作与 Wasm 插件 |

宿主一侧怎样发现、配置插件与处理失败见[进程外插件](/plugins/out-of-process)。

## 安装

```bash
cargo add xihan-framework
```

写插件时打开 feature `plugin`：

```bash
cargo add xihan-framework --features plugin
```

最低 Rust 1.85（`Cargo.toml` 的 `rust-version`，edition 2024），CI 另有一个任务用 1.85 编译库、测试与示例。crate 禁用 `unsafe` 代码。feature `plugin` 是唯一的 feature：它带来 tonic、tonic-prost、prost、tokio、tokio-stream 与 hyper-util，不打开时这些依赖都不进来，其余模块也不依赖任何异步运行时。版本列表见 [Releases](https://github.com/XiHanFun/framework-sdk-rust/releases)。

## 模块

整个 SDK 是一个 crate `xihan-framework`；领域词与规范术语表一致，只换本语言的大小写风格。

| 模块 | 内容 | 规范 |
| --- | --- | --- |
| `primitives` | `Error` / 错误码、`Result<T>`（标准库 `Result<T, Error>`）与线上编码 `WireResult`、`Maybe<T>`（`Option<T>`）、`TypedId<Tag, V>`、`LifecycleState`、`PipelineStage`、`Stability`、Baggage 键与值约束、消息键与模板、`Catalog`、`FrameworkError`；`primitives::json` 是 JSON 文本的共同读取检查与按值模型的读写 | RFC-0001、RFC-0010、`conventions/` |
| `manifest` | `xihan.manifest.json` 的模型、读取、按规范排版的写出与校验，能力声明与依赖文本 | RFC-0002、`manifest/manifest.schema.json` |
| `invocation` | `Context`：可等待、父子传播的 `CancellationToken`，后台定时器触发的截止时间，W3C 追踪、已登记的 Baggage、按类型存取的对象袋 | RFC-0003 |
| `pipeline` | 十一阶段的 `Builder`：`use_middleware` / `use_at` / `use_named_instance`、`before` / `after`、`describe` / `dump` / `build`；中间件与终点都是异步的 | RFC-0004 |
| `operation` | `Contract`、`Schema`、异步 `Handler<Req, Res>`、容量 10000 的 `Registry`、经完整管道执行的 `Invoker`（XGI：JSON 请求与响应；另有不经 JSON 的类型化入口） | RFC-0011 |
| `plugin`（feature `plugin`） | 进程外插件运行时 `Plugin`（协议 `xihan.plugin.v1`）、宿主回调客户端 `Host`、往 stderr 写 JSON 行的 `Logger`、消息目录 `MessageCatalog`；`plugin::v1` 是 `plugin.proto` 的生成代码 | RFC-0017、`plugin/` |

## 快速开始

例子用到 serde 的派生，`run()` 交给任一执行器运行（如 tokio 或 `futures::executor::block_on`）：

```bash
cargo add xihan-framework
cargo add serde --features derive
```

```rust
use std::sync::Arc;
use std::time::Duration;

use serde::{Deserialize, Serialize};
use xihan_framework::invocation::Context;
use xihan_framework::operation::{self, Contract, EXPOSE_HTTP, Invoker, Registry, Request};
use xihan_framework::pipeline::{self, APP_OWNER, Builder, Placement};
use xihan_framework::primitives::{BAGGAGE_TENANT, Error, PipelineStage, Stability};

#[derive(Clone, Deserialize)]
struct CreateOrder {
    quantity: u32,
}

#[derive(Serialize)]
struct OrderCreated {
    quantity: u32,
    tenant: Option<String>,
}

async fn run() -> Result<(), Box<dyn std::error::Error>> {
    let registry = Arc::new(Registry::new());
    registry.add(
        Contract::new("orders.create").with_stability(Stability::Experimental).with_expose([EXPOSE_HTTP]),
        operation::handler_fn(|ctx: &Context, request: CreateOrder| {
            Box::pin(async move {
                if request.quantity == 0 {
                    return Err(Error::validation("ORDERS_VALIDATION_001", "orders.quantity.invalid").with_detail("quantity", 0));
                }
                Ok(OrderCreated { quantity: request.quantity, tenant: ctx.tenant().map(str::to_owned) })
            })
        }),
    )?;

    let observe = pipeline::middleware_fn("Observe", |ctx, next| {
        Box::pin(async move {
            let outcome = next.run(ctx).await;
            if let Err(error) = &outcome {
                eprintln!("{} failed: {error}", ctx.trace_id());
            }
            outcome
        })
    });
    let mut builder = Builder::new();
    builder.use_at(observe, PipelineStage::Observe, Placement::End, APP_OWNER)?;
    print!("{}", builder.dump()?); // observe      Observe

    let invoker = Invoker::new(registry, &builder)?;
    let ctx = Context::builder().timeout(Duration::from_secs(2)).baggage(BAGGAGE_TENANT, "t1").build();
    let payload = invoker.invoke(&ctx, Request::new("orders.create", r#"{"quantity":2}"#)).await?;
    assert_eq!(payload, br#"{"quantity":2,"tenant":"t1"}"#);
    Ok(())
}
```

1. 中间件、处理器与管道终点返回 `BoxFuture`（`Pin<Box<dyn Future + Send>>`），写 `Box::pin(async move { … })`；本 crate 不依赖任何异步运行时，future 交给 tokio、`futures::executor::block_on` 或任何执行器。`Invoker::invoke` 与 `invoke_typed` 返回 `Send` 的 future，`invoke_owned` 返回 `'static` 的 future，可以直接 `tokio::spawn`。`pipeline::middleware_fn`、`step_fn` 与 `operation::handler_fn` 把闭包包成中间件、管道步骤与处理器（`pipeline::from_fn` 是 `middleware_fn` 的别名）。
2. 可恢复失败返回 `Err(Error)`，错误码按 `<领域大写>_<KIND>_<NNN>`，文案用消息键 + 参数（`Error::validation(code, key).with_detail(…)`）。`Error::message` 先按 `primitives::set_default_messages` 设置的解析器解析，再按 SDK 自带的 en-US 模板（`primitives::builtin_catalog()`），都没有时是「键 (参数)」。`Error`、`Contract`、`Plugin`、`Subscription` 与 `Envelope` 的 `with_*` 消耗原值、返回改过的值，都标了 `#[must_use]`；`Context` 的 `with_*` 借用原值、派生新的上下文。
3. 契约的 `expose` 为空表示不对外发布：不调 `with_expose` 的操作在任何协议上都不发布，全部协议写 `with_expose(operation::EXPOSE_ALL)`；五个协议名之外的值与写了两次的名字在登记时被拒绝。
4. 编程错误（不合文法的错误码、消息键或 Baggage 键）panic，各函数的文档写明 panic 条件；panic 的内容是 `FrameworkError` 本身（`std::panic::panic_any`），接住后用 `downcast_ref::<FrameworkError>()` 取出。来自不可信输入的值先用 `is_error_code`、`is_baggage_key_well_formed` 判断，或用 `Error::try_new`。清单校验、管道排序、操作登记等配置期失败返回 `FrameworkError`，它可以用 `?` 转成 `Error`。操作 ID 不超过 128 个字符（`operation::ID_MAX_LENGTH`），`operation::is_id` 判定，`Registry::add` 收到更长的返回 `PRIMITIVES_VALIDATION_001`。
5. 取消与截止时间只经令牌通知：`Context::done()` 在调用方取消或到达截止时间时完成，`Context::cancellation_error()` 给出 `KERNEL_TIMEOUT_001` 或 `KERNEL_CANCELLED_001`；调用器不中止处理器、不丢弃它的 future，处理器把取消写成结果（`Err(ctx.cancellation_error()…)`）时才按令牌归因。截止时间由进程里一个后台线程（`xihan-deadline-timer`）按时触发。`with_cancellation`、`with_deadline`、`with_timeout` 派生还跟随另一个令牌、或截止时间更紧的上下文，追踪、Baggage 与对象袋共享。
6. 调用器把排在 `ObserveMiddleware` 之后的中间件与处理器的 panic 翻译成 `KERNEL_UNEXPECTED_001`（要 `panic = "unwind"`），排在它之前的 panic 原样交给调用方。中间件经 `operation::with_response` 看编码之前的响应；响应写不出（浮点是 NaN 或无穷、序列化不支持的值，或写出的文本没过 JSON 文本的共同检查）时调用以未处理失败结束，不抛给调用方。

## 写一个插件

这一节是插件一侧用 Rust 的写法；宿主怎样发现、启动与降级插件，见[进程外插件](/plugins/out-of-process)。插件是宿主启动的子进程，工作目录就是插件目录：`serve` 核对清单与声明，监听本机端点，向 stdout 写握手行，然后服务到 `Stop`、stdin 关闭或 SIGTERM。

> 图：进程外插件的一生：宿主启动进程、读握手行，按固定次序配置与启动，之后双向调用都带会话令牌，停止时插件在宽限内以退出码 0 退出

```bash
cargo add xihan-framework --features plugin
cargo add tokio --features macros,rt
cargo add serde --features derive
```

```rust
use std::sync::Arc;

use serde::{Deserialize, Serialize};
use xihan_framework::operation::{self, Contract, Registry};
use xihan_framework::plugin::{MANIFEST_FILE_NAME, Plugin};

#[derive(Deserialize)]
struct Ping {
    text: String,
}

#[derive(Serialize)]
struct Pong {
    text: String,
}

#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    let registry = Arc::new(Registry::new());
    registry.add(
        Contract::new("pings.create"),
        operation::handler_fn(|_ctx, ping: Ping| Box::pin(async move { Ok(Pong { text: ping.text }) })),
    )?;
    // 握手交给宿主的清单必须与插件目录里的文件一致：工作目录就是插件目录，直接读它
    Plugin::from_manifest_file(MANIFEST_FILE_NAME)?.with_operations(registry).serve().await?;
    Ok(())
}
```

插件目录里放可执行文件与清单 `xihan.manifest.json`：

```json
{
  "id": "xihan.samples.ping",
  "version": "1.0.0",
  "primitives": "1",
  "stability": "experimental",
  "kind": "plugin",
  "isolation": "out-of-process",
  "contributes": { "operations": [ "pings.create" ] },
  "entry": "ping"
}
```

1. 清单与启动前的核对：`kind` 为 `plugin`、`isolation` 为 `out-of-process`，`entry` 是相对插件目录的可执行文件（Windows 上没有扩展名时宿主补 `.exe`），`primitives` 等于本 SDK 实现的原语层大版本 `1`，不写 `contributes.pipeline`（只有 Wasm 插件能贡献中间件）；登记的每个操作都要在 `contributes.operations` 里。`serve` 在监听与写握手行之前核对这些，以及订阅与消息目录（要有 `en-US`），不合即在 stderr 记一条 `error`、不监听，返回 `FrameworkError`。健康项写进 `contributes.health`；启动时不核对，健康回调报上来的未声明的名字在上报时丢弃。清单 `activation` 里 `onEvent:` 的模式可以带下划线（如 `onEvent:order_events.*`）。插件清单不写 `nodeRoles`：插件在哪个节点上加载由插件宿主的配置决定，写了即以 `primitives.manifest.node_roles_not_allowed` 拒绝（ADR-0370）。
2. 订阅用 `with_subscription(Subscription::new(主题), event_handler_fn(…))` 登记，至少一次投递，处理器必须幂等；`with_mode` 选订阅方式，同一（主题，类型）只能声明一次。信封的数据用 `Envelope::data_as::<T>()` 按 JSON 读、`with_json_data` 写。
3. 生命周期与配置：`with_hooks` 接入 `Hooks`（`configure`、`start`、`stop`、`health`）。`Configuration` 的 `section` 是配置节原文，`decode::<T>()` 是类型化读取：成员名按 ASCII 不区分大小写，宿主写成字符串的叶子可以读成数字（按 JSON 数字的文法）与布尔（`true` / `false`，按 ASCII 不区分大小写）。钩子返回的错误原样交给宿主；panic 报成 `plugins.process.failed`，`reason` 是 `panic`，内容只写进 stderr。`Configuration` 的 `bindings` 是清单声明并获批的资源绑定，每个 `Binding` 带 `name`、`resource_type`、主值 `value` 与属性表 `properties`（`BTreeMap<String, String>`）：属性名区分大小写、原样交出，没有属性时是空表，只给了属性的绑定 `value` 为空。主值与属性值可能是凭据，不要写进日志；`Binding` 与 `Configuration` 的 `Debug` 只带绑定名、类型与属性名。清单里的绑定缺省必需（`required` 缺省 `true`），部署里没有它时宿主不配置插件；可以没有的写 `"required": false`，这时 `bindings` 里可能没有它。
4. 回调宿主：处理器经 `plugin::host(ctx)`（调用之外经 `Configuration::host()`）取 `Host`。`invoke` 收发 JSON 字节，`invoke_json` 是类型化的入口，`publish` 是批量、逐项结果。`Envelope.time` 是 `Option<SystemTime>`（用 `with_time` 设置，chrono 的 `DateTime` 可以 `into()` 成 `SystemTime`）：发布时换算成 UTC 写成 RFC 3339，以 `Z` 结尾，秒的小数去掉末尾的 0、整秒不写小数点（Linux 等最多九位，Windows 的 `SystemTime` 是 100 纳秒、最多七位）；SDK 不在本地核对，年份越界的时刻照写，由宿主以 `messaging.envelope.invalid_time` 拒绝那一项。投递时宿主写来的文本按规范的文法读，比本平台 `SystemTime` 更细的小数截断、不进位；读不出、或本平台表示不了（Windows 上 1601 年之前）的投递以 gRPC `InvalidArgument` 拒绝。`data_schema`（`with_data_schema`）是 CloudEvents 的 `dataschema`，`None` 与空串是没有，投递与发布都原样传递、不核对。清单 `permissions` 要声明 `capability:kernel.pipeline`（`Host.Invoke`）或 `capability:messaging.queue`（`Host.Publish`）并由宿主授予；权限、租户与截止时间在发出之前先在本地核对，不合不发请求。回调端点取 `XIHAN_PLUGIN_HOST_ADDRESS` 里第一个本平台能连的项（`Network::supported()`：Unix 上是 `unix` 与 `tcp`，Windows 上是 `npipe` 与 `tcp`），一个都没有时插件照常服务，回调以 `PLUGINS_UNAVAILABLE_001` + `plugins.host.unavailable` 失败。运行时收尾（停止或 `shutdown` 之后 `wait` 返回）时关闭回调客户端：之后经留下的 `Host` 回调不发请求、不重新连接，收尾时进行中的回调被切断，都以 `plugins.host.unavailable`（`reason` 为 `Unavailable: the host client is closed`，与其余五个 SDK 相同）失败；本地核对与 `invoke_json` 的编码排在它之前，截止时间已到或调用方取消时仍按映射表相应的行（ADR-0359）。
5. 监听端点：Unix 上是 Unix 域套接字，放在临时目录下新建的私有目录里（目录 `0700`、套接字 `0600`，临时目录的路径含空白或不是 UTF-8 时改用 `/tmp`），停止后连同目录删掉；Windows 上是命名管道 `\\.\pipe\xihan-plugin-<随机>`，拒绝远程客户端，用系统缺省的安全描述符（本 crate 禁用 `unsafe`，设不了只含当前用户的访问控制表），隔离与回环 TCP 一样靠会话令牌；`with_network(Network::Tcp)` 只绑定 `127.0.0.1`。
6. 日志与退出：stdout 只有握手行，日志用 `Logger` 写 stderr 的 JSON 行（`with_logger` 换成自己的）。`Stop`、stdin 关闭与 SIGTERM（Unix）按规范的时限收尾，`serve` 返回 `Ok`，进程以退出码 0 退出。测试里用 `Plugin::start(launch)` 取 `Running`，它的 `shutdown` 按同样的步骤收尾但不结束进程。
7. 消息目录：插件自己的目录用 `MessageCatalog`（`from_json` 从各区域的 JSON 文本建，至少要有 `en-US`），`with_catalog` 交给运行时随握手发送。运行时自己的消息键由宿主的目录翻译，SDK 自带同样的 10 种区域文案（`plugin::runtime_catalog()`）供本地渲染。

用框架的命令 `xihan plugin verify` 核对（NuGet 上的 .NET 工具，要 .NET SDK；选项见 [plugin verify](/packages/cli#plugin-verify)）：

```bash
cargo build --release --example echo --features plugin
xihan plugin verify --dir <插件目录> --config '{"greeting":"hello"}' \
  --sample 'echoes.create={"text":"hi"}' --exclude echoes.crash --envelopes events.list
```

这几个选项是给示例 `examples/echo` 的：插件目录里放构建出的可执行文件与示例的清单，`echoes.create` 读配置里的 `greeting`、`echoes.crash` 故意崩溃、`events.list` 回显收到的信封。验证自己的插件时按自己的操作换掉；不给 `--envelopes` 时用例 `event-envelope` 跳过。

完整的示例是仓库的 [`examples/echo`](https://github.com/XiHanFun/framework-sdk-rust/blob/main/examples/echo/main.rs)：五个操作（含故意崩溃、验证时排除的 `echoes.crash`）、两个订阅、健康项、配置与宿主回调。

## 与宿主共用的行为

线上编码、文法、次序与时限的唯一出处是规范，各语言与 .NET 宿主相同，这一页不复述。规范怎样组织见[规范与多语言](/appendix/spec)，插件一侧规则的摘要见[进程外插件](/plugins/out-of-process#插件一侧的规则)。

| 行为 | 规范 |
| --- | --- |
| `Result`、`Error`、`Maybe` 的线上编码，JSON 文本的共同读取检查，空白字符 | [RFC-0001](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0001-primitives.md) |
| 清单的读取顺序、错误与写出的排版 | [RFC-0002](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0002-manifest.md) |
| 追踪、Baggage、截止时间与取消的归因 | [RFC-0003](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0003-invocation-context.md) |
| 管道的阶段、排序规则与配置错误 | [RFC-0004](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0004-pipeline-stages.md) |
| 消息键、模板、格式说明符与区域 | [RFC-0010](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0010-localization.md) |
| 载荷解码、调用器的内置步骤、内核错误 | [RFC-0011](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0011-operations.md) |
| 握手行、环境变量、回调端点列表 | [`plugin/handshake.md`](https://github.com/XiHanFun/framework-spec/blob/main/plugin/handshake.md) |
| 调用次序、配置、就绪、健康、停止与收尾 | [`plugin/lifecycle.md`](https://github.com/XiHanFun/framework-spec/blob/main/plugin/lifecycle.md) |
| 调用、事件投递、错误的写出与读入、回调与映射表、日志、运行时的消息键 | [`plugin/invocation.md`](https://github.com/XiHanFun/framework-spec/blob/main/plugin/invocation.md) |

Rust 的写法与差异：

### 线上编码

```rust
use xihan_framework::primitives::{Error, WireResult};

let ok = serde_json::to_string(&WireResult(Ok::<_, Error>(7))).unwrap();
assert_eq!(ok, r#"{"ok":true,"value":7}"#);
let failed = serde_json::to_string(&WireResult(Err::<u32, _>(Error::literal("ORDERS_CONFLICT_001", "stale")))).unwrap();
assert_eq!(failed, r#"{"ok":false,"error":{"code":"ORDERS_CONFLICT_001","message":"stale"}}"#);
```

- `Result<()>` 是不带值的成功，只写 `{"ok":true}`；值类型是 `Maybe<T>`（`Option<T>`）时 `value` 可以是 `null`；`TypedId` 编码为底层值。
- `WireResult` 与 `Error` 序列化时先把整段文本写进缓冲、过 JSON 文本的共同检查，通过了才交给序列化器（RFC-0001「写出与转交」，ADR-0320）：从结果或错误的根算起嵌套超过 64 层（成功值的最外层是第 2 层），或 `RawValue`（含 `json::Json`）原样写进去的文本有重复成员、`"\ud800"` 这样的孤立代理项转义时写不出，序列化以 `PRIMITIVES_VALIDATION_001` 的错误失败、不交出文本。对任何序列化器都生效：交给别的序列化器（如 `serde_json::to_vec`）时先在缓冲里写一遍核对、再写出，经 `json::to_vec` 写出时只写一遍、由它写完之后核对整段文本，结果相同（ADR-0340）；嵌在里面的 `WireResult` 与 `Error` 由最外层一并核对。`String` 总是合法的 UTF-8，字符串规则不用另查。
- 插件写给宿主的错误细节是值树，字符串合法、成员名不重复，写不出的只有嵌套超过 64 层：这时这个错误不带细节、其余字段照写，内部错误的细节各自核对，正好 64 层照常写出（`plugin/invocation.md` §3，ADR-0320）。
- 插件写给宿主的错误文案（含内部错误的）照写、不做 U+FFFD 替换：它取自 `Error` 的文案或错误码，都是 `String`，总是合法的 UTF-8，`plugin/invocation.md` §3「写出 `Error` 的文案」（ADR-0339）对 Rust 不用改。
- 线上文本用 `primitives::json::from_slice` 读：它先过共同的 JSON 读取检查，数字按值模型。直接用 `serde_json::from_str` 读不到这些检查。写出用 `json::to_vec`（类型化，非有限的浮点写不出）或 `json::Model` / `json::to_value`（无类型，非有限的浮点写成字符串）。
- `json::to_vec` 写完之后对整段文本过 JSON 文本的共同检查（`primitives::json::check`，ADR-0340）：从这个值的根算起嵌套超过 64 层（原样嵌进去的 `RawValue` 与 `json::Json` 也算）、任何一层有重复的成员名，或 `RawValue` 里有 `"\ud800"` 这样的孤立代理项转义时返回 `PRIMITIVES_VALIDATION_001` 的错误、不交出文本。`Host::invoke_json`、`Envelope::with_json_data` 与调用器编码响应都经它；交给宿主的线上文本（含 `WireResult` 与 `Error`）用它写，只写一遍。层数从整个值的根算起：64 层的结果外面再包一层结构体时 `json::to_vec` 写不出，`serde_json::to_vec` 照写。
- `Error::literal` 与 `Error::with_text` 的文案为空或只有空白时 panic，`try_literal` 与 `try_with_text` 返回 `PRIMITIVES_VALIDATION_001`。空白按 RFC-0001 写死的 25 个码位判断（`primitives::is_whitespace`、`is_blank`），不用 `char::is_whitespace`。
- 应答与发布的数据：`Envelope.data`、`Host::invoke` 的载荷与操作的应答都是字节（`Vec<u8>`），收字符串的入口（`Host::invoke`、`Envelope::with_data`）经 `Into<Vec<u8>>`，`&str` 总是合法的 UTF-8，`plugin/invocation.md` §1、§5 的严格编码（ADR-0312、ADR-0315）对 Rust 不用改。
- 类型化的响应写出之后过 JSON 文本的共同检查（`primitives::json::check`，RFC-0011 规则 10 的「编码」，ADR-0319）：嵌套超过 64 层（从响应的根算起，嵌进去的 `RawValue` 与 `json::Json` 也算）、任何一层有重复的成员名（自定义的 `Serialize` 两次写同一个名字、`#[serde(flatten)]` 的映射键与字段同名、`RawValue` 原样交出的）、`RawValue` 里 `"\ud800"` 这样的孤立代理项转义，都在本地以 `KERNEL_UNEXPECTED_001` + `kernel.invocation.unhandled_exception` 失败，没有参数、不带 `inner`、没有载荷。serde_json 写出时不数层数、不核对成员名，`RawValue::from_string` 只核对语法，所以 `json::to_vec` 写完再读一遍整段文本，代价与写出同阶。`String` 总是合法的 UTF-8，ADR-0318 的字符串规则对 Rust 不用另查；任意 JSON 的成员用 `json::Json`。

### 消息模板

`format_message` 等按不变文化；`format_message_in` / `try_format_message_in` / `format_value_in` 按区域取小数点与分组符，`Catalog` 按请求的区域格式化。内置的 10 种区域在 `primitives::LOCALES`，`Catalog::from_json` 从各区域的 JSON 文本建目录。

### 清单

清单用 `manifest::read` 读入、`manifest::write` 按规范的排版写出。读出时与 .NET 的类型化模型一样填上缺省值（`role` 为 `provider`、`activation` 为 `["onStartup"]`、绑定的 `required` 为 `true`，`$schema` 不保留），写出的清单再读回来与写出前相等；超过 128 个字符的操作 ID 读成 `kernel.manifest.invalid`。`Kind`、`Role`、`Isolation` 等按名字编码的枚举都有 `ALL`、`as_str()`、`parse()` 与 `FromStr`，serde 只按字符串读写。可选的 `nodeRoles` 是 `Manifest.node_roles`，按 `manifest::is_node_role` 核对（文法 `^[a-z][a-z0-9-]*$`，不超过 `NODE_ROLE_MAX_LENGTH` 即 64 个字符，不重复）；只有应用与特性的清单能写它。

## 语言映射

规范留给各语言写明的映射。

### 请求类型的成员

RFC-0011 规则 2。载荷按 serde 读入请求类型：成员名区分大小写，未知成员忽略（不要加 `deny_unknown_fields`），数字不从字符串读，整数超出类型的范围即不符，对象位置只收 JSON 对象。

| 规范 | Rust |
| --- | --- |
| 必填，不接受 `null` | 不带缺省值的非 `Option` 成员：`n: i64` |
| 必填，接受 `null` | `#[serde(deserialize_with = "operation::nullable")] name: Option<String>`：缺少即不符，`null` 为 `None` |
| 可选，不接受 `null`（整数、浮点、布尔） | `#[serde(default)] count: i64`：缺少取缺省值，`null` 不符 |
| 可选，接受 `null`（字符串、数组、对象） | `Option<T>`：缺少与 `null` 都是 `None` |
| 接受 `null` 的数组项 | `Vec<Option<String>>` |
| 任意 JSON | `primitives::json::Json`（照原文保留数字），接受 `null` 表示没有时 `Option<Json>`；`serde_json::Value` 会把 `1e400` 读成 `null`、把超出 64 位的整数读成近似值 |

缺少必填成员在所在对象结束时报该对象的路径，类型不符按文本顺序报第一处；这两条都由 serde 派生的读入顺序给出，自定义的 `Deserialize` 要照样在读完对象之后再报缺少的成员。

### 值模型

RFC-0010「模板」。模板参数与错误细节是 `serde_json::Value`：

- 整数：`Value` 里 `i64` 范围内的整数是整数；`u64` 的上半段（大于 `i64::MAX`）是双精度浮点；`i128` / `u128` 经 `json::to_value` 转，64 位之外的是双精度浮点。
- 浮点：`f64` 原样；`f32` 先换成最接近的 `f64`（`json::to_value(&0.1f32)` 是 `0.10000000149011612`）。`Value` 装不下非有限的浮点：`Value::from(f64::NAN)` 是 `null`，`json::to_value(&f64::NAN)` 是字符串 `"NaN"`；读入时上溢的数（`1e400`）进 `f64` 成员是无穷，进 `Value` 是 `null`，进 `json::Json` 照原文保留。
- 字符：`char` 经 `json::to_value` 是一个字符的字符串。`BTreeMap<String, _>`、`HashMap<String, _>` 与结构体是对象，`Vec`、数组、元组是数组。
- 模型之外的类型（`chrono` 的时间、`uuid::Uuid`、枚举等）：先按它们的 `Serialize`（`json::to_value`）或 `to_string()` 转成值，SDK 不另行格式化；要跨语言格式化时先转成字符串。

### 文法

规范里的正则都是手写的逐字节判定，整串匹配，结尾的换行不算匹配。RFC-0001「孤立的代理项」在 Rust 里遇不到：`&str` 总是合法的 UTF-8，组不出孤立的代理项，Baggage 的值（`is_baggage_value_acceptable`）不用另判（ADR-0321）。回调宿主时写进 `metadata.baggage` 的值同样是 `String`、总是合法的 UTF-8，prost 原样写出：`plugin/invocation.md` §5 排在截止时间之后的元数据核对（ADR-0347）在 Rust 里没有这一步，本地核对仍是回调端点、权限、租户、截止时间与取消。

## 设计取舍

依赖：

| crate | 用途 |
| --- | --- |
| `serde`（`derive`）、`serde_json`（`raw_value`） | `Result` / `Error` / `Maybe` 的线上编码、XGI 载荷编解码、清单读写；`serde_json::Value` 是错误细节与模板参数的值类型；`raw_value` 让 `json::Json` 照原文写出 |
| `getrandom` | 追踪 ID、Span ID 与插件端点名的随机数 |
| `serde_path_to_error` | 载荷不合法时给出出错位置的 JSON 路径：RFC-0011 规则 2 要求 `reason` 只写路径，`serde_json` 本身只报行列 |
| `tonic`、`tonic-prost`、`prost` | 只在 feature `plugin`：`xihan.plugin.v1` 的 gRPC 服务端与回调客户端、protobuf 编解码 |
| `tokio`、`tokio-stream`、`hyper-util` | 只在 feature `plugin`：监听端点、在途调用、健康推送、停止宽限与 SIGTERM，回调时自建连接；只用到当前线程的运行时，多线程与否由插件作者选 |

- JSON 文本的共同读取检查是自带的逐字节读取器（`primitives::json`），读出保留文档顺序的值树，再经自带的 serde `Deserializer` 读入目标类型：`serde_json` 对重复成员取最后一个、不查孤立的代理项转义、把 `-0` 读成浮点、对 `1e400` 报错，都与规范不符。
- 规范里的文法是手写的逐字节判定，不依赖正则库；取消令牌与截止时间是自带的轻量实现，不依赖异步运行时。没有开发依赖。
- Rust 没有异常：编程错误 panic `FrameworkError`，可恢复失败是 `Err(Error)`，配置期失败是 `Err(FrameworkError)`。
- 协议代码 `src/plugin/generated/xihan.plugin.v1.rs` 由 `spec/plugin/plugin.proto` 生成并提交，使用者不需要 protoc。生成的 `plugin::v1` 类型用结构体字面量构造时写 `..Default::default()`；`v1::Binding` 的 `properties` 是 `HashMap`，不实现 `Eq` 与 `Hash`。
- `plugin::Network`、`Level`、`SubscriptionMode`、`HealthStatus`、`manifest::Kind` 与 `Manifest` 标了 `#[non_exhaustive]`：crate 外的 `match` 要有通配分支，以后加成员不算破坏。
- `Context::cancellation()` 与 `plugin::ERROR_CODE_UNEXPECTED` 标了 `#[deprecated]`，对应的名字是 `cancellation_error()` 与 `ERROR_CODE_PLUGIN_UNEXPECTED`。

## 一致性

- 现状：原语、清单、调用上下文、管道、操作与进程外插件运行时可用，示例 echo 通过黑盒核对的全部用例：`events.list` 回显处理器拿到的信封（`envelopes`），以 `--envelopes events.list` 跑 `event-envelope`（ADR-0327）。
- 认领的档（RFC-0024）：`core` 与 `plugin`；档的定义见规范仓库的 [`conformance/profiles.json`](https://github.com/XiHanFun/framework-spec/blob/main/conformance/profiles.json)。
- 缺口：无。
- 钉的规范版本：SDK 仓库 `spec/` 子模块指向的规范标签。
- 成熟度：Stable，发布版钉在规范正式版标签上。
- 范围外（不在认领的档里）：流式操作（操作契约还没有流式形态，`InvokeStream` 读第一帧后以 `InvalidArgument` 或 `Unimplemented` 结束）、Wasm 插件（RFC-0018，见 [Wasm 插件](/plugins/wasm)）与远程 Provider 的操作集（RFC-0019，首个是 `caching.distributed@1`）。
- 怎样验证：测试直接读取 `spec/conformance/vectors/`；[`tests/conformance_vectors.rs`](https://github.com/XiHanFun/framework-sdk-rust/blob/main/tests/conformance_vectors.rs) 按档表核对认领的档要求的每个向量要么被回放、要么列为缺口；[`tests/plugin_conformance.rs`](https://github.com/XiHanFun/framework-sdk-rust/blob/main/tests/plugin_conformance.rs) 构建示例 echo，用 `xihan plugin verify` 跑全部用例。CI 在 ubuntu 与 windows 上跑这些测试，另以最低 Rust 版本编译库、测试与示例。
- 信封的 `time`：回放 `plugin/sdk-envelope-times.json` 里本平台 `SystemTime` 精度的一列（ADR-0310）：Windows 取 `hundredNanoseconds`，其余平台取 `nanoseconds`。写出的文本与 `text` 逐字相同，读出的时刻与 `utc` 相等，`unreadable` 的每一条投递都以 `InvalidArgument` 拒绝。Windows 的 `SystemTime` 从 1601 年起，表示不了更早的时刻：换算成 UTC 早于 1601 年的两条写出用例（0001 年）跳过，读入里「最早的时刻之后 100 纳秒」按读不出核对，投递以 `InvalidArgument` 拒绝。`plugin/envelope-times.json` 同在 `plugin` 档，回放其中的 `valid` 与 `invalid` 两组。
- Baggage 的值：`primitives/baggage-keys.json` 的 `values` 另有以码元写出的 `acceptableUtf16` 与 `unacceptableUtf16`：前一组（成对的代理项）组成字符串后 `is_baggage_value_acceptable` 照收，后一组组不成 Rust 的字符串，测试核对组字符串失败（ADR-0321）。
- 错误文案：回放 `plugin/error-text-writing.json` 的 `bytes` 与 `utf16` 两组（ADR-0346）。替换发生在外来的字节或码元变成 `String` 的那一步：`bytes` 经 `String::from_utf8_lossy`、`utf16` 经 `String::from_utf16_lossy` 组成字符串（两者都按最大子部分换成 U+FFFD），再经 `to_proto_error` 原样写出，顶层与内部错误的 `text` 都等于期望值。`codePoints` 是 Python 的 `str` 的写法，Rust 的 `char` 放不进代理项码点，不回放。

### 在 CI 里跑一致性

SDK 仓库自己怎样验证：

- [`tests/conformance_vectors.rs`](https://github.com/XiHanFun/framework-sdk-rust/blob/main/tests/conformance_vectors.rs) 直接读 `spec/conformance/vectors/`，列出认领的档与回放的向量文件，按 `profiles.json` 核对：认领的档要求的每个向量要么被回放、要么列为缺口，回放的文件都存在。
- [`tests/plugin_conformance.rs`](https://github.com/XiHanFun/framework-sdk-rust/blob/main/tests/plugin_conformance.rs) 用 cargo 构建示例 echo（可执行文件的路径取自 cargo 的构建消息），用 `xihan plugin verify` 跑全部用例。跑之前先 `dotnet tool restore`；机器上没有 .NET 时这条测试失败，确实要跳过时设 `XIHAN_CONFORMANCE_REQUIRED=0`。
- CI 在 Linux 与 Windows 上跑格式与 clippy、文档、`cargo test` 与 `cargo test --features plugin`、`cargo publish --dry-run`；另有一个任务用 Rust 1.85 编译库、测试与示例，一个任务重新生成协议代码并核对与提交的一致。

你自己的插件仓库照同样的思路接进 CI：构建产物与清单放进同一个目录，命令的版本记在本地工具清单里（`dotnet new tool-manifest` 后 `dotnet tool install XiHan.Framework.Cli`，把 `.config/dotnet-tools.json` 提交进仓库），退出码不为 0 即失败。

```bash
cargo build --release --bin ping
mkdir -p out && cp target/release/ping xihan.manifest.json out/   # Windows 上产物名带 .exe，清单的 entry 仍写 ping
dotnet tool restore
dotnet tool run xihan plugin verify --dir ./out --json --sample 'pings.create={"text":"hi"}'
```

## 大型项目建议

- **一个插件一个目录**：可执行文件、`xihan.manifest.json` 与它要读的文件放在同一个目录，宿主按目录发现。`Plugin::from_manifest_file(MANIFEST_FILE_NAME)` 读工作目录里的清单，握手时原样交给宿主；把清单 `include_str!` 进二进制时，同一份文件也要拷进目录，两者不一致即握手失败。
- **跨语言互通**：错误只带错误码、消息键与参数，由宿主按调用方的语言翻译；参数里不放 `chrono` 的时间、`Uuid`、枚举这类只有 Rust 认得写法的值，先转成字符串（见[值模型](#值模型)）。任意 JSON 用 `json::Json`，大整数与 `1e400` 照原文保留。
- **版本对齐**：SDK 的发布版钉一个规范正式版标签，就是仓库 `spec/` 子模块所在的标签；宿主容忍同一大版本里任一 MINOR 的插件，插件不必与宿主同步换版本。清单的 `primitives` 写 `"1"`，与宿主的原语层大版本不同即握手失败。换 SDK 版本之前读它的 [CHANGELOG](https://github.com/XiHanFun/framework-sdk-rust/blob/main/CHANGELOG.md)。
- **异步运行时**：插件运行时只用到 tokio 当前线程的运行时，`#[tokio::main(flavor = "current_thread")]` 就够；计算密集的处理器放进 `spawn_blocking` 或自己的线程池，别让它卡住健康回调与停止。
- **运维**：日志用 `Logger` 写 stderr 的 JSON 行，宿主按级别与字段转进自己的日志；健康回调在 `Start` 时、每次 `Health` 与 `WatchHealth` 开始时以及之后周期性调用，要快、不阻塞；订阅至少一次投递，处理器必须幂等。
- **安全**：绑定的主值与属性可能是凭据，`Binding` 与 `Configuration` 的 `Debug` 不带值，自己也不要写进日志与错误；`permissions` 只声明用得到的回调权限；回环 TCP 与 Windows 命名管道的隔离靠会话令牌。

## 扩展点

| 扩展点 | 用途 |
| --- | --- |
| `Plugin::with_pipeline` | 插件内的管道，按阶段加自己的中间件（`Builder::use_at`、`before` / `after`）；调用器的三个内置步骤总会加上 |
| `Plugin::with_hooks`（`Hooks`） | `configure`、`start`、`stop`、`health` 四个生命周期回调 |
| `Plugin::with_subscription` | 事件订阅与处理器，`with_mode` 选订阅方式 |
| `Plugin::with_catalog`（`MessageCatalog`） | 插件自己的消息目录，握手时发给宿主 |
| `Plugin::with_logger`（`Logger`） | 运行时写日志的地方，`with_field` 加作用域属性、`with_minimum` 设最低级别 |
| `pipeline::Middleware`、`operation::Handler` | 自己实现中间件与处理器的 trait，不用闭包包装 |
| `primitives::set_default_messages` | `Error::message` 解析文案用的目录 |
| `Plugin::start` | 在测试里于同一个进程中起插件，`shutdown` 收尾而不结束进程 |

宿主一侧的扩展（自己的 Provider、协议适配器）在 .NET 里写，见[写一个 Provider](/extending/provider)。

## 常见问题

### 直接 cargo run 插件，进程一启动就报错退出

插件要由宿主或 `xihan plugin verify` 启动：`serve` 读宿主下发的 `XIHAN_PLUGIN_*` 环境变量，缺失即拒绝启动并在 stderr 写明原因。本地调试用 `xihan plugin verify --dir <插件目录>`，或把插件目录交给 .NET 宿主。

### 宿主报握手超时，或进程在握手之前退出

看插件写到 stderr 的 `error` 日志：清单与声明的核对没过（操作没列进 `contributes.operations`、消息目录缺 `en-US`、写了 `contributes.pipeline` 或 `nodeRoles`）时不监听、不写握手行。另一个常见原因是握手行之前往 stdout 打印了东西（`println!`）：stdout 只留给握手行，日志一律写 stderr。

### 不打开 feature `plugin` 时找不到 `xihan_framework::plugin`

插件运行时只在 feature `plugin` 里，`cargo add xihan-framework --features plugin`；只用原语、清单、管道与操作的程序不打开它，也就不带 tonic 与 tokio。

### 回调宿主得到 `plugins.callback.denied`

清单 `permissions` 没有声明，或宿主没有授予回调要的权限：`Host::invoke` 要 `capability:kernel.pipeline`，`Host::publish` 要 `capability:messaging.queue`。权限在发请求之前就在本地核对。

### 处理器返回了 `Ok`，调用方却拿到 `KERNEL_UNEXPECTED_001`

响应写不出：浮点是 NaN 或无穷、嵌套超过 64 层、自定义的 `Serialize` 或 `#[serde(flatten)]` 写出了重复的成员名，或 `RawValue` 里的文本不合规。任意 JSON 用 `json::Json`，响应的层数从根算起。

## 延伸阅读

- [规范与多语言](/appendix/spec)：规范、一致性档与各 SDK 的总览
- [进程外插件](/plugins/out-of-process)：宿主一侧的加载、配置、回调与失败降级
- [一致性套件与门禁](/testing/conformance)：.NET 侧的套件与回放向量
- SDK 仓库：[README](https://github.com/XiHanFun/framework-sdk-rust)、[CHANGELOG](https://github.com/XiHanFun/framework-sdk-rust/blob/main/CHANGELOG.md)（各版本使用者可感知的变更）、示例 [`examples/echo`](https://github.com/XiHanFun/framework-sdk-rust/blob/main/examples/echo/main.rs)
- [docs.rs 上的 API 文档](https://docs.rs/xihan-framework)、[tonic](https://docs.rs/tonic)
