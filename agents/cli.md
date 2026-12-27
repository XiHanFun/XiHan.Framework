来源：https://framework.docs.xihanfun.com/agents/cli

# xihan 工具

本页讲 AI 编程工具与开发者怎样在命令行核对一个基于本框架的应用：用应用自带的 `graph`、`pipeline`、`operations`、`invoke` 看装配结果、调一次操作，以及用 `xihan` 工具省去每次手写 `dotnet run`。命令的完整参考见 [Cli 包](/packages/cli)。

## 概念

AI 编程工具写完代码，最怕「看起来对」：特性忘了装配、Provider 没换成功、中间件排错了位置、操作没暴露到想要的协议。这些问题编译不报错，只有运行起来才知道。框架给每个装配了命令行宿主（`Hosting.CommandLine`）的应用内置了几条自省命令，它们读的是应用此刻装配出的能力图谱、管道与操作登记表，结果与运行时一致，不依赖文档写得对不对，也不需要启动 HTTP 服务或外部设施。

| 想确认的事 | 命令 | 看什么 |
| --- | --- | --- |
| 装配了哪些特性、每个能力由谁提供 | `graph` | 能力图谱：每个特性一段，清单 ID 与版本（默认实现标 `(default)`、被顶替的标 `(shadowed)`），`provides` 行（没被选中的标 `(not selected)`），`requires … -> <提供者>` 行 |
| 中间件是否在预期阶段、先后顺序对不对 | `pipeline` | 各管道阶段与中间件的最终顺序 |
| 操作是否登记、暴露到了哪些协议、要什么权限 | `operations` | 每行 `ID<TAB>稳定性<TAB>暴露的协议<TAB>授权`；授权列是 `permission=…` 或 `policy=…`，声明了 `StepUpMaxAge` 时再加 `,stepUpMaxAge=<秒>`，都没有是 `-` |
| 操作的真实行为 | `invoke <操作 ID>` 或 `<资源> <动词>` | 经完整内核管道调用一次，看响应与错误码 |

运行这些命令有两条路：直接 `dotnet run --project <项目> -- <命令>`，或用 `xihan <命令>` 让工具替你找项目、拼命令行。`xihan` 只是转发，命令始终由应用执行：

> 图：转发命令：xihan 只负责找到项目并起 dotnet run，命令由应用自己的命令行宿主在装配好的应用上执行，输出与退出码原样回到调用方

`xihan` 是 .NET 工具包 `XiHan.Framework.Cli` 的命令名。除了转发，它还负责生成部署产物（`pack`）、核对进程外插件（`plugin verify`）与提供框架知识库（`mcp`、`setup`），见下文[xihan 的其他命令](#xihan-的其他命令)。

## 快速开始

在框架仓库根运行命令行示例 `framework/samples/SimpleCli`，先直接用 `dotnet run`：

```bash
dotnet run --project framework/samples/SimpleCli -- operations
dotnet run --project framework/samples/SimpleCli -- greetings create --name Ada --times 2
dotnet run --project framework/samples/SimpleCli -- invoke greetings.create --json '{"name":"Ada","times":99}'; echo $?
```

第三条的 `times` 超出 1–10，stderr 输出一行失败 JSON（错误码 `SAMPLES_VALIDATION_001`），退出码 2。

装上 `xihan` 后，同样的命令可以这样写：

```bash
dotnet tool install --global XiHan.Framework.Cli
xihan operations --project framework/samples/SimpleCli
xihan greetings create --name Ada --times 2 --project framework/samples/SimpleCli
```

在应用清单 `xihan.app.json` 所在目录执行时可以省掉 `--project`，工具会读清单里的 `project`。

## 详细用法

### 应用要做的准备

自省命令由命令行宿主提供。应用在通用宿主上调用 `AddXiHanCommandLine()` 并以 `RunXiHanCommandLineAsync(args)` 运行，`help`、`graph`、`pipeline`、`operations`、`invoke` 就可用；加入 `McpProtocolFeature` 后还有 `mcp`。完整的 `Program.cs` 见[命令行宿主](/protocols/command-line#最小示例)。Web 应用与命令行用两种宿主，常见做法是按第一个参数分流，或把能力包放进类库、另建一个命令行入口项目。

### 调用操作

`invoke` 与 `<资源> <动词>` 简写把操作经完整内核管道调用一次，认证、授权、校验、事务与 HTTP 调用相同：

```bash
xihan invoke orders.create --json '{"name":"widget","amount":3}'
xihan invoke orders.create --data ./order.json
xihan orders create --name widget --amount 3 --tenant acme --locale zh-CN --timeout 30
```

| 选项 | 作用 |
| --- | --- |
| `--json <对象>` / `--data <文件>` / `--<字段> <值>` | 请求载荷的三种来源，写法见[命令行宿主](/protocols/command-line#调用操作与载荷来源) |
| `--authorization '<方案> <值>'` | 凭据；没有时取环境变量 `XIHAN_AUTHORIZATION` |
| `--tenant`、`--correlation`、`--locale`、`--timeout` | 租户、关联 ID、区域、超时秒数，进入调用上下文 |

只有暴露给命令行的操作能被调用；`operations` 会列出全部操作，包括没有暴露给命令行的，用来核对各协议上的暴露情况。凭据放进环境变量，比写在参数里更不容易出现在进程列表与 shell 历史中。

### 转发规则

`xihan graph`、`pipeline`、`operations`、`invoke` 与简写都按同一规则转发：

| 项 | 规则 |
| --- | --- |
| 项目 | `--project`；没给时取当前目录 `xihan.app.json` 的 `project`（相对清单目录）；都没有时交给 `dotnet run` 在当前目录找 |
| 构建配置 | `--configuration`，缺省 `Release` |
| 其余选项 | 除 `--project`、`--configuration` 外原样转发，含 `--locale` |
| 输出 | 应用的 stdout、stderr 逐行转发 |
| 退出码 | 应用进程的退出码；`dotnet` 启动不了时为 `CLI_UNAVAILABLE_001`、退出码 6；Ctrl+C 结束应用进程树、退出码 8 |

简写只在命令名不是 `xihan` 已登记的命令时生效，资源段叫 `pack`、`plugin`、`mcp`、`setup`、`migrate`、`version`、`help` 的操作要写完整的 `xihan invoke <操作 ID>`。`xihan <命令> --help` 显示的是 `xihan` 自己的帮助；要看应用的帮助，运行 `dotnet run --project <项目> -- help`。

### 输出与退出码

这些命令的输出为脚本与 AI 编程工具设计：

- 成功：结果写 stdout，`invoke` 写一行响应 JSON，退出码 0。
- 失败：stderr 最后一行是 JSON `{"code":"<错误码>","detail":"<文案>","traceId":"<trace-id>"}`（还没发起调用就失败时没有 `traceId`）；stderr 同时承载日志，取最后一行再解析。
- 退出码按错误码的 KIND 段映射：校验失败 2、不存在 3、拒绝 4、冲突 5、不可用 6、超时 7、取消 8、其他 1，用法错误 64。对照表见[结果与错误处理](/web/errors#错误码)，细节见[命令行宿主](/protocols/command-line#输出与退出码)。

AI 编程工具据此不必解析文案：看退出码判断成败，看 `code` 判断原因。

### xihan 的其他命令

| 命令 | 作用 | 详见 |
| --- | --- | --- |
| `xihan pack` | 从 `xihan.app.json` 生成 Dockerfile、Kustomize、Compose 与 Aspire 产物 | [应用清单与 xihan pack](/deployment/pack) |
| `xihan plugin verify --dir <插件目录>` | 以宿主身份核对任何语言写的进程外插件 | [Cli 包](/packages/cli#plugin-verify) |
| `xihan mcp` | 以 stdio 提供框架知识库的 MCP 服务 | [MCP Server](/agents/mcp) |
| `xihan setup --client <claude\|cursor\|vscode\|codex>` | 把知识库服务与使用技能写进编码助手的项目配置 | [MCP Server](/agents/mcp#用-setup-一步配好) |
| `xihan migrate <来源版本>` | 按来源版本的规则集改写源码；这一版没有登记任何规则集，任何版本都以 `CLI_VALIDATION_002` 失败 | [Cli 包](/packages/cli#migrate) |
| `xihan version` | 打印 `XiHan Framework <版本>` | — |
| `xihan help` | 命令列表 | — |

## 进阶与大型项目

### 让 AI 编程工具自己核对

在项目说明文件（`AGENTS.md`、`CLAUDE.md` 等）里写明「改完运行 `graph`、`pipeline`、`operations` 核对」，AI 编程工具会在提交前自查；现成的提示词见 [For Agents](/agents/agents#复制这段提示词)。比对改动前后的输出最有效：

```bash
xihan graph --project src/Shop.Cli > before.txt
# 修改代码后
xihan graph --project src/Shop.Cli > after.txt
git diff --no-index before.txt after.txt
```

### 在 CI 里

- 每次转发都经 `dotnet run` 构建一次应用。CI 里先 `dotnet build -c Release`，之后直接运行构建出的应用可执行文件更快，结果相同。
- 把 `graph` 与 `pipeline` 的输出存成构建产物，评审时能看出一次改动是否换了 Provider、改了管道顺序。
- `invoke` 适合做冒烟检查：用测试租户与只读操作，判断退出码即可。
- 团队里固定工具版本：用本地工具清单（`dotnet new tool-manifest` 后 `dotnet tool install XiHan.Framework.Cli`，CI 里 `dotnet tool restore`），或写成 `dnx XiHan.Framework.Cli@<版本> --yes -- <命令>`。

### 多个应用

一个仓库里有多个可执行项目时，每次用 `--project` 指明，或在各自目录放一份 `xihan.app.json` 再进入该目录执行。同一镜像拆成接口与后台两种角色时，自省命令看到的是同一份装配；角色只影响启动哪些后台工作，见[按节点角色启动](/startup/lifecycle#按节点角色启动)。

## 常见问题

### 转发后应用启动成 Web 服务、一直不退出

`--project` 指到的是没有命令行宿主的 Web 入口项目：`dotnet run -- graph` 里的 `graph` 被当成普通参数忽略，应用照常启动 Kestrel。按[应用要做的准备](#应用要做的准备)给应用加上命令行入口，再把 `--project` 指向它。

### 每次执行都很慢

转发走的是 `dotnet run --configuration Release`，每次都会检查并构建项目。频繁调用时先构建一次，再直接运行应用的可执行文件；或用 `--configuration Debug` 与开发时共用同一份构建输出，增量构建更快。

### 为什么 `xihan mcp` 不是我应用的 MCP 服务

`xihan mcp` 是框架知识库，`xihan` 不转发 `mcp`。应用自己的 stdio MCP 服务用 `dotnet run --project <项目> -- mcp` 启动，见 [MCP Server](/agents/mcp#应用的-mcp-端点)。

### 开关后面的值被吞掉了

解析器把开关后面紧跟的普通记号当成它的值。开关放到最后，或写成 `--flag=true`。

## 延伸阅读

- 站内：[For Agents](/agents/agents)、[MCP Server](/agents/mcp)、[LLMs.txt](/agents/llms)、[Cli 包](/packages/cli)、[命令行宿主](/protocols/command-line)、[Hosting.CommandLine](/packages/hosting-commandline)、[基础概念：可观测性](/concepts/observability)
- 官方文档：[dotnet run](https://learn.microsoft.com/zh-cn/dotnet/core/tools/dotnet-run)、[.NET 工具](https://learn.microsoft.com/zh-cn/dotnet/core/tools/global-tools)
