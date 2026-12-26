来源：https://framework.docs.xihanfun.com/plugins/wasm

# Wasm 插件

Wasm 插件是在宿主进程内由 wasmtime 沙箱运行的 WebAssembly 模块，复用进程外插件的 `xihan.plugin.v1` 消息，调用约定换成导出函数加线性内存。这一页讲 ABI v1 的模块形态与内存约定、用 Rust 写并接进宿主、向管道贡献中间件、沙箱的资源上限与崩溃重建，以及 Windows 宿主的 `CETCompat` 要求。读完你能把一个不可信的插件放进应用，并在管道阶段插入它的逻辑。前置知识是[隔离级别与清单](/plugins/overview)与[进程外插件](/plugins/out-of-process)。

::: warning Experimental
`Plugins.Wasm` 与 ABI v1 处于实验阶段（规范 RFC-0018）：ABI 只增不改，但不承诺同一大版本内不升 ABI 版本。生产环境需要稳定的承诺时先用进程外插件。
:::

## 概念

进程外插件隔离了崩溃与依赖，但它能做的事等同于运行它的系统账户：宿主限制不了它读哪些文件、连哪些网络、吃多少内存与 CPU。Wasm 模块天然有边界：线性内存与栈有上限，CPU 按截止时间强制中断，没有网络，文件系统只有宿主映射的目录。宿主在自己的进程里运行它，调用没有进程间通信，这也让插件可以在管道阶段插入中间件，另外两种隔离级别做不到。Wasm 插件可以贡献操作、事件处理器与中间件，不能贡献协议适配器与 Provider。

代价是只能用编译到 `wasm32-wasip1` 的语言写，ABI 由作者自己实现（多语言 SDK 只提供进程外插件的运行时），每个插件一个实例、调用串行。

### ABI v1：核心模块、线性内存与 JSON

插件是 WASI preview 1（`wasi_snapshot_preview1`）的 reactor 模块：导出线性内存 `memory`，可选导出 `_initialize`；导出 `_start` 的命令式模块不被接受。消息与进程外插件相同，按 proto3 JSON 映射编码为 UTF-8 文本（字段名 lowerCamelCase，`bytes` 为 base64，枚举为名字），经导出函数与线性内存传递：

> 图：一次导出调用怎样借线性内存交换 JSON：宿主向模块要一块内存写请求，模块把响应的位置与长度拼成一个 i64 交回，宿主复制后再让模块释放

- **传入**：宿主调用 `xihan_alloc(len)` 取得偏移，写入请求，再调用导出函数 `(ptr, len)`；写入的内存由插件处理完请求后自行回收。
- **传出**：导出函数返回 `i64`，`(ptr << 32) | len` 指向客体内存里的响应；宿主复制后调用 `xihan_free(ptr, len)`。返回 `0` 表示插件给不出响应，宿主按崩溃处理。
- `xihan_alloc` 失败返回 `0`，宿主按 `PLUGINS_UNAVAILABLE_002` 处理。

插件实现的导出：

| 导出 | 签名 | 必需 | 消息 |
| --- | --- | --- | --- |
| `memory` | 线性内存 | 是 | — |
| `xihan_abi_version` | `() -> i32`，返回 `1` | 是 | — |
| `xihan_alloc` / `xihan_free` | `(size) -> ptr` / `(ptr, size)` | 是 | — |
| `xihan_handshake`、`xihan_configure`、`xihan_start`、`xihan_stop`、`xihan_health`、`xihan_invoke` | `(ptr: i32, len: i32) -> i64` | 是 | 与进程外插件同名 RPC 的请求与响应 |
| `xihan_handle_event` | 同上 | 声明了订阅时 | `HandleEventRequest` → `HandleEventResponse` |
| `xihan_middleware` | 同上 | 清单 `contributes.pipeline` 非空时 | `MiddlewareRequest` → `MiddlewareResponse` |

宿主提供模块名 `xihan` 下的三个导入：

| 导入 | 签名 | 权限 | 语义 |
| --- | --- | --- | --- |
| `log` | `(level: i32, ptr: i32, len: i32)` | 无 | 一行日志，`level` 0–5 为 trace 到 critical，来源 `plugins.<清单 ID>`；一条最多读 16 KiB，超出的部分不读，另记一条告警 |
| `invoke` | `(ptr: i32, len: i32) -> i64` | `capability:kernel.pipeline` | 同 `Host.Invoke`：以插件身份经宿主完整管道调用操作 |
| `publish` | `(ptr: i32, len: i32) -> i64` | `capability:messaging.queue` | 同 `Host.Publish`：按主题分组批量发布；信封的 `time` 是空串或带秒与偏移的 RFC 3339 时刻，不合文法的那一项以 `messaging.envelope.invalid_time` 不发布；`dataSchema` 两个方向都原样传递，空串或省略表示没有 |

模块不是 reactor、`xihan_abi_version` 不是 1、缺必需导出、签名不符或导入了宿主不提供的函数，加载失败 `PLUGINS_VALIDATION_005`。没有 `WatchHealth` 与 `InvokeStream`：健康只轮询，声明流式操作在握手时以 `PLUGINS_VALIDATION_004` 拒绝；未声明的操作由 `xihan_invoke` 返回 `KERNEL_NOTFOUND_001` 的失败状态。

## 快速开始

仓库示例 `samples/EchoWasmPlugin` 用 Rust 实现（目标 `wasm32-wasip1`、`cdylib`，只依赖 `serde_json` 与 `base64`，不依赖任何 XiHan 包）。下面按它的结构写一个回声插件。

### 写清单

```json
{
  "$schema": "https://spec.xihanfun.com/manifest/v1.json",
  "id": "xihan.samples.echowasm",
  "package": "EchoWasmPlugin",
  "version": "1.0.0",
  "primitives": "1",
  "stability": "experimental",
  "kind": "plugin",
  "isolation": "wasm",
  "requires": [ { "id": "kernel.plugins", "version": "1" } ],
  "contributes": {
    "pipeline": [ { "middleware": "echo-guard", "stage": "observe" } ],
    "operations": [ "echoes.create" ],
    "config": { "section": "XiHan:Echo" },
    "health": [ "echo" ]
  },
  "permissions": [ "capability:kernel.pipeline" ],
  "activation": [ "onStartup" ],
  "entry": "echo.wasm"
}
```

握手时插件要原样交回这份清单，宿主与插件目录里的文件核对。示例用 `include_str!("../plugin/xihan.manifest.json")` 把它编进模块，改清单之后要重新构建。

### 写导出

内存与读写的骨架（`src/lib.rs`，完整实现见示例）：

```rust
use serde_json::{json, Map, Value};
use std::alloc::{alloc, dealloc, Layout};

#[link(wasm_import_module = "xihan")]
extern "C" {
    fn log(level: i32, ptr: i32, len: i32);
    fn invoke(ptr: i32, len: i32) -> i64;
}

#[no_mangle]
pub extern "C" fn xihan_abi_version() -> i32 {
    1
}

#[no_mangle]
pub extern "C" fn xihan_alloc(size: i32) -> i32 {
    if size <= 0 {
        return 0;
    }
    // 对齐 1：宿主只写字节
    unsafe { alloc(Layout::from_size_align_unchecked(size as usize, 1)) as i32 }
}

#[no_mangle]
pub extern "C" fn xihan_free(ptr: i32, size: i32) {
    if ptr == 0 || size <= 0 {
        return;
    }
    unsafe { dealloc(ptr as *mut u8, Layout::from_size_align_unchecked(size as usize, 1)) }
}

/// 读宿主写入的请求并回收这块内存
fn input(ptr: i32, len: i32) -> Value {
    if ptr == 0 || len <= 0 {
        return Value::Object(Map::new());
    }
    let bytes = unsafe { std::slice::from_raw_parts(ptr as *const u8, len as usize) };
    let value = serde_json::from_slice(bytes).unwrap_or_else(|_| Value::Object(Map::new()));
    xihan_free(ptr, len);
    value
}

/// 把响应写进客体内存，以 (ptr << 32) | len 返回
fn output(value: &Value) -> i64 {
    let bytes = value.to_string().into_bytes();
    let len = bytes.len() as i32;
    let ptr = xihan_alloc(len);
    if ptr == 0 {
        return 0;
    }
    unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), ptr as *mut u8, len as usize) }
    ((ptr as i64) << 32) | (len as i64 & 0xFFFF_FFFF)
}

#[no_mangle]
pub extern "C" fn xihan_start(ptr: i32, len: i32) -> i64 {
    let _request = input(ptr, len);
    output(&json!({ "status": { "ok": true } }))
}
```

`xihan_handshake`、`xihan_configure`、`xihan_stop`、`xihan_health`、`xihan_invoke`、`xihan_handle_event` 与 `xihan_middleware` 都是同一个形状：`input` 读请求，按 `plugin.proto` 的消息组织响应，`output` 写回。操作的载荷在请求的 `payload` 字段里，是 base64 编码的 JSON。

### 构建

在示例目录执行（Windows 上也可以直接跑 `./build.ps1`）：

```bash
rustup target add wasm32-wasip1
cargo build --release --target wasm32-wasip1
cp target/wasm32-wasip1/release/echo_wasm_plugin.wasm plugin/echo.wasm
```

`plugin/` 目录里就是完整的插件：`echo.wasm` 与 `xihan.manifest.json`。

### 接进宿主

```bash
dotnet add package XiHan.Framework.Plugins.Wasm
```

装配特性、映射健康与操作端点（`Program.cs` 的骨架见[第一个应用](/getting-started/first-app)）：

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
app.MapXiHanHealthDetails();
app.MapXiHanOperations();
```

指向插件目录并授予权限与配置节：

```json
{
  "XiHan": {
    "Plugins": {
      "Wasm": {
        "Directories": [ "plugins/echo-wasm" ],
        "Grants": { "xihan.samples.echowasm": [ "capability:kernel.pipeline", "config:XiHan:Echo" ] }
      }
    },
    "Echo": { "Greeting": "hello" }
  }
}
```

把 `plugin/` 下的两个文件放到 `plugins/echo-wasm`，Windows 上先按[下文](#windows-上关闭-cet-兼容)关闭 CET 兼容，再启动应用：`POST /echoes` 带 `{"text":"hi"}` 得到带问候语与租户的回声；带 Baggage 租户 `blocked` 的调用在 Observe 阶段被中间件 `echo-guard` 短路为 `ECHOWASM_DENIED_001`；`/health/details` 里出现 `plugins.xihan.samples.echowasm`。

## 详细用法

### 消息的读写规则

宿主按严格的 UTF-8 解码客体写来的消息，每条消息整条过 JSON 文本的共同检查（孤立代理项的转义、任何一层的重复成员、不超过 64 层，未知字段里的也算）。用 protobuf 库的 proto3 JSON 写出器写的消息没有重复成员，只有错误套了 62 层以上的内部错误时才会碰到层数上限。

::: details 读不出、写不出时怎样处理
- **导出的响应**整条不合法（含非法的 UTF-8 字节序列、没过共同检查）：调用方得到 `PLUGINS_UNEXPECTED_001`（`reason` 为 `the response is not a valid JSON message`），实例按崩溃重建，不挑出读得出的字段（ADR-0345）。中间件钩子的响应同此，失败即关闭这次调用。
- **成功应答的 `payload`** 不为空却过不了 JSON 文本的共同检查（语法、64 层、合法的 UTF-8 与 Unicode、重复成员）：只让这次调用以 `PLUGINS_UNEXPECTED_001` 失败（`reason` 为 `the response payload is not valid JSON text at '<路径>'`），载荷不交给调用方，实例仍是 `Ready`，与进程外插件同一处核对（ADR-0315）。`payload` 为空表示没有响应体，不做这道检查，开了幂等的调用照常记录、回放出同样的空载荷；只有空白的不为空，照样检查（ADR-0318）。
- **插件一侧的类型化响应**写不成合法的 JSON 文本（字符串有孤立的代理项，以字节存放字符串的语言里不是合法的 UTF-8，浮点成员是 NaN，嵌套超过 64 层，有重复的成员名）：插件在本地失败，`Status.error` 为 `KERNEL_UNEXPECTED_001` + `kernel.invocation.unhandled_exception`（没有参数、不带 `inner`），`payload` 为空，不写成 U+FFFD 或转义交给宿主；宿主照常读入这个错误，实例不变（`plugin/invocation.md` §1，ADR-0318、ADR-0319）。
- **导入 `invoke`、`publish` 的请求**不是合法的 JSON 消息：以 `PLUGINS_VALIDATION_005` 应答（发布一条都不发），回调不陷阱，实例不变（ADR-0345）。
- **上下文的已登记 Baggage**（只有幂等键可能）有孤立的代理项：这次调用、投递或中间件钩子不交给插件，以 `PLUGINS_UNEXPECTED_001` 结束（`reason` 为 `baggage '<键>' has a lone surrogate and cannot be encoded as UTF-8`），中间件随之关闭调用，实例不变（ADR-0334）。
- **宿主写给插件的错误**（回调与发布的结果、中间件 `after` 阶段的 `outcome`）：文案里的孤立代理项各换成一个 U+FFFD 照写，插件不会因此陷阱，`after` 阶段拿到的仍是下游自己的失败（ADR-0339）；细节里的字符串有孤立的代理项或写出的文本没过共同检查时，这个错误不带细节、其余照写（ADR-0320）。
:::

### 回调宿主

`xihan.invoke` 与 `xihan.publish` 的语义、身份与租户规则和进程外插件的[回调](/plugins/out-of-process#回调-host-invoke-与-host-publish)相同，差别在载体：

- 权限须在清单声明且已授予，否则返回 `PLUGINS_DENIED_002`，不陷阱。回调与发布只能带当前调用的租户，带别的租户同样是 `PLUGINS_DENIED_002`（ADR-0195）。
- 回调受当前调用（宿主进入模块的那次导出调用）的截止时间与取消约束，到期返回 `KERNEL_TIMEOUT_001`；嵌套深度上限 8 层，超过返回 `PLUGINS_UNAVAILABLE_002`。回调元数据里的 `deadline` 按规范的文法严格读，读不出当作没有（仍不晚于当前调用的截止时间），不为空而读不出时宿主记一条带清单 ID 与原文长度的限频 Warning。
- 回调期间管道可能再次进入同一插件：再入在同一线程上、导入函数返回前同步完成，所以模块跨导入调用不得持有不可重入的锁。
- WASI 的 stdout / stderr 写入即丢弃（ADR-0186），日志走 `xihan.log`；环境变量只有 `XIHAN_PLUGIN_PRIMITIVES`、`XIHAN_PLUGIN_PROTOCOL_VERSIONS`、`XIHAN_PLUGIN_INSTANCE`、`XIHAN_PLUGIN_LOCALE`。

### 贡献中间件

Wasm 插件清单 `contributes.pipeline` 的每一项在对应阶段插入一个中间件，名字为 `<清单 ID>:<中间件名>`、归属为清单 ID，阶段不能是 `handle`。每次调用宿主在进入下游前后各调一次 `xihan_middleware`：

| 阶段 | 插件应答 | 宿主行为 |
| --- | --- | --- |
| before | `CONTINUE` | 合并应答里的 Baggage（未登记的键丢弃，`xihan.principal` 与 `xihan.tenant` 不可改写）后进入下游 |
| before | `SHORT_CIRCUIT` | 把应答里的失败结果写为调用结果，不进入下游；结果缺失或不是失败按 `KERNEL_VALIDATION_001` 处理 |
| after | 任意 | 只观察下游结果，动作与 Baggage 忽略 |

示例的 `echo-guard` 在 before 阶段对租户 `blocked` 应答：

```json
{
  "action": "MIDDLEWARE_ACTION_SHORT_CIRCUIT",
  "outcome": { "ok": false, "error": { "code": "ECHOWASM_DENIED_001", "messageKey": "echowasm.tenant.blocked" } }
}
```

中间件只看得到元数据、操作 ID 与结果，看不到也改不了载荷，需要载荷的逻辑写成操作。每次钩子调用的时限是 `MiddlewareTimeoutMilliseconds`（缺省 100 毫秒）。钩子失败时调用随之失败（失败即关闭），码与操作调用的同一种失败相同：陷阱或返回 `0` 是 `PLUGINS_UNEXPECTED_002`，超时是 `KERNEL_TIMEOUT_001`，响应读不出是 `PLUGINS_UNEXPECTED_001`，这三种插件都按崩溃重建（ADR-0355）；插件退避重建中或已停止时是 `PLUGINS_UNAVAILABLE_001`。安全相关的阶段不能失败即放行。

排序按[执行管道](/startup/pipeline)的规则：每个中间件登记在所在阶段（基准位置是阶段末尾），清单项的 `before` / `after` 每一项先按本插件 `contributes.pipeline` 里的中间件名解析，否则原样作为管道里的中间件名，即另一个插件的 `<清单 ID>:<middleware>` 或只登记一次的宿主中间件类型全名。目标未登记、有歧义或跨阶段为 `KERNEL_PIPELINE_003`，成环为 `KERNEL_PIPELINE_001`：配置阶段发现的插件在宿主构建或打印管道时报出，运行期 `LoadAsync` 的插件在加载时报出、整个插件不登记。

中间件随插件的运行期加载与卸载进出管道：

- 运行期 `LoadAsync`：中间件与代理操作、声明的权限码一次登记，全进或全不进；加载成功之后开始的调用经过它的中间件。
- `UnloadAsync`：先把中间件撤出管道，再撤回操作与权限码、停止插件。已经进入管道的调用按进入时的管道走完。
- 宿主或别的插件的中间件以次序约束引用了它（比如宿主中间件声明 `After(类型全名, "xihan.samples.echowasm:echo-guard")`）时，卸载被拒（`KERNEL_PIPELINE_003`）、什么都不撤，先撤回引用方。
- 卸载之后可以直接再加载同一插件，中间件按同样的排序规则就位，不用重启宿主。

### 沙箱边界

每个插件一个实例，调用串行，并发到达的调用排队，排队时间计入截止时间：

> 图：每个 Wasm 插件一个沙箱实例：资源上限由宿主配置，对外只有宿主映射的目录与三个受权限约束的导入，越界即陷阱并按崩溃重建

| 边界 | 配置键（`XiHan:Plugins:Wasm`） | 缺省 |
| --- | --- | --- |
| 线性内存 | `MemoryLimitBytes` | 64 MiB |
| 每个表的元素数（`table.grow` 超过即增长失败） | `MaxTableElements` | 100000 |
| Wasm 栈 | `StackLimitBytes` | 1 MiB |
| CPU 截止的粒度（epoch 间隔） | `EpochIntervalMilliseconds` | 10 毫秒 |
| 生命周期调用与没有截止时间的调用 | `CallTimeoutSeconds` | 30 秒 |
| 中间件钩子 | `MiddlewareTimeoutMilliseconds` | 100 毫秒 |

CPU 按 epoch 中断强制截止：操作与事件用调用上下文的剩余时间（没有时取 `CallTimeoutSeconds`），中间件用 `MiddlewareTimeoutMilliseconds`，生命周期调用用 `CallTimeoutSeconds`。

还没轮到就到了截止时间的调用不进插件，以 `KERNEL_TIMEOUT_001` 结束，实例不重建。轮到时扣掉已经等过的时间，但至少给 1 秒（不超过原来的时限），免得正常的调用刚开始就被中断。中间件钩子同样计：并发高时排队容易超过缺省的 100 毫秒，调用随之失败，这时调大 `MiddlewareTimeoutMilliseconds`。

- **网络**：没有。`net.outbound:` 永不授予，声明了即加载失败；需要访问外部服务的逻辑经 `xihan.invoke` 回调宿主操作完成。
- **文件系统**：只有预开放目录。`Mounts:<清单 ID>:<客体路径>` 把客体路径映射到宿主目录，清单的 `fs.read:` / `fs.write:` 只有映射了才算授予，没有映射时加载以 `PLUGINS_DENIED_001` 拒绝。
- **配置与绑定**：清单声明并授予的配置节与资源绑定随 `xihan_configure` 下发，核对规则与进程外插件相同，见[配置节](/plugins/out-of-process#配置节)与[资源绑定](/configuration/bindings#下发给插件的绑定)。

全部键、类型与取值范围见[包参考](/packages/plugins-wasm#配置)。

### 失败与重建

| 情形 | 结果 |
| --- | --- |
| 陷阱、导出返回 `0` | 插件 `Failed`（`PLUGINS_UNEXPECTED_002`，细节只写陷阱种类，原文进日志），按 1 秒起翻倍、上限 60 秒退避重建实例，重建后的握手声明必须与首次一致 |
| 调用执行中超过截止时间 | 调用方得到 `KERNEL_TIMEOUT_001`，实例按崩溃重建 |
| 排队时就到了截止时间 | 不进插件，调用方得到 `KERNEL_TIMEOUT_001`，实例不重建（ADR-0401） |
| 内存超过上限 | `memory.grow` 失败或陷阱，按崩溃重建 |
| 回调嵌套超过 8 层、客体内存分配失败 | `PLUGINS_UNAVAILABLE_002`，实例不变 |
| 启动阶段失败（组装 `Configure` 请求、`xihan_configure`、`xihan_start`） | 插件 `Failed`，按退避重建实例、计入重启次数；运行期加载的失败照样返回给调用方（ADR-0337） |
| 退避期间 | 调用与投递 `PLUGINS_UNAVAILABLE_001`，不绕过退避提前重建；改正配置之后在下一次退避结束时恢复 |
| 重建次数在 `RestartWindowSeconds` 内达到 `RestartLimit` | 停在 `Failed`，后台不再重试；之后的调用与投递是 `PLUGINS_UNAVAILABLE_001`、不再重建实例，直到卸载再加载 |
| 发现时清单不合法、权限未授予或未映射、模块文件不存在 | 不实例化，插件以 `Failed` 登记，不重试 |

懒激活（只写 `onOperation:` / `onEvent:`）的插件在握手后丢弃实例，首次调用时再实例化，那次失败由下一次调用再试。`WasmPluginHost.FindStatus(清单 ID)` 返回 `Maybe<WasmPluginStatus>`（未加载时无值）：状态、ABI 版本、协议版本、重建次数、是否懒激活。宿主为每次调用插件的操作与每次事件投递记一条 Span `xihan.plugin.invoke`（标签 `xihan.plugin.id`），见[日志与可观测性](/common/observability#内核发出什么)。

### Windows 上关闭 CET 兼容

::: warning 宿主的可执行项目必须设 `CETCompat=false`
wasmtime 处理陷阱时改写线程上下文，与 Windows 用户态影子栈（CET）冲突；.NET 的 apphost 默认开启 CET 兼容，影子栈强制时第一次陷阱就让整个进程 fail-fast（退出码 `0xC0000409`），到不了宿主的崩溃处理。宿主应用、测试项目与跑一致性套件的项目都要设：

```xml
<PropertyGroup>
  <CETCompat>false</CETCompat>
</PropertyGroup>
```

`WasmPluginHost` 创建时检测进程的影子栈策略，强制时以 `PLUGINS_UNAVAILABLE_003` 抛出 `FrameworkException`。Linux 与 macOS 不受影响。
:::

### 能力边界

- ABI v1 只有核心模块：不支持组件模型 / WIT，不支持流式操作，每插件一个实例、不并发。
- 事件订阅与进程外插件相同（竞争或广播，至少一次投递，处理器须幂等；`HandleEventRequest.mode` 带这次投递的方式）。
- 包不兼容 Native AOT（wasmtime 原生绑定与 protobuf 未声明 AOT 兼容）。

## 进阶与大型项目

- **资源配额**：按插件的实际需要压低 `MemoryLimitBytes` 与 `CallTimeoutSeconds`，上限是给失控的插件准备的，不是给正常负载的；`MiddlewareTimeoutMilliseconds` 计入每一次经过该阶段的调用，中间件里只做元数据上的判断。这几项是整个宿主的设置，对所有 Wasm 插件生效。
- **最小权限**：不可信插件只授予它需要的 `capability:`，文件映射只给专用目录、能只读就 `fs.read:`；插件主体回调宿主时只授予它要调用的那些操作的权限码。
- **串行的吞吐**：每个插件一个实例、调用串行，排队时间计入截止时间。热点操作不要放进 Wasm 插件，或者把它拆成多个插件。
- **版本治理**：清单编进模块、与目录里的文件核对，换版本时模块与清单一起换，再 `UnloadAsync` + `LoadAsync`；有别的中间件以次序约束引用它时先撤回引用方。
- **监控**：插件的 `xihan.log` 进宿主日志（来源 `plugins.<清单 ID>`），健康条目 `plugins.<清单 ID>`，重建次数在 `FindStatus` 的快照里；陷阱的原文只在日志里。

## 扩展与二次开发

- **用别的语言写**：任何能产出 WASI preview 1 reactor 模块的语言都可以，按上面的导出与导入表实现。导出、导入与签名的机器可读版本是规范仓库的共同向量 `conformance/vectors/plugin/wasm-exports.json`。规范与各语言实现的关系见[语言中立规范与多语言 SDK](/concepts/language-neutral)。
- **验证 ABI**：测试项目继承 `Plugins.Conformance` 的 `WasmPluginConformance`，给出 `PluginDirectory`，按需覆写 `ConfigurationJson`、`SampleRequests`、`ExcludedOperations` 与 `TrapOperation`（套件借它验证陷阱后重建、握手一致），见[一致性套件与门禁](/testing/conformance)。
- **需要网络或原生库**：改写成[进程外插件](/plugins/out-of-process)，用多语言 SDK（如 [Rust](/sdks/rust)、[Go](/sdks/go)）。

## 常见问题

### Windows 上第一次陷阱整个进程就退出了

退出码是 `0xC0000409` 时，是宿主项目没有设 `CETCompat=false`，见[上文](#windows-上关闭-cet-兼容)。测试项目与跑一致性套件的项目也要设。

### 加载报 `PLUGINS_VALIDATION_005`

模块不合 ABI：常见的是用 `cargo build` 默认的 bin 目标产出了导出 `_start` 的命令式模块（要 `crate-type = ["cdylib"]`），或缺了某个必需导出、签名不符、导入了 `xihan` 与 WASI 之外的函数。`WasmPluginConformance` 的 `Module_ExportsFollowTheAbi` 能逐项指出。

### 插件里能不能发 HTTP 请求

不能，沙箱没有网络，`net.outbound:` 永不授予。把外部调用写成宿主的操作，插件经 `xihan.invoke` 回调；或者把插件做成进程外插件。

### 调用总是超时

每个插件的调用串行，并发到达的调用排队，排队时间也计入截止时间。看是不是有慢操作堵住了后面的调用；CPU 密集的操作会在截止时间被 epoch 中断，实例随之重建。

## 延伸阅读

- 包参考：[Plugins.Wasm](/packages/plugins-wasm)、[Plugins.Protocol](/packages/plugins-protocol)、[Plugins.OutOfProcess](/packages/plugins-outofprocess)、[Conformance](/packages/conformance)
- 相关章节：[隔离级别与清单](/plugins/overview)、[进程外插件](/plugins/out-of-process)、[执行管道](/startup/pipeline)、[一致性套件与门禁](/testing/conformance)
- 规范：RFC-0018《Wasm 插件 ABI》
- 官方文档：[WebAssembly](https://webassembly.org/)、[Wasmtime](https://docs.wasmtime.dev/)、[WASI](https://wasi.dev/)
- 下一步：[应用清单与 xihan pack](/deployment/pack)讲怎样把应用打成镜像与部署产物
