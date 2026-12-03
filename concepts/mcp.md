来源：https://framework.docs.xihanfun.com/concepts/mcp

# MCP

这一页讲 MCP（Model Context Protocol，模型上下文协议）：主机、客户端、服务端三个角色怎样分工，服务端能提供工具、资源、提示词哪几类能力，消息怎样经 stdio 与 Streamable HTTP 两种传输交换，以及让大模型调用业务系统时要注意什么。最后讲框架里的两处 MCP：把应用的操作发布成工具的 `Protocols.Mcp`，和给 AI 编程工具查框架资料的 `xihan mcp`。

前置知识：[HTTP](/concepts/http)。

## 概念

大模型本身只会生成文字。要让它查订单、建工单、读文件，就得把这些能力以「工具」的形式交给它：告诉模型有哪些工具、每个工具要什么参数，模型决定调用哪个，应用替它执行再把结果交回去。在 MCP 出现之前，每个 AI 应用接每个外部系统都要写一套专用的对接代码，N 个应用接 M 个系统就是 N×M 份工作。

MCP 是 Anthropic 发起的开放协议，统一了 AI 应用与外部能力之间的接口：外部系统实现一次 MCP 服务端，所有支持 MCP 的 AI 应用都能直接使用；工作量从 N×M 变成 N+M。它的作用常被比作 AI 应用的 USB-C 接口。

### 三个角色

> 图：MCP 的三个角色：主机里每个客户端连一个服务端，经 stdio 或 Streamable HTTP 交换 JSON-RPC 消息；服务端对外提供工具、资源与提示词三类能力

| 角色 | 是什么 | 例子 |
| --- | --- | --- |
| 主机（host） | 用户直接使用的 AI 应用，内含大模型，负责管理连接、征求用户同意 | 桌面 AI 助手、带 AI 的 IDE、自建的智能体 |
| 客户端（client） | 主机里的连接器，每个客户端与一个服务端保持一对一连接 | 主机按配置为每个服务端建一个 |
| 服务端（server） | 对外提供能力的程序，可以在本机，也可以在远端 | 文件系统服务、数据库服务、你的业务应用 |

### 服务端提供的能力

| 能力 | 谁决定使用 | 用途 |
| --- | --- | --- |
| 工具（tools） | 大模型 | 可执行的函数，如「下单」「查询订单」；有名字、说明与参数的 JSON Schema |
| 资源（resources） | 应用或用户 | 只读的上下文数据，如文件内容、数据库记录，由应用选择附加给模型 |
| 提示词（prompts） | 用户 | 预置的提示模板，用户在界面上挑选使用，如「总结这次代码改动」 |

反过来，客户端也能向服务端提供能力，如采样（sampling，服务端借主机的大模型生成内容）与征询（elicitation，服务端经主机向用户追问信息）。

工具是最常用的一类。每个工具除了名字、说明与 `inputSchema`，还可以声明 `outputSchema` 与**注解**（annotations）：`readOnlyHint`（只读）、`destructiveHint`（可能造成破坏）、`idempotentHint`（重复调用无副作用）等。主机据此决定是否先请用户确认。注解只是提示，主机不应把来自不可信服务端的注解当作安全保证。

### 消息与生命周期

MCP 的消息是 JSON-RPC 2.0：请求带 `id` 与 `method`，响应带同一个 `id` 与 `result` 或 `error`，通知没有 `id`、不需要答复。一次会话的过程：

1. 客户端发 `initialize`，带上自己支持的协议版本与能力；服务端答复它的协议版本、能力与服务端信息，可附一段给模型的使用说明（`instructions`）。
2. 客户端发 `notifications/initialized` 通知，会话进入正常阶段。
3. 客户端用 `tools/list` 取工具列表，交给模型；模型决定调用时，客户端发 `tools/call`，带工具名与参数。
4. `tools/call` 的结果是一组内容（`content`，通常是文本），可以附结构化结果（`structuredContent`）。工具执行失败时结果带 `isError: true`，让模型读到失败原因、调整下一步；这与请求本身不合法时的 JSON-RPC 错误是两回事。

协议有版本号，本页对应的是 `2025-06-18` 版规范。

### 两种传输

| 传输 | 怎样工作 | 适合 |
| --- | --- | --- |
| stdio | 主机把服务端当作子进程启动，经标准输入、标准输出交换消息，每行一条；日志写标准错误 | 本机工具，不需要网络与端口，凭据从环境变量取 |
| Streamable HTTP | 服务端提供一个 HTTP 端点，客户端每条消息 `POST` 一次；服务端可以直接回 JSON，也可以开 SSE 流陆续推送；可以用 `Mcp-Session-Id` 头维持会话 | 远程服务、多用户共享的服务端，用 HTTP 的认证机制 |

Streamable HTTP 的请求要带 `MCP-Protocol-Version` 头声明协议版本。服务端要校验 `Origin` 头，防止任意网页借用户的浏览器调用本机或内网的 MCP 服务。

### 安全

让大模型调用业务系统，最大的风险是模型做了用户本不能做或不想做的事。几条基本原则：

- **权限不能超过当前用户**：工具调用要以用户的身份认证与授权，不能用一个万能账号替所有人执行。
- **有副作用的操作要人确认**：写清注解，让主机对可能破坏的工具先征求用户同意。
- **工具说明也是输入**：工具的描述与返回内容会进入模型的上下文，来自不可信服务端的内容可能夹带诱导模型的指令。

## 优缺点与适用场景

| 优势 | 局限 |
| --- | --- |
| 一次实现，所有支持 MCP 的 AI 应用都能用 | 协议仍在快速演进，版本之间有不兼容的变化 |
| 工具用 JSON Schema 描述参数，与现有 API 契约容易对齐 | 工具多了会占用模型的上下文，挑选也更容易出错 |
| stdio 方式零部署，适合本机工具 | 远程服务端的认证、多租户与审计要自己做好 |
| 结果里区分业务失败与协议错误，模型能据此自我修正 | 模型调用的正确性依赖工具说明写得好不好 |

适合用 MCP 的场景：让 AI 助手查询与操作业务数据、让 AI 编程工具查阅项目或框架的资料、把内部系统接入智能体。不适合的场景：普通前端与服务之间的调用（用 [HTTP](/concepts/http)），以及对延迟与吞吐要求高的服务间调用（用 [gRPC](/concepts/grpc)）。

## 怎么取舍

- **先选哪些操作做成工具**：从只读查询开始，确认模型用得对，再逐步开放有副作用的操作。不是所有接口都适合给模型，批量删除这类高风险操作宁可不暴露。
- **stdio 还是 HTTP**：随开发机运行、单用户使用的选 stdio；已经部署、多人共享、需要按用户鉴权的选 Streamable HTTP。
- **写好名字与说明**：模型靠名字与说明挑工具，说明要写清用途、参数含义与适用场景，比写给人看的接口文档更直白。
- **不要另起一套业务逻辑**：MCP 工具调用的应该是和 HTTP 接口同一份业务实现，走同样的授权与校验，否则会出现「从 AI 入口绕过权限」的漏洞。

## 本框架怎么落地

框架里有两处 MCP，用途完全不同。

> 图：框架里的两处 MCP：Protocols.Mcp 把应用的操作发布成工具，xihan mcp 给 AI 编程工具查框架资料；后者本身也是用 Protocols.Mcp 搭起来的

### `Protocols.Mcp`：把操作发布成工具

`Protocols.Mcp` 把契约 `Expose` 含 `Mcp` 的操作发布成工具。工具不是另写的一层：名字由操作 ID 推出，`inputSchema` 与 `outputSchema` 就是契约的 JSON Schema，每次 `tools/call` 经完整的内核管道执行，认证、按契约授权、校验、事务与 HTTP 调用完全相同，模型拿不到比当前用户更多的权限。

```csharp
[Operation(Id, Expose = Expose.Http | Expose.Mcp, ReadOnly = true, Permission = "orders.read")]
public sealed class SearchOrders(OrderBook book) : IOperation<SearchOrdersRequest, OrderList>
{
    public const string Id = "orders.search";

    public ValueTask<Result<OrderList>> HandleAsync(SearchOrdersRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new OrderList(book.Search(request.Keyword))));
}
```

```csharp
using XiHan.Framework.Protocols.Mcp;
using XiHan.Framework.Protocols.Mcp.Transports;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<McpProtocolFeature>()
    .UseFeature<OrdersFeature>());

// app.UseXiHan() 之后
app.MapXiHanMcp();   // POST /mcp
```

契约到工具的对应：

| 工具的字段 | 来自 |
| --- | --- |
| `name` | `{resource}_{verb}`，如 `orders_search`；可在 `XiHan:Protocols:Mcp:Tools:<操作 ID>` 改名 |
| `title`、`description` | 消息目录里的 `<操作 ID>.title` 与 `.description`，按调用方语言翻译 |
| `inputSchema`、`outputSchema` | 请求、响应的 JSON Schema |
| `annotations` | 按动词推导：`get`、`list` 与声明了 `ReadOnly = true` 的动词是只读；`delete` 与其他未声明只读的自定义动词标为可能破坏；只读动词与 `update`、`delete` 标为幂等 |

查询类的自定义动词（如上面的 `orders.search`）一定要写 `ReadOnly = true`，否则按 MCP 的默认标成可能破坏，主机每次都会请用户确认。

调用的结果：成功时 `content[0].text` 是响应 JSON，响应是对象时同时给 `structuredContent`；操作失败（校验不过、没有权限、冲突）不是协议错误，而是 `isError: true` 的结果，文本是 `<错误码>: <文案>`，模型读得到原因。

### 框架实现了协议的哪些部分

框架只实现服务端的工具能力，以及两种传输里请求与响应的部分：

- **方法**：`initialize`、`ping`、`tools/list`、`tools/call`，协议版本 `2025-06-18`。资源与提示词不提供，其他方法答复 JSON-RPC 的「方法不存在」错误（-32601）。
- **Streamable HTTP**：`MapXiHanMcp()` 在 `POST /mcp` 上一条消息一个 JSON 答复，不开 SSE 流、不建会话，`GET` 与 `DELETE` 答 405；`MCP-Protocol-Version` 与服务端不一致时答 400；请求带 `Origin` 时必须在 `AllowedOrigins` 里，否则答 403。凭据走 `Authorization` 头，由宿主在外层认证。
- **stdio**：装配了命令行宿主（`AddXiHanCommandLine()`）与 `McpProtocolFeature` 的应用，`mcp` 命令就是 stdio 服务端，凭据取环境变量 `XIHAN_AUTHORIZATION` 或 `--authorization` 选项。
- **不提供的**：服务端主动通知（工具列表变化时客户端要重新 `tools/list`）、采样与征询等客户端能力。

选项、错误码与 stdio 的细节见 [MCP 协议适配](/protocols/mcp)，各 AI 工具里怎样配置见 [MCP Server](/agents/mcp)。

### `xihan mcp`：框架的离线知识库

`XiHan.Framework.Cli` 的 `mcp` 命令是另一回事：它不发布你的应用，而是以 stdio 提供框架自身的资料，让 AI 编程工具在写代码时按项目引用的框架版本查证包、能力、配置键与文档，不靠模型的记忆猜。它提供三个只读工具：

| 工具 | 用途 |
| --- | --- |
| `xihan_framework_info` | 包、特性与能力：安装命令、依赖、特性清单，能力 ID 的提供者与依赖方 |
| `xihan_framework_config` | 配置键的路径、类型、缺省值、取值范围与 appsettings 片段 |
| `xihan_framework_search` | 检索文档，或取一页全文 |

在项目根运行 `setup`，它会读出项目引用的框架版本，把服务写进对应工具的配置：

```bash
dnx XiHan.Framework.Cli --yes -- setup --client claude    # 或 cursor、vscode、codex
```

`xihan mcp` 本身也是一个用 `Protocols.Mcp` 搭起来的小应用：三个只读操作只暴露给 MCP，协议处理全部交给同一个包。用法与各工具的手写配置见 [MCP Server](/agents/mcp) 与 [Cli 包](/packages/cli#mcp)。

## 常见问题

### 两处 MCP 我该用哪个

写代码时让 AI 工具了解框架，用 `xihan mcp`；让 AI 助手调用你的业务，给应用装配 `Protocols.Mcp`。两者可以同时配置在一个 AI 工具里，各占一项，互不影响。

### 匿名客户端能看到工具列表吗

能。没有凭据的请求照常进入，`tools/list` 列出全部发布的工具；调用需要权限的工具时，授权在这次 `tools/call` 的管道里判定，结果是带 `SECURITY_DENIED_001` 的 `isError`。工具列表不按调用方的权限过滤。

### 为什么不支持 SSE 与会话

操作契约是「一个请求、一个响应」的模型，一次 `POST` 一个答复已经覆盖工具调用的全部需要，也让服务端保持无状态、易于水平扩展。

## 延伸阅读

- 站内：[MCP 协议适配](/protocols/mcp)、[MCP Server](/agents/mcp)、[命令行宿主](/protocols/command-line)、[操作契约](/web/operations)
- 相关概念：[HTTP](/concepts/http)、[REST 与 OpenAPI](/concepts/rest-openapi)、[动态 API](/concepts/dynamic-api)
- [MCP 官网](https://modelcontextprotocol.io/)、[架构概述](https://modelcontextprotocol.io/docs/learn/architecture)
- [MCP 规范 2025-06-18](https://modelcontextprotocol.io/specification/2025-06-18)：[生命周期](https://modelcontextprotocol.io/specification/2025-06-18/basic/lifecycle)、[传输](https://modelcontextprotocol.io/specification/2025-06-18/basic/transports)、[工具](https://modelcontextprotocol.io/specification/2025-06-18/server/tools)、[资源](https://modelcontextprotocol.io/specification/2025-06-18/server/resources)、[提示词](https://modelcontextprotocol.io/specification/2025-06-18/server/prompts)
- [JSON Schema](https://json-schema.org/)
