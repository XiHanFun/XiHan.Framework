来源：https://framework.docs.xihanfun.com/agents/agents

# For Agents

本页给 Claude Code、Cursor、Codex、GitHub Copilot 这类 AI 编程工具与使用它们的开发者：一段可以直接放进项目说明文件的提示词、框架为 AI 编程工具准备了哪些资料，以及写完代码后怎样让它自己核对。

::: tip 和开发指南里的「AI」章不是一回事
本章讲的是用 AI 编程工具写基于 XiHan Framework 的代码。要在应用里接入大模型、把操作暴露成模型工具，见开发指南的 [AI](/ai/chat) 与 [MCP](/protocols/mcp)。
:::

## 概念

AI 编程工具最常犯的错不是语法错，而是「编造」：包名、配置键、扩展方法名凭记忆补全，看起来像，实际不存在或属于另一个版本。本框架的写法又很显式（特性要登记、依赖按能力 ID 声明、操作要登记序列化上下文），漏一步编译不一定报错，运行时才失败。所以给 AI 编程工具的资料分两头：写之前能查证，写之后能核对。

> 图：AI 编程工具写代码前从文档与按版本钉住的知识库查证，写完后用应用自己的命令核对装配结果

| 资料 | 内容 | 位置 |
| --- | --- | --- |
| LLMs.txt 与单页 Markdown | 文档站的纯文本：索引、全文、教程与包参考分册，任一页地址后加 `.md` 得到这页 | [LLMs.txt](/agents/llms) |
| 框架知识库 MCP | `xihan_framework_info`（包、特性、能力）、`xihan_framework_config`（配置键与缺省值）、`xihan_framework_search`（文档检索与全文），数据与项目引用的框架版本一致 | `xihan mcp`，见 [MCP Server](/agents/mcp) |
| 公开 API 清单 | 每个包的 `PublicAPI.Shipped.txt` 与 `PublicAPI.Unshipped.txt`，逐行列出公开类型与成员 | 框架源码 `framework/src/<包 ID>/` |
| 规范 | RFC、术语表、能力 ID、错误码、Baggage 键、操作 ID 文法 | [XiHan Spec](https://github.com/XiHanFun/framework-spec) |
| 应用自省命令 | `graph`（能力图谱）、`pipeline`（管道顺序）、`operations`（操作登记表）、`invoke`（调一次操作） | 应用的命令行宿主，或 `xihan` 转发，见 [xihan 工具](/agents/cli) |
| 应用的 MCP 端点 | 把应用自己的操作作为 MCP tool 交给 AI 编程工具调用 | 见 [MCP Server](/agents/mcp#应用的-mcp-端点) |

怎么选：查「框架有什么、叫什么、缺省值多少」用知识库 MCP，它最准且按版本钉住；理解概念与写法读文档页；确认「我的应用此刻是什么样」只能运行应用自己的命令。MCP 协议本身见[基础概念：MCP](/concepts/mcp)。

## 快速开始

在项目根执行一次，把知识库服务与使用技能写进你用的编码助手（`--client` 取 `claude`、`cursor`、`vscode` 或 `codex`）：

```bash
dnx XiHan.Framework.Cli --yes -- setup --client claude
```

再把下一节的提示词放进项目说明文件，重启编码助手。之后它写代码前会先查知识库，写完会运行自省命令核对。

## 复制这段提示词

放进项目的 `AGENTS.md`、`CLAUDE.md`、`.cursor/rules` 或 `.github/copilot-instructions.md`：

```text
这个项目的后端用 XiHan Framework（.NET 10）。写代码前读文档站的 llms.txt，按需取其中列出的页面（页面地址后加 .md 得到 Markdown）。

框架的写法：
- 装配：特性实现 IFeature，带 Manifest（按能力 ID 声明 Requires），在 Program.cs 用 builder.AddXiHan(x => x.UseFeature<T>()) 显式加入；服务在 Configure 里显式注册。
- 接口：一个操作一个类，[Operation("<资源复数>.<动词>")] + IOperation<TRequest, TResponse>，请求与响应登记到 JsonSerializerContext，特性里调用 context.AddGeneratedOperations()。
- 失败：返回 Result / Error，不抛异常；错误码 <域>_<KIND>_<NNN>，Error 的第二个参数是消息键常量，文案写在 Localization/<区域>.json（10 种区域各一个文件）。
- 横切逻辑：写 IPipelineMiddleware，按 PipelineStage 登记；跨包依赖用 After/Before 声明次序。

包名、能力 ID、配置键与缺省值用 xihan-framework MCP 工具查（xihan_framework_info / xihan_framework_config / xihan_framework_search）；类型、成员与命名空间以项目引用的框架源码或包的 PublicAPI.Shipped.txt / PublicAPI.Unshipped.txt 为准，不确定时先查，不要凭记忆补全。
改完后运行应用的 graph、pipeline、operations 命令（或 xihan graph --project <项目>）核对能力图谱、管道顺序与操作登记。
```

文档站地址是 `https://framework.docs.xihanfun.com`；在 XiHan.Framework 仓库内工作时，直接读 `docs/` 下的 Markdown 源文件，内容与站点相同。`setup` 写入的使用技能讲的是同一套写法，两者配合使用：技能告诉编码助手何时查、怎么查，提示词写明项目自己的约定。

## 给 AI 编程工具的检查清单

AI 编程工具写完代码后，按这几项自查最容易出错的地方：

| 检查项 | 漏了会怎样 | 怎么核对 |
| --- | --- | --- |
| 每个新特性都在 `AddXiHan` 里 `UseFeature` 了，清单 ID 唯一，`Requires` 用 `<领域>Capabilities` 常量 | 特性不生效，或依赖的能力找不到提供者 | `graph` |
| 每个操作的请求与响应类型都登记到了 `JsonSerializerContext` | 编译报 `XHG002` | 编译 |
| 操作的 `Permission` 引用的权限码在特性里用 `AddPermission` 登记过 | 启动即失败，`KERNEL_VALIDATION_005` | 启动、`operations` |
| 操作的 `Policy` 与端点上 `RequireXiHanPolicy` / `RequireXiHanPermission` 引用的策略存在、权限码已登记 | 启动即失败，`SECURITY_VALIDATION_004` | 启动 |
| 新增的消息键在每个语言文件里各有一行，占位符与 `en-US.json` 一致 | 缺的语言回退成默认区域的文案；占位符不一致时参数填不进去 | 测试、`invoke --locale` |
| 管道外使用仓储时自己开了工作单元（`UnitOfWorkScope.RunAsync`） | 仓储抛出带 `PERSISTENCE_UNAVAILABLE_001` 的异常 | [工作单元与事务](/persistence/unit-of-work#在管道外开工作单元) |
| 没有引入反射、`dynamic` 或运行期程序集扫描 | 裁剪与 Native AOT 分析报警告，发布后行为不可靠 | AOT 分析警告 |

## 进阶与大型项目

**小项目**：一个仓库、一个应用。仓库根放一份说明文件（上面的提示词加上项目自己的约定），执行一次 `setup`，把生成的配置与技能文件一起提交，团队成员拉下代码就有同样的环境。

**多服务仓库**：

- 说明文件分层写：仓库根写通用约定（框架写法、提交规范），各服务目录再写本服务的特性、绑定与端口；多数编码助手会按目录就近读取。
- 各服务的框架版本保持一致，用中央包管理 `Directory.Packages.props` 统一写版本；知识库按仓库检测到的版本钉住，版本混用时查到的数据可能对不上。
- 升级框架的那次提交里同时重新执行 `setup`；CI 里跑 `setup --check`，配置与版本不一致时以退出码 5 失败。
- 把 `graph`、`pipeline` 的输出存成 CI 产物，评审 AI 编程工具的改动时对比前后差异，能看出是否换了 Provider、改了管道顺序。

**权限与安全**：知识库只读、离线；应用的 MCP 端点能写数据，只连本地或测试环境，用权限最小的开发账号，凭据放环境变量，不提交进仓库。

## 常见问题

### 编码助手还是写出了不存在的配置键

确认知识库服务已连上（编码助手的 MCP 面板里能看到 `xihan-framework`），并在提示词里写明「配置键只用 `xihan_framework_config` 查得到的」。框架之外的配置（ASP.NET Core、第三方库、应用自己的节）不在知识库里。

### 提示词和使用技能冲突吗

不冲突。技能是工具内置的通用说明，随工具版本更新；提示词放项目自己的约定。两边写法不同时以项目说明为准，并在提示词里写明。

### 团队里有人不用 MCP

提示词里的 `llms.txt` 与单页 Markdown 不需要任何安装；在仓库里工作时直接读 `docs/` 源文件即可。知识库是更准、按版本钉住的补充。

### AI 编程工具改完说「已验证」，但运行失败

让它按上面的检查清单逐项运行命令并贴出输出：`graph` 看特性与提供者、`operations` 看操作登记、`invoke` 调一次关键操作看退出码。只读代码不运行，发现不了装配问题。

## 延伸阅读

- 站内：[MCP Server](/agents/mcp)、[xihan 工具](/agents/cli)、[LLMs.txt](/agents/llms)、[快速上手](/getting-started/first-app)、[能力包与中间件](/extending/feature)、[基础概念：MCP](/concepts/mcp)
- 外部：[Model Context Protocol](https://modelcontextprotocol.io/)、[llms.txt 约定](https://llmstxt.org/)
