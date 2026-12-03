来源：https://framework.docs.xihanfun.com/packages/protocols-mcp

# XiHan.Framework.Protocols.Mcp

MCP（Model Context Protocol）协议适配器，提供 `protocols.mcp@1`：把 `Expose.Mcp` 的操作契约发布为 MCP tool，JSON-RPC 2.0，协议版本 `2025-06-18`，支持 Streamable HTTP 与 stdio 两种传输。适用于让大模型客户端经同一份契约调用业务操作的场景。用法教程见 [MCP](/protocols/mcp)，协议本身见概念页 [MCP](/concepts/mcp)。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.Protocols.Mcp` |
| 环层 | Ring 5（协议与插件） |
| 能力 | 提供 `protocols.mcp@1`；依赖 `kernel.hosting@1` |
| 特性入口 | `McpProtocolFeature`（清单 ID `xihan.protocols.mcp`，种类 `Protocol`） |
| 配置节 | `XiHan:Protocols:Mcp` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Hosting.AspNetCore`、`XiHan.Framework.Hosting.CommandLine`、`XiHan.Framework.Localization.Abstractions`；共享框架 `Microsoft.AspNetCore.App` |
| AOT | 兼容（`IsAotCompatible`） |
| 稳定性 | Preview |

## 概念

`McpProtocolFeature` 登记选项、本包的消息目录、`McpServer` 与 `mcp` 命令（`McpStdioCommand`）。服务端在第一次解析时建 tool 表，之后跟随操作登记表：插件运行期登记的操作随即是 tool，撤回的随即不是。

> 图：两种传输把消息交给同一个 McpServer，tool 表跟随操作登记表变化，每个 tools/call 由传输给出的工厂建调用上下文

- **tool 表**：tool 名按 `{resource}_{verb}` 推导或由配置指定；`inputSchema` / `outputSchema` 是操作的请求 / 响应 Schema；`title` / `description` 取消息目录里的 `<操作 ID>.title` / `<操作 ID>.description`（ID 里的 `-` 换成 `_`），按调用方区域翻译；`annotations` 由契约推导。
- **调用**：每个 `tools/call` 以新的调用上下文、在自己的服务作用域里经完整内核管道执行，认证、按契约授权、校验与事务都与 HTTP 上相同；操作失败以 `isError: true` 的结果返回，文本是 `<错误码>: <文案>`，不是协议错误。
- **Streamable HTTP**：`MapXiHanMcp()` 映射 `POST /mcp`，一条消息一个答复，通知回 202，不开 SSE、不建会话。`/mcp` 经过 `UseXiHan()`，请求凭据在外层认证，凭据无效时整个请求 401；上下文由 `HttpInvocation` 从请求头建。
- **stdio**：命令行宿主的 `mcp` 命令，stdin / stdout 每行一条 JSON-RPC 消息，日志只写 stderr；会话的凭据（`--authorization` 或 `XIHAN_AUTHORIZATION`）、租户、关联、区域与时限取自命令行选项与环境变量，与 `invoke` 同一套映射（`CommandLineInvocation`），作用于每个 `tools/call`。

## 何时使用

| 场景 | 选择 |
| --- | --- |
| 让 Claude、Cursor 等 MCP 客户端调用应用的业务操作 | 本包 |
| 远程服务、多个用户共用一个服务端 | 本包的 HTTP 传输 |
| 客户端在本机以子进程启动应用 | 本包的 stdio 传输（需要 [Hosting.CommandLine](/packages/hosting-commandline)） |
| 应用自己调大模型，把操作当工具交给模型 | `Expose.Ai`，见[工具与知识库](/ai/tools) |
| AI 编程工具查框架的包、配置与文档 | `xihan mcp`，见 [MCP Server](/agents/mcp) |

## 安装与启用

```bash
dotnet add package XiHan.Framework.Protocols.Mcp
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。`Profiles.Full` 已包含本包并装配了特性，端点仍要自己映射。

```csharp
using XiHan.Framework.Protocols.Mcp;
using XiHan.Framework.Protocols.Mcp.Transports;

builder.AddXiHan(xihan => xihan.UseStandardProfile().UseFeature<McpProtocolFeature>());

// app.UseXiHan() 之后
app.MapXiHanMcp();      // POST /mcp
```

命令行宿主里装配 `McpProtocolFeature` 并调用 `AddXiHanCommandLine()` 后，`mcp` 命令即可用，见[命令行宿主](/protocols/command-line#mcp-stdio)。没有装配特性时 `MapXiHanMcp()` 抛 `FrameworkException`；节点没有 `http` 角色时返回空的路由组。

## 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:Protocols:Mcp:ServerName` | string | 宿主的应用名 | `initialize` 答复的 `serverInfo.name` |
| `XiHan:Protocols:Mcp:ServerVersion` | string | 应用的版本 | `serverInfo.version`；缺省取入口程序集的信息版本（去掉 `+` 之后的构建元数据），没有信息版本时取程序集版本，都取不到为 `0.0.0`；不得为空 |
| `XiHan:Protocols:Mcp:Instructions` | string | 空 | `initialize` 答复的 `instructions`，空时不写 |
| `XiHan:Protocols:Mcp:Tools:<操作 ID>` | string | — | 显式 tool 名，匹配 `^[A-Za-z0-9_-]{1,64}$` |
| `XiHan:Protocols:Mcp:AllowedOrigins:<序号>` | string | 空 | HTTP 入口允许的浏览器源（`scheme://host[:port]`，`http` 或 `https`，不带路径，规范成小写）；请求带的 `Origin` 不在其中即 403 |
| `XiHan:Protocols:Mcp:MaxRequestBodyBytes` | 正整数（64 位） | 4194304 | HTTP 入口的请求体上限，超过即 413 |
| `XiHan:Protocols:Mcp:MaxStdioLineBytes` | 正整数（32 位） | 4194304 | stdio 一行的字节上限（行尾与开头的 BOM 不算），超过的一行丢弃、答复解析错误（-32700）、接着读下一行 |

写了值就必须合法：两个上限不是正整数、`Tools` 里的名字或操作 ID 不合法、`AllowedOrigins` 里的值不是源时，读取配置就抛出异常，应用启动不起来。

```json
{
  "XiHan": {
    "Protocols": {
      "Mcp": {
        "ServerName": "orders",
        "Instructions": "Use orders_list before placing an order.",
        "Tools": { "orders.create": "place_order" },
        "AllowedOrigins": [ "http://localhost:6274" ]
      }
    }
  }
}
```

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `McpProtocolFeature` | 特性入口 |
| `McpProtocolOptions` | `ServerName`、`ServerVersion`、`Instructions`、`Tools`、`AllowedOrigins`、`MaxRequestBodyBytes`、`MaxStdioLineBytes`（缺省常量 `DefaultMaxRequestBodyBytes`、`DefaultMaxStdioLineBytes`）；`ToolNameFor(contract)`、`IsAllowedOrigin(origin)`、`FromConfiguration` |
| `Transports.McpEndpointRouteBuilderExtensions` | `MapXiHanMcp(pattern)`，缺省 `/mcp`，端点名 `xihan.protocols.mcp` |
| `Transports.McpStdioTransport` | `RunAsync(server, services, input, output, ct)`：以匿名的新上下文执行每个 `tools/call`；`RunAsync(server, services, input, output, createContext, ct)`：由委托为每个调用建上下文。`input` 是 stdin 的字节流，由调用方释放 |
| `Server.McpServer` | JSON-RPC 服务端：`ServerName`、`Tools`、`FindTool(name)`；常量 `ProtocolVersion` = `2025-06-18`、`ProtocolVersionHeader` = `MCP-Protocol-Version` |
| `Tools.McpTool` | 一个 tool：`Name`、`Descriptor`、`InputSchema`、`OutputSchema`、`Annotations`；常量 `DefaultInputSchema` |
| `Tools.McpToolAnnotations` | `ReadOnly`、`Destructive`、`Idempotent`；`For(contract)` 按契约推导 |
| `Tools.McpToolName` | `IsValid`、`Validate`；常量 `MaxLength` = 64 |
| `Tools.McpToolNameConvention` | `Derive(contract)`：`{resource}_{verb}` |
| `McpErrors`、`McpMessages` | 本包的错误码与消息键 |

## 使用示例

```bash
curl -s -X POST http://localhost:5000/mcp -H "Content-Type: application/json" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
curl -s -X POST http://localhost:5000/mcp -H "Content-Type: application/json" -H "Authorization: ApiKey dev-alice-key" \
  -d '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"orders_create","arguments":{"name":"widget","amount":3}}}'
echo '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | dotnet run --project framework/samples/SimpleCli -- mcp
```

完整的项目、真实的答复与注解推导表见 [MCP 快速开始](/protocols/mcp#快速开始)与 [tool 名与 `tools/list`](/protocols/mcp#tool-名与-tools-list)。

## 行为与限制

- **方法**：只有 `initialize`、`ping`、`tools/list`、`tools/call`；`initialize` 总是答本服务端的协议版本与 `capabilities.tools.listChanged = false`。不提供资源、提示词、服务端通知、采样与征询。
- **tool 表**：`tools/list` 不分页、不按调用方的权限过滤；`inputSchema` 在请求 Schema 的 `type` 不是 `object` 或没有 Schema 时为 `{"type":"object"}`，`outputSchema` 只在响应 Schema 是对象时给出。
- **注解**：`create` 全为假；`update` 幂等；`delete` 破坏性且幂等；只读（`get`、`list` 与 `ReadOnly = true` 的其他动词）只读且幂等；其他动词破坏性。
- **调用结果**：成功时 `content[0].text` 是响应 JSON，响应是对象时同时给 `structuredContent`。调用来源记 `mcp` 与 tool 名，HTTP 传输时远端地址与 User-Agent 沿用外层请求。
- **幂等键**：Baggage `xihan.idempotency-key` 交给每个 `tools/call`，外层 `/mcp` 请求不按它去重。
- **HTTP 传输**：入口依次校验 `Origin`（403）、`Content-Type`（415）、`MCP-Protocol-Version`（400，缺失按当前版本）、请求体大小（413）；不开 SSE 流、不建会话（不发 `Mcp-Session-Id`），`GET` / `DELETE` 为 405。
- **JSON 文本检查**：两种传输交来的每条消息先整条过共同检查：非法的 UTF-8、转义出的孤立代理项、任何一层重复的成员（含 `arguments` 里的）、嵌套超过 64 层，都与不是 JSON 一样答复解析错误（-32700，`id` 为 `null`，HTTP 400），不执行任何 tool。
- **stdio**：stdin 按字节分行（LF、CR 或 CR LF，开头的 BOM 不算），逐行严格解码成 UTF-8，与控制台代码页无关；有非法 UTF-8 的一行或超过 `MaxStdioLineBytes` 的一行答复解析错误、接着读下一行；答复只含 ASCII（非 ASCII 字符转义成 `\uXXXX`）；每读一块之前核对取消，读一行的中途取消抛出 `OperationCanceledException`。自己托管时传 `Console.OpenStandardInput()`，不要用 `Console.In`。
- **stdio 的认证**：没有外层认证，会话的凭据在每个 `tools/call` 的管道里认证，没给或无效时要求权限或登录的操作得到 `isError` 结果；会话选项不合法时不进入会话、不读 stdin，用法错误按 `--locale` 翻译，退出码 64。

| 错误码 | 情形 | JSON-RPC `error.code` |
| --- | --- | --- |
| `PROTOCOLS_VALIDATION_001` | 不是 JSON、没过 JSON 文本的共同检查、stdio 的一行不是合法的 UTF-8 或超过 `MaxStdioLineBytes`（-32700）；不是 JSON-RPC 2.0 请求（-32600）；`tools/call` 缺 `name`（-32602） | -32700 / -32600 / -32602 |
| `PROTOCOLS_VALIDATION_002` | 协议版本不受支持（HTTP 400） | -32600 |
| `PROTOCOLS_VALIDATION_003` | tool 参数不是 JSON 对象 | -32602 |
| `PROTOCOLS_VALIDATION_004` | 推导或配置的 tool 名不合法（启动失败；运行期登记时整组不登记） | — |
| `PROTOCOLS_DENIED_001` | HTTP 请求的 `Origin` 不在 `AllowedOrigins` 里（HTTP 403） | -32600 |
| `PROTOCOLS_VALIDATION_015` | HTTP 请求的 `Content-Type` 不是 `application/json`（HTTP 415） | -32600 |
| `PROTOCOLS_VALIDATION_016` | HTTP 请求体超过 `MaxRequestBodyBytes`（HTTP 413） | -32600 |
| `PROTOCOLS_NOTFOUND_001` | JSON-RPC 方法不受支持 | -32601 |
| `PROTOCOLS_NOTFOUND_002` | tool 未登记 | -32602 |
| `PROTOCOLS_CONFLICT_001` | 两个操作得到同一个 tool 名（启动失败；运行期登记时整组不登记） | — |

框架错误码在 `error.data.code` 里，`error.message` 按调用方区域翻译。

## 扩展点

- **端点约定**：`MapXiHanMcp()` 返回的约定构建器可以挂 `RequireXiHanAuthentication()` 等，作用于外层请求：匿名请求在进入 JSON-RPC 之前就被拒绝。
- **tool 名**：配置 `Tools:<操作 ID>`；`McpToolNameConvention.Derive` 与 `McpProtocolOptions.ToolNameFor` 查推导与实际的名字。
- **自己托管 stdio**：`McpStdioTransport.RunAsync` 的 `createContext` 重载让你决定每个 `tools/call` 的凭据、租户与区域。
- **读 tool 表**：`McpServer.Tools`、`FindTool(name)`，可用于自检或生成文档。
- **文案**：本包的消息目录名是 `protocols.mcp`，应用的目录可以覆盖译文。

## 常见问题

### `Profiles.Full` 里已经有了，为什么 `/mcp` 还是 404

组合包只装配特性，端点要在 `app.UseXiHan()` 之后自己 `app.MapXiHanMcp()`。

### stdio 的 `mcp` 命令不存在

还要调用 `builder.Services.AddXiHanCommandLine()` 并以 `RunXiHanCommandLineAsync(args)` 运行；Web 宿主里这条命令没有消费者。

### 匿名客户端能看到全部 tool

`tools/list` 不按权限过滤。不想暴露给匿名客户端，给端点挂 `RequireXiHanAuthentication()`。

## 延伸阅读

- [MCP](/protocols/mcp)、[命令行宿主](/protocols/command-line)、[操作契约](/web/operations)、概念页 [MCP](/concepts/mcp)
- [Hosting.AspNetCore](/packages/hosting-aspnetcore)、[Hosting.CommandLine](/packages/hosting-commandline)、[Protocols.Http](/packages/protocols-http)
- [MCP 规范 2025-06-18](https://modelcontextprotocol.io/specification/2025-06-18)
