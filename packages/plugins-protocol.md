来源：https://framework.docs.xihanfun.com/packages/plugins-protocol

# XiHan.Framework.Plugins.Protocol

插件协议 `xihan.plugin.v1`（RFC-0017）的 .NET 类型：端点与握手行、版本协商、环境变量名、`PLUGINS_*` 错误码与消息键。进程外宿主、Wasm 宿主与插件一致性套件共用它，应用通常不直接引用。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Plugins.Protocol` |
| 环层 | Ring 3（实现） |
| 能力 | — |
| 特性入口 | —（两个插件宿主特性登记它的消息目录） |
| 配置节 | — |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Messaging.Abstractions`、`XiHan.Framework.Localization.Abstractions`；`Google.Protobuf`、`Grpc.Core.Api`（`Grpc.Tools` 只在构建期） |
| AOT | 不兼容（`Google.Protobuf` 的描述符反射未声明裁剪兼容） |
| 稳定性 | Preview |

## 概念

协议在两个方向各有一个 gRPC 服务：`service Plugin` 由宿主调用插件，`service Host` 由插件回调宿主。进程外插件经本机 gRPC 承载它，Wasm 插件把同一套消息按 proto3 JSON 经导出函数与线性内存传递。本包是两种载体共用的那一层：

> 图：协议 xihan.plugin.v1 两个方向各一个服务；本包放两个宿主共用的协议常量、端点文法、错误码与生成的消息类型

协议消息与 gRPC 桩由规范里的同一份 `spec/plugin/plugin.proto` 在构建期生成，生成的类型是 `internal`，不进公开面。握手核对（`HandshakeValidator`）、上下文与 `InvocationMetadata` 的映射、`Error` / `Result` 与协议状态的映射、消息信封映射、代理操作描述符、插件贡献的登记（清单声明的权限码与代理操作一次登记，ADR-0080）这些载体无关的部分也在本包，经 `InternalsVisibleTo` 只给 `Plugins.OutOfProcess`、`Plugins.Wasm`、`Plugins.Conformance` 使用。

公开的只有协议常量与端点类型：写 .NET 宿主扩展、诊断工具或测试时用它们解析握手行、协商版本、按错误码判断插件失败。

| 要做的事 | 用不用本包 |
| --- | --- |
| 应用加载插件 | 不直接引用，[Plugins.OutOfProcess](./plugins-outofprocess) 或 [Plugins.Wasm](./plugins-wasm) 会带上它 |
| 按错误码区分插件失败（如把 `PLUGINS_UNAVAILABLE_001` 当作可重试） | 引用本包，用 `PluginErrors` 的常量，不手写字符串 |
| 握手行检查、端点解析等诊断工具 | 用 `PluginEndpoint` 与 `PluginProtocol` |
| 用 .NET 写进程外插件 | 不需要，从 `plugin.proto` 生成自己的桩即可（见 `samples/EchoPlugin`） |
| 用别的语言写插件 | 用对应语言的 SDK，见[语言中立规范与多语言 SDK](/concepts/language-neutral) |

## 快速开始

```bash
dotnet add package XiHan.Framework.Plugins.Protocol
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。本包没有特性入口；`OutOfProcessPluginsFeature` 与 `WasmPluginsFeature` 在 `Configure` 时登记它的消息目录 `PluginMessages.Catalog`（目录名 `plugins.protocol`，10 种区域各一个文件）。

解析插件写到 stdout 的握手行、读写回调端点列表、协商版本：

```csharp
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Handshake;

if (PluginEndpoint.TryParseHandshakeLine("xihan-plugin/1 tcp 127.0.0.1:50123", out var endpoint))
{
    Console.WriteLine($"{endpoint.Network} {endpoint.Address}");
}

// 非回环的 TCP 地址与 127.1 这样的简写都不是合法端点
Console.WriteLine(PluginEndpoint.TryParseHandshakeLine("xihan-plugin/1 tcp 10.0.0.5:50123", out _));
Console.WriteLine(PluginEndpoint.TryParseHandshakeLine("xihan-plugin/1 tcp 127.1:50123", out _));

// 宿主回调端点列表：按偏好排序，插件取第一个自己能连的
if (PluginEndpoint.TryParseList(@"npipe \\.\pipe\xihan-host-1f3a;tcp 127.0.0.1:50123", out var hosts))
{
    Console.WriteLine(hosts[^1]);
}

// 生成一行握手行与一个端点列表
var line = new PluginEndpoint(PluginEndpoint.Tcp, "127.0.0.1:50123").ToHandshakeLine();
var list = PluginEndpoint.FormatList([new PluginEndpoint(PluginEndpoint.Unix, "/tmp/xihan-1f3a/host.sock"), new PluginEndpoint(PluginEndpoint.Tcp, "127.0.0.1:50124")]);

// 取双方都支持的最高版本；没有交集为无值
var negotiated = PluginProtocol.Negotiate(PluginProtocol.SupportedVersions, [1u, 2u]);
Console.WriteLine(negotiated.HasValue);
```

按错误码区分插件不可用与业务失败：

```csharp
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Primitives;

static bool IsTransient(Error error)
    => error.Code is PluginErrors.Unavailable or PluginErrors.Crashed;
```

## 详细用法

### 主要类型

| 类型 | 说明 |
| --- | --- |
| `Handshake.PluginEndpoint` | 本机 gRPC 端点：`Network`（常量 `Unix`、`Tcp`、`NamedPipe`，即 `unix` / `tcp` / `npipe`）与 `Address`。`TryParseHandshakeLine` 解析握手行（前缀 `HandshakeLinePrefix`，即 `xihan-plugin/1`），`TryParse` 解析单个端点 `<network> <address>`，`TryParseList` / `FormatList` 读写 `XIHAN_PLUGIN_HOST_ADDRESS` 的端点列表（以 `ListSeparator` 即 `;` 分隔、按偏好排序），`ToHandshakeLine()` 生成握手行 |
| `PluginProtocol` | 协议版本 `Version`（`1`）与 `SupportedVersions`、版本协商 `Negotiate`（返回 `Maybe<uint>`）、会话元数据键 `SessionMetadataKey`（`xihan-plugin-session`）、错误码尾部元数据键 `ErrorCodeTrailer`（`xihan-error-code`）、六个环境变量名 |
| `PluginErrors` | 进程外与 Wasm 载体共用的 `PLUGINS_*` 错误码常量 |
| `PluginMessages` | 对应的消息键常量与消息目录 `Catalog`（`CatalogName` 为 `plugins.protocol`）；含插件运行时与宿主共用的键（`spec/plugin/invocation.md` §8），如 `EventUnsubscribed`（`plugins.event.unsubscribed`）、`HostUnavailable`（`plugins.host.unavailable`），宿主要有它们的目录才翻译得出插件转来的错误 |

端点的文法：地址是一个或多个非空白字符（空白与 .NET 正则的 `\s` 相同）；`tcp` 只接受写法固定的回环地址加端口：`127.0.0.0/8` 的点分十进制且不带前导零，或 `[::1]`，端口 1–65535、不带前导零；列表里的地址不得含 `;`。

`PluginProtocol` 的环境变量常量（宿主启动进程外插件时设置，Wasm 宿主只给其中四个）：

| 常量 | 环境变量 | Wasm |
| --- | --- | --- |
| `ProtocolVersionsVariable` | `XIHAN_PLUGIN_PROTOCOL_VERSIONS` | 有 |
| `PrimitivesVariable` | `XIHAN_PLUGIN_PRIMITIVES` | 有 |
| `SessionVariable` | `XIHAN_PLUGIN_SESSION` | — |
| `HostAddressVariable` | `XIHAN_PLUGIN_HOST_ADDRESS`（一个或多个端点，`;` 分隔） | — |
| `InstanceVariable` | `XIHAN_PLUGIN_INSTANCE` | 有 |
| `LocaleVariable` | `XIHAN_PLUGIN_LOCALE` | 有 |

### 错误码

全集见规范 `spec/conventions/error-codes.md`：

| 常量 | 错误码 | 含义 |
| --- | --- | --- |
| `InvalidSource` | `PLUGINS_VALIDATION_001` | 插件清单、种类或隔离级别不合法，或缺少 `entry`，或进程外插件的清单写了 `contributes.pipeline`（只有 Wasm 插件能贡献中间件） |
| `InvalidHandshake` | `PLUGINS_VALIDATION_003` | 握手行不合法，或协议版本没有交集 |
| `HandshakeMismatch` | `PLUGINS_VALIDATION_004` | 握手响应与清单不一致：原语层版本、清单字段、未声明或重复的操作 / 健康项 / 订阅（同一主题与类型以两种方式各声明一次也算重复）、订阅方式 `mode` 不是空 / `competing` / `broadcast`，重启后的声明与首次不同 |
| `InvalidModule` | `PLUGINS_VALIDATION_005` | Wasm 模块不合法（不是 reactor、ABI 版本不支持、缺少必需导出或签名不符、导入了宿主不提供的函数） |
| `NotFound` | `PLUGINS_NOTFOUND_001` | 插件目录、清单或可执行文件不存在，或插件未加载 |
| `PermissionDenied` | `PLUGINS_DENIED_001` | 插件声明的权限，或清单要读的配置节与绑定（`config:`、`binding:`）未被宿主授予 |
| `CallbackDenied` | `PLUGINS_DENIED_002` | 插件回调的会话令牌无效，所需权限未在清单声明、未被授予，或带的租户不是宿主交给插件的租户（ADR-0195） |
| `AlreadyLoaded` | `PLUGINS_CONFLICT_001` | 同一清单 ID 的插件已加载 |
| `Unavailable` | `PLUGINS_UNAVAILABLE_001` | 插件未就绪、正在停止、已退出、退避重启中或不可达 |
| `ResourceExhausted` | `PLUGINS_UNAVAILABLE_002` | Wasm 沙箱资源不足：回调嵌套超限、客体内存分配失败 |
| `HostUnsupported` | `PLUGINS_UNAVAILABLE_003` | 宿主进程不满足载体要求：Windows 强制用户态影子栈时 Wasm 陷阱会终止进程 |
| `Timeout` | `PLUGINS_TIMEOUT_001` | 握手、配置、启动或停止超时 |
| `Unexpected` | `PLUGINS_UNEXPECTED_001` | 配置、启动、停止或调用时发生未预期的失败；清单声明的绑定读不出、超过大小上限或下发前的核对不合，配置节有孤立的代理项，`Configure` 请求超过总上限；插件交回的应答载荷不是合法的 JSON 文本；要写给插件的已登记 Baggage 值有孤立的代理项（ADR-0334） |
| `Crashed` | `PLUGINS_UNEXPECTED_002` | 插件进程异常退出，或 Wasm 实例陷阱、导出函数返回 0 |

`PLUGINS_UNAVAILABLE_003` 是配置错误，以 `FrameworkException` 抛出、不本地化；其余错误以 `Result` 返回，文案按调用方区域翻译。宿主以 gRPC 状态拒绝回调（令牌无效为 `Unauthenticated`、权限不足为 `PermissionDenied`）时，尾部元数据 `xihan-error-code` 带 `PLUGINS_DENIED_002`；业务失败在响应的 `Status` 里。进程内宿主有自己的一组错误码常量，见 [Plugins.InProcess](./plugins-inprocess#错误码)。

### 两个载体共用的规则

下面几处核对在本包实现，进程外与 Wasm 结论相同（ADR-0292、ADR-0293、ADR-0315、ADR-0334、ADR-0339）：

- **写给插件的元数据**：代理操作的调用、投递与 Wasm 中间件的钩子交给载体之前核对上下文里已登记的 Baggage，有孤立的代理项（只有幂等键可能带着）即这一次不交给插件，`PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`id` 为清单 ID，`phase` 为操作 ID、`event` 或中间件名，`reason` 为 `baggage '<键>' has a lone surrogate and cannot be encoded as UTF-8`），不启动进程、不取实例，插件照常服务、不计入重启；有 Idempotency 阶段的宿主先在那里以 `CACHING_VALIDATION_001` 拒绝（`plugin/invocation.md` §2）。
- **写给插件的错误**：`Error` 的文案（`text`，含内部错误的）里的孤立代理项各换成一个 U+FFFD 写出（成对的照抄，长度不变），`code`、`message_key`、`details` 与 `inner` 照写；进程内的 `Error` 与日志仍是原文（`plugin/invocation.md` §3）。
- **核对插件交回的应答**：成功应答的载荷不为空时先过内核 `JsonText.FindProblem` 的共同检查，没过即 `PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`phase` 为操作 ID，`reason` 为 `the response payload is not valid JSON text at '<路径>'`），载荷不交出；核对在 `xihan.plugin.invoke` Span 之内，不按崩溃处理。幂等回放做同一道检查，没过返回 `KERNEL_VALIDATION_001`。空的载荷表示没有响应体，不查，回放时原样包回同样的空载荷；只有空白的载荷照样检查（ADR-0318）。
- **组装 `Configure` 请求**：清单声明的配置节先写成 JSON，键或值里有孤立的代理项即不发（`reason` 为 `the configuration has a lone surrogate and cannot be encoded as UTF-8`）；再按清单的顺序逐个绑定核对有没有、类型与属性，都合格之后整个请求按 protobuf 二进制编码不超过 2097152 字节；下发的 `type` 总是清单声明的类型。不合即不发，`PLUGINS_UNEXPECTED_001` + `plugins.process.failed`（`phase` 为 `configure`），`reason` 是只带绑定名、类型名与上限的固定英文文本（全文见[资源绑定](/configuration/bindings#下发给插件的绑定)），并记一条 Error 日志。
- **读插件写来的信封**：`time` 是空串或带秒与偏移的 RFC 3339 时刻（原语层 `TimestampText` 的文法），读成 UTC；不合文法即那一项 `MESSAGING_VALIDATION_002` + `messaging.envelope.invalid_time`（参数 `time` 是原文），其余属性不合法时是 `messaging.envelope.invalid`。写给插件的信封是 UTC、七位小数、`+00:00`，没有时间写空串。

## 进阶与大型项目

- **按错误码做运维判断**：`PLUGINS_UNAVAILABLE_001` 与 `PLUGINS_UNEXPECTED_002` 是插件暂时不可用，调用方可以退避重试；`PLUGINS_VALIDATION_*` 与 `PLUGINS_DENIED_001` 是部署或授权错误，重试无用，告警给运维。把 `PluginErrors` 的常量用在告警规则与重试策略里，不手写字符串。
- **协议版本**：宿主按 `SupportedVersions` 与插件协商最高的共同版本，插件的运行时在握手时给出自己支持的版本集合，没有交集即 `PLUGINS_VALIDATION_003`；协议大版本体现在 protobuf 包名 `xihan.plugin.v1` 里。
- **会话令牌**：令牌只对一次进程有效，两个方向都按常数时间比较；写诊断工具时不要把令牌写进日志。

## 扩展与二次开发

- 本包没有可替换的服务：协议的映射与核对是 `internal`，由两个宿主共用，保证载体之间行为一致。
- 新的载体或新的宿主语言按规范仓库的 `plugin/*.md` 与共同向量实现，用 `Plugins.Conformance` 或 `xihan-conformance plugin` 核对，见[一致性套件与门禁](/testing/conformance)。
- 各语言插件 SDK 见 [Go](/sdks/go)、[TypeScript](/sdks/typescript)、[Rust](/sdks/rust)、[Java](/sdks/java)、[Python](/sdks/python)、[PHP](/sdks/php)。

## 常见问题

### 为什么拿不到生成的 protobuf 消息类型

生成的类型是 `internal`，不属于公开面，协议的映射与核对都在宿主内部完成。需要消息类型的代码（如用 .NET 手写插件）自己从 `plugin.proto` 生成桩。

### `PluginEndpoint.TryParseHandshakeLine` 为什么拒绝 `localhost`

`tcp` 端点只接受写法固定的回环地址，主机名要解析、可能落到非回环地址，不合规范的文法。插件监听 `127.0.0.1` 或 `[::1]` 并按这个写法输出握手行。

### 插件的错误文案为什么显示成消息键

宿主没有登记插件运行时共用键的目录。两个宿主特性会自动登记 `PluginMessages.Catalog`；不用特性、自己组装宿主时要 `AddMessageCatalog(PluginMessages.Catalog)`。插件自己的消息键由它在握手时发来的目录翻译。

## 延伸阅读

- 相关章节：[隔离级别与清单](/plugins/overview)、[进程外插件](/plugins/out-of-process)、[Wasm 插件](/plugins/wasm)
- 包参考：[Plugins.OutOfProcess](./plugins-outofprocess)、[Plugins.Wasm](./plugins-wasm)、[Conformance](./conformance#plugins)
- 规范：RFC-0017《进程外插件协议》、RFC-0018《Wasm 插件 ABI》
- 官方文档：[gRPC](https://grpc.io/docs/)、[Protocol Buffers 的 JSON 映射](https://protobuf.dev/programming-guides/json/)
