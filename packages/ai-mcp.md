来源：https://framework.docs.xihanfun.com/packages/ai-mcp

# XiHan.Framework.AI.Mcp

让应用以 MCP 客户端的身份连接别人的 MCP 服务，把其中选定的工具交给模型；提供 `ai.mcp@1`。把自己的操作暴露给外部 Agent 是反过来的事，见 [Protocols.Mcp](./protocols-mcp)。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.AI.Mcp` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `ai.mcp@1`（`role: provider`）；依赖 `kernel.hosting@1` |
| 特性入口 | `McpClientFeature`（清单 `xihan.ai.mcp`，`kind: provider`） |
| 配置节 | 无 |
| 依赖 | `XiHan.Framework.AI.Abstractions`；`ModelContextProtocol.Core`、`Microsoft.Extensions.Http` |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概念

本包管怎么连、怎么调：握手、超时、断开、密钥、出站限制、失败怎样告诉模型。连哪些服务、放行哪些工具、哪些用户能用由应用决定并保存，框架不带这部分的存储与界面。

| 类型 | 作用 |
| --- | --- |
| `McpEndpoint` 与 `McpCredential` | 一个服务的地址、时限与密钥，由应用从自己的配置里拼出来 |
| `McpConnector` | 单例；读取工具清单，给一次回复开会话 |
| `McpToolSession` | 一次回复里用到的外部工具，说完释放 |

本包不进任何 Profile，用到时单独启用。

## 快速开始

```bash
dotnet add package XiHan.Framework.AI.Mcp
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。在 `Program.cs` 里启用，模型 Provider 的配置见 [AI.OpenAI](./ai-openai#快速开始)：

```csharp
using XiHan.Framework.AI.Mcp;
using XiHan.Framework.AI.OpenAI;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OpenAIFeature>()
    .UseFeature<McpClientFeature>());
```

先读对方有哪些工具，给配置服务的人挑选：

```csharp
using XiHan.Framework.AI.Mcp;

var weather = new McpEndpoint("weather", new Uri("https://mcp.example.com/mcp"))
{
    Credential = McpCredential.Bearer(secret),
    Timeout = TimeSpan.FromSeconds(20),
};

var listing = await connector.ListToolsAsync(weather, context);
if (listing.Tools is null)
{
    // 没连上：FailureReason 给配置服务的人看，不要返回给最终用户
    return new TestResult(false, listing.FailureReason);
}
```

把挑好的工具存下来，聊天时交给模型：

```csharp
using Microsoft.Extensions.AI;
using XiHan.Framework.AI.Abstractions.Chat;
using XiHan.Framework.AI.Mcp;
using XiHan.Framework.Primitives;

namespace MyApp.Assistants;

public sealed class WeatherAssistant(IAIChat chat, McpConnector connector, ApprovedTools approved)
{
    public async ValueTask<Result<string>> AskAsync(string question, InvocationContext context)
    {
        // 一次回复一个会话，说完断开；模型没有调用外部工具就不会去连
        await using var session = connector.OpenSession(context);
        session.Add(approved.Endpoint, approved.Tools);

        var reply = await chat.CompleteAsync(new AIChatRequest
        {
            Messages = [new ChatMessage(ChatRole.User, question)],
            Tools = ["orders_list"],
            ExtraTools = session.Tools,
        }, context.CancellationToken);
        return reply.Map(static response => response.Text);
    }
}
```

`ApprovedTools` 是应用自己的类型，`Tools` 里每一项是 `McpToolBinding(交给模型的名字, 对方的工具名, 说明, 输入 Schema)`。流式输出时，会话要等整条流读完再释放。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `McpClientFeature` | 能力包入口；常量 `HttpClientName`（`xihan.ai.mcp`） |
| `McpEndpoint` | 名字（只用于日志）、地址、`Credential`、`Timeout`（缺省 30 秒，连接也算在内）；地址必须是绝对的 http 或 https 地址，不能带用户名与口令 |
| `McpCredential` | `Bearer(secret)`、`Header(name, secret)`、`Query(name, secret)`；没有读取密钥的公开成员 |
| `McpConnector` | `ListToolsAsync(endpoint, caller)`、`OpenSession(caller)` |
| `McpToolListing` | `Tools`（没连上为 `null`，空列表是连上了但一个工具都没有）、`FailureReason`、`ServerName`、`ServerVersion`、`Elapsed` |
| `McpRemoteTool` | 对方报的工具：名字、说明、输入 Schema、是否声明只读 |
| `McpToolBinding` | 要交给模型的工具：名字、对方的工具名、说明、输入 Schema |
| `McpToolSession` | `Add(endpoint, tools)`、`Tools`、`DisposeAsync()`；常量 `MaxResultLength`（32768） |

## 行为与限制

模型调用会话里的工具时：

| 场景 | 结果 |
| --- | --- |
| 第一次调用某个服务的工具 | 这时才连接，同一个会话里只连一次 |
| 没连上 | 这个会话里不再重试，之后的调用直接失败 |
| 对方说没有执行成，或按协议拒绝 | `AI_UNAVAILABLE_003`，`message` 是对方给的原因 |
| 到了 `Timeout` 还没有应答 | `AI_TIMEOUT_002` |
| 断线、错误页、响应过大等 | `AI_UNAVAILABLE_003`，只说没有调成，细节在 Warning 日志里 |
| 调用方取消，或 Provider 超时 | 照常抛出取消，由 `IAIChat` 归因（[超时与取消](/ai/chat#超时与取消)） |

- 失败都以 `{"error","message"}` 交给模型，不抛异常，`message` 按调用方的区域翻译。
- 只取文字：多段以换行相接，图片与音频不取；没有文字时取结构化内容的 JSON。超过 32768 个字符即截断，并告诉模型后面还有。
- 响应超过 4 MiB 即中断。
- 不自动重试：分不清对方执行了没有，会改数据的工具可能执行两遍。
- 不声明客户端能力，对方不能反过来调用模型或向用户提问。
- 只支持 Streamable HTTP 传输与静态密钥，不支持 OAuth、stdio 与旧的 HTTP+SSE。

发出的请求：

- 过[出站地址策略](/security/outbound)，内网与回环地址缺省连不上；连自己内网里的服务用策略的放行配置。
- 不跟随重定向，不收 Cookie，请求头与 JSON-RPC 正文里都没有追踪上下文。
- 密钥只在发出的那一刻写进请求，应用给 `xihan.ai.mcp` 挂的处理器看不到；对方回显的密钥换成 `***` 之后才交给模型、写进日志。

## 进阶与大型项目

- **先审核再放行**：工具的说明会进提示词，对方改一句话就能影响模型。把说明与输入 Schema 存下来、由人看过再放行，`McpToolBinding` 用的是存下的这一份；重新读取清单发现变了，就退回未放行。
- **名字带上服务的前缀**：两个服务可能有同名的工具，会话里重名会抛 `ArgumentException`。用 `<服务>__<工具>` 这样的写法，并按 `^[A-Za-z0-9_-]{1,64}$` 替换不允许的字符。
- **会改数据的工具要人确认**：`IsReadOnly` 只是对方自己的声明，不能当成安全边界。
- **外部内容不可信**：工具返回的文字同样可能夹带指令，不要让它和高权限的操作工具出现在同一次对话里，见[提示词注入与最小权限](/ai/chat#提示词注入与最小权限)。
- **记出站日志**：给命名客户端挂自己的处理器即可，登记的先后不影响密钥是否可见：

```csharp
builder.Services.AddHttpClient(McpClientFeature.HttpClientName)
    .AddHttpMessageHandler<OutboundCallLogHandler>();
```

## 常见问题

### 连本机或内网的 MCP 服务报 outbound address policy

出站地址策略缺省拒绝回环与内网地址。开发时放行回环地址，生产上只放行需要的网段，写法见[出站地址策略](/security/outbound)。

### 会话里的工具一个都没有被调用

先看请求有没有带上 `ExtraTools = session.Tools`，而且是在 `Add` 之后取的；再看工具有没有说明，模型靠说明判断什么时候用它。

## 延伸阅读

- [工具与知识库](/ai/tools#外部-mcp-工具)、[模型与对话](/ai/chat)
- [AI.Abstractions](./ai-abstractions)、[Protocols.Mcp](./protocols-mcp)
- [出站地址策略](/security/outbound)
- 规范：RFC-0022《AI：聊天、嵌入、工具与知识》
- 官方网站：[Model Context Protocol](https://modelcontextprotocol.io)
