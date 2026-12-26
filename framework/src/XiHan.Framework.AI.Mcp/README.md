# XiHan.Framework.AI.Mcp

## 关于

`XiHan.Framework.AI.Mcp` 让应用以 MCP 客户端的身份连接别人的 MCP 服务，把其中选定的工具交给模型。它管怎么连、怎么调；连哪些服务、放行哪些工具、谁能用由应用决定。把自己的操作暴露成 MCP tool 是另一件事，用 `XiHan.Framework.Protocols.Mcp`。

## 主要特性

* 读出对方的全部工具，没连上时给出原因
* 模型真的调用了工具才去连，同一个服务在一次回复里只连一次
* 对方报错、超时、断线都作为 `{"error","message"}` 交给模型，回复照常进行
* 密钥放在 Bearer、请求头或地址参数里，日志与交给模型的内容里都看不到
* 请求过出站地址策略，不跟随重定向，不收 Cookie，不把追踪上下文发给对方

## 如何使用

### 安装

```bash
dotnet add package XiHan.Framework.AI.Mcp
```

### 使用

启用特性，再配一个模型 Provider：

```csharp
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OpenAIFeature>()
    .UseFeature<McpClientFeature>());
```

一次回复开一个会话，会话里的工具经 `ExtraTools` 交给模型：

```csharp
var weather = new McpEndpoint("weather", new Uri("https://mcp.example.com/mcp")) { Credential = McpCredential.Bearer(secret) };

await using var session = connector.OpenSession(context);
session.Add(weather, [new McpToolBinding("weather__get_forecast", "get_forecast", "Weather forecast of a city.", inputSchema)]);

var reply = await chat.CompleteAsync(new AIChatRequest
{
    Messages = [new ChatMessage(ChatRole.User, question)],
    ExtraTools = session.Tools,
}, context.CancellationToken);
```

## 主要类型

此库提供的主要类型：

* `McpClientFeature`：启用入口
* `McpEndpoint`、`McpCredential`：连接配置与密钥
* `McpConnector`：读取工具清单，开会话
* `McpToolSession`：一次回复里用到的外部工具
* `McpToolListing`、`McpRemoteTool`、`McpToolBinding`：工具清单、对方的工具与交给模型的工具

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/ai-mcp)
* [外部 MCP 工具](https://framework.docs.xihanfun.com/ai/tools)

## 相关包

* AI 抽象：[XiHan.Framework.AI.Abstractions](https://www.nuget.org/packages/XiHan.Framework.AI.Abstractions)
* 模型 Provider：[XiHan.Framework.AI.OpenAI](https://www.nuget.org/packages/XiHan.Framework.AI.OpenAI)
* 把操作暴露成 MCP tool：[XiHan.Framework.Protocols.Mcp](https://www.nuget.org/packages/XiHan.Framework.Protocols.Mcp)

## 反馈与贡献

`XiHan.Framework.AI.Mcp` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
