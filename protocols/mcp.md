来源：https://framework.docs.xihanfun.com/protocols/mcp

# MCP

这一页讲 MCP（Model Context Protocol）适配器：操作怎样变成大模型可调用的 tool，`tools/list` 里的名字、Schema、标题描述与注解从哪里来，`tools/call` 怎样经过完整管道并区分业务失败与协议错误，Streamable HTTP 与 stdio 两种传输各自的规则、选项与错误码。读完你能让 Claude、Cursor 这类 MCP 客户端直接调用你的业务操作，而不另写一个 MCP 服务端。前置知识是[操作契约](/web/operations)与 [gRPC](/protocols/grpc#一份契约-多个载体) 开头的「一份契约，多个载体」；MCP 协议本身（主机、客户端、服务端三个角色，工具、资源与提示词，生命周期与传输）见概念页 [MCP](/concepts/mcp)。

## 概念

### 为什么不手写 tool

要让大模型调用业务系统，通常得为每个功能手写一个 tool：名字、描述、参数 Schema、调用代码，再处理认证与错误。这些信息业务系统其实都有，只是分散在控制器、DTO、注释与权限配置里，手写一遍就多一份会过期的拷贝，而且 tool 的实现往往绕过了业务层的授权与校验。

框架把 MCP 当作操作契约的又一个载体：tool 名由操作 ID 推出，`inputSchema` / `outputSchema` 就是契约的 JSON Schema，标题与描述来自消息目录并按调用方语言翻译，注解按动词推导。每个 `tools/call` 在自己的服务作用域里经完整内核管道执行，认证、按契约授权、校验与事务和 HTTP 上完全一样，大模型拿不到比当前凭据更多的权限。

### 框架实现了哪些部分

| 方面 | 实现 | 不提供 |
| --- | --- | --- |
| 协议版本 | `2025-06-18` | 其他版本：请求头给了别的版本答 400 |
| 方法 | `initialize`、`ping`、`tools/list`、`tools/call` | `resources/*`、`prompts/*`、`completion/*` 等其余方法，答 -32601 |
| 服务端能力 | `capabilities.tools.listChanged = false` | 资源、提示词、日志、服务端主动通知 |
| 客户端能力 | — | 采样（sampling）、征询（elicitation）、根目录（roots） |
| Streamable HTTP | 一条 `POST` 一条消息、一个 `application/json` 答复；通知与客户端的响应答 202 | SSE 流、会话 ID（`Mcp-Session-Id`）、`GET` 与 `DELETE`（405）、JSON-RPC 批量 |
| stdio | 命令行宿主的 `mcp` 命令，每行一条消息 | — |

### 与 AI 工具、MCP Server 的区别

框架里有三处和「大模型调用」相关，别混用：

- **本页的 MCP 适配器**（`Protocols.Mcp`）：把应用的操作发布给**外部**的 MCP 客户端（Claude Desktop、Cursor、VS Code 等），条件是 `Expose.Mcp`。
- **AI 对话里的工具**：应用**自己**调用大模型时，把操作交给模型当工具，条件是 `Expose.Ai`，见[工具与知识库](/ai/tools)。
- **`xihan mcp`**：框架 CLI 提供的离线知识库，让 AI 编程工具查框架的包、配置与文档，和你的业务无关，见 [MCP Server](/agents/mcp)。

适用：让大模型客户端直接调用业务操作，给内部运营、客服、开发者的 AI 助手接入业务能力。不适用：需要服务端主动推送或长任务进度流（不开 SSE，用[实时通信](/web/realtime)），需要以资源或提示词形式提供内容（未实现），面向浏览器网页的普通接口（用 [HTTP](/web/routing)）。

## 快速开始

我们给 [gRPC 快速开始](/protocols/grpc#快速开始)里的 `Orders` 项目加上 MCP。三步：引用包并在契约的 `Expose` 里带上 `Mcp`；在消息目录里给要暴露的操作写标题与描述；装配 `McpProtocolFeature` 并映射端点。

```bash
dotnet add package XiHan.Framework.Protocols.Mcp
```

契约只改 `Expose`，再加一个自定义动词的查询，演示只读注解（`Orders.cs` 里的其余部分与 gRPC 页相同，`SearchOrdersRequest` 也要登记进 `OrdersJsonContext`）：

```csharp
public sealed record SearchOrdersRequest(string Keyword);

[Operation(Id, Expose = Expose.Http | Expose.Grpc | Expose.Mcp, Permission = "orders.write")]
public sealed class CreateOrder(TimeProvider clock) : IOperation<PlaceOrderRequest, OrderResponse>
{
    // 同 gRPC 页
}

// 自定义的查询动词要显式声明只读，MCP 才把它标成 readOnlyHint
[Operation(Id, ReadOnly = true, Expose = Expose.Mcp, Permission = "orders.read")]
public sealed class SearchOrders : IOperation<SearchOrdersRequest, OrderList>
{
    public const string Id = "orders.search";

    public ValueTask<Result<OrderList>> HandleAsync(SearchOrdersRequest request, InvocationContext context)
        => ValueTask.FromResult(Result.Success(new OrderList([])));
}
```

标题与描述放在应用的语言文件里，每种语言一个文件，键是 `<操作 ID>.title` 与 `<操作 ID>.description`，写法见[全球化和本地化](/common/localization)：

::: code-group

```json [Localization/en-US.json]
{
  "orders.create.title": "Place an order",
  "orders.create.description": "Place an order with a name and an amount.",
  "orders.list.title": "List orders",
  "orders.list.description": "List the orders of the current tenant in creation order."
}
```

```json [Localization/zh-CN.json]
{
  "orders.create.title": "下单",
  "orders.create.description": "按名称与金额下单。",
  "orders.list.title": "列出订单",
  "orders.list.description": "按创建顺序列出当前租户的订单。"
}
```

```xml [Orders.csproj]
<ItemGroup>
  <EmbeddedResource Include="Localization/*.json" LogicalName="Localization/%(Filename)%(Extension)" />
</ItemGroup>
```

:::

`Program.cs` 装配特性、注册消息目录，再映射端点（`appsettings.json` 与 gRPC 页相同，演示账号 `alice` 持有 `orders.read` 与 `orders.write`；只用 MCP 时 Kestrel 不需要单开 HTTP/2 端口）：

```csharp
using Orders;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Profiles.Standard;
using XiHan.Framework.Protocols.Mcp;
using XiHan.Framework.Protocols.Mcp.Transports;

var builder = WebApplication.CreateBuilder(args);

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<McpProtocolFeature>()
    .UseFeature<OrdersFeature>());

// tool 的 title 与 description 从应用的消息目录取
builder.Services.AddMessageCatalog(MessageCatalog.FromEmbeddedResources(OrdersMessages.CatalogName, typeof(OrdersMessages)));

var app = builder.Build();
app.UseXiHan();
app.MapXiHanMcp();   // POST /mcp

app.Run();
```

`OrdersMessages` 只是给消息目录定位程序集的标记类，放进 `Orders.cs`：

```csharp
public static class OrdersMessages
{
    public const string CatalogName = "acme.orders";
}
```

`dotnet run` 之后握手：

```bash
curl -s -X POST http://localhost:5000/mcp -H "Content-Type: application/json" \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"curl","version":"1"}}}'
```

```json
{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-06-18","capabilities":{"tools":{"listChanged":false}},"serverInfo":{"name":"Orders","version":"1.0.0"}}}
```

`serverInfo.name` 缺省是宿主的应用名，`version` 缺省是入口程序集的版本。再以中文列 tool：

```bash
curl -s -X POST http://localhost:5000/mcp -H "Content-Type: application/json" -H "Accept-Language: zh-CN" \
  -d '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
```

答复里有 `orders_create`、`orders_list`、`orders_search` 三个 tool。答复里的非 ASCII 字符一律转义成 `\uXXXX`，这里把 `orders_list` 解码后排版出来：

```json
{
  "name": "orders_list",
  "title": "列出订单",
  "description": "按创建顺序列出当前租户的订单。",
  "inputSchema": {
    "$schema": "https://json-schema.org/draft/2020-12/schema",
    "title": "ListOrdersRequest",
    "type": "object",
    "properties": {}
  },
  "outputSchema": {
    "$schema": "https://json-schema.org/draft/2020-12/schema",
    "title": "OrderList",
    "type": "object",
    "properties": { "items": { "type": "array", "items": { "$ref": "#/$defs/OrderResponse" } } },
    "required": ["items"],
    "$defs": { "OrderResponse": { "…": "…" } }
  },
  "annotations": { "readOnlyHint": true, "destructiveHint": false, "idempotentHint": true }
}
```

`orders_search` 没有 `title` 与 `description`（语言文件里没写这两个键），注解同样是只读；`orders_create` 三个注解都是 `false`。不带凭据调用下单：

```bash
curl -s -X POST http://localhost:5000/mcp -H "Content-Type: application/json" \
  -d '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"orders_create","arguments":{"name":"widget","amount":3}}}'
```

```json
{"jsonrpc":"2.0","id":3,"result":{"content":[{"type":"text","text":"SECURITY_DENIED_001: This invocation requires authentication."}],"isError":true}}
```

这不是协议错误，而是一次业务失败：大模型读得到原因，可以据此提示用户登录。带上 `alice` 的凭据（`-H "Authorization: ApiKey dev-alice-key"`）再调一次，得到新订单：

```json
{
  "jsonrpc": "2.0",
  "id": 3,
  "result": {
    "content": [{ "type": "text", "text": "{\"id\":\"…\",\"name\":\"widget\",\"amount\":3,\"createdAt\":\"…\"}" }],
    "structuredContent": { "id": "…", "name": "widget", "amount": 3, "createdAt": "…" }
  }
}
```

## 详细用法

### 一次调用经过什么

> 图：MCP 的 Streamable HTTP 会话：一条 POST 一个答复，tools/list 来自登记表，每个 tools/call 以新上下文走完整管道，业务失败是 isError 结果

`/mcp` 是经过 `UseXiHan()` 的普通端点：请求先在外层认证，凭据无效时整个请求以 401 Problem Details 拒绝、带 `WWW-Authenticate` 质询，不进入 JSON-RPC；应用未就绪时 503。之后依次做入口检查（见下文「Streamable HTTP 传输」），再把消息交给 `McpServer`。没有凭据的请求照常进入：匿名客户端能 `initialize` 与 `tools/list`，调需要权限的 tool 时得到 `isError`。

### tool 名与 `tools/list`

tool 名按 `{resource}_{verb}` 推导（`orders.create` → `orders_create`），显式覆盖写在配置 `XiHan:Protocols:Mcp:Tools:<操作 ID>`。名字必须匹配 `^[A-Za-z0-9_-]{1,64}$`：配置里的名字不合法在读配置时就抛 `ArgumentException`；推导出的名字不合法时以 `PROTOCOLS_VALIDATION_004`、两个操作同名时以 `PROTOCOLS_CONFLICT_001` 启动失败。`tools/list` 不分页，一次给出全部 tool，每个 tool 的字段：

| 字段 | 来源 |
| --- | --- |
| `name` | tool 名 |
| `title` / `description` | 消息目录 `<操作 ID>.title` / `<操作 ID>.description`（操作 ID 里的 `-` 换成 `_`），按调用方区域翻译；目录里没有这个键就不给这个字段 |
| `inputSchema` | 请求 Schema；Schema 的 `type` 不是 `object` 或操作没有 Schema 时为 `{"type":"object"}` |
| `outputSchema` | 响应 Schema，仅当其 `type` 是 `object` |
| `annotations` | 按契约推导，见下表 |

| 契约 | `readOnlyHint` | `destructiveHint` | `idempotentHint` |
| --- | --- | --- | --- |
| 动词 `create` | false | false | false |
| 动词 `update` | false | false | true |
| 动词 `delete` | false | true | true |
| 只读（`get`、`list`，或 `ReadOnly = true` 的其他动词） | true | false | true |
| 其他动词 | false | true | false |

只读必须在 `[Operation]` 上显式声明：没有声明的查询类自定义动词（如 `orders.search`）按 MCP 的默认标成可能破坏，客户端会要求用户确认。描述里不写授权要求；`tools/list` 也不按调用方的权限过滤，列出的是全部发布的 tool。

### `tools/call` 的语义

`params.name` 是 tool 名，`arguments`（缺省或 `null` 时为 `{}`，否则必须是对象）就是操作的载荷。每个 `tools/call` 是一次独立调用：以承载这条消息的请求头建新的调用上下文，在自己的服务作用域里经完整管道执行，工作单元与作用域服务不与外层 HTTP 请求共享；调用来源记协议 `mcp`、目标为 tool 名，HTTP 上的远端地址与 User-Agent 沿用外层请求。

| 结果 | 答复 |
| --- | --- |
| 成功 | `content[0]` 是 `type: "text"`、文本为响应 JSON；响应是对象时同时给 `structuredContent` |
| 操作失败（校验、未授权、未找到、冲突、超时……） | `isError: true`，`content[0].text` 是 `<错误码>: <文案>`，文案按调用方区域翻译 |
| 协议错误（tool 不存在、`arguments` 不是对象……） | JSON-RPC `error` 对象，见下文错误表 |

这样区分的原因：大模型需要读到业务失败的原因来调整下一步（改参数、换 tool、告诉用户没权限），而协议错误只说明请求本身不合法。比如 `amount` 传了字符串，结果是 `isError`，文本是 `KERNEL_VALIDATION_003: The request of operation 'orders.create' does not match its contract: $.amount: expected type 'integer' but found string`。

幂等键（Baggage `xihan.idempotency-key`）交给 `tools/call`：外层的 `/mcp` 请求不按它去重，每个 `tools/call` 按它去重与回放，重试同一个调用得到首次的结果。

### Streamable HTTP 传输

`MapXiHanMcp(pattern = "/mcp")` 映射一个 `POST` 端点（端点名 `xihan.protocols.mcp`）。消息为 JSON-RPC 2.0：一条 `POST` 一条消息，答复 `application/json; charset=utf-8`；通知（没有 `id`，如 `notifications/initialized`）与客户端发来的响应不答复，回 202 无正文；不开 SSE 流、不建会话，`GET` 与 `DELETE` 是 405。没有装配 `McpProtocolFeature` 时 `MapXiHanMcp()` 抛 `FrameworkException`；节点没有 `http` 角色时返回空的路由组，不映射任何端点。

入口检查按顺序进行，任一不过即以 JSON-RPC 错误答复（`id` 为 `null`），不解析消息：

| 顺序 | 检查 | 不过时 |
| --- | --- | --- |
| 1 | 请求带 `Origin` 时，它必须在 `AllowedOrigins` 里 | 403，`PROTOCOLS_DENIED_001` |
| 2 | `Content-Type` 的媒体类型是 `application/json`（可带参数） | 415，`PROTOCOLS_VALIDATION_015` |
| 3 | 带了 `MCP-Protocol-Version` 头时，值必须是 `2025-06-18`；缺失按当前版本处理 | 400，`PROTOCOLS_VALIDATION_002` |
| 4 | 请求体不超过 `MaxRequestBodyBytes` | 413，`PROTOCOLS_VALIDATION_016` |

不带 `Origin` 的非浏览器客户端不受第一条影响；浏览器里的客户端（如 MCP Inspector）要把它的源配进 `AllowedOrigins`。前两条一起保证本机开着的 MCP 服务不会被任意网页用不经预检的简单请求调用，也不会借 DNS 重绑定被读到结果。

### JSON 文本检查与错误码

两种传输交来的每条消息先整条过 JSON 文本的共同检查：字符串里非法的 UTF-8、转义出的孤立代理项（如 `"\ud800"`，`method`、`id` 与 `arguments` 里都算）、任何一层重复的成员（含重复的 `id`、`method`、`params.name` 与 `arguments` 里的成员）、嵌套超过 64 层，都与不是 JSON 一样答复解析错误，不执行任何 tool。所以重复的 `name` 不会悄悄执行后一个 tool。

JSON-RPC 错误的 `error.data.code` 是框架错误码，`error.message` 按调用方区域翻译：

| 情形 | HTTP 状态 | JSON-RPC 码 | `data.code` |
| --- | --- | --- | --- |
| 不是 JSON，或没过上面的共同检查 | 400 | -32700 | `PROTOCOLS_VALIDATION_001` |
| 不是 JSON-RPC 2.0 请求（根不是对象、`jsonrpc` 不是 `"2.0"`、缺 `method`、`id` 不是字符串或数字、`params` 不是对象） | 400 | -32600 | `PROTOCOLS_VALIDATION_001` |
| 入口检查不过 | 403 / 415 / 400 / 413 | -32600 | 见上表 |
| 方法不受支持（如 `resources/list`） | 200 | -32601 | `PROTOCOLS_NOTFOUND_001` |
| `tools/call` 缺 `name` 或 `params` | 200 | -32602 | `PROTOCOLS_VALIDATION_001` |
| `arguments` 不是对象 | 200 | -32602 | `PROTOCOLS_VALIDATION_003` |
| tool 未登记 | 200 | -32602 | `PROTOCOLS_NOTFOUND_002` |

例如 `resources/list` 的答复（JSON 里的 `\u0027` 是单引号）：

```json
{"jsonrpc":"2.0","id":5,"error":{"code":-32601,"message":"Method \u0027resources/list\u0027 is not supported.","data":{"code":"PROTOCOLS_NOTFOUND_001"}}}
```

### stdio 传输

桌面 MCP 客户端常以子进程方式启动服务端，经 stdin / stdout 通信。两种传输共用同一个 `McpServer` 与 tool 表：

> 图：两种传输共用同一个 McpServer 与 tool 表，差别在入口、凭据与消息的分界

装配了 `McpProtocolFeature` 与 `AddXiHanCommandLine()` 的命令行宿主提供 `mcp` 命令（宿主的搭建见[命令行宿主](/protocols/command-line#最小示例)）：stdin 与 stdout 每行一条 JSON-RPC 消息，日志只写 stderr，stdin 关闭即结束会话、退出码 0。

```bash
echo '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | dotnet run -- mcp --authorization "ApiKey dev-alice-key"
```

`mcp` 命令接受与 `invoke` 相同的上下文选项，作用于整个会话里的每个 `tools/call`：

| 选项 | 作用 |
| --- | --- |
| `--authorization '<scheme> <value>'` 或环境变量 `XIHAN_AUTHORIZATION` | 凭据；选项优先。MCP 规范要求 stdio 服务端从运行环境取凭据，所以客户端配置里通常写环境变量 |
| `--tenant <id>`、`--correlation <id>` | 租户与关联 ID |
| `--locale <区域>` | `tools/list` 的标题与描述、失败文案按它翻译 |
| `--timeout <秒>` | 每个 `tools/call` 的时限 |

每个 `tools/call` 经完整管道，凭据在这次调用的 Authenticate 阶段认证；stdio 没有外层认证，凭据无效时需要认证的 tool 得到 `isError`（`SECURITY_DENIED_003`），会话继续。选项不合法（凭据不是 `<scheme> <value>`、时限不是正数）时不进入会话、不读 stdin，stderr 写一行用法错误（`detail` 按 `--locale` 翻译，没给或不合法时是默认区域），退出码 64。调用来源只有协议 `mcp` 与 tool 名。stdio 列出的是 `Expose.Mcp` 的操作，与是否带 `Expose.CommandLine` 无关。

::: details stdin 的读法与边界

- stdin 按字节读：先按 LF、CR 或 CR LF 分行（开头的 UTF-8 BOM 不算内容），再把每一行严格解码成 UTF-8，与控制台代码页无关（Windows 上重定向的标准输入不按 936、437 等代码页解码，中文参数不会成乱码）。
- 一行里有非法的 UTF-8（截断的序列、单独的 `0xFF`、编码成 UTF-8 的代理项）时与不是 JSON 的一样答复解析错误（`id` 为 `null`、-32700、`data.code` 为 `PROTOCOLS_VALIDATION_001`），这一行不执行，接着读下一行；只有空白的行跳过。
- 一行不超过 `MaxStdioLineBytes`（缺省 4194304 字节，即 4 MiB，与 HTTP 入口的请求体上限相同；行尾与开头的 BOM 不算），刚好等于上限的照常处理；超过的一行边读边丢弃、直到行尾，不缓冲，同样答复解析错误，接着读下一行，会话不结束。要收更长的消息就配大 `XiHan:Protocols:Mcp:MaxStdioLineBytes`。
- 解码之后的每一行同样过上面的 JSON 文本共同检查，不过的答复解析错误、接着读下一行。
- 取消在读一行的中途到达时，每读一块之前核对，`RunAsync` 抛出 `OperationCanceledException`。
- 答复里的非 ASCII 字符按 JSON 转义成 `\uXXXX`，只含 ASCII，按任何控制台输出代码页写出都是合法的 UTF-8。

:::

### 配置

配置节 `XiHan:Protocols:Mcp`（`McpProtocolOptions`）：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `ServerName` | string | 宿主的应用名 | `initialize` 答复里的 `serverInfo.name` |
| `ServerVersion` | string | 入口程序集的信息版本（去掉 `+` 之后的部分） | `serverInfo.version`，不得为空 |
| `Instructions` | string | 空 | 给大模型的使用说明，写进 `initialize` 答复的 `instructions`；空时不写 |
| `Tools:<操作 ID>` | string | 按约定推导 | 显式指定 tool 名，必须匹配 `^[A-Za-z0-9_-]{1,64}$` |
| `AllowedOrigins` | string[] | 空 | HTTP 入口允许的浏览器源，写成 `scheme://host[:port]`（`http` 或 `https`，不带路径），比较前规范成小写 |
| `MaxRequestBodyBytes` | long | 4194304 | HTTP 请求体上限，至少 1 |
| `MaxStdioLineBytes` | int | 4194304 | stdio 一行的字节上限，至少 1 |

```json
{
  "XiHan": {
    "Protocols": {
      "Mcp": {
        "Instructions": "Order tools of Acme. Search before placing an order.",
        "Tools": { "orders.search": "find_orders" },
        "AllowedOrigins": [ "http://localhost:6274" ]
      }
    }
  }
}
```

### tool 表跟随登记表

`tools/list` 与 `tools/call` 按处理这条消息时的操作登记表：插件运行期加载的操作随即是 tool，卸载之后随即不是（`tools/call` 得 `PROTOCOLS_NOTFOUND_002`）。服务端建立之后登记的操作，tool 名不合法、与已有的或同一组里的重名时整组不登记，登记返回 `PROTOCOLS_VALIDATION_004` / `PROTOCOLS_CONFLICT_001`。`initialize` 总是答 `listChanged = false`、服务端不发通知，客户端要重新 `tools/list` 才看得到变化。

## 进阶与大型项目

### MCP 的授权

- **按契约授权是底线**：每个 `tools/call` 都按操作声明的 `Permission` / `Policy` 判定，大模型只能做当前凭据能做的事。给 AI 助手单独建主体（服务账号或专用 API Key），只授它需要的权限，别直接复用管理员凭据。
- **不想让匿名客户端看到 tool 列表**：给端点加约定，外层请求就要求登录，匿名请求在进入 JSON-RPC 之前得 401：

  ```csharp
  app.MapXiHanMcp().RequireXiHanAuthentication();
  ```

- **需要人确认的写操作**：注解决定客户端是否弹确认；删除、转账这类操作保持 `destructiveHint`，查询类自定义动词写 `ReadOnly = true`，避免用户对确认框麻木。需要更强保证的操作在契约上声明 `StepUpMaxAge`，要求近期重新认证。
- **浏览器里的客户端**：只把确实要用的源写进 `AllowedOrigins`，不要为了方便放开任意源。
- **限流**：限流规则的缺省协议集合含 `mcp`，大模型的重试风暴会和 HTTP 一样被限住，规则见[限流](/caching/rate-limiting#配置规则)。

### 部署与网关

HTTP 传输不建会话，每条消息独立处理，所以多实例部署不需要粘性会话，放在任意负载均衡后面即可。经反向代理时注意：代理不要改写 `Content-Type`；代理自己的请求体上限要不小于 `MaxRequestBodyBytes`；浏览器客户端经代理访问时 `Origin` 是浏览器页面的源，按它配置 `AllowedOrigins`。让 AI 客户端访问内网服务时，优先用 stdio（客户端在本机启动应用）或经带认证的网关暴露 `/mcp`，不要把匿名可达的 `/mcp` 放到公网。

### 写好给大模型看的元数据

大模型选 tool 主要看名字与描述。描述写清「做什么、什么时候用、参数的含义与单位」，不写授权要求；多种语言的描述分别放进对应语言文件，客户端按 `Accept-Language`（stdio 按 `--locale`）取。整个服务的使用约定（先查后改、金额单位）写进 `Instructions`。tool 名对模型不友好时（如 `tenant-members_list`），用 `Tools:<操作 ID>` 改名，不必改操作 ID。

## 扩展与二次开发

- **改端点路径与约定**：`MapXiHanMcp("/ai/mcp")` 换路径；返回的 `IEndpointConventionBuilder` 可继续挂 ASP.NET Core 的约定（`RequireHost`、CORS 策略等）与 `RequireXiHan*`。
- **改 tool 名**：配置 `Tools:<操作 ID>`；`McpToolNameConvention.Derive(contract)` 是缺省推导，`McpProtocolOptions.ToolNameFor(contract)` 给出某个操作实际的 tool 名，`McpToolName.IsValid` / `Validate` 校验名字。
- **读 tool 表**：从容器取 `McpServer`，`Tools` 是当前的 tool 表（`McpTool` 带名字、操作描述、Schema 与 `McpToolAnnotations`），`FindTool(name)` 按名字查找，可用于自检或生成文档。
- **自己托管 stdio**：不经命令行宿主时，把 stdin 的字节流交给 `McpStdioTransport.RunAsync`，不要用 `Console.In`（它在 Windows 上按控制台代码页解码）；流由调用方释放。缺省重载以匿名的新上下文执行每个 `tools/call`，要带凭据、租户或区域时用接受 `createContext` 委托的重载，为每个调用建上下文：

  ```csharp
  // services 是装配了 McpProtocolFeature 的根服务
  var server = services.GetRequiredService<McpServer>();
  await using var stdin = Console.OpenStandardInput();
  await McpStdioTransport.RunAsync(server, services, stdin, Console.Out, cancellationToken);
  ```

- **文案**：协议错误的文案在消息目录 `protocols.mcp` 里（如 `protocols.mcp.tool_unknown`），应用可以用自己的目录覆盖译文，见[全球化和本地化](/common/localization)。

## 常见问题

### tool 列表里没有我的操作

依次检查：`[Operation]` 的 `Expose` 是否含 `Mcp`（没写 `Expose` 时取程序集的 `OperationDefaults`，再没有就是全部协议）；`Stability` 是否为 `Internal`（内部操作不在任何协议上发布）；操作所在的特性是否 `UseFeature` 了、`Configure` 里是否调用了 `AddGeneratedOperations()`。用命令行宿主的 `operations` 命令能直接看到每个操作暴露在哪些协议上。

### 标题与描述是空的

`tools/list` 只在消息目录里有 `<操作 ID>.title` / `<操作 ID>.description` 键时才输出这两个字段。确认语言文件里有这两个键、文件以 `LogicalName="Localization/%(Filename)%(Extension)"` 嵌入、`AddMessageCatalog` 已注册。操作 ID 带连字符时键里要换成下划线：`tenant-members.list` 的键是 `tenant_members.list.title`。

### 客户端每次都要求确认我的查询 tool

MCP 客户端按 `destructiveHint` 决定是否确认。只有 `get`、`list` 两个动词自动算只读，`search`、`export` 这类自定义动词要在 `[Operation]` 上写 `ReadOnly = true`，否则按默认标成可能破坏。

### 客户端报 403、415 或 400，连 `initialize` 都过不去

看答复里的 `data.code`：`PROTOCOLS_DENIED_001` 是浏览器客户端的源没配进 `AllowedOrigins`；`PROTOCOLS_VALIDATION_015` 是请求没带 `Content-Type: application/json`；`PROTOCOLS_VALIDATION_002` 是客户端声明了 `2025-06-18` 以外的协议版本，换支持这个版本的客户端。

### 能用 SSE 或长连接吗

不能。这个实现只做 Streamable HTTP 的请求 / 响应部分：一条 `POST` 一个答复，不开 SSE 流、不建会话。服务端到客户端的通知与 `listChanged` 都不支持：tool 列表随登记表变化（插件加载与卸载），客户端重新 `tools/list` 才看得到。

## 延伸阅读

- 概念：[MCP](/concepts/mcp)、[动态 API](/concepts/dynamic-api)
- 包参考：[Protocols.Mcp](/packages/protocols-mcp)、[Hosting.CommandLine](/packages/hosting-commandline)
- 相关页：[操作契约](/web/operations)、[全球化和本地化](/common/localization)、[工具与知识库](/ai/tools)、[MCP Server](/agents/mcp)、[命令行宿主](/protocols/command-line)
- 下一步：[CloudEvents](/protocols/cloudevents)，把 HTTP 上的事件接进消息子系统
- 规范：[MCP 2025-06-18](https://modelcontextprotocol.io/specification/2025-06-18)、[传输](https://modelcontextprotocol.io/specification/2025-06-18/basic/transports)、[工具](https://modelcontextprotocol.io/specification/2025-06-18/server/tools)
