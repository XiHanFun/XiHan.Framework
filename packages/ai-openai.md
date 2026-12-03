来源：https://framework.docs.xihanfun.com/packages/ai-openai

# XiHan.Framework.AI.OpenAI

AI 的 OpenAI 兼容 Provider：`Kind` 为 `openai` 的 Provider 都由本包按配置创建聊天客户端与嵌入生成器，覆盖 OpenAI 官方端点与 Ollama、vLLM、LM Studio 等 OpenAI 兼容端点；提供 `ai.chat@1` 与 `ai.embedding@1`。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.AI.OpenAI` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `ai.chat@1`、`ai.embedding@1`（`role: provider`）；依赖 `kernel.hosting@1` |
| 特性入口 | `OpenAIFeature`（清单 `xihan.ai.openai`，`kind: provider`，`IHostedFeature`） |
| 配置节 | `XiHan:AI` |
| 依赖 | `XiHan.Framework.AI.Abstractions`；`Microsoft.Extensions.AI`、`Microsoft.Extensions.AI.OpenAI`、`Microsoft.Extensions.Http` |
| AOT | 不兼容（OpenAI SDK 未声明 AOT 兼容，csproj 设 `IsAotCompatible=false`） |
| 稳定性 | Preview |

## 概念

本包只做一件事：把 `XiHan:AI:Providers:<名字>` 里 `Kind` 为 `openai` 的配置变成 Microsoft.Extensions.AI 的客户端。目录、提示词、护栏、工具与知识库都在 [AI.Abstractions](./ai-abstractions)，业务代码不直接引用本包的类型。

> 图：Provider 目录按名字取配置、按 Kind 找工厂；Kind 为 openai 的由本包创建客户端，按名缓存到失效为止

`OpenAIFeature` 调用 `AddAI(configuration)` 登记 AI 核心服务，再登记两个工厂：

- `OpenAIChatClientFactory`：`OpenAIClient` → `GetChatClient(ChatModel).AsIChatClient()`，再套上 Microsoft.Extensions.AI 的函数调用循环（`UseFunctionInvocation`），模型发起的工具调用在客户端里自动执行。
- `OpenAIEmbeddingGeneratorFactory`：`GetEmbeddingClient(EmbeddingModel).AsIEmbeddingGenerator(EmbeddingDimensions)`。

装配与启动不访问网络，客户端在第一次解析时创建并按 Provider 名缓存。启动时构建工具目录：操作推导或 `XiHan:AI:Tools:<操作 ID>` 覆盖的工具名不合法、与别的工具重名（`AI_VALIDATION_001`）即启动失败。再解析提示增强器：`XiHan:AI:Knowledge:PromptName` 指向的模板不存在（`AI_NOTFOUND_002`）或用了 `{context}`、`{question}` 以外的占位符（`AI_VALIDATION_001`）即启动失败；只装本特性（不装 `AIToolsFeature` 与知识库 Provider）时也一样。

### 何时使用

| 场景 | 选择 |
| --- | --- |
| OpenAI 官方 API | 本包，不写 `Endpoint` |
| 本地推理服务或兼容网关（Ollama、vLLM、LM Studio 等提供 `/v1` 接口的服务） | 本包，`Endpoint` 指向服务的 OpenAI 兼容地址 |
| 接口不兼容 OpenAI 的模型服务 | 自己实现工厂，见 [AI.Abstractions](./ai-abstractions#扩展与二次开发) |
| 测试里不想连真实模型 | `AI.Conformance` 的 `HashingEmbeddingFeature`（只有嵌入）或测试替身 |

本包不进 `Profiles.Full`，因为它需要外部端点。

## 快速开始

```bash
dotnet add package XiHan.Framework.AI.OpenAI
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上，只多两个特性：

```csharp
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.AI.OpenAI;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<AIToolsFeature>()
    .UseFeature<OpenAIFeature>());
```

配一个官方端点的 Provider 与一个本地 Ollama 的 Provider：

```json
{
  "XiHan": {
    "AI": {
      "DefaultProvider": "cloud",
      "Providers": {
        "cloud": {
          "Kind": "openai",
          "ApiKey": "dev-openai-key",
          "ChatModel": "gpt-4o-mini",
          "EmbeddingModel": "text-embedding-3-small",
          "EmbeddingDimensions": 1536
        },
        "local": {
          "Kind": "openai",
          "Endpoint": "http://localhost:11434/v1",
          "ChatModel": "qwen2.5",
          "TimeoutSeconds": 90
        }
      }
    }
  }
}
```

之后在业务代码里注入 `IAIChat` 调用模型，`Provider = "local"` 就切到本地模型，示例见[模型与对话](/ai/chat#快速开始)。

## 配置

Provider 写在 `XiHan:AI:Providers:<name>` 下，`Kind` 为 `openai`（必填，不写时启动失败）。配置在装配时读一次、不热更新，改了要重启应用。各键的类型与缺省（含 `DefaultProvider`、提示词、护栏、知识库）见 [AI.Abstractions](./ai-abstractions#配置)，本包对 Provider 几个键的处理：

| 键 | 本包的处理 |
| --- | --- |
| `Endpoint` | 为空时连官方端点；写了就是 `OpenAIClientOptions.Endpoint` |
| `ApiKey` | 为空时用占位凭据 `no-key`，供不校验密钥的本地端点使用 |
| `ChatModel` | 解析聊天客户端时必填，缺失返回 `AI_VALIDATION_001`（`ai.provider.invalid`，`reason` 为 `ChatModel is required`） |
| `EmbeddingModel` | 解析嵌入生成器时必填，缺失同上（`reason` 为 `EmbeddingModel is required`） |
| `EmbeddingDimensions` | 交给 `AsIEmbeddingGenerator`，请求指定维度的嵌入（模型要支持） |
| `TimeoutSeconds` | 同时作 `OpenAIClientOptions.NetworkTimeout`；缺省 100 秒 |

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `OpenAIFeature` | 能力包入口；常量 `HttpClientName`（`xihan.ai.openai`） |
| `OpenAIChatClientFactory` | `Kind` 为 `openai`（常量 `KindName`）的聊天客户端工厂 |
| `OpenAIEmbeddingGeneratorFactory` | 同种类的嵌入生成器工厂 |

两个工厂都可以接收可选的 `IHttpClientFactory`；聊天工厂还接收可选的 `ILoggerFactory`，交给函数调用循环写日志。

## 使用示例

### 经代理或出站策略访问端点

经代理或在测试里替换传输时，在 `Program.cs` 里给名为 `xihan.ai.openai` 的 `HttpClient` 配置处理器，本包从 `IHttpClientFactory` 取它发请求：

```csharp
using System.Net;
using XiHan.Framework.AI.OpenAI;

// 经公司代理访问模型端点；超时不在这里设，由 Provider 的 TimeoutSeconds 决定
builder.Services.AddHttpClient(OpenAIFeature.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(static () => new SocketsHttpHandler { Proxy = new WebProxy("http://proxy.internal:8080") });
```

框架的端点来自 `XiHan:AI:Providers`，是运维配的，不过[出站地址策略](/security/outbound)。应用替换提供商目录、让用户自己填端点时，给这个名字接上策略，挡住指向内网与元数据地址的端点：

```csharp
using XiHan.Framework.AI.OpenAI;
using XiHan.Framework.Kernel.Security;

// 用户可以自己填端点时：本包发出的请求同样过出站地址策略
builder.Services.AddHttpClient(OpenAIFeature.HttpClientName)
    .UseSocketsHttpHandler(static (handler, services) => services.GetRequiredService<OutboundAddressPolicy>().Apply(handler));
```

### 叠加 Microsoft.Extensions.AI 中间件

缓存、遥测等横切逻辑用 Microsoft.Extensions.AI 自己的中间件。要让 `IAIChat` 用上它们，新建一个种类的工厂包住 `OpenAIChatClientFactory`，在返回的客户端上 `AsBuilder()` 叠中间件，Provider 的 `Kind` 改成新种类，完整写法见[模型与对话](/ai/chat#接别的模型服务)。

聊天、工具与护栏的用法见[模型与对话](/ai/chat)。

## 行为与限制

- 容器里有 `IHttpClientFactory` 时（应用在任何地方调用过 `AddHttpClient`），本包就从它取名为 `xihan.ai.openai` 的客户端发请求；没有专门配置这个名字时取到的是工厂的缺省客户端，应用用 `ConfigureHttpClientDefaults` 给全部客户端加的处理器（如弹性处理器）同样作用于它。
- 超时只以 `TimeoutSeconds` 为准：取到的客户端的 `HttpClient.Timeout` 由本包置为不限，与 SDK 自己的传输一样，不会被缺省的 100 秒截断；在 `AddHttpClient` 里设的 `Timeout` 不生效。
- 端点返回错误或不可达记 `AI_UNAVAILABLE_001`（`reason` 只写异常类型，完整异常进日志），超时记 `AI_TIMEOUT_001`；这两项在 `IAIChat` 与知识库流水线里映射，直接从目录取客户端的调用拿到的是 SDK 的原始异常。
- 经 `IAIChat` 与知识库流水线的调用另有框架的超时令牌（同取 `TimeoutSeconds`，按容器的 `TimeProvider` 计时），覆盖整次调用，含函数调用循环；SDK 的 `NetworkTimeout` 照常作用于每次网络请求。两者同时触发、或超时与调用方取消同时发生时，SDK 报的是调用方的取消，框架按自己的令牌报 `AI_TIMEOUT_001`（[超时与取消](/ai/chat#超时与取消)）。
- 函数调用循环由 Microsoft.Extensions.AI 的 `FunctionInvokingChatClient` 执行，迭代次数等参数取它的缺省值。
- 通过 `AI.Conformance` 的 `AIProviderConformance`。

## 进阶与大型项目

- **多个端点分担负载**：同一模型部署在多个兼容端点上时，配成多个 Provider（`gpu-a`、`gpu-b`），由业务按租户或按请求选名字；或者把负载均衡交给前面的网关，只配一个 `Endpoint`。
- **超时按模型设**：本地大模型首个令牌慢、长回答更慢，`TimeoutSeconds` 要按最长的正常回答留余量；面向用户的同步接口优先用流式输出。
- **代理与弹性**：给 `xihan.ai.openai` 配代理、重试等处理器时注意重试会重复计费，只对连接失败、429 这类明确可重试的结果重试。
- **密钥**：`ApiKey` 走环境变量或密钥服务；同一个端点给不同租户用不同的密钥时，每个租户一个 Provider 名。

## 扩展与二次开发

- 本包的两个工厂都是公开类型，可以被包在自己的工厂里复用：新种类的工厂在内部 `new OpenAIChatClientFactory(httpClients, loggers)`，取得客户端后叠加中间件或改写选项。
- 与本包同种类（`openai`）登记另一个工厂会顶替本包的实现（同种类以后登记的为准），一般用新种类名更清楚，配置里改 `Kind` 即可切换。
- 自写的 Provider 包用 `AIProviderConformance` 验证目录语义，见[一致性套件与门禁](/testing/conformance)。

## 常见问题

### 连 Ollama 报 404

`Endpoint` 要写到 OpenAI 兼容接口的根，Ollama 是 `http://localhost:11434/v1`，少了 `/v1` 就会 404。

### 解析客户端返回 `AI_VALIDATION_001`

`reason` 会说明缺的是 `ChatModel` 还是 `EmbeddingModel`：只配了聊天模型的 Provider 不能用来嵌入，给知识库单独指定一个配了 `EmbeddingModel` 的 Provider（`XiHan:AI:Knowledge:EmbeddingProvider` 或 `DefaultEmbeddingProvider`）。

### 在 `AddHttpClient` 里设了 `Timeout` 没生效

本包把取到的 `HttpClient.Timeout` 设为不限，时限只认 Provider 的 `TimeoutSeconds`，这样框架才能准确地区分超时与取消。

## 延伸阅读

- [模型与对话](/ai/chat)、[工具与知识库](/ai/tools)
- [AI.Abstractions](./ai-abstractions)、[AI.VectorData](./ai-vectordata)
- [出站地址策略](/security/outbound)
- 规范：RFC-0022《AI：聊天、嵌入、工具与知识》
- 官方文档：[Microsoft.Extensions.AI 库](https://learn.microsoft.com/zh-cn/dotnet/ai/microsoft-extensions-ai)
