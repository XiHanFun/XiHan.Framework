来源：https://framework.docs.xihanfun.com/packages/cli

# XiHan.Framework.Cli

命令行工具 `xihan` 的参考页：每个命令的用途、选项、缺省值、输出、退出码与错误码，以及在小项目和 CI 里怎么用它。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Cli` |
| 环层 | 工具链 |
| 能力 | —（不提供能力，也不作为库引用） |
| 特性入口 | —（.NET 工具，`PackAsTool`，命令名 `xihan`） |
| 配置节 | —（不读 appsettings；`mcp` 内嵌应用的配置写在内存里） |
| 依赖 | `XiHan.Framework.Hosting.CommandLine`（参数解析、帮助、失败输出与退出码）、`XiHan.Framework.Localization.InMemory`（文案）、`XiHan.Framework.Protocols.Mcp`（`mcp` 的协议与 stdio 传输，带入 ASP.NET Core 共享框架）、`XiHan.Framework.Plugins.OutOfProcess` 与 `XiHan.Framework.Plugins.Protocol`（`plugin verify` 以宿主身份启动插件）；第三方 `Microsoft.CodeAnalysis.CSharp`（`migrate` 的语法树） |
| AOT | 不适用（以框架依赖的 .NET 工具运行） |
| 稳定性 | Preview |

## 概念

`xihan` 是一个 .NET 工具（tool），面向两类使用者：开发者与 CI 用它生成部署产物、核对应用；AI 编程工具用它查证框架的包、能力、配置键与文档。它不是基于本框架的应用，也不装配特性：启动时只建一个小容器，借用命令行宿主 `Hosting.CommandLine` 的解析器、帮助与失败输出，所以参数写法、失败格式与退出码和应用自己的命令行宿主完全一致（[命令行宿主](/protocols/command-line)）。

> 图：xihan 借用命令行宿主的解析与失败输出，自有命令在工具进程里完成，转发命令交给应用自己的命令行宿主

命令分两组：

| 组 | 命令 | 在哪里执行 |
| --- | --- | --- |
| 自有命令 | `pack`、`plugin`、`mcp`、`setup`、`migrate`、`version`、`help` | 工具进程本身 |
| 转发命令 | `graph`、`pipeline`、`operations`、`invoke`，以及 `<资源> <动词>` 简写 | `dotnet run` 起应用进程，由应用的命令行宿主执行 |

转发命令要求应用装配了 `Hosting.CommandLine`（`AddXiHanCommandLine()`），否则应用不认识这些命令。工具的公开面只有消息键常量 `CliMessages`（消息目录名 `cli`，10 种区域各一个文件）；命令都是内部类型，不能当库引用或扩展。

### 怎么运行

| 方式 | 写法 | 适合 |
| --- | --- | --- |
| 全局工具 | `dotnet tool install --global XiHan.Framework.Cli`，之后直接 `xihan …` | 个人开发机，一台机器只用一个版本 |
| 本地工具 | 仓库里 `dotnet new tool-manifest` 后 `dotnet tool install XiHan.Framework.Cli`，用 `dotnet xihan …` 或 `dotnet tool run xihan …` | 团队与 CI：版本记在 `.config/dotnet-tools.json`，`dotnet tool restore` 后人人一致 |
| `dnx` 按版本运行 | `dnx XiHan.Framework.Cli@<版本> --yes -- <命令>` | 不想安装，或必须钉住版本（编码助手里的 `mcp` 服务就是这样配的） |
| 从源码运行 | 在框架仓库根执行 `dotnet run --project framework/src/XiHan.Framework.Cli -- <命令>` | 改框架本身、验证未发布的改动 |

工具与框架共用一条版本线：`xihan version` 打印的就是这份工具对应的框架版本。`pack` 生成的产物与 `mcp` 提供的知识库都随工具版本变，团队协作时优先用本地工具或 `dnx` 钉住版本。

::: tip 运行环境
工具目标框架是 .NET 10，依赖 ASP.NET Core 共享框架；装了 .NET 10 SDK 就同时具备运行时与 `dnx`。转发命令还要能对应用执行 `dotnet run`，即要有能构建应用的 SDK。
:::

## 快速开始

安装并确认版本：

```bash
dotnet tool install --global XiHan.Framework.Cli
xihan version          # XiHan Framework <版本>
xihan help             # 命令列表，写到 stdout，退出码 0
```

在应用项目旁写一份最小的应用清单 `xihan.app.json`（字段见[应用清单与 xihan pack](/deployment/pack)），然后在清单所在目录：

```bash
xihan pack             # 读 ./xihan.app.json，写到 ./deploy/
xihan operations       # 转发：dotnet run --project <清单里的 project> --configuration Release -- operations
xihan orders create --name widget --amount 3   # 简写：转发成 invoke orders.create
```

让 Claude Code 用上框架知识库（在项目根执行，写 `.mcp.json` 与使用技能）：

```bash
dnx XiHan.Framework.Cli --yes -- setup --client claude
```

## 详细用法

### 命令行约定

参数由 `Hosting.CommandLine` 的解析器处理，规则对所有命令相同：

- 第一个不以 `--` 开头的记号是命令名，其余是位置参数。
- `--name value` 与 `--name=value` 等价；选项名区分大小写；同一选项写多次时取最后一个值，`plugin verify` 的 `--sample`、`--exclude`、`--case` 除外，它们每次都算。
- `--flag` 后面紧跟一个不以 `--` 开头的记号时，这个记号会被当成它的值。开关后面还要写位置参数时，写成 `--flag=true` 或把开关放到最后。
- 单独的 `--` 之后全部按位置参数处理。
- 开关只看是否出现：`--dry-run`、`--check`、`--json`、`--quiet` 出现即生效，写成 `--dry-run=false` 也算打开。
- `--locale <区域>` 对所有命令有效，决定帮助、失败文案与 `mcp` 的 tool 描述用哪种语言；不给时取当前 UI 区域，协商不到就用 `en-US`。转发命令会把它一并交给应用。

输出约定：正常结果写 stdout；失败写 stderr，格式是一行 JSON `{"code":"<错误码>","detail":"<文案>"}`，非 ASCII 字符以 `\u` 转义。没有命令（只写 `xihan` 或只写选项）时把帮助写到 stderr 并以 64 退出；任何命令带 `--help` 都把帮助写到 stdout 并以 0 退出，转发命令也一样，所以 `xihan graph --help` 显示的是 `xihan` 的帮助，不是应用的。

### 命令一览

| 命令 | 作用 | 详见 |
| --- | --- | --- |
| `pack` | 从 `xihan.app.json` 生成 Dockerfile、Kustomize、Compose 与 Aspire 产物 | [pack](#pack) |
| `graph` / `pipeline` / `operations` / `invoke` | 转发给应用的命令行宿主 | [转发命令](#转发命令) |
| `<资源> <动词> …` | `invoke <资源>.<动词> …` 的简写 | 同上 |
| `plugin verify` | 以宿主身份核对任何语言写的进程外插件 | [plugin verify](#plugin-verify) |
| `mcp` | 以 stdio 提供框架离线知识库的 MCP 服务 | [mcp](#mcp) |
| `setup` | 把 `mcp` 服务与使用技能写进编码助手的项目配置 | [setup](#setup) |
| `migrate` | 按来源版本的规则集改写应用源码；当前没有登记规则集 | [migrate](#migrate) |
| `version` | 打印 `XiHan Framework <版本>` | — |
| `help` | 打印命令列表 | — |

### pack

```bash
xihan pack [--manifest <路径>] [--output <目录>] [--only <种类,…>]
```

| 选项 | 类型 | 缺省 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `--manifest` | 路径 | `./xihan.app.json` | 否 | 应用清单；相对路径按当前目录解析 |
| `--output` | 目录 | 清单所在目录下的 `deploy/` | 否 | 输出目录；相对路径按当前目录解析 |
| `--only` | 逗号分隔的种类 | 全部四种 | 否 | `dockerfile`、`kustomize`、`compose`、`aspire`，不区分大小写 |

执行顺序：读清单并校验全部字段 → 选了 `kustomize` 时扫描 `config.files` 里的凭据 → 生成并写出 → 逐行打印写出的文件（相对输出目录）→ 最后一行 `已写出 <数量> 个文件到 '<输出目录>'。`，退出码 0。

- 只读清单与它引用的文件（项目文件、构建上下文、`config.files`），不构建项目，不调用 Docker、kubectl 或网络。
- 产物整份覆盖写入（UTF-8 无 BOM、LF 换行），但不会删除输出目录里已有的其他文件：去掉 `scaling` 后旧的 `hpa.yaml` 还留着（新的 `kustomization.yaml` 不引用它），需要时自己清理输出目录。
- 清单里的 JSON 允许注释与尾逗号，属性名不区分大小写，不认识的属性（如 `$schema`）被忽略；校验失败时 `detail` 一次列出全部问题。
- 凭据扫描只在选了 `kustomize` 时进行，因为只有它把文件放进 ConfigMap；扫描规则与被拒绝时的处理见[应用清单与 xihan pack](/deployment/pack#凭据不进-configmap)。
- 要进 ConfigMap 的文件按宽松的 UTF-8 读：非法字节换成 U+FFFD，不报错。

每种产物生成哪些文件、清单字段怎样映射，见[应用清单与 xihan pack](/deployment/pack)。

### 转发命令

```bash
xihan graph [--project <项目>] [--configuration <配置>] [其余选项…]
xihan invoke <操作 ID> [--json <对象> | --data <文件>] [--<字段> <值> …] [其余选项…]
xihan <资源> <动词> [--<字段> <值> …]
```

| 选项 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `--project` | 项目文件或目录 | 当前目录 `xihan.app.json` 的 `project`（相对清单目录）；都没有时不传，由 `dotnet run` 在当前目录找 | 不转发给应用 |
| `--configuration` | 字符串 | `Release` | 构建配置，不转发给应用 |
| 其余选项 | — | — | 原样转发，开关转成 `--<名字> true` |

工具执行的是：

```text
dotnet run [--project <项目>] --configuration <配置> -- <命令> <位置参数…> --<选项> <值> …
```

- 应用的 stdout 与 stderr 逐行转发；退出码就是应用进程的退出码，含义见[命令行宿主](/protocols/command-line#输出与退出码)。
- 当前目录的 `xihan.app.json` 不合法时不报错，退回由 `dotnet run` 自己找项目。
- `dotnet` 启动不了时以 `CLI_UNAVAILABLE_001` 失败，退出码 6。
- Ctrl+C 会结束整个应用进程树，退出码 8。
- 每次转发都会经 `dotnet run` 构建一次应用，首次较慢；在 CI 或脚本里频繁调用时，先 `dotnet build -c Release`，或直接运行应用的可执行文件。

简写规则：命令名不是已登记的命令，且「命令名.第一个位置参数」是合法的操作 ID 时，改写成 `invoke <命令名>.<参数> …`。工具自己的命令名优先：资源段恰好叫 `pack`、`plugin`、`mcp`、`setup`、`migrate`、`version` 或 `help` 的操作只能写完整的 `xihan invoke <操作 ID>`。既不是命令、也不构成合法操作 ID 的输入以 `HOSTING_NOTFOUND_002` 失败，退出码 64。

### plugin verify

以宿主身份启动一个进程外插件，按插件协议逐个用例核对。插件可以用任何语言写，不需要 .NET 测试项目；用例与 [Plugins.Conformance](/packages/conformance#plugins) 的 `PluginProtocolConformance` 是同一份。Wasm 插件不归它管，用 `WasmPluginConformance`。

```bash
xihan plugin verify --dir ./bin --exclude echoes.crash --sample 'echoes.create={"text":"hi"}' --envelopes events.list
xihan plugin verify --dir ./bin --json --quiet
```

| 选项 | 含义 |
| --- | --- |
| `--dir` | 插件目录（含 `xihan.manifest.json` 与 `entry` 指向的可执行文件），必填 |
| `--timeout` | 每一步的时限，秒数，大于 0、不超过 3600，缺省 15 |
| `--config` | `Configure` 下发的配置节，须是 JSON 对象，缺省 `{}` |
| `--sample <操作>=<json>` | 某个操作的请求样例，可重复；没有样例的操作以 `{}` 调用 |
| `--exclude <操作>` | 不调用的操作，可重复；用于故意崩溃或依赖宿主回调的操作 |
| `--envelopes <操作>` | 回显收到的信封的操作，用例 `event-envelope` 用它；不给时那个用例跳过 |
| `--case <用例>` | 只跑这些用例，可重复；缺省全部，用例名见[一致性套件与门禁](/testing/conformance#plugins-conformance-与-xihan-plugin-verify) |
| `--json` | 结果输出为 JSON 数组，全部跑完后一次写出 |
| `--quiet` | 不转发插件自己的输出 |

- 每个用例单独启动一次插件进程，一个没过不影响后面的。命令会执行插件目录里的程序，只对信得过的插件运行。
- 文本输出每个用例一行：`PASS` 后面是用时，`SKIP` 与 `FAIL` 后面是原因（英文），最后一行汇总。
- JSON 每项是 `case`、`passed`、`skipped`、`message`（没有时不写）、`durationMs`；跳过的 `passed` 也是 `true`。
- 插件写到 stderr 的内容（以及握手之后的 stdout）逐行转发到工具的 stderr。
- 命令不提供宿主回调服务：要回调宿主的操作会以失败应答，这算通过，但可能要等插件重试完，嫌慢就用 `--exclude` 排除。

| 情况 | 退出码 | 错误码 |
| --- | --- | --- |
| 全部通过或跳过 | 0 | — |
| 有用例没过 | 1 | —，原因在结果里，stderr 不写失败 JSON |
| 子命令或选项不对 | 64 | `HOSTING_VALIDATION_001` |
| 清单读不出、不是进程外插件或没写入口 | 2 | `PLUGINS_VALIDATION_001` |
| 入口文件不存在 | 3 | `PLUGINS_NOTFOUND_001` |
| Ctrl+C | 8 | — |

### mcp

```bash
xihan mcp [--path <目录>] [--locale <区域>]
dnx XiHan.Framework.Cli@<版本> --yes -- mcp
```

| 选项 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `--path` | 目录 | 当前目录 | 从这里向上找项目，读出项目引用的 `XiHan.Framework.*` 版本，与工具版本比较 |
| `--locale` | 区域 | 当前 UI 区域 | tool 的标题、描述、服务端说明与错误文案的语言 |

以 stdio 提供 MCP 服务（协议版本 `2025-06-18`），服务名与 `serverInfo.name` 都是 `xihan-framework`，`serverInfo.version` 是工具版本。工具内嵌一个最小的 XiHan 应用：内存本地化、`Protocols.Mcp` 与知识库特性，三个只读操作只暴露给 MCP，协议处理、`tools/list` 与 `tools/call` 都由 [Protocols.Mcp](/packages/protocols-mcp) 完成。

| tool | 标题 | 输入 | 用途 |
| --- | --- | --- | --- |
| `xihan_framework_info` | 包、特性与能力 | `name`（可省） | 包的安装命令、依赖、特性清单；能力 ID 的提供者与依赖方 |
| `xihan_framework_config` | 配置节 | `query`（可省） | 配置键的路径、类型、缺省值、取值范围与 appsettings 片段 |
| `xihan_framework_search` | 检索文档 | `query` 与 `limit`，或 `page` | 检索指南、包页、RFC、约定与 README，或读一页全文 |

三个 tool 的输入输出字段、查不到时的候选、数据来源与版本钉住的完整说明见 [MCP Server](/agents/mcp#三个-tool)。进程行为：

- stdin 每行一条 JSON-RPC 消息，按字节严格解码成 UTF-8，非法字节答复解析错误（-32700）后继续读下一行；stdout 只写协议消息。
- 内嵌应用不打印[启动 Banner](/startup/bootstrap#启动-banner)，stdout 与 stderr 都不写，也没有开关能打开：MCP 客户端把 stderr 当日志收集，每次启动都刷一段 Logo 只是噪声。
- 项目引用的框架版本与工具不同时，向 stderr 写一行提示，并把同一句话追加进服务端说明（`initialize` 结果的 `instructions`），提示改用 `dnx XiHan.Framework.Cli@<项目版本> --yes -- mcp`。
- stdin 关闭后内嵌应用按顺序停止，退出码 0。

### setup

```bash
xihan setup --client <claude|cursor|vscode|codex> [--mode <mcp|skill|both>] [--pin <版本>] [--path <目录>] [--dry-run] [--check]
```

| 选项 | 类型 | 缺省 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `--client` | `claude` / `cursor` / `vscode` / `codex` | — | 是 | 编码助手 |
| `--mode` | `mcp` / `skill` / `both` | `both` | 否 | `mcp` 只写服务配置，`skill` 只写使用技能 |
| `--pin` | 版本号 | 项目引用的框架版本，找不到时为工具版本 | 否 | 写进 `dnx XiHan.Framework.Cli@<版本>` 的版本 |
| `--path` | 目录 | 当前目录 | 否 | 从这里向上找项目根 |
| `--dry-run` | 开关 | 关 | 否 | 只打印将要写的内容，不写文件；要合并的配置读不了时照样打印它的片段，并在 stderr 说明原因，退出码 0 |
| `--check` | 开关 | 关 | 否 | 只核对是否就绪，不写文件；与 `--dry-run` 同给时以 `--check` 为准 |

每个客户端写哪些文件、合并规则与输出格式见 [MCP Server](/agents/mcp#用-setup-一步配好)。要点：JSON 配置只替换 `xihan-framework` 这一项，其余服务与顶层键原样保留，重复执行结果相同；技能文件整份覆盖；Codex 的服务配置在家目录，工具只打印片段，不改用户级文件。

### migrate

```bash
xihan migrate <来源版本> [--path <目录|.csproj|.slnx>] [--fixers <规则编号,…>] [--dry-run] [--report <文件>]
```

| 参数或选项 | 类型 | 缺省 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `<来源版本>` | 位置参数 | — | 是 | 应用当前所用的框架版本，用来选规则集 |
| `--path` | 目录或文件 | 当前目录 | 否 | 给 `.csproj` 或 `.slnx` 时取它所在的目录 |
| `--fixers` | 逗号分隔的规则编号 | 规则集的全部规则 | 否 | 只跑其中几条，仍按规则集里的顺序执行；不区分大小写 |
| `--dry-run` | 开关 | 关 | 否 | 只出结果不写文件；要写在位置参数之后，或写成 `--dry-run=true` |
| `--report` | 文件路径 | — | 否 | 另把 JSON 报告写到这个文件 |

::: warning 当前没有登记任何规则集
这一版工具的规则集是空的，任何来源版本都以 `CLI_VALIDATION_002` 失败（退出码 64），文案是「这一版工具没有任何迁移规则集，无法迁移 '<版本>'。」。来源版本最先核对，所以 `--path` 不存在（`CLI_NOTFOUND_002`）与 `--fixers` 不认识（`CLI_VALIDATION_003`）这两种失败要等有了规则集才会出现。
:::

机制按规范 RFC-0020 实现，规则集登记后即按下面的方式工作：

- 语法级改写：用 Roslyn 语法树，不加载 MSBuild 工作区；先扫描全部文件收集跨文件事实，再按规则顺序准备、改写、回写；生成文件、删除与改名在回写之后进行，`--dry-run` 时都跳过。
- 改不了的位置留下标记注释 `// xihan-migrate(<规则编号>): <说明>`；对已迁移的代码再跑一遍应当零改动。
- 跳过 `bin/`、`obj/`、`.git/`、`.vs/`、`node_modules/`、`*.g.cs`、`*.Designer.cs`，不跟随符号链接与目录联接（链接可能指向 `--path` 之外）。
- 源码按宽松的 UTF-8 读写，非法字节换成 U+FFFD。
- 终端输出：一张「规则 | 改动 | 标记 | 文件」的表，每条标记一行 `<文件>:<行>  <规则>  <说明>`，最后一行汇总「涉及 N 个文件、M 处改动，留下 K 个标记待处理。」；试运行再加一行「试运行：没有写入任何文件。」。
- `--report` 的 JSON：`version`、`path`、`dryRun`、`rules`（每条 `id`、`changed`、`markers`、`files`）、`markers`（每条 `rule`、`file`、`line`、`message`）。

### 退出码与错误码

退出码按错误码的 KIND 段映射，与应用的命令行宿主同一张表（[结果与错误处理](/web/errors#错误码)）：

| 退出码 | 含义 |
| --- | --- |
| 0 | 成功 |
| 1 | 未预期的异常；`plugin verify` 有用例没过 |
| 2 | 校验失败（`VALIDATION`） |
| 3 | 不存在（`NOTFOUND`） |
| 4 | 拒绝（`DENIED`） |
| 5 | 冲突（`CONFLICT`） |
| 6 | 不可用（`UNAVAILABLE`） |
| 7 | 超时（`TIMEOUT`） |
| 8 | 取消（Ctrl+C） |
| 64 | 用法错误：没有命令、命令不认识、选项取值不合法 |

工具自己的错误码：

| 错误码 | 命令 | 情形 | 退出码 |
| --- | --- | --- | --- |
| `CLI_NOTFOUND_001` | `pack` | 应用清单不存在 | 3 |
| `CLI_VALIDATION_001` | `pack` | 清单不合法，`detail` 列出全部问题 | 2 |
| `CLI_VALIDATION_001` | `pack` | `--only` 里有不认识的种类 | 64 |
| `CLI_VALIDATION_007` | `pack` | 要进 ConfigMap 的文件里有带值的凭据，`detail` 列出键路径（不带值），不写任何文件 | 2 |
| `CLI_UNAVAILABLE_001` | 转发命令 | `dotnet` 无法启动 | 6 |
| `CLI_VALIDATION_002` | `migrate` | 来源版本没有规则集（当前任何版本都是） | 64 |
| `CLI_NOTFOUND_002` | `migrate` | `--path` 不存在 | 3 |
| `CLI_VALIDATION_003` | `migrate` | `--fixers` 里有不认识的规则编号 | 64 |
| `CLI_VALIDATION_005` | `setup` | `--client` 或 `--mode` 取值不合法 | 64 |
| `CLI_NOTFOUND_004` | `setup` | `--path` 及其上级都没有项目 | 3 |
| `CLI_VALIDATION_006` | `setup` | 要合并的配置文件读不了（带注释的 JSONC、顶层不是对象、不是合法 UTF-8），不改动任何文件；带 `--dry-run` 时不报 | 2 |
| `CLI_CONFLICT_001` | `setup --check` | 配置或技能未就绪，`detail` 逐项列出 | 5 |
| `CLI_NOTFOUND_003` | `mcp` 的 tool | 查不到，文案带最接近的候选 | 以 `isError` 结果返回，不退出 |
| `CLI_VALIDATION_004` | `mcp` 的 tool | 检索既没给 `query` 也没给 `page` | 以 `isError` 结果返回，不退出 |
| `HOSTING_VALIDATION_001` | `plugin` | 子命令或选项不对 | 64 |
| `PLUGINS_VALIDATION_001` | `plugin verify` | 清单读不出、不是进程外插件或没写入口 | 2 |
| `PLUGINS_NOTFOUND_001` | `plugin verify` | 入口文件不存在 | 3 |
| `HOSTING_NOTFOUND_002` | 任意 | 未知命令 | 64 |

## 进阶与大型项目

### 小项目

单个应用、单人或小团队：全局安装 `xihan`，清单放在项目旁，`xihan pack` 之后 `docker compose -f deploy/compose.yaml up --build` 在一台机器上连同依赖服务起来；`xihan setup --client <助手>` 一次配好知识库。转发命令省去每次手写 `dotnet run --project … --`。

### 团队与 CI

- **钉住版本**：用本地工具清单，或在脚本里写 `dnx XiHan.Framework.Cli@<版本> --yes -- pack`，版本与项目引用的框架包一致。全局工具各人版本不同，生成的产物会有差异。
- **产物不漂移**：把 `deploy/` 提交进仓库，CI 里重新执行 `pack` 再比较工作区，有差异就失败；框架自己的示例由测试保证产物与清单一致，做法相同。

  ```bash
  dotnet tool restore
  dotnet xihan pack --manifest src/Orders/xihan.app.json
  git diff --exit-code -- src/Orders/deploy
  ```

- **多个应用**：每个可部署的应用各写一份清单，各自 `--manifest`、各自输出目录；同一个镜像拆成接口与后台两种角色时只需要一份清单，角色差异放在 Kustomize overlay 里（[Kubernetes](/deployment/kubernetes#接口与后台分开部署)）。
- **核对装配**：CI 里在测试之后运行 `xihan graph`、`xihan pipeline` 并保存输出，评审时能看出一次改动是否换了 Provider 或改了管道顺序。
- **核对插件**：写进程外插件的仓库在 CI 里构建后运行 `xihan plugin verify --dir <插件目录>`，看退出码即可；要逐条断言时加 `--json`。
- **知识库与技能**：`setup --check` 在 CI 或提交钩子里检查编码助手配置与当前工具版本是否一致，升级框架后它会提示重新执行 `setup`。

## 扩展

工具本身不提供扩展点：命令是内部类型，`pack` 的模板与知识库数据都随工具版本固定。需要的定制通常放在这些地方：

- **应用自己的命令**：在应用里实现 `ICommand` 并用 `AddXiHanCommand<T>()` 登记，应用的命令行宿主就能执行（[命令行宿主](/protocols/command-line)）；`xihan` 只转发四个内置命令名，自定义命令用 `dotnet run --project <项目> -- <命令>` 运行。
- **部署产物的差异**：不改生成的文件，用 Kustomize overlay 或 Compose override 叠加（[应用清单与 xihan pack](/deployment/pack#按环境叠加差异)）。
- **贡献框架时维护知识库**：包与特性清单 `Knowledge/catalog.json` 由测试从项目文件、`framework/README.md` 的包表与各特性的清单生成，与代码不一致时 `KnowledgeCatalogTests` 失败，在仓库根运行 `pwsh framework/scripts/Update-CliKnowledge.ps1` 重新生成；配置键索引 `Knowledge/configuration.json` 是人工整理的，`KnowledgeConfigurationTests` 逐条核对它与 Options、Provider 读取的键一致；文档、RFC、约定与各包 README 在构建工具时嵌入。

## 常见问题

### `xihan graph --project …` 报 64 或找不到命令

应用没有装配命令行宿主。在应用的 `Program.cs` 里调用 `AddXiHanCommandLine()` 并以 `RunXiHanCommandLineAsync(args)` 运行，写法见[命令行宿主](/protocols/command-line#最小示例)。Web 应用与命令行用的是两种宿主，常见做法是按第一个参数分流，或把业务能力包放进类库、另建一个命令行入口项目（[命令行宿主](/protocols/command-line#同一个可执行文件能既当-web-服务又当命令行吗)）。

### `xihan mcp` 是我应用的 MCP 服务吗

不是。`xihan mcp` 提供的是框架自身的知识库；应用装配 `McpProtocolFeature` 后自己的 `mcp` 命令要用 `dotnet run --project <项目> -- mcp` 启动，`xihan` 不转发 `mcp`。两者的区别见 [MCP Server](/agents/mcp)。

### 开关后面的参数丢了

解析器把开关后面紧跟的普通记号当成开关的值：`xihan migrate --dry-run <来源版本>` 里来源版本成了 `--dry-run` 的值，位置参数是空的。把开关放到最后，或写成 `--dry-run=true`。

### 升级工具后 `pack` 的产物变了

依赖服务的镜像、Dockerfile 的写法都由工具版本决定。产物提交进仓库后，升级工具那次提交里一并重新生成并审阅差异；依赖服务镜像的具体标签看生成的 `compose.yaml`。

### 帮助或失败文案不是中文

文案按 `--locale` 或当前 UI 区域协商。加 `--locale zh-CN`，或在终端设置对应的区域。失败的 `detail` 在 JSON 里以 `\u` 转义，脚本解析 JSON 后即是原文。

## 延伸阅读

- 站内：[xihan 工具](/agents/cli)、[MCP Server](/agents/mcp)、[应用清单与 xihan pack](/deployment/pack)、[Kubernetes](/deployment/kubernetes)、[命令行宿主](/protocols/command-line)、[Hosting.CommandLine](/packages/hosting-commandline)、[Protocols.Mcp](/packages/protocols-mcp)
- 规范：RFC-0016《应用清单与打包》、RFC-0020《版本迁移》
- 官方文档：[.NET 工具](https://learn.microsoft.com/zh-cn/dotnet/core/tools/global-tools)、[安装和使用本地工具](https://learn.microsoft.com/zh-cn/dotnet/core/tools/local-tools-how-to-use)
