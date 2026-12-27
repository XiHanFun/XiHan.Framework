来源：https://framework.docs.xihanfun.com/concepts/language-neutral

# 语言中立规范与多语言 SDK

这一页讲「先写语言中立的规范，再让各语言的实现去符合它」这种做法：它和只发一份接口描述文件、或者每种语言各写一个相似的框架有什么不同，解决什么问题，代价在哪里；以及本框架怎样组织 XiHan Spec、一致性测试与各语言 SDK，什么时候需要别的语言、别的语言怎样接进 .NET 宿主。读完你能判断自己的项目要不要碰规范与 SDK，要碰的话从哪里开始。

## 是什么

**语言中立规范**把一套框架或协议里「各实现必须一致」的部分写成与编程语言无关的文本：值怎样编码成字节、名字按什么文法推导、一次调用经过哪些步骤、出错时返回什么。每种语言的实现照着它写，再用同一套测试证明自己符合。

一份完整的规范通常有四样东西：

- **规范性文本**：用分级的用语写清每条规则的约束力。「必须」「不得」是硬性要求；「应当」是推荐，有站得住的理由可以不照做；「可以」是任选。这套分级来自 IETF 的 RFC 2119，绝大多数网络协议都这样写。
- **接口描述**：用接口描述语言（IDL）写出机器可读的形状，比如 protobuf 的 `.proto` 描述 gRPC 消息，JSON Schema 描述 JSON 文档。它们能生成各语言的代码，但只说「长什么样」，不说先后、超时、出错这些语义，所以要和规范性文本配合。
- **一致性测试**：把规则写成可执行的检查。输入与期望输出确定的规则写成数据文件，叫**向量**，各实现在自己的单元测试里逐条回放；要有对端才能核对的行为写成**黑盒运行器**，它扮演对端，从进程外面驱动被测的实现。
- **参考实现**：一个完整的实现，证明规范写得出、跑得通，也用来算出向量的期望值。参考实现与规范不一致时，以规范为准。

> 图：规范先写下语义、线上格式与一致性向量，各语言实现以子模块引用同一份规范，回放向量、跑同一个黑盒运行器来证明自己符合

让多种语言「行为一致」，常见的有三种做法：

| 做法 | 各语言之间靠什么一致 | 常见的问题 |
| --- | --- | --- |
| 只发一份接口描述文件，各语言生成代码 | 消息的形状 | 形状一致，行为各写各的：超时、重试、错误怎样表达都可能不同 |
| 每种语言各写一个风格相似的框架 | 文档里的约定与作者的自觉 | 细节慢慢分叉，出了分歧说不清谁对谁错 |
| 先写规范，各实现通过同一套一致性测试 | 写下来的语义，加上可执行的检查 | 写规范、维护测试的成本 |

HTTP、gRPC、OpenTelemetry、CloudEvents、Model Context Protocol 走的都是第三种：规范独立于任何一种语言，每种语言各有实现。

## 解决什么问题

- **跨语言的行为可以核对**：同一个操作在 Go 和 .NET 里推导出同一条路由、同一个错误码，不是「看起来差不多」，而是同一份向量都回放通过。
- **参考实现的偶然行为不会变成事实标准**：没写进规范的细节，别的实现不必模仿；写进规范的细节，参考实现自己也得遵守。
- **设计决定有据可查**：公开契约先写提案、再记决策、再写代码，回头能查到每条规则为什么这样定。
- **新语言有明确的门槛**：要实现哪些规范文件、回放哪些向量、通过哪些运行器用例，都列在清单里，做完就算符合。
- **对接方不必读源码**：写插件、写客户端的人读规范与向量，就知道线上该收什么、发什么。

## 优点与代价

| 优点 | 代价 |
| --- | --- |
| 各语言的行为一致，而且可以证明 | 改一条公开契约要先改规范，比直接改代码慢 |
| 规范、实现、向量互相校验，偏差早暴露 | 规范与各实现要一起维护，需要门禁核对它们没有脱节 |
| 各实现可以按本语言的习惯设计 API，只在行为上一致 | 规范要写得精确，措辞的成本高 |
| 第三方可以独立写实现 | 向量与运行器覆盖不到的行为，仍可能分叉 |
| 规范独立定版，实现各自钉住一个版本 | 每个实现都要跟进规范的版本，语言越多，跟进的工作越多 |

## 适用与不适用

适合：

- 同一套约定要在多种语言里成立：插件协议、跨语言服务之间的错误与上下文传播。
- 契约要长期稳定，并且被你不认识的人依赖：线上格式、协议映射、清单格式。
- 已经有、或者预期会有多个实现。

不适合：

- 只有一种语言、一个团队、只在内部使用的应用代码，写规范的成本收不回来。
- 设计还在快速试错：先用代码试出形状，稳定之后再写进规范。
- 只需要消息形状一致、行为完全由一方掌控的场景，一份接口描述文件就够了。

## 怎么取舍

- **只把互通必需的部分写成规范性**：线上编码、名字的文法、步骤的先后、错误的表达，各实现必须一致；API 长什么样、包怎样布局、日志用什么库，留给各语言自己决定。规定行为，不规定名字。
- **能写成数据的规则写成向量**：文法、换算、编码、判定表这类输入输出确定的规则写成 JSON 向量；要有对端才能核对的协议行为写成黑盒运行器的用例；要有真实后端（数据库、消息代理）才能核对的，留给实现一侧的一致性套件。
- **期望值由程序算出**：向量的期望值不手算，也不取被测实现自己的输出，否则测试只是拿同一个错误和自己比。
- **规范独立定版**：规范用自己的语义化版本，实现钉住某个标签，只对那个版本负责；只增的修订让同一大版本里的实现照常互通。
- **接口描述与文字各管一半**：`.proto`、JSON Schema 管形状，文字管语义，两者在规范里互相引用。

## 本框架怎么落地

### XiHan Spec

本框架的本体是一份语言中立的规范 XiHan Spec，放在独立仓库 [XiHanFun/framework-spec](https://github.com/XiHanFun/framework-spec)，正文用中文写，以 git 子模块的形式进入每个实现：XiHan.Framework 放在 `framework/spec`，各语言 SDK 放在 `spec/`。规范按主题分目录：

| 目录 | 管什么 |
| --- | --- |
| `rfcs/` | 提案与已采纳的 RFC |
| `conventions/` | 规范用语、术语表，以及包 ID、能力 ID、操作 ID、错误码、Baggage 键的文法 |
| `manifest/` | 清单 `xihan.manifest.json` 的 JSON Schema |
| `plugin/` | 进程外插件协议 `plugin.proto` 与握手、生命周期、调用的规则，以及 Wasm 载体 |
| `protocol/` | HTTP、gRPC、MCP、CloudEvents、入站 Webhook、命令行的映射 |
| `packaging/` | 应用清单 `xihan.app.json` 与 `xihan pack` 的产物 |
| `provider/` | 远程 Provider 的通用规则与各能力的操作集 |
| `migration/` | `xihan migrate` 的约定与规则集 |
| `conformance/` | 一致性档表、向量与黑盒运行器 |

规范也约束 .NET 自己：公开契约先在 `rfcs/` 写提案，评审通过后在框架仓库的 `plans/adr/` 记一条架构决策，再把实现与一致性向量一起合并；没有 RFC 的公开契约变更不合并。规范用语与 RFC 2119 的关键词一一对应（`conventions/normative-language.md`）。哪些内容是规范性的、哪些留给各语言，以及版本规则，见[规范与多语言](/appendix/spec#规范性与信息性)。

### 一个操作 ID，各协议上的样子

协议映射是规范性的：操作 ID 一旦定下，它在每种协议上的名字与失败的形态也就定了，任何实现的协议适配器都必须推导出同样的结果。以 `orders.create` 为例，失败以校验错误为例：

| 载体 | 调用 | 校验失败时 |
| --- | --- | --- |
| HTTP | `POST /orders`，成功为 201 | 400，RFC 9457 Problem Details：`type` 为 `urn:xihan:error:<错误码>`，扩展字段 `code` 与 `traceId` |
| gRPC | 服务 `Orders` 的方法 `Create` | 状态 `InvalidArgument`，尾部元数据 `xihan-error-code` 带错误码 |
| MCP | tool `orders_create` | 结果带 `isError: true`，文本为 `<错误码>: <文案>` |
| 命令行 | `orders create`，等价于 `invoke orders.create` | 退出码 2，stderr 写一行带 `code` 的 JSON |

推导规则在规范的 `conventions/operation-ids.md`，各协议的细节在 `protocol/` 下对应的文件。.NET 一侧怎样声明操作见[操作契约](/web/operations)，各协议本身见 [REST 与 OpenAPI](/concepts/rest-openapi)、[gRPC](/concepts/grpc) 与 [MCP](/concepts/mcp)。

### 一致性：向量与黑盒核对

一致性分两层：

- **向量**：`conformance/vectors/` 下按主题分目录的 JSON 文件。各实现在自己的测试里逐条回放，再用一个覆盖测试按档表 `conformance/profiles.json` 核对：认领的档要求的每个向量，要么被回放，要么逐条写明理由列为缺口。.NET 一侧由 `XiHan.Framework.Testing.Workspace` 的 `SpecVectors` 读取向量，架构测试 `SpecVectorCoverageTests` 做覆盖核对。
- **黑盒核对** `xihan plugin verify`：与被测语言无关，以宿主的身份启动任意语言写的进程外插件，逐个用例核对握手、会话令牌、调用次序、事件投递与停止。插件作者在 CI 里用 `xihan plugin verify --dir <插件目录>` 跑它。规范仓库的 Go 运行器 `xihan-conformance` 用例相同，六个 SDK 的 CI 现在用的是它。

要有运行中的存储或代理才能核对的行为（缓存的一致性、消息的投递与死信等）不在向量里，由 .NET 各子系统的一致性套件覆盖，见[一致性套件与门禁](/testing/conformance)。

实现按**一致性档**认领责任，只对认领的档负责：所有实现都认领 `core`（原语与线上编码、清单、调用上下文、管道阶段与排序、操作契约）；各语言 SDK 另认领 `plugin`，即写进程外插件的那一侧；.NET 认领 `plugin` 之外的全部档，包括宿主 `host`、Wasm 插件 ABI `wasm`、每个子系统各一档，以及远程 Provider 操作集的宿主适配器一侧；Go SDK 还认领了 `provider:caching.distributed@1` 的插件一侧。档的定义与成熟度的判定见[规范与多语言](/appendix/spec#一致性档)。

### 各语言 SDK

| 语言 | 包 |
| --- | --- |
| [Go](/sdks/go) | 模块 `github.com/xihanfun/framework-sdk-go` |
| [TypeScript](/sdks/typescript) | npm `xihan-framework` |
| [Rust](/sdks/rust) | crate `xihan-framework` |
| [Java](/sdks/java) | Maven `com.xihanfun:xihan-framework` |
| [Python](/sdks/python) | PyPI `xihan-framework` |
| [PHP](/sdks/php) | Composer `xihanfun/xihan-framework` |

每个 SDK 都提供同样几块：原语（`Result`、`Error`、`Maybe`、错误码与消息键）、清单读写、调用上下文、固定阶段的管道、操作契约，以及进程外插件运行时；Go 另有远程分布式缓存 Provider 的插件一侧。SDK 都不提供宿主：能力求解、插件宿主、协议适配器，持久化、消息这些子系统，流式操作与 Wasm 载体，都只在 .NET 里。所以 SDK 的定位是「用别的语言给 .NET 宿主写扩展」，以及「在别的语言写的服务里沿用同一套原语」，不是一个能独立运行的同等框架。

### 别的语言怎样接进 .NET 宿主

> 图：别的语言写的插件进程经 xihan.plugin.v1 接进 .NET 宿主，它声明的操作成为代理操作，和本地操作一样经完整管道、按各协议发布

有两条路。

**进程外插件**：插件是宿主启动的子进程，经本机 gRPC 按协议 `xihan.plugin.v1` 与宿主通信，业务载荷是 JSON。握手时插件声明的操作登记为宿主的代理操作，和本地操作一样经过完整管道：认证、租户、授权都在宿主执行，协议适配器按契约把它发布成 HTTP 路由、MCP tool 等，调用方看不出这个操作是用哪种语言写的。插件也能反过来经 `Host.Invoke` 调宿主的操作、经 `Host.Publish` 发消息，这两种回调要在清单里声明、由宿主授予对应的权限。插件崩溃只让它自己成为 `Failed`、应用成为 `Degraded`，宿主按退避重启它。

**远程 Provider**：子系统的能力也可以由插件提供。宿主一侧的 `Caching.Remote` 适配器提供 `caching.distributed@1`，插件只实现规范规定的操作集 `cache-entries.*`，适配器把它接成缓存存储、分布式锁与幂等中间件，和 Redis Provider 一样参与能力求解。规范里的操作集目前只有分布式缓存这一个，Go SDK 带现成的插件一侧。

宿主一侧的装配：

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<OutOfProcessPluginsFeature>()   // 进程外插件宿主：按目录启动插件进程并握手
    .UseFeature<RemoteCachingFeature>());       // 远程 Provider：caching.distributed 由插件提供
```

插件目录与授予写在配置节 `XiHan:Plugins:OutOfProcess`。清单里声明的回调权限、要读的宿主配置节，都要在 `Grants:<清单 ID>` 下授予，否则插件不加载。下面两个插件是框架仓库里 Go 写的示例：

```json
{
  "XiHan": {
    "Plugins": {
      "OutOfProcess": {
        "Directories": [ "plugins/echo-go", "plugins/cache-go" ],
        "Grants": {
          "xihan.samples.echo-go": [ "capability:kernel.pipeline", "config:XiHan:Echo" ],
          "xihan.samples.cache-go": [ "config:XiHan:Cache" ]
        }
      }
    }
  }
}
```

进程外插件宿主 `Plugins.OutOfProcess` 是 Preview，远程缓存适配器 `Caching.Remote` 是 Experimental。宿主一侧的发现、配置与失败处理见[进程外插件](/plugins/out-of-process)，远程 Provider 的细节见[进程外插件](/plugins/out-of-process#远程-provider)与 [Caching.Remote 包参考](/packages/caching-remote)。

### 别的语言写的独立服务

别的语言写的若是一个独立服务而不是插件，SDK 的原语、清单、调用上下文、管道与操作契约可以单独用，不必引入插件运行时：`Result` 与 `Error` 的 JSON 形态和 .NET 相同，错误码按同一个文法、文案用同一套消息键，调用上下文里的 Baggage 键也与 .NET 一致，两边的错误因此可以直接互认。SDK 不带 HTTP 或 gRPC 服务器，服务之间怎样通信由那门语言自己的框架决定。

## 何时该用，何时不该用

- **只用 .NET 写应用**：不必读规范，规范的规则已经落在各个包里。扩展本身是 .NET 代码时直接写成能力包；要在运行期装载受信任的 .NET 扩展用进程内插件，见[微内核](/concepts/microkernel)。
- **团队或现成代码在别的语言里**：用对应语言的 SDK 写进程外插件，操作由 .NET 宿主统一鉴权与发布。数据处理、模型推理这类在别的生态里更顺手的活，适合这样接进来。
- **要用别的语言实现分布式缓存**：用 Go SDK 的远程 Provider 插件一侧，接 `Caching.Remote`。
- **要在沙箱里运行不可信代码**：用 Wasm 插件。它的 ABI 也在规范里，但目前只有 .NET 宿主一侧，各语言 SDK 不提供，见 [Wasm 插件](/plugins/wasm)。
- **不要把进程外插件当成跨机器的服务拆分**：插件是宿主在同一台机器上启动的子进程，经本机 gRPC 通信，生命周期跟着宿主走。跨机器的服务之间走 HTTP、gRPC 或消息，见 [gRPC](/concepts/grpc) 与[事件驱动](/concepts/event-driven)。
- **不要指望脱离 .NET 宿主、只用 SDK 运行插件**：插件要由一个实现了 `host` 档的宿主来启动与调度，目前只有 .NET 的 XiHan.Framework。
- **要动框架的公开契约**：先在规范仓库提 RFC，见[贡献指南](/appendix/contributing#规范先于实现)。
- **前端也有同样的问题**：同一个组件在 Vue、React 与 Web Components 里的行为、键盘与可访问性要一致，视图组件站的做法见[视图组件站的概念总览](https://ui.docs.xihanfun.com/concepts/)。

## 延伸阅读

- 站内：[规范与多语言](/appendix/spec)、[Go SDK](/sdks/go)、[TypeScript SDK](/sdks/typescript)、[Rust SDK](/sdks/rust)、[Java SDK](/sdks/java)、[Python SDK](/sdks/python)、[PHP SDK](/sdks/php)、[隔离级别与清单](/plugins/overview)、[进程外插件](/plugins/out-of-process)、[一致性套件与门禁](/testing/conformance)、[Plugins.Protocol 包参考](/packages/plugins-protocol)、[微内核](/concepts/microkernel)、[渐进式框架](/concepts/progressive)
- 规范仓库 [XiHanFun/framework-spec](https://github.com/XiHanFun/framework-spec)
- [RFC 2119：在 RFC 中表示要求级别的关键词](https://www.rfc-editor.org/rfc/rfc2119)、[RFC 9457：HTTP API 的问题详情](https://www.rfc-editor.org/rfc/rfc9457)（RFC Editor）
- [Protocol Buffers 概述](https://protobuf.dev/overview/)、[JSON Schema](https://json-schema.org/)、[gRPC 简介](https://grpc.io/docs/what-is-grpc/introduction/)（官方文档）
- [OpenTelemetry 规范](https://opentelemetry.io/docs/specs/otel/)、[CloudEvents](https://cloudevents.io/)、[Model Context Protocol](https://modelcontextprotocol.io/)：同样以一份规范组织多语言实现的项目
- [接口描述语言](https://zh.wikipedia.org/wiki/接口描述语言)（维基百科）、[Reference implementation](https://en.wikipedia.org/wiki/Reference_implementation)、[Conformance testing](https://en.wikipedia.org/wiki/Conformance_testing)（维基百科英文版）
