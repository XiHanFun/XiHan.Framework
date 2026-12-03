来源：https://framework.docs.xihanfun.com/agents/mcp

# MCP Server

本页讲怎样把两种 MCP 服务接进 Claude Code、Cursor、VS Code、Codex：框架自带的知识库 `xihan mcp`，让 AI 编程工具按项目所用的版本查证包、能力、配置键与文档；以及你的应用自己的 MCP 端点，让 AI 编程工具在开发时直接调用应用的操作。

## 概念

MCP（Model Context Protocol）是 AI 应用调用外部工具的开放协议：服务端以 `tools/list` 列出工具及其输入输出 JSON Schema，客户端以 `tools/call` 调用。协议本身见[基础概念：MCP](/concepts/mcp)与 [MCP 官方文档](https://modelcontextprotocol.io/)。和本框架有关的 MCP 服务有两种，用途完全不同：

> 图：同一个 AI 编程工具可以同时连两种 MCP 服务：框架知识库只读、离线、按版本钉住；应用的端点调用你自己的操作，走完整内核管道

| | 框架知识库 `xihan mcp` | 应用的 MCP 端点 |
| --- | --- | --- |
| 回答的问题 | 框架有哪些包、某个能力谁提供、某个配置键叫什么、缺省值多少、文档怎么写 | 我的应用里这个操作调用后返回什么 |
| 提供者 | `XiHan.Framework.Cli` 工具 | 装配了 `McpProtocolFeature` 的应用 |
| tool | 固定三个：`xihan_framework_info`、`xihan_framework_config`、`xihan_framework_search` | 应用里暴露给 MCP 的操作，名字 `{resource}_{verb}` |
| 传输 | stdio | Streamable HTTP（`POST /mcp`）或 stdio（应用的 `mcp` 命令） |
| 数据 | 嵌在工具里，离线、只读，不需要应用在运行 | 应用的真实数据，经完整内核管道，可能写库 |
| 凭据 | 不需要 | 按应用的认证配置给 |

建议两种都配：写代码前让 AI 编程工具用知识库查证，免得它凭记忆编出不存在的包名或配置键；写完后用应用端点或[应用自省命令](/agents/cli)核对结果。

## 快速开始

在项目根（含 `.git`、解决方案或项目文件的目录）执行一条命令，按你用的编码助手选 `--client`：

```bash
dnx XiHan.Framework.Cli --yes -- setup --client claude    # 或 cursor、vscode、codex
```

它读出项目引用的 `XiHan.Framework.*` 版本，把 `xihan-framework` 服务写进该助手的项目配置，再写入一份使用技能（告诉助手什么时候查、怎么查）。输出类似：

```text
已在 /src/shop/.mcp.json 的 'mcpServers' 里写入 'xihan-framework'：
{
  "mcpServers": {
    "xihan-framework": {
      "command": "dnx",
      "args": [
        "XiHan.Framework.Cli@<版本>",
        "--yes",
        "--",
        "mcp"
      ]
    }
  }
}
已写入 /src/shop/.claude/skills/xihan-framework/SKILL.md。
```

确认就绪，然后重启编码助手让它载入新配置：

```bash
dnx XiHan.Framework.Cli --yes -- setup --client claude --check
# claude 的 XiHan.Framework.Cli@<版本> 配置已就绪。
```

之后可以直接问助手「`XiHan:Caching:Redis` 有哪些配置键」「哪个包提供 `caching.distributed`」，它会调用知识库的 tool 回答。

::: tip 前置条件
需要 .NET 10 SDK（自带 `dnx`）。`dnx` 首次运行某个版本时会从 NuGet 下载工具包，`--yes` 跳过确认提示；之后用本地缓存。
:::

## 框架知识库 xihan mcp

### 三个 tool

三个 tool 都只读：注解 `readOnlyHint` 为真、`destructiveHint` 为假、`idempotentHint` 为真，客户端通常不会每次都要求确认。成功结果同时给 `structuredContent` 与一段文本内容，文本就是同一份 JSON；每个结果都带 `version`，即数据所属的框架版本。查不到或参数不对时返回 `isError` 结果，文本形如 `CLI_NOTFOUND_003: 框架索引里没有与 'xxx' 匹配的条目。最接近的：…`，不是协议错误，助手可以据此换个写法再查。

#### xihan_framework_info

查包、特性或能力。输入 `{ "name": string }`，可省。

| `name` 的写法 | 示例 | 返回 |
| --- | --- | --- |
| 不给 | — | `index`：全部包的 `id`、`ring`、`summary`、`features` |
| 包 ID 或短名 | `XiHan.Framework.Caching.Redis`、`Caching.Redis` | `packages`：这个包的完整信息 |
| 包页名 | `caching-redis`、`packages/caching-redis.md` | 同上 |
| 清单 ID | `xihan.caching.redis` | 同上 |
| 特性类型名 | `RedisCachingFeature` | 同上 |
| 能力 ID | `caching.distributed`（可带 `@版本`） | `capability`：提供者与依赖方 |

包的字段：

| 字段 | 内容 |
| --- | --- |
| `id`、`ring`、`summary`、`description` | 包 ID、环层、一句话摘要、包描述 |
| `install` | 安装命令 `dotnet add package <包 ID> --version <版本>` |
| `references` | 引用的框架包 |
| `dependencies` | 第三方包（`id`、`version`） |
| `frameworkReferences` | 共享框架引用 |
| `features` | 每个特性的清单：`type`、`package`、`id`、`kind`、`role`、`stability`、`provides`（能力 ID 与版本）、`requires`（`id`、`version`、`optional`）、`bindings`（`name`、`type`、`required`）、`config`（配置节）、`pipeline`（`middleware`、`stage`、`before`、`after`）、`operations`、`permissions`、`health` |
| `sections` | 包读取的配置节 |
| `docs` | 相关文档页 |

能力的字段：`id`；`providers`（`feature`、`type`、`package`、`role`、`version`，`role` 为 `default` 的是零外部依赖的默认实现）；`requiredBy`（`feature`、`package`、`version`、`optional`）。查不到时文案带至多 8 个候选：按名字的包含关系或编辑距离不超过 2 挑出。

#### xihan_framework_config

查配置键。输入 `{ "query": string }`，可省。

| `query` 的写法 | 示例 | 匹配 |
| --- | --- | --- |
| 不给 | — | `index`：全部配置节的 `section`、`package`、`options`、`keys`（键数） |
| 配置节 | `XiHan:Messaging:Kafka` | 这一节及其下子节 |
| 完整键路径 | `XiHan:Caching:Redis:KeyPrefix` | 键所在的节；路径里按名字展开的段（如命名实例名）任意值都能匹配 |
| 包 ID 或短名 | `Caching.Redis` | 包读取的全部配置节；包不读任何配置节时返回 `CLI_NOTFOUND_003` |
| Options 类名 | `RedisCachingOptions` | 这个类绑定的节 |
| 键名或说明里的文字 | `KeyPrefix`、`连接字符串` | 含这些键的节 |

`sections` 每一项：`section`、`options`（Options 类全名）、`package`、`binding`（这一节对应的资源绑定名，有才给）、`keys`、`appsettings`（按缺省值写出、必填项填示例值的 appsettings 片段）。`keys` 每一项：

| 字段 | 内容 |
| --- | --- |
| `path` | 完整键路径 |
| `type` | `string`、`number`、`boolean` 等 |
| `default` | 缺省值，没有缺省值时省略 |
| `required` | 是否必填 |
| `minimum`、`exclusiveMinimum`、`maximum` | 取值范围，有才给 |
| `values` | 可选值，有才给 |
| `summary` | 说明 |
| `readBy` | 不由这一节的 Options 类、而由 Provider 直接读取的键，给出读取它的类型全名 |

#### xihan_framework_search

检索文档或读一页全文。输入 `{ "query": string, "page": string, "limit": integer }`，`limit` 取 1–50，缺省 10。

- 给 `page` 时读一页，返回 `page`：`path`、`title`、`summary`、`markdown`（全文）。`page` 可写仓库内路径（`docs/getting-started/first-app.md`，可省 `docs/` 与 `.md`）、RFC 或约定的文件名、RFC 编号（`0006`、`rfc-0006`）、包 ID（读这个包的 README），或在全部页面里唯一的文件名。
- 不给 `page` 时按 `query` 检索：空格分开的词必须同时出现，不区分大小写；返回 `results`，每条 `path`、`title`、`summary`、`score`、`snippet`（至多 160 字的摘录），按 `score` 从高到低。
- 两者都没给返回 `CLI_VALIDATION_004`；没有命中返回 `CLI_NOTFOUND_003`；`limit` 超出 1–50 时请求在契约校验处就被拒绝（`KERNEL_VALIDATION_003`）。

::: details 检索的打分
每个词在页面标题或路径里出现得 20 分，再按含有这个词的行加分：以 `#` 开头的标题行每行 5 分，其他行每行 1 分；单个词最多计 60 分，有一个词完全没出现这页就不算命中，各词得分相加。检索范围是文档站全部页面、规范的 RFC 与约定、各包 README；使用技能文件不在其中。
:::

### 数据从哪里来

知识库在构建工具时嵌进程序集，运行时不联网、不读项目源码：

| 数据 | 来源 | 怎样保持准确 |
| --- | --- | --- |
| 包与特性清单 | 由测试从项目文件、`framework/README.md` 的包表与各特性的清单生成 | 与代码不一致时测试失败，重新生成后才能合入 |
| 配置键索引 | 人工整理，逐键写类型、缺省值、范围与说明 | 测试逐条核对它与 Options、Provider 读取的键一致 |
| 文档全文 | 文档站 `docs/` 下全部 Markdown、规范的 `rfcs/` 与 `conventions/`、各包 README | 构建时嵌入，与同版本的文档站内容相同 |

所以知识库回答的是「这个版本的框架」，不是「你的应用」：你的应用装配了哪些特性、实际生效的配置是什么，要用应用的 `graph` 命令或[应用自省命令](/agents/cli)看。

### 版本钉住

数据随工具版本走，项目用哪一版框架，就该运行哪一版工具：

> 图：版本钉住：setup 读出项目引用的框架版本写进启动命令，dnx 按这个版本运行工具，查到的数据与项目一致；mcp 每次启动再核对一次

- **检测项目版本**：从 `--path`（缺省当前目录）向上找项目根，优先 git 根，否则是第一个含 `*.sln*` 或 `*.csproj` 的目录；再向下扫描 `.csproj` 与 `.props`（至多 2000 个文件，跳过 `.git`、`.vs`、`.idea`、`bin`、`obj`、`node_modules`、`dist`、`artifacts`、`TestResults` 与链接目录），找 `<PackageReference>` 或中央包管理的 `<PackageVersion>` 里 `Include="XiHan.Framework.…"` 的 `Version`，取被引用次数最多的版本，次数相同取字典序靠后的。
- **写进命令**：`setup` 把这个版本写成 `dnx XiHan.Framework.Cli@<版本> --yes -- mcp`；`--pin` 可以指定别的版本，项目里检测不到版本时用工具自己的版本。
- **启动时核对**：`xihan mcp` 每次启动都按同样的规则检测一次，版本与工具不同就向 stderr 写一行提示，并把同一句话追加进服务端说明，助手在 `initialize` 时就能看到；服务照常提供。

::: warning 检测不到的写法
检测只认属性写在同一个标签里、`Include` 在 `Version` 之前、版本是字面值的写法。版本写成 MSBuild 属性（`Version="$(XiHanVersion)"`）或子元素 `<Version>` 时检测不到，用 `setup --pin <版本>` 明确指定。
:::

### 用 setup 一步配好

```bash
xihan setup --client <claude|cursor|vscode|codex> [--mode mcp|skill|both] [--pin <版本>] [--path <目录>] [--dry-run] [--check]
```

选项的类型、缺省值与错误码见 [Cli 包](/packages/cli#setup)。各客户端写的文件：

| `--client` | MCP 服务配置 | 使用技能 |
| --- | --- | --- |
| `claude` | 项目根 `.mcp.json` 的 `mcpServers`；Windows 上命令写成 `cmd /c dnx …` | `.claude/skills/xihan-framework/SKILL.md` |
| `cursor` | `.cursor/mcp.json` 的 `mcpServers` | `.agents/skills/xihan-framework/SKILL.md` |
| `vscode` | `.vscode/mcp.json` 的 `servers`，这一项带 `"type": "stdio"` | `.agents/skills/xihan-framework/SKILL.md` |
| `codex` | 不写文件，打印要加进 `~/.codex/config.toml` 的片段 | `.agents/skills/xihan-framework/SKILL.md` |

- **合并而不覆盖**：JSON 配置只替换 `xihan-framework` 这一项，别的服务与顶层键原样保留，重复执行结果相同；写出时缩进、LF 换行、UTF-8 无 BOM、末尾一个换行。
- **读不了就不写**：要合并的配置文件带注释（JSONC）、顶层不是对象、或不是合法 UTF-8 时以 `CLI_VALIDATION_006` 失败，一个文件都不写。加上 `--dry-run` 不会失败：stderr 写一行与失败时 `detail` 相同的说明，stdout 以「把下面这段加进 `<文件>`：」给出这一项要合并的片段，其余各项照常列出，退出码 0，照这段手工合并即可。
- **技能整份覆盖**：`SKILL.md` 是工具内置的使用说明，每次整份写入；`--mode both` 时 Codex 也会写它。
- **核对**：`--check` 逐项比较配置项与技能文件内容是否与当前工具版本期望的一致，全部一致输出「`<client>` 的 XiHan.Framework.Cli@`<版本>` 配置已就绪。」，否则以 `CLI_CONFLICT_001`（退出码 5）列出缺少或不一致的项。Codex 的家目录配置无法核对，只核对技能文件。

### 手写配置

不想运行 `setup`，或配置文件是 JSONC 时，按客户端把下面这一项合并进去，`<版本>` 写项目引用的 `XiHan.Framework.*` 版本：

::: code-group

```json [Claude Code：.mcp.json]
{
  "mcpServers": {
    "xihan-framework": {
      "command": "dnx",
      "args": ["XiHan.Framework.Cli@<版本>", "--yes", "--", "mcp"]
    }
  }
}
```

```json [Claude Code（Windows）：.mcp.json]
{
  "mcpServers": {
    "xihan-framework": {
      "command": "cmd",
      "args": ["/c", "dnx", "XiHan.Framework.Cli@<版本>", "--yes", "--", "mcp"]
    }
  }
}
```

```json [Cursor：.cursor/mcp.json]
{
  "mcpServers": {
    "xihan-framework": {
      "command": "dnx",
      "args": ["XiHan.Framework.Cli@<版本>", "--yes", "--", "mcp"]
    }
  }
}
```

```json [VS Code：.vscode/mcp.json]
{
  "servers": {
    "xihan-framework": {
      "type": "stdio",
      "command": "dnx",
      "args": ["XiHan.Framework.Cli@<版本>", "--yes", "--", "mcp"]
    }
  }
}
```

```toml [Codex：~/.codex/config.toml]
[mcp_servers.xihan-framework]
command = "dnx"
args = ["XiHan.Framework.Cli@<版本>", "--yes", "--", "mcp"]
```

:::

技能文件可以用 `setup --mode skill` 单独写出。

## 应用的 MCP 端点

`Protocols.Mcp` 把应用里暴露给 MCP 的操作发布为 MCP tool：tool 名是 `{resource}_{verb}`（`orders.create` → `orders_create`），输入与输出的 JSON Schema 取自操作契约，标题与描述取自消息目录里的 `<操作 ID>.title` / `<操作 ID>.description`，按调用方区域翻译。`tools/call` 以一次独立调用经过完整的内核管道，认证、授权、校验、事务与 HTTP 调用一致。协议细节见 [MCP](/protocols/mcp)。

### 两种传输

| 传输 | 启用方式 | 认证 | 适用 |
| --- | --- | --- | --- |
| Streamable HTTP | Web 应用加入 `McpProtocolFeature`，`app.MapXiHanMcp()`，端点 `POST /mcp` | 请求头 `Authorization` 由 `UseXiHan()` 在外层认证 | 需要身份与权限的操作；连接已在运行的开发服务器 |
| stdio | 命令行宿主加入 `McpProtocolFeature` 后运行应用的 `mcp` 命令，AI 编程工具以子进程方式启动 | 环境变量 `XIHAN_AUTHORIZATION` 或参数 `--authorization`，每个 `tools/call` 在管道里认证；不给就是匿名 | 本机以子进程启动的工具类应用 |

HTTP 传输的 Web 应用，在[第一个应用](/getting-started/first-app)的 `Program.cs` 上多装配一个特性、多映射一个端点：

```csharp
using XiHan.Framework.Protocols.Mcp;
using XiHan.Framework.Protocols.Mcp.Transports;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<McpProtocolFeature>());

// app.UseXiHan() 之后
app.MapXiHanMcp();   // POST /mcp
```

stdio 传输的命令行应用（仓库示例 `framework/samples/SimpleCli`）：在通用宿主上装配 `McpProtocolFeature` 并调用 `AddXiHanCommandLine()`，以 `RunXiHanCommandLineAsync(args)` 运行，完整的 `Program.cs` 见[命令行宿主](/protocols/command-line#最小示例)。在仓库根验证：

```bash
echo '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | dotnet run --project framework/samples/SimpleCli -- mcp
```

stdin 与 stdout 每行一条 JSON-RPC 消息，日志只写 stderr；一行超过 `XiHan:Protocols:Mcp:MaxStdioLineBytes`（缺省 4 MiB）时答复解析错误（-32700）、这一行不执行，读法见 [MCP](/protocols/mcp#stdio-传输)。应用的 `mcp` 命令接受与 `invoke` 相同的上下文选项：`--authorization`（或环境变量 `XIHAN_AUTHORIZATION`）、`--tenant`、`--correlation`、`--locale`、`--timeout`，作用于会话里的每个 `tools/call`。

::: warning 应用的 mcp 命令不经 xihan 转发
`xihan` 只转发 `graph`、`pipeline`、`operations`、`invoke`；`xihan mcp` 永远是框架知识库。应用自己的 stdio 服务用 `dotnet run --project <项目> -- mcp` 启动。
:::

### 在各工具中配置

以下示例中，HTTP 端点假定应用运行在 `http://localhost:5000`，`dev-alice-key` 是 `Security.InMemory` 在开发配置里登记的 ApiKey；stdio 示例以 `dotnet run` 启动项目。

::: code-group

```json [Claude Code：.mcp.json]
{
  "mcpServers": {
    "shop": {
      "type": "http",
      "url": "http://localhost:5000/mcp",
      "headers": { "Authorization": "ApiKey dev-alice-key" }
    },
    "shop-cli": {
      "command": "dotnet",
      "args": ["run", "--project", "src/Shop.Cli", "--", "mcp", "--locale", "zh-CN"],
      "env": { "XIHAN_AUTHORIZATION": "ApiKey dev-alice-key" }
    }
  }
}
```

```json [Cursor：.cursor/mcp.json]
{
  "mcpServers": {
    "shop": {
      "url": "http://localhost:5000/mcp",
      "headers": { "Authorization": "ApiKey dev-alice-key" }
    }
  }
}
```

```json [VS Code：.vscode/mcp.json]
{
  "servers": {
    "shop": {
      "type": "http",
      "url": "http://localhost:5000/mcp",
      "headers": { "Authorization": "ApiKey dev-alice-key" }
    },
    "shop-cli": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["run", "--project", "src/Shop.Cli", "--", "mcp"]
    }
  }
}
```

```toml [Codex：~/.codex/config.toml]
[mcp_servers.shop-cli]
command = "dotnet"
args = ["run", "--project", "src/Shop.Cli", "--", "mcp", "--locale", "zh-CN"]
env = { XIHAN_AUTHORIZATION = "ApiKey dev-alice-key" }
```

:::

支持 MCP 的其他工具都可以按这两种形式配置：HTTP 传输填端点地址与 `Authorization` 头，stdio 传输填启动命令与 `mcp` 参数，凭据放进环境变量 `XIHAN_AUTHORIZATION`，比写在参数里更不容易出现在进程列表与日志中。

### 使用约束

- 只有暴露给 MCP、稳定性不是 `Internal` 的操作会出现在 `tools/list` 里；操作没写 `Expose` 时取程序集级缺省，再没有就是全部协议。
- 操作失败时 `tools/call` 以 `isError: true` 返回，文本为「错误码: 文案」，文案按调用方区域翻译。
- 行为提示按动词推导：`get`、`list` 与声明只读的操作只读且幂等；`update` 幂等；`delete` 破坏性且幂等；`create` 既不破坏也不幂等；其他动词按 MCP 缺省（可能破坏、不幂等）。AI 编程工具据此决定是否需要你确认。
- 开发用的 ApiKey 只放在本地配置里，不要提交进仓库；生产环境的 MCP 端点按[认证](/security/authentication)配置正式的认证 Provider。

## 进阶与大型项目

**小项目**：一个仓库、一个应用。在仓库根执行一次 `setup`，把 `.mcp.json`（或对应客户端的文件）与技能文件提交进仓库，团队成员拉下代码即可用知识库；应用端点的配置带凭据，放在各人的本地配置里，不提交。

**多服务仓库**：

- 项目根取 git 根，一个仓库只写一份 `xihan-framework` 配置。各服务的框架版本保持一致（用中央包管理 `Directory.Packages.props` 统一写版本），检测才可靠；确实混用版本时，按主力服务的版本 `--pin`，其余服务的差异查对应版本的文档站。
- 升级框架的那次提交里同时重新执行 `setup`，让配置里的版本与包引用一起变；CI 或提交钩子里跑 `setup --check`，版本漂移时它以退出码 5 失败。
- 每个可调用的服务各配一个应用端点，名字区分清楚（`orders`、`billing`），AI 编程工具能按名字选。

**安全**：知识库只读、离线，可以放心提交配置。应用端点能写数据：开发时连本地或测试环境，用权限最小的开发账号；不要把生产端点配进编码助手。

## 常见问题

### 助手说找不到 xihan-framework 服务或启动失败

确认装了 .NET 10 SDK、命令行里 `dnx` 能用；Windows 上的 Claude Code 要经 `cmd /c` 调用，`setup` 已经这样写，手写配置时别漏。改完配置要重启编码助手。

### setup 报 CLI_VALIDATION_006

目标配置文件带注释、顶层不是对象或不是 UTF-8，工具不改它，也不写别的文件。同样的参数加上 `--dry-run` 再运行一次，stdout 给出这个文件要合并的片段（也可以照[手写配置](#手写配置)里对应客户端的写法），手工合并进去。合并后文件仍带注释时 `setup` 依旧读不了它，技能文件用 `--mode skill` 单独写入。

### 提示「当前项目引用的是 …，这份工具的数据对应 …」

运行的工具版本与项目引用的框架版本不同，查到的包和配置键可能对不上。重新执行 `setup`（或把配置里 `@` 后的版本改成项目版本），再重启编码助手。

### 查不到一个确实存在的配置键

`xihan_framework_config` 只收各 Options 与 Provider 读取的框架配置键；应用自己的配置节、ASP.NET Core 或第三方库的键不在里面。先不给 `query` 列出全部配置节，或用 `xihan_framework_search` 检索文档。

### 应用端点的 tool 列表里没有我的操作

操作没有暴露给 MCP，或稳定性是 `Internal`；排查步骤见 [MCP](/protocols/mcp#tool-列表里没有我的操作)。

## 延伸阅读

- 站内：[For Agents](/agents/agents)、[xihan 工具](/agents/cli)、[LLMs.txt](/agents/llms)、[Cli 包](/packages/cli)、[MCP](/protocols/mcp)、[Protocols.Mcp](/packages/protocols-mcp)、[基础概念：MCP](/concepts/mcp)
- 官方文档：[Model Context Protocol](https://modelcontextprotocol.io/)、[MCP 规范 2025-06-18](https://modelcontextprotocol.io/specification/2025-06-18)、[dotnet tool exec 与 dnx](https://learn.microsoft.com/zh-cn/dotnet/core/tools/dotnet-tool-exec)
