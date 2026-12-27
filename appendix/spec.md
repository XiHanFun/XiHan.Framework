来源：https://framework.docs.xihanfun.com/appendix/spec

# 规范与多语言

这一页讲 XiHan Spec：规范怎样组织、哪些内容各语言必须一致、一致性测试怎样跑、规范怎样定版，以及六个语言 SDK 的现状与选型。要写插件、远程 Provider 或另一种语言 SDK 的读者需要读它；只用 .NET 的读者读完[规范是什么](#规范是什么)一节即可。「语言中立规范」这个做法本身的来龙去脉见[语言中立规范与多语言 SDK](/concepts/language-neutral)。

## 规范是什么

XiHan Framework 的本体是一份语言中立的规范：原语的语义与线上编码、清单 Schema、调用上下文与传播、管道阶段与排序、进程外插件协议 `xihan.plugin.v1`、协议映射、应用清单与打包，以及把这些写成可执行检查的一致性向量和黑盒运行器。.NET 的 XiHan.Framework 是参考实现，Go、TypeScript、Rust、Java、Python、PHP 六个 SDK 按同一份规范实现，并通过同一套一致性测试。

> 图：规范写下语义，一致性档与向量把语义变成可执行的检查；.NET 参考实现与六个 SDK 回放同一份向量、插件经同一个黑盒运行器验收

「同一个名字各语言都能用」只有两条路：每种语言各写一个风格相似的框架，在文档里宣称它们是一家；或者先写下语言中立的语义，再让每种实现去通过同一套测试。前者经不起细看，后者是 OpenTelemetry、MCP、CloudEvents 走通的路，XiHan 选了后者。

规范还约束 .NET 自己：公开契约先写进规范，再写架构决策记录（ADR），再写代码与一致性向量，没有 RFC 的公开契约变更不合并。这让「随手加一个公开方法」不可能发生，每个设计决定都有据可查。

| 你要做的事 | 要不要读规范 |
| --- | --- |
| 只用 .NET 写应用 | 不必。规范的规则已经落在 .NET 包里，读各包的文档即可 |
| 用 Go、TypeScript 等写进程外插件 | 读本页的 SDK 总览与对应语言的 SDK 页；遇到线上细节再查规范正文 |
| 用别的语言实现远程 Provider | 读 RFC-0019 与 `provider/` 下对应能力的操作集 |
| 为一种新语言写 SDK | 通读 `core` 与 `plugin` 两档的规范文件，按[写另一种语言的 SDK](#写另一种语言的-sdk) 走 |
| 改框架的公开契约 | 按[变更流程](#变更流程)先改规范 |

### 规范仓库

规范在独立仓库 [XiHanFun/framework-spec](https://github.com/XiHanFun/framework-spec)，正文用中文写：

```text
spec/
├─ rfcs/           提案：先 RFC，再 ADR，再实现
├─ conventions/    规范性：规范用语、术语表、包 ID、能力 ID、操作 ID、错误码、Baggage 键、批量优先
├─ manifest/       规范性：xihan.manifest.json 的 JSON Schema
├─ plugin/         规范性：插件协议 plugin.proto 与握手、生命周期、调用文本；Wasm 载体 wasm.md
├─ protocol/       规范性：HTTP、gRPC、MCP、CloudEvents、入站 Webhook、命令行的映射
├─ packaging/      规范性：应用清单 xihan.app.json 与 xihan pack 的产物映射
├─ provider/       规范性：远程 Provider 的通用规则与各能力的操作集（caching.distributed）
├─ migration/      规范性：xihan migrate 的通用约定（命令、标记、报告格式）与各来源版本的规则集
├─ conformance/    一致性档表（profiles.json）、向量（vectors/）与黑盒运行器（Go 模块）
└─ tools/          规范自身的门禁（speccheck）
```

### 引用规范

规范文件按相对路径互相链接，整个仓库作为 git submodule 放进实现仓库：

```bash
git submodule add https://github.com/XiHanFun/framework-spec.git spec
git submodule update --init
```

XiHan.Framework 放在 `framework/spec`，各语言 SDK 放在 `spec`。`plugin/plugin.proto` 由各语言用自己的 protobuf 工具链生成代码，生成物提交进仓库，使用 SDK 的人不需要 protobuf 工具链。

## 规范性与信息性

不是所有东西都要各语言一致。规范把内容分成两类：

| 规范性（认领了所属档的实现必须一致） | 信息性（各语言自选） |
| --- | --- |
| 原语语义与线上编码（`Result`、`Error`、`Maybe` 的 JSON 形态） | 内部 API 形态 |
| 清单 Schema | 包管理与目录布局 |
| 上下文传播键与载体 | 日志实现 |
| 管道阶段名与排序规则 | 具体中间件 |
| 插件协议 | 隔离机制 |
| 协议映射（路由推导、错误信封） | 服务器实现 |
| 术语表、错误码、能力 ID、操作 ID、包 ID 命名 | 代码风格 |
| 批量优先：集合入参、原生批量、部分失败语义（`conventions/batch-first.md`） | 批次大小 |

举例：`orders.create` 在任何实现里都推导为 `POST /orders`，失败时都返回 RFC 9457 的 Problem Details，错误码都是 `<领域大写>_<KIND>_<三位序号>`；但 Go 用 `context.Context` 传递取消、.NET 用 `CancellationToken`，这是各语言自己的事。要求落在行为上，不落在名字上：规范正文里的 .NET 类型名是参考实现落实这条规则的地方，别的语言不必同名。

一条规则有多强的约束力看它的用语（`conventions/normative-language.md`），含义与 RFC 2119 的五个关键词相同：

| 用语 | 同组的写法 | 约束力 |
| --- | --- | --- |
| 必须 | 须 | 绝对的要求，不照做就不符合规范 |
| 不得 | 不能、不可、禁止 | 绝对的禁止 |
| 应当 | 应、应该 | 推荐的做法，有站得住的理由可以不照做 |
| 不应当 | 不应、不应该 | 不推荐的做法，有站得住的理由可以这样做 |
| 可以 | 可、可选 | 任选，做与不做都符合规范，两边仍然要能互通 |

规范性内容里描述行为、线上格式或取值的陈述句与「必须」同等约束，正文不逐句加这个词。

## 一致性档

规范性内容按一致性档划分（RFC-0024）。一个实现认领若干档，只对认领的档负责。档表 [`conformance/profiles.json`](https://github.com/XiHanFun/framework-spec/blob/main/conformance/profiles.json) 是唯一事实源：每个档列出规范文件、必须回放的向量与必须通过的运行器子命令；每个 RFC 的状态行写着它属于哪些档，`tools/speccheck` 核对两边一致。

| 档 | 内容 | 谁认领 |
| --- | --- | --- |
| `core` | 原语与线上编码、清单读写、调用上下文、管道阶段与排序、消息模板、操作契约与载荷、命名约定 | 所有实现 |
| `plugin` | 用本实现写进程外插件：握手、生命周期、调用与回调的插件一侧，并通过黑盒运行器的 `plugin` 子命令 | 六个 SDK |
| `host` | 宿主：能力求解、进程外插件宿主、协议映射、应用清单与打包、`xihan migrate` | .NET |
| `wasm` | Wasm 插件 ABI，档的稳定性是 `experimental` | .NET |
| 子系统档 | 一个子系统 RFC 一档，按能力 ID 前缀命名：`persistence`、`caching`、`multitenancy`、`security`、`messaging`、`localization`、`objectstorage`、`scheduling`、`configuration`、`auditing`、`workflow`、`ai`、`observability` | .NET |
| `provider:<操作集>` | 远程 Provider 的操作集，提供操作集的插件与宿主一侧的适配器都认领，各自回放与本角色有关的部分；目前有 `provider:caching.distributed@1` | .NET（适配器）、Go（插件） |

> 图：每个实现只对认领的档负责：.NET 承担宿主与全部子系统，六个 SDK 承担插件一侧

一个 RFC 的内容分属几个档时按章节归属：RFC-0002 的读写属于 `core`、能力求解属于 `host`；RFC-0010 的模板与消息键属于 `core`，目录、区域协商与 Provider 属于 `localization`。`experimental` 的档不影响 Stable 的判定，但认领了就必须回放它的向量。

## 一致性测试

一致性有两层：

| 层 | 位置 | 形式 | 谁用 |
| --- | --- | --- | --- |
| 数据驱动向量 | `conformance/vectors/` | JSON 文件，按主题分目录（`primitives/`、`manifest/`、`context/`、`pipeline/`、`operations/`、`plugin/`、`caching/`、`provider/`，以及各子系统的目录），收文法、换算、编码与判定表这类输入输出确定的规则 | 各实现的单元测试直接读取；Go 可以 `go get` 规范模块后经内嵌的文件读取 |
| 黑盒运行器 | `conformance/cmd/xihan-conformance` | 用 Go 写成、语言中立，以宿主身份启动任意语言写的进程外插件 | 插件作者、远程 Provider 作者、SDK 作者 |

要有运行中的存储或代理才能核对的行为（缓存一致性、消息的投递与死信、对象存储的往返等）不在向量里，由 .NET 侧每个子系统的 `<领域>.Conformance` 套件覆盖：默认实现与 Provider 都要通过，远程 Provider 跑同一套，用法见[一致性套件与门禁](/testing/conformance)。

### 跑黑盒运行器

机器上有 .NET SDK 时，用框架的命令 `xihan plugin verify` 更省事，用例相同，见 [Cli 包](/packages/cli#plugin-verify)。下面是规范仓库自带的 Go 运行器。

安装运行器，`<规范标签>` 换成[规范的标签](https://github.com/XiHanFun/framework-spec/tags)，或你的 SDK 钉住的那个规范标签：

```bash
go install github.com/xihanfun/framework-spec/conformance/cmd/xihan-conformance@<规范标签>
xihan-conformance plugin --dir ./bin/echo --exclude echoes.crash --sample 'echoes.create={"text":"hi"}' --envelopes events.list
xihan-conformance vectors
```

::: warning 不要写 @latest
Go 按「提供这个包的最长模块路径」解析，`@latest` 会装到已停用的子目录模块 `github.com/xihanfun/framework-spec/conformance` 的旧版本。总是写明标签。
:::

| 命令 | 作用 |
| --- | --- |
| `xihan-conformance plugin --dir <插件目录>` | 按 `plugin/handshake.md`、`lifecycle.md`、`invocation.md` 逐个用例核对插件：握手与版本协商、会话令牌、调用次序、未知操作、声明的操作、未就绪时的调用与投递、订阅投递、没人订阅的投递、`InvokeStream` 的第一帧、配置节不是 JSON 对象、`Start` 之前的 `Stop`、stdin 关闭即退出 |
| `xihan-conformance vectors` | 校验向量文件本身 |
| `xihan-conformance version` | 打印运行器的版本，握手时它也作为宿主 SDK 版本上报 |

`plugin` 子命令的选项：

| 选项 | 含义 |
| --- | --- |
| `--dir` | 插件目录（含 `xihan.manifest.json` 与 `entry` 指向的可执行文件） |
| `--timeout` | 每一步的截止时间，默认 `15s` |
| `--config` | `Configure` 下发的配置节 JSON，默认 `{}` |
| `--sample op=json` | 某个操作的请求样例；没给样例的操作用 `{}` |
| `--exclude op` | 不调用的操作（如会故意崩溃的操作） |
| `--envelopes op` | 回显交给作者的信封的操作，用例 `event-envelope` 用它；不给时这个用例跳过 |
| `--case name` | 只跑指定用例，可重复 |
| `--json` | 结果输出为 JSON |
| `--quiet` | 不转发插件的 stderr |

退出码：`0` 全部通过（含跳过），`1` 有用例失败，`2` 参数或目录错误。每个用例单独启动一次插件进程；运行器给插件的 `XIHAN_PLUGIN_HOST_ADDRESS` 与 .NET 宿主一样是两项的列表、回环 TCP 在最后，但两项都没人监听：运行器不提供宿主回调服务，回调的令牌、权限、本地核对与状态映射由各实现回放 `plugin/callback-status.json` 覆盖。各用例的核对内容见规范仓库的 [conformance/README.md](https://github.com/XiHanFun/framework-spec/blob/main/conformance/README.md)。

### 回放向量

各实现在自己的测试里读向量文件、逐条回放，并有一个覆盖测试按档表核对：认领的档要求的每个向量文件，要么有测试回放，要么列为缺口（逐条写理由）；缺口必须在认领的档里，不能同时被回放；回放的文件必须存在。规范新增向量文件时，各实现在升规范指针的那次提交里回放它或登记为缺口。

| 实现 | 读向量 | 覆盖测试 |
| --- | --- | --- |
| .NET | `XiHan.Framework.Testing.Workspace` 的 `SpecVectors` 严格读取，见[回放规范向量](/testing/conformance#回放规范向量) | 架构测试 `SpecVectorCoverageTests` |
| Go | `go get github.com/xihanfun/framework-spec@<规范标签>`，经 `conformance.Vectors` 或类型化入口读内嵌的文件，`conformance.Profiles().RequiredVectors(档…)` 给出必须回放的向量 | 仓库根的 `vectors_test.go` |
| 其他 SDK | 读 submodule 里的 `spec/conformance/vectors/` 与 `spec/conformance/profiles.json` | 各 SDK 的覆盖测试，见各 SDK 页的「一致性」 |

向量的期望值由 .NET 参考实现的程序算出，不手算，也不取某个 SDK 的输出。插件一侧（`plugin` 档）没有 .NET 实现的向量，期望值由 Go 一致性模块（`conformance/rules`，不是 Go SDK）的规则函数算出，再用 .NET 能用的部分与各语言的标准库交叉核对；向量顶部的 `$comment` 注明算出期望值的规则函数与核对方。

::: details 含孤立代理项的用例怎样读
JSON 字符串写不出孤立的代理项（转义出的孤立代理项，System.Text.Json 读到即抛出，Go 的 `encoding/json` 换成 U+FFFD，Python 原样保留），所以 `objectstorage/blob-keys.json`、`objectstorage/download-file-names.json`、`objectstorage/blob-metadata.json`（元数据的值）、`caching/cache-keys.json`、`security/resource-names.json` 里含孤立代理项的用例不写原文，改以 `utf16` 列出四位十六进制的 UTF-16 码元（如 `["0061", "D800"]`），也不标 `utf8Bytes`；`primitives/baggage-keys.json` 的字符串数组照旧，码元写在兄弟数组 `acceptableUtf16` 与 `unacceptableUtf16` 里。

各语言照原样组出文本：以 UTF-16 存放字符串的语言直接组成；以字节存放字符串的语言按 WTF-8 编成字节（成对的代理项合成一个字符编成 4 个字节，孤立的代理项各编成 3 个字节 `ED A0 80`–`ED BF BF`），Go 用一致性模块的 `conformance.CodeUnits` 与用例的 `Input()`；Python 把成对的代理项合成一个码位。
:::

## 规范的版本

规范以独立的语义化版本 `vX.Y.Z` 打标签，与框架的版本线分开（RFC-0024）。Go 的一致性模块是规范仓库根的模块 `github.com/xihanfun/framework-spec`（包在 `conformance/` 下），随同一个标签发布。

| 级别 | 什么改动 | 对实现的影响 |
| --- | --- | --- |
| PATCH | 不改任何规范性内容：措辞、示例、理由、非规范性文档，以及不改期望值的工具缺陷修复 | 不用改 |
| MINOR | 只增（新 RFC 与章节、可选字段与操作、新档、新向量与用例、运行器新用例），或把尚未规定的行为写死；写死不得让按同一大版本里较早 MINOR 实现的对端互通失败；`packaging/` 里依赖服务的镜像升级也算 MINOR | 升规范指针时回放新增的向量或登记为缺口 |
| MAJOR | 改已经写明的行为、删除内容、线上不兼容；把向量移出档 | 新的大版本与旧的并存 |

- **大版本与线上的数字一致**：MAJOR 等于 .NET 的 `FrameworkInfo.SpecVersion`，也等于清单 `primitives` 的值与 Schema `$id` 里的 `v1`，目前都是 `1`。只有 `v2` 会改这些数字，那时与 `v1` 并存，对应原语层的冻结规则（RFC-0001）。
- **协议版本另算**：插件协议的版本（握手里的 `protocol_versions`）是一个整数，只在线上不兼容时新增，新旧版本由握手协商、并存；同一协议版本里的写死按规范的 MINOR 走，不在握手里协商。
- **宿主的容忍**：宿主必须容忍同一大版本里任一 MINOR 的插件；读取一侧对较早 MINOR 可能写出的形式要么照收，要么那次修订算 MAJOR。
- **变更记录**：每个改动规范性内容的提交在规范仓库 [CHANGELOG.md](https://github.com/XiHanFun/framework-spec/blob/main/CHANGELOG.md) 的「未发布」一节记一条，标明级别与 ADR，打标签时改成版本号。

实现怎样钉规范：

1. 日常分支可以指向规范已推送的任意提交，即先改规范、再改实现。
2. 实现发版时，规范 submodule 必须正好在某个规范标签上；Go 的 `go.mod` 必须以同一个标签依赖规范模块，不能是伪版本。正式版只钉规范的正式版标签，预发布可以钉 rc 标签。七个实现的发布工作流都核对这一条。
3. 实现在 README 的「状态」一节写明钉的规范版本、认领的档与缺口。

规范的日常提交在 `dev`，`main` 由 `dev` 快进，标签打在 `main` 上，不为每个 MINOR 开维护分支。

## 多语言 SDK

| 语言 | 包 | 运行环境最低要求 | 认领的档 | 成熟度 |
| --- | --- | --- | --- | --- |
| .NET | NuGet `XiHan.Framework.*` | 见[安装](/getting-started/installation) | `plugin` 之外的全部档 | Reference |
| [Go](/sdks/go) | 模块 `github.com/xihanfun/framework-sdk-go` | Go 1.26 | `core`、`plugin`、`provider:caching.distributed@1` | Stable |
| [TypeScript](/sdks/typescript) | npm `xihan-framework` | Node.js 22，只有 ESM | `core`、`plugin` | Stable |
| [Rust](/sdks/rust) | crate `xihan-framework` | Rust 1.85 | `core`、`plugin` | Stable |
| [Java](/sdks/java) | Maven `com.xihanfun:xihan-framework` | Java 21 | `core`、`plugin` | Stable |
| [Python](/sdks/python) | PyPI `xihan-framework` | Python 3.12 | `core`、`plugin` | Stable |
| [PHP](/sdks/php) | Composer `xihanfun/xihan-framework` | PHP 8.3 | `core`、`plugin` | Stable |

六个 SDK 都提供同样六块：原语、清单、调用上下文、管道、操作契约与进程外插件运行时；Go 另有远程缓存 Provider `caching.distributed@1` 的插件侧。它们都不提供宿主能力（能力求解、插件宿主、协议适配器）、子系统（持久化、消息、调度等）、流式操作与 Wasm 载体：这些在 .NET 宿主里。

成熟度按认领的档判定（RFC-0024）：

| 级别 | 条件 |
| --- | --- |
| Reference | XiHan.Framework：认领 `core`、`host`、`wasm`、全部子系统档与它适配的 Provider 档，缺口逐条列出 |
| Stable | 认领 `core`；认领的每个 `stable` 档的向量都回放并通过；要求的运行器子命令都通过且没有名单外的跳过；没有缺口；已有钉在规范正式版标签上的发布版 |
| Experimental | 认领 `core`，但有缺口，或还没有钉在规范标签上的发布版 |
| Community | 在 XiHanFun 之外维护 |

SDK 仓库按 `framework-sdk-<语言>` 命名。除 .NET 外，每种语言的 SDK 只有一个包，包名都是 `xihan-framework`，需要写所有者的生态用 `xihanfun`；Go 的模块路径必须是仓库地址，所以跟着仓库名。各语言的领域词与术语表一致，只换大小写风格。

### 选型建议

插件跑在独立进程里，宿主不关心它用什么语言写，选语言看团队与依赖：

| 场景 | 建议 |
| --- | --- |
| 扩展本身就是 .NET 代码 | 不用 SDK：要向宿主登记操作就直接做成特性；要在运行期装载受信任的 .NET 扩展用进程内插件，见[插件总览](/plugins/overview) |
| 要用别的语言实现分布式缓存，接进 .NET 的缓存子系统 | Go：只有 Go SDK 提供 `caching.distributed@1` 的插件侧（`caching.RegisterOperations`），示例 `CacheGoPlugin` 经远程 Provider 适配器通过了 .NET 的缓存一致性套件 |
| 想要单个静态可执行文件、部署最省事 | Go 或 Rust |
| 复用 Node 生态或前端团队的代码 | TypeScript；除插件运行时与读清单文件的子路径外，其余模块浏览器里也能用 |
| 已有 JVM 服务、库或团队 | Java |
| 数据处理、AI 推理脚本这类 Python 生态的活 | Python |
| 已有 PHP 业务代码要以操作的形式暴露给宿主 | PHP |
| 不写插件，只想在本语言的应用里用同一套 `Result` / `Error`、清单与管道 | 任一 SDK 的原语到操作这几块，不必引入插件运行时的依赖 |

Go 是第一个非 .NET 实现：它离 C# 最远，能证明规范不是 .NET 形状的，也适合承载进程外插件与黑盒运行器。XiHan.Framework 的 `framework/samples/EchoGoPlugin` 演示用 Go 写的插件在 .NET 宿主里服务操作、崩溃时宿主降级而不退出；`CacheGoPlugin` 演示用 Go 实现的分布式缓存经远程 Provider 适配器 `Caching.Remote` 接进宿主。写法见[进程外插件](/plugins/out-of-process)。

## 大型项目建议

### 多语言服务互通

- **错误按码与键传递，不按文本**：插件交回的 `Error` 只带错误码、消息键与参数，宿主在出口（Egress）按调用方的语言翻译。插件自己的文案放进随握手发送的消息目录（每份都要有 `en-US`），不要把已翻译的文本塞进错误。
- **只跨语言传值模型认得的值**：模板参数与错误细节按 RFC-0010 的值模型写成文本，日期、时长、结构体这类各语言自己的文本不跨语言，插件要让宿主格式化的值先转成字符串。
- **共用命名**：操作 ID、能力 ID、错误码、Baggage 键与主题都走规范的文法与术语表，各 SDK 都按同一份向量核对，跨语言改名就是线上不兼容。
- **回调经宿主的完整管道**：插件经 `Host.Invoke` 调宿主的操作、经 `Host.Publish` 发消息，认证、租户、授权与审计都在宿主执行；插件之间不直接互调，统一经宿主。

### 插件版本与规范版本对齐

- 每个 SDK 的发布版钉在一个规范正式版标签上，SDK 页的「一致性」写着它怎样钉。宿主按大版本兼容：同一大版本里任一 MINOR 的插件都能被宿主加载，所以插件不必与宿主同步升级。
- 插件的清单写 `primitives: "1"`，与宿主的原语层大版本不同即握手失败（`PLUGINS_VALIDATION_004`）；协议版本由握手协商，没有共同版本时插件以 `FailedPrecondition` 拒绝。
- 在插件仓库里锁定 SDK 的版本（`go.sum`、锁文件、`Cargo.lock` 等），换 SDK 版本之前读它仓库的 CHANGELOG。

### 在 CI 里跑一致性

- **插件作者**：构建插件后用黑盒运行器跑全部用例，`--exclude` 排除故意崩溃的操作，`--sample` 给需要请求体的操作，`--envelopes` 指明回显信封的操作，`--json` 便于解析；运行器的版本写死成 SDK 钉住的规范标签，不用 `@latest`。退出码不为 0 即让 CI 失败。
- **SDK 与 Provider 作者**：除运行器外，再加一个覆盖测试按档表核对向量（见[回放向量](#回放向量)），规范升级时漏掉的向量会让它失败。
- **.NET 应用**：架构测试与各子系统的一致性套件已在框架的 CI 里跑；应用自己的 Provider 按[一致性套件与门禁](/testing/conformance)接入同一套套件。

### 写另一种语言的 SDK

1. 新建仓库 `framework-sdk-<语言>`，把规范作为 submodule 放在 `spec/`，用本语言的 protobuf 工具链从 `plugin/plugin.proto` 生成协议代码并提交。
2. 认领 `core` 与 `plugin`，按两档的规范文件实现原语、清单、调用上下文、管道、操作契约与插件运行时；领域词照术语表，只换大小写风格。
3. 写覆盖测试读 `spec/conformance/profiles.json`，回放两档要求的全部向量；写一个示例插件，在测试里用黑盒运行器跑全部用例、不许有名单外的跳过。
4. 在 README 的「状态」一节写明钉的规范版本、认领的档与缺口；发版工作流核对 submodule 正好在规范标签上。XiHanFun 之外维护的实现成熟度是 Community。

## 变更流程

公开契约的变更按固定顺序走 RFC 流程：

1. 在 `rfcs/` 新建 `NNNN-<slug>.md`，状态为 `草案`。
2. 评审通过后写架构决策记录（XiHan.Framework 的 `plans/adr/`），RFC 状态改成 `已采纳`，正文并入对应的规范性目录。
3. 实现与一致性向量随 RFC 一起合并；没有 RFC 的公开契约变更不合并。
4. 改动规范性内容的提交在 `CHANGELOG.md` 的「未发布」一节记一条，标明 PATCH、MINOR 或 MAJOR 与 ADR；新的规范文件与向量要写进档表。

新的术语表条目同样走 RFC。错误码、能力 ID、Baggage 键、操作 ID 一经发布不改；能力登记表里已经登记、还没有任何实现提供的 ID 标成「保留，尚无实现」，不删、不挪作他用，落地时走 RFC。规范仓库自己的门禁与写法约定见它的 [AGENTS.md](https://github.com/XiHanFun/framework-spec/blob/main/AGENTS.md)，在框架这边怎样提 RFC 见[贡献指南](/appendix/contributing#规范先于实现)。

## 已采纳的 RFC

全部 RFC 都已采纳。参考实现一列是 XiHan.Framework 的包，省略前缀 `XiHan.Framework.`。

| RFC | 标题 | 一致性档 | 内容 | 参考实现 |
| --- | --- | --- | --- | --- |
| [0001](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0001-primitives.md) | 原语层 | `core` | 原语层全部公开类型的跨语言语义与线上编码：`Result`、`Error`、`Maybe`、生命周期、管道阶段、Baggage 键，JSON 文本的共同读取检查与写出、孤立的代理项；零行为、零依赖、只增不改 | `Primitives` |
| [0002](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0002-manifest.md) | 清单 | `core`、`host` | `xihan.manifest.json`：身份、提供与依赖的能力、资源绑定、贡献点、激活事件、权限与节点角色；清单是装配的事实源 | `Kernel`、`Primitives`（激活事件的文法） |
| [0003](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0003-invocation-context.md) | 调用上下文与传播 | `core`、`host` | `InvocationContext` 的内容，Baggage 键与各协议载体的传播映射，截止时间的文本文法；上下文不绑定 HTTP | `Primitives`，载体映射随协议适配器 |
| [0004](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0004-pipeline-stages.md) | 管道阶段与排序 | `core` | 固定阶段的执行管道，特性按阶段贡献中间件，排序确定、可打印、可测试 | `Kernel` |
| [0005](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0005-persistence.md) | 领域协议与持久化 | `persistence` | 领域层只定义协议；仓储、工作单元与查询的语义，Provider 按协议维护审计、租户、并发与软删除字段 | `Domain`、`Persistence.*` |
| [0006](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0006-caching.md) | 缓存、分布式锁、幂等与限流 | `caching` | 字节级存储契约，类型化缓存、分布式锁与幂等建在它之上；可选的限流存储 | `Caching.*` |
| [0007](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0007-multitenancy.md) | 多租户 | `multitenancy` | 租户由 Tenant 阶段一次解析、校验并写入安全上下文，之后的阶段只读它；没有环境态访问器 | `MultiTenancy.*` |
| [0008](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0008-security.md) | 认证与授权 | `security` | 凭据、处理器、授权要求、策略目录与 RBAC 授予；认证与授权各自是可换 Provider 的能力 | `Security.*` |
| [0009](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0009-messaging.md) | 消息、CloudEvents 信封与发件箱 | `messaging` | CloudEvents 1.0 信封，投递经过与请求相同的管道，至少一次投递、重试、死信与延迟投递，事务性发件箱 | `Messaging.*` |
| [0010](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0010-localization.md) | 本地化 | `core`、`localization` | 代码只引用消息键，每种区域一个语言文件，`Error` 只带键与参数、由宿主在 Egress 翻译；默认英文与内置的 10 种区域 | `Primitives`、`Localization.*` |
| [0011](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0011-operations.md) | 操作契约与 XGI | `core` | 操作 ID、稳定性、暴露的协议与授权要求；协议适配器把线上消息翻译成 XGI 请求，经完整管道执行，再翻译回各协议 | `Kernel`、`Protocols.*` |
| [0012](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0012-objectstorage.md) | 对象存储 | `objectstorage` | 字节流级的 blob 契约：批量写入与删除、按键与范围读取、按前缀分页列举；分片上传与预签名是可选能力 | `ObjectStorage.*` |
| [0013](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0013-scheduling.md) | 调度与领导选举 | `scheduling` | 作业每次运行都经完整管道；计划推算、misfire、并发、恢复与历史在抽象包，Provider 只实现作业存储与领导选举 | `Scheduling.*` |
| [0014](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0014-configuration.md) | 远程配置与密钥 | `configuration` | 远程配置客户端与密钥库两个 Provider 契约及接进 `IConfigurationBuilder` 的适配器；默认是 .NET 原生的文件与环境变量 | `Configuration.*` |
| [0015](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0015-auditing.md) | 审计 | `auditing` | Observe 阶段把选中的调用写成审计事件，调用期间补充动作与细节，查询契约 `IAuditTrail` | `Auditing.*` |
| [0016](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0016-packaging.md) | 应用清单与打包 | `host` | `xihan.app.json` 描述应用，`xihan pack` 只读它生成 Dockerfile、Kustomize、Compose 与 Aspire 的部署产物；资源绑定的解析 | `Cli` |
| [0017](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0017-plugin-protocol.md) | 进程外插件协议 | `plugin`、`host` | 插件是宿主启动的子进程，以 gRPC 协议 `xihan.plugin.v1` 通信：握手、配置、启停、健康、调用、事件投递与回调 | `Plugins.OutOfProcess`、`Plugins.Protocol` |
| [0018](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0018-wasm-plugins.md) | Wasm 插件 ABI（Experimental） | `wasm` | 同一套协议消息改经导出函数与线性内存，宿主在进程内沙箱运行，可在管道阶段插入中间件 | `Plugins.Wasm` |
| [0019](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0019-remote-providers.md) | 远程 Provider：子系统能力经插件操作提供 | `provider:caching.distributed@1` | 宿主侧 `<领域>.Remote` 适配器实现子系统抽象，插件实现规定的一组操作；首个操作集 `caching.distributed@1` | `Caching.Remote` |
| [0020](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0020-migration.md) | 版本迁移：`xihan migrate` | `host` | 大版本之间不做运行期兼容桥，由 `xihan migrate <来源版本>` 按规则集做语法级重写、留标记、出报告 | `Cli` |
| [0021](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0021-workflow.md) | 工作流：持久化执行 | `workflow` | 定义、实例与节点活动，等待以书签挂起、从存储恢复；表达式的文法与求值；Provider 只实现存储、实例锁与到期书签的轮询 | `Workflow.*` |
| [0022](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0022-ai.md) | AI：聊天、嵌入、工具与知识 | `ai` | 以 `Microsoft.Extensions.AI` 为线格式：模型 Provider 目录、聊天入口、把操作桥接成工具、知识库流水线 | `AI.*` |
| [0023](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0023-observability.md) | 可观测性：导出与运行信息 | `observability` | 把内核的 Activity、Meter 与日志接到后端，读取进程与主机的运行信息；内核的遥测名 | `Observability.*` |
| [0024](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0024-versions-and-profiles.md) | 规范的版本与一致性档 | `core` | 规范的语义化版本、实现怎样钉规范、一致性档与成熟度、规范用语 | 架构测试 `SpecVectorCoverageTests` |
| [0025](https://github.com/XiHanFun/framework-spec/blob/main/rfcs/0025-webhooks.md) | 入站 Webhook 协议适配 | `host` | 第三方回调按接收方类型进来，存下、验签后以服务身份调用内部操作并按对方格式应答，可按标识批量重放 | `Protocols.Webhooks` |

每个 RFC 的修订经过记在它自己的状态行与规范仓库的 CHANGELOG 里。

## 常见问题

### 规范与 .NET 的行为不一致时以谁为准

以规范为准。.NET 是参考实现，向量的期望值由它的程序算出，所以不一致通常会先在向量回放里暴露；真发现了，在规范仓库提 Issue，修订走[变更流程](#变更流程)，规范、ADR、实现与向量一起改。

### 规范打了新标签，我的 SDK 或插件要马上跟吗

不必。实现钉在某个规范标签上，只对那个版本负责；同一大版本里宿主容忍任一 MINOR 的插件。升规范指针的那次提交再回放新向量或登记为缺口。

### 能不能不要 .NET 宿主，只用某个 SDK

可以用 SDK 的原语、清单、上下文、管道与操作在本语言的应用里组织代码；但进程外插件需要一个实现了 `host` 档的宿主来启动和调度，目前只有 .NET 的 XiHan.Framework。

### `go install …@latest` 装出来的运行器版本不对

见上文[跑黑盒运行器](#跑黑盒运行器)：`@latest` 会解析到已停用的子目录模块，总是写明规范标签。

## 延伸阅读

- [语言中立规范与多语言 SDK](/concepts/language-neutral)：这个做法的来龙去脉
- [核心概念](/getting-started/concepts)：规范里的概念在 .NET 实现里对应什么
- [进程外插件](/plugins/out-of-process)：宿主一侧怎样加载、配置插件与处理失败
- [一致性套件与门禁](/testing/conformance)：.NET 侧的套件与回放向量
- [贡献指南](/appendix/contributing)：怎样提一个 RFC
- 规范仓库 [XiHanFun/framework-spec](https://github.com/XiHanFun/framework-spec)、[conformance/README.md](https://github.com/XiHanFun/framework-spec/blob/main/conformance/README.md) 与 [CHANGELOG.md](https://github.com/XiHanFun/framework-spec/blob/main/CHANGELOG.md)
- [RFC 2119](https://www.rfc-editor.org/rfc/rfc2119)：规范用语的出处；[CloudEvents](https://cloudevents.io/)、[OpenTelemetry](https://opentelemetry.io/)、[Model Context Protocol](https://modelcontextprotocol.io/)：同样以规范加一致性测试组织多语言实现的项目
