来源：https://framework.docs.xihanfun.com/ai/chat

# 模型与对话

这一页讲 AI 子系统的基础：怎样配置 OpenAI 兼容的 Provider、按名字解析模型客户端，以及聊天入口 `IAIChat` 怎样把提示词、护栏与工具叠在模型调用之上、怎样归因超时与取消。读完后，你能在一个操作里把用户问题交给模型，并把回答或失败以 `Result` 返回。前置知识是[操作契约](/web/operations)、[结果与错误处理](/web/errors)与[配置模型与选项](/configuration/options)；工具与知识库在[下一页](/ai/tools)。

## 概念

直接在业务代码里 `new` 一个模型 SDK 的客户端，很快会遇到几件重复的事：多个模型端点要按环境切换，系统提示词散落各处，用户输入要先过一遍拦截，调用要有超时又不能把截断的回答当成功，模型报错要翻译成调用方能理解的错误。框架不另造模型接口，只在 Microsoft.Extensions.AI 的类型上加目录、提示词、护栏、工具与知识库这几层；解析出的客户端仍是标准的 `IChatClient`，可以叠加任何 Microsoft.Extensions.AI 中间件。

公开签名使用 `Microsoft.Extensions.AI.Abstractions` 的 `IChatClient`、`IEmbeddingGenerator<string, Embedding<float>>`、`ChatMessage`、`AITool`，以及 `Microsoft.Extensions.VectorData.Abstractions` 的 `VectorStore`。子系统按能力拆开：

| 能力 | 含义 | 实现 |
| --- | --- | --- |
| `ai.chat@1` | 按名字解析 `IChatClient`；`IAIChat` 在其上叠加提示词、护栏与工具 | [AI.OpenAI](/packages/ai-openai) |
| `ai.embedding@1` | 按名字解析 `IEmbeddingGenerator<string, Embedding<float>>` | [AI.OpenAI](/packages/ai-openai) |
| `ai.tools@1` | 工具目录：显式登记的 `AITool` 与 `Expose.Ai` 的操作 | `AI.Abstractions` 的 `AIToolsFeature`（`role: default`，`Profiles.Full` 已包含） |
| `ai.knowledge@1` | 知识库存储 `IKnowledgeStore` | [AI.VectorData](/packages/ai-vectordata) |
| `ai.mcp@1` | 连接外部 MCP 服务，把它的工具交给模型 | [AI.Mcp](/packages/ai-mcp) |

模型端点、向量存储与 MCP 服务都是外部资源，`ai.chat`、`ai.embedding`、`ai.knowledge`、`ai.mcp` 没有默认实现，框架不伪造；只有进程内的工具目录有默认实现。

一次 `CompleteAsync` 依次经过下面几层，任何一层失败都以 `Result` 返回，不抛到调用方：

> 图：一次 CompleteAsync 的顺序：先渲染提示词、绑定工具、过输入护栏，再按名取模型客户端；工具调用经宿主完整管道，回复再过输出护栏

什么时候用 `IAIChat`、什么时候直接从目录取 `IChatClient`：

| 场景 | 选择 | 原因 |
| --- | --- | --- |
| 面向用户的问答、要带系统提示词或工具 | `IAIChat` | 提示词渲染、护栏、工具绑定、超时归因与错误翻译都由框架完成 |
| 内部的批处理、分类、摘要，输入可信 | `IAIChat`，必要时 `SkipGuardrails = true` | 仍需要超时与错误映射 |
| 要用 Microsoft.Extensions.AI 的原生 API（结构化输出、自己的中间件链） | `IAIProviderCatalog.ResolveChatClient` | 拿到的是标准 `IChatClient`；失败是 SDK 的原始异常，超时只有 SDK 自己的网络超时 |

## 快速开始

### 安装与配置

```bash
dotnet add package XiHan.Framework.AI.OpenAI
```

在 `appsettings.json` 的 `XiHan:AI` 下配置 Provider、提示词与护栏：

```json
{
  "XiHan": {
    "AI": {
      "DefaultProvider": "local",
      "Providers": {
        "local": {
          "Kind": "openai",
          "Endpoint": "http://localhost:11434/v1",
          "ChatModel": "qwen2.5",
          "EmbeddingModel": "nomic-embed-text",
          "TimeoutSeconds": 300
        },
        "cloud": {
          "Kind": "openai",
          "ApiKey": "dev-openai-key",
          "ChatModel": "gpt-4o-mini"
        }
      },
      "Prompts": {
        "assistant": { "Template": "You are the order assistant of {company}. Answer briefly.", "Description": "Order assistant" }
      },
      "Guardrails": { "Enabled": true, "BlockedKeywords": [ "password" ] }
    }
  }
}
```

`local` 指向本机 Ollama 的 OpenAI 兼容端点，其他提供 OpenAI 兼容接口的服务同样配成 `Kind: openai` 加 `Endpoint`；`cloud` 不写 `Endpoint` 即官方端点。真实密钥不要写进仓库里的配置文件，放到环境变量或密钥服务里（[配置模型与选项](/configuration/options)）。

### 写一个问答操作

```csharp
using Microsoft.Extensions.AI;
using XiHan.Framework.AI.Abstractions.Chat;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace MyApp.Assistants;

public sealed record AskRequest(string Question);

public sealed record AskResponse(string Answer);

[Operation("assistants.ask", Expose = Expose.Http)]
public sealed class AskAssistant(IAIChat chat) : IOperation<AskRequest, AskResponse>
{
    public async ValueTask<Result<AskResponse>> HandleAsync(AskRequest request, InvocationContext context)
    {
        var reply = await chat.CompleteAsync(new AIChatRequest
        {
            Messages = [new ChatMessage(ChatRole.User, request.Question)],
            Prompt = "assistant",
            PromptArguments = new Dictionary<string, object?> { ["company"] = "Acme" },
            // 限制回答长度，也就限制了这一次的费用上限
            Options = new ChatOptions { MaxOutputTokens = 512 },
        }, context.CancellationToken);

        // 护栏拦截、模型不可达、超时都以 Result 返回，由宿主翻译成调用方语言
        return reply.Map(static response => new AskResponse(response.Text));
    }
}
```

请求与响应类型登记到项目的 `JsonSerializerContext`（`[JsonSerializable(typeof(AskRequest))]` 等），操作由业务特性以 `context.AddGeneratedOperations()` 登记，完整的特性写法在[下一页](/ai/tools#快速开始)。

### 装配并运行

接在[第一个应用](/getting-started/first-app)换成 Standard 组合后的 `Program.cs` 上，只多三个特性：

```csharp
using MyApp.Assistants;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.AI.OpenAI;

builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<HttpProtocolFeature>()
    .UseFeature<AIToolsFeature>()
    .UseFeature<OpenAIFeature>()
    .UseFeature<AssistantsFeature>());
```

运行后：

- `POST /assistants/ask` 带 `{"question": "..."}` 返回 `{"answer": "..."}`，发给模型的第一条消息是渲染后的系统提示 `You are the order assistant of Acme. Answer briefly.`。
- 问题里含 `password` 时得到 403 的 Problem Details，`code` 是 `AI_DENIED_001`，细节带 `guardrail: keyword-blocklist`。
- Ollama 没起来时得到 `AI_UNAVAILABLE_001`，`reason` 只有异常类型的全名，完整异常在日志里。

`OpenAIFeature` 的装配与启动不访问网络：配置值不合法（缺 `Kind`、`Endpoint` 不是绝对的 http(s) 地址等，逐项见 [AI.Abstractions](/packages/ai-abstractions#配置)）在装配时就让启动失败，工具名与知识库引用的提示词在启动时校验；缺 `ChatModel`、`Kind` 没有对应的工厂、端点不可达这类问题要到第一次解析客户端或调用模型时才暴露。

## 详细用法

### Provider 目录

`IAIProviderCatalog` 按名字解析客户端：`ResolveChatClient(name)`、`ResolveEmbeddingGenerator(name)` 返回 `Result`，名字为空时取目录的默认 Provider。

默认名也由目录给出：`DefaultProvider` 是默认聊天 Provider，`DefaultEmbeddingProvider` 是默认嵌入 Provider，`null` 表示没有默认。两者是同步属性，读的是目录当前的状态，不做 I/O。框架自带的目录从配置推出它们：

- `DefaultProvider` 取 `XiHan:AI:DefaultProvider`；没写且只配了一个 Provider 时就是它，否则没有默认。
- `DefaultEmbeddingProvider` 取 `XiHan:AI:DefaultEmbeddingProvider`，没写时同 `DefaultProvider`。

`IAIChat` 与知识库在请求没写 Provider 时只问目录的这两个属性，不读配置。应用用自己的目录替换框架的实现（例如 Provider 存在库里、在界面上设默认）时，默认名随它走，不必在配置里再写一份。没有默认又没写名字时返回 `AI_NOTFOUND_001`，消息键聊天是 `ai.provider.default_missing`、嵌入是 `ai.provider.embedding_default_missing`。默认名不在 Provider 表里（例如配置写错）时，与其他未配置的名字一样报 `ai.provider.not_found`。

每个 Provider 有一个种类 `Kind`（必填，转成小写），由登记的 `IChatClientFactory` / `IEmbeddingGeneratorFactory` 的 `Kind` 匹配：Provider 包以 `AddAIChatClientFactory<T>()`、`AddAIEmbeddingGeneratorFactory<T>()` 登记工厂，同一种类登记两次以后登记的为准；没有对应工厂的种类返回 `AI_NOTFOUND_001`（`ai.provider.kind_unknown`）。Provider 名字、提示词名字与 `XiHan:AI:Knowledge:Collection` 的文法是 `^[a-z0-9][a-z0-9._-]{0,63}$`，不合法时构造选项抛出 `ArgumentException`。

解析结果按名字缓存，同名并发解析只建一个实例。`Invalidate(names)` 释放这些名字缓存的实例，下次解析重建；清全部用 `InvalidateAll()`。选项在装配时从配置读一次，`Invalidate` 用的仍是这份选项，改了 `XiHan:AI:Providers` 要重启应用才生效。

直接从目录取 `IChatClient` 的调用不经提示词、护栏与工具绑定，也不经框架的超时与错误映射，需要这些时走 `IAIChat`。

### 聊天入口

`IAIChat` 是作用域服务，`CompleteAsync` 返回 `Result<ChatResponse>`，`StreamAsync` 返回 `Result<IAsyncEnumerable<ChatResponseUpdate>>`。一次请求按以下顺序准备：

1. 提示词：`Prompt` 不为空时按 `PromptArguments` 渲染模板，结果作为第一条 `System` 消息；模板不存在为 `AI_NOTFOUND_002`。
2. 工具：`Tools` 不为空时，列出的名字从工具目录绑定到当前调用（调用方的上下文；不在调用里时新建一个），绑定结果覆盖 `Options.Tools`；目录里没有的名字为 `AI_NOTFOUND_003`。`Tools` 为空时 `Options.Tools` 原样传给模型。`ExtraTools` 接在这些工具后面，与已选的或彼此重名为 `AI_VALIDATION_001`。
3. 护栏：`SkipGuardrails` 为假时按登记顺序以输入方向检查全部消息，任一拦截即返回。
4. Provider：`Provider` 为空取目录的 `DefaultProvider`（没有即 `AI_NOTFOUND_001`），解析客户端。
5. 调用模型；`CompleteAsync` 拿到响应后再以输出方向检查一次，被拦下就返回错误、不交出响应。

| `AIChatRequest` 成员 | 说明 |
| --- | --- |
| `Messages` | 必填，对话消息 |
| `Provider` | Provider 名，空取目录的默认聊天 Provider |
| `Prompt`、`PromptArguments` | 提示词模板名与参数 |
| `Tools` | 要带上的工具名（目录里的名字）；空表示不从目录绑定，`Options.Tools` 里自己放的工具照常带上，见[工具与知识库](/ai/tools) |
| `ExtraTools` | 工具目录之外、只给这次请求用的工具，如[外部 MCP 工具](/ai/tools#外部-mcp-工具)；可以与 `Tools` 一起用 |
| `Options` | `ChatOptions`：温度、`MaxOutputTokens` 等原样传给模型 |
| `SkipGuardrails` | 跳过护栏，缺省 `false` |

`StreamAsync` 在返回流之前完成提示词、工具、护栏与 Provider 解析，这些失败以 `Result` 返回；流开始后模型端点的异常在枚举时抛出。模型端点不可达或返回错误记 `AI_UNAVAILABLE_001`，`reason` 只写异常类型的全名（异常消息可能带地址或密钥片段），完整异常进日志（每次失败一条 Warning，带 Provider 名）；超时记 `AI_TIMEOUT_001`。

### 超时与取消

`IAIChat` 与知识库流水线调用 Provider 时，把这个 Provider 的 `TimeoutSeconds` 按容器的 `TimeProvider` 落成超时令牌，与调用方的取消令牌链接后交给 Provider：

| 调用 | 时限的范围 |
| --- | --- |
| `CompleteAsync` | 从调用 Provider 起到它返回，含 Provider 自己的函数调用循环与其中的工具调用 |
| 摄入、检索 | 每一次嵌入批调用 |
| `StreamAsync` | 等每个更新（含第一个）的时长：只在等 Provider 时计时，调用方处理更新的时间不算，流的总时长不限 |

流式按每次更新计时，不按整条流计时，那会把正常输出的长回答、调用方处理得慢的流截断；也不是不计时，卡住的连接因此有上限。要限制一次对话的总时长，给 `StreamAsync` 传自己的取消令牌，或给调用设截止时间（只有调用方取消时枚举抛出 `OperationCanceledException`）。

归因只看令牌，Provider 抛出与接住取消后正常返回是同一个回答：

| 触发的令牌 | `CompleteAsync`、摄入、检索 | `StreamAsync` 的枚举 |
| --- | --- | --- |
| Provider 的超时令牌（调用方是否也取消不论） | `AI_TIMEOUT_001` | 抛出 `TimeoutException` |
| 只有调用方取消 | 抛出 `OperationCanceledException`，经管道时按调用的截止时间归因（截止时间没到即 `KERNEL_CANCELLED_001`） | 抛出 `OperationCanceledException` |
| 都没有触发，Provider 却抛出取消或 `TimeoutException`（它自己的传输超时） | `AI_TIMEOUT_001` | 抛出 `TimeoutException` |

Provider 接住取消、交回截断的应答、条数不全的嵌入或提前结束的流时，框架按触发的令牌改报超时或取消，不把截断的结果当作成功；成功返回的回答看起来被截断，更可能是 `ChatOptions.MaxOutputTokens` 太小。完整应答的时限覆盖整个函数调用循环，工具调用多、总时长可能超过 `TimeoutSeconds` 的应用要调大它。

### 提示词模板

`AIPromptTemplate(name, template, description)` 的占位符写成 `{name}`，连写两个左花括号（或两个右花括号）输出一个字面的花括号。`Render(arguments)` 从左到右扫描一遍：

::: v-pre
- 单独的 `{` 到其后第一个 `}` 之间的文本去掉两侧的空白就是占位符的名字，不作别的限制：可以为空（`{}` 取名字为空串的参数），可以含空格；不认格式说明符，`{amount:N2}` 的名字就是 `amount:N2`。
- 找不到 `}` 的 `{` 连同其后直到结尾的文本原样写出，这段文本里连写的两个左花括号也原样写出；单独的 `}` 原样写出。
- 值按不变文化转成字符串，`null` 为空串；同一个占位符出现几次取几次，多给的参数不用。参数值原样拼入，不会再被当作模板解析。
- 缺少参数返回 `AI_VALIDATION_001`（消息键 `ai.prompt.argument_missing`），报模板里第一个找不到的占位符名，不输出半截文本。
:::

提示词目录合并两处来源：配置 `XiHan:AI:Prompts:<name>:Template` 与 `:Description`（也可以把模板直接写成 `XiHan:AI:Prompts:<name>` 的值），以及 `AddAIPrompt(template)` 的显式登记；同名时显式登记优先。

```csharp
using XiHan.Framework.AI.Abstractions.Prompts;

// 代码里登记的模板，覆盖配置里同名的 assistant
builder.Services.AddAIPrompt(new AIPromptTemplate("assistant", "You are the order assistant of {company}. Reply in {language}.", "Order assistant"));
```

用户输入不要拼进模板文本，而是作为 `User` 消息放进 `Messages`：参数值虽然不会被再次解析，但写进系统提示的用户文本会被模型当作指令。

### 护栏

护栏实现 `IAIGuardrail`：收到一个 `GuardrailInspection`（`Direction` 与 `Messages`），返回 `GuardrailVerdict.Allow()` 或 `GuardrailVerdict.Block(reasonKey, reasonArguments)`。原因是消息键加参数，`IAIChat` 拦截时返回 `AI_DENIED_001`，错误细节带 `guardrail`（护栏名）与 `reason`（按当前区域渲染的原因）。护栏抛出异常或返回失败时记 `AI_UNEXPECTED_001`：抛出时 `reason` 只写异常类型的全名，完整异常进日志（每次一条 Error，带护栏名）；返回失败时 `reason` 是那个错误的文案。

```csharp
using Microsoft.Extensions.AI;
using XiHan.Framework.AI.Abstractions.Guardrails;
using XiHan.Framework.Primitives;

namespace MyApp.Assistants;

public sealed class QuestionLengthGuardrail : IAIGuardrail
{
    // 应用自己消息目录里的键，模板如 "The question is longer than {limit} characters."
    public const string TooLong = "assistants.question.too_long";

    private const int Limit = 4000;

    public string Name => "question-length";

    public ValueTask<Result<GuardrailVerdict>> InspectAsync(GuardrailInspection inspection, CancellationToken cancellationToken)
    {
        // 只管用户的提问：模型的回答直接放行
        if (inspection.Direction != GuardrailDirection.Input)
        {
            return ValueTask.FromResult(Result.Success(GuardrailVerdict.Allow()));
        }

        var tooLong = inspection.Messages.Any(static message => message.Role == ChatRole.User && message.Text.Length > Limit);
        var verdict = tooLong ? GuardrailVerdict.Block(TooLong, MessageArguments.Of(("limit", Limit))) : GuardrailVerdict.Allow();
        return ValueTask.FromResult(Result.Success(verdict));
    }
}
```

护栏以 `AddAIGuardrail<T>()` 登记（下一页的 `AssistantsFeature` 里有示例），按登记顺序执行：

- 输入方向（`GuardrailDirection.Input`）在调用模型之前，收到的是包括渲染后系统提示在内的全部消息。
- 输出方向（`GuardrailDirection.Output`）只在 `CompleteAsync` 拿到响应之后，收到的是模型这次返回的消息。
- 流式调用只有输入方向：已经推给调用方的内容收不回来，要审查回答就用 `CompleteAsync`。
- 只关心一个方向的护栏对另一个方向直接放行。消息键的写法见[全球化和本地化](/common/localization)。

内置的 `KeywordBlocklistGuardrail`（名字 `keyword-blocklist`）在 `XiHan:AI:Guardrails:Enabled` 为 `true` 时登记，只检查输入方向的 `User` 消息：`BlockedKeywords` 里的关键词按不区分大小写的子串匹配，命中为 `ai.guardrail.keyword`；另有缺省开启的内置中英文提示注入模式（如「ignore previous instructions」「忽略以上指令」）与可追加的注入正则 `InjectionPatterns`，命中为 `ai.guardrail.injection`。正则不区分大小写、单次匹配限时 250 毫秒。键见 [AI.Abstractions](/packages/ai-abstractions#配置)。

### 配置

AI 配置不热更新：`XiHan:AI` 下的全部键在装配时读一次，改了要重启应用；提示词目录、工具目录、护栏、知识库选项与提示增强器都在创建时取定。这些配置在启动时校验（工具名、知识库提示词）并被多个单例取用，热更新只会部分生效（例如换了嵌入模型而向量集合的维度没变），AI 配置的改动通常本就伴随部署。

最常用的几个键：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:AI:DefaultProvider` | string | 只有一个 Provider 时取它 | 框架自带目录的默认聊天 Provider |
| `XiHan:AI:DefaultEmbeddingProvider` | string | 同 `DefaultProvider` | 默认嵌入 Provider |
| `XiHan:AI:Providers:<name>:Kind` | string | 必填 | Provider 种类，转成小写后匹配工厂 |
| `XiHan:AI:Providers:<name>:Endpoint` | string | 空，即 Provider 的官方端点 | 模型端点，绝对的 http(s) 地址 |
| `XiHan:AI:Providers:<name>:ApiKey` | string | 空 | 访问密钥；选项的 `ToString()` 里打码 |
| `XiHan:AI:Providers:<name>:ChatModel`、`EmbeddingModel` | string | — | 解析聊天客户端、嵌入生成器时必填 |
| `XiHan:AI:Providers:<name>:TimeoutSeconds` | number | 100 | Provider 调用的时限，范围与归因见上文 |
| `XiHan:AI:Guardrails:Enabled` | bool | `false` | 登记内置的关键词与注入护栏 |

完整配置（嵌入维度、提示词、护栏、工具与知识库的键，取值不合法时的启动失败）见 [AI.Abstractions](/packages/ai-abstractions#配置)。

### 错误码

| 错误码 | 何时 |
| --- | --- |
| `AI_NOTFOUND_001` | Provider 名未配置、种类没有工厂、没有默认 Provider |
| `AI_NOTFOUND_002` | 请求的提示词模板不存在 |
| `AI_NOTFOUND_003` | `Tools` 里的工具名不在目录里 |
| `AI_VALIDATION_001` | 提示词缺参数、`ExtraTools` 与已选的工具重名、Provider 配置不足以创建客户端（如缺 `ChatModel`） |
| `AI_DENIED_001` | 护栏拦截，细节带 `guardrail` 与 `reason` |
| `AI_TIMEOUT_001` | Provider 调用超时 |
| `AI_UNAVAILABLE_001` | 模型端点不可达或返回错误 |
| `AI_UNEXPECTED_001` | 护栏抛出异常或返回失败 |

全部错误码与消息键见 [AI.Abstractions](/packages/ai-abstractions#错误码)。

## 进阶与大型项目

### 多个模型分工

把 Provider 当作「用途」而不是「厂商」来命名：例如 `fast` 指向小模型做分类与改写，`smart` 指向大模型做最终回答，`embed` 只配 `EmbeddingModel`。业务代码在 `AIChatRequest.Provider` 里写用途名，换厂商只改配置。`DefaultEmbeddingProvider` 单独指向嵌入专用的 Provider，聊天与嵌入的默认就互不影响。

### 费用与限流

- 每次请求都设 `ChatOptions.MaxOutputTokens`，它决定了单次调用输出部分的费用上限。
- 回答的用量在 `ChatResponse.Usage`（Microsoft.Extensions.AI 的 `UsageDetails`），按租户、按操作记成业务指标就能做成本看板，写法见[日志与可观测性](/common/observability#业务打点)。
- 聊天入口放在操作里，就能用内核的按操作限流、熔断与并发上限（[弹性与限流](/common/resilience#按操作的限制)），以及按调用方或租户分区、多实例共享额度的[分区限流](/caching/rate-limiting)。模型端点自己的限流返回错误时，调用方得到 `AI_UNAVAILABLE_001`。
- `TimeoutSeconds` 按模型实际的响应时间设：本地推理与长回答要调大，面向用户的同步接口宁可短一些、配合流式输出。

### 提示词注入与最小权限

内置的关键词与注入模式只是第一道筛子，绕过它们的写法很多，安全不能建立在「模型不会听坏话」上：

- 工具以发起聊天的用户身份执行、经 Authorize 阶段判定（[工具与知识库](/ai/tools#工具以调用方身份执行)）：模型能做的事不超过这个用户本人能做的事。危险或不可撤销的操作不标 `Expose.Ai`，或单独要求更高的权限码。
- 检索到的文档、网页、邮件也是不可信输入，它们进入提示词后同样可能夹带指令；只给模型完成任务必需的工具。
- 需要审查回答时用 `CompleteAsync` 加输出方向的护栏；`SkipGuardrails` 只用于框架之外已经审查过、或完全来自系统自身的文本。
- 用户文本放进 `User` 消息，不拼进系统提示模板。

### 密钥与出站

- `ApiKey` 从环境变量或密钥服务注入配置，不进代码库；`AIProviderOptions.ToString()` 打码，日志里不会出现完整密钥。
- Provider 端点来自运维配置，不过[出站地址策略](/security/outbound)；应用让用户自己填端点时，给 `AI.OpenAI` 的命名 `HttpClient` 接上策略，写法见 [AI.OpenAI](/packages/ai-openai#经代理或出站策略访问端点)。

## 扩展与二次开发

### 接别的模型服务

模型服务不兼容 OpenAI 接口时，实现 `IChatClientFactory`（与 `IEmbeddingGeneratorFactory`）：`Kind` 返回新的种类名，`Create(AIProviderOptions)` 读选项创建客户端，配置不足返回 `AI_VALIDATION_001` 的失败。以 `AddAIChatClientFactory<T>()` 登记后，配置里写 `"Kind": "<新种类>"` 的 Provider 就由它创建。

同样的办法可以给已有的 Provider 叠加 Microsoft.Extensions.AI 中间件，下例新建种类 `openai-traced`，在 OpenAI 客户端外面套一层 OpenTelemetry：

```csharp
using Microsoft.Extensions.AI;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.AI.OpenAI;
using XiHan.Framework.Primitives;

namespace MyApp.Assistants.Telemetry;

// 新的 Kind：配置里写 "Kind": "openai-traced" 的 Provider 由它创建
public sealed class TracedOpenAIChatClientFactory(IHttpClientFactory? httpClients = null, ILoggerFactory? loggers = null) : IChatClientFactory
{
    private readonly OpenAIChatClientFactory _inner = new(httpClients, loggers);

    public string Kind => "openai-traced";

    public Result<IChatClient> Create(AIProviderOptions options)
        // 先由 OpenAI 工厂建好带函数调用循环的客户端，再在外面套 Microsoft.Extensions.AI 的 OpenTelemetry 中间件
        => _inner.Create(options).Map(static client => client.AsBuilder().UseOpenTelemetry(sourceName: "MyApp.AI").Build());
}
```

```csharp
builder.Services.AddAIChatClientFactory<TracedOpenAIChatClientFactory>();
```

### 替换 Provider 目录与护栏

- Provider 存在数据库、由管理界面维护时，实现 `IAIProviderCatalog` 并替换框架的登记；默认名由你的目录给出，配置里不必再写一份。自写目录用 `AI.Conformance` 的 `AIProviderConformance` 验证（[一致性套件与门禁](/testing/conformance)）。
- 护栏是普通的 `IAIGuardrail`：敏感词服务、内容审核接口、按租户的策略都写成护栏，按登记顺序执行；返回 `Result` 失败而不是抛出，错误会带出你给的文案。

## 常见问题

### 调用返回 `AI_NOTFOUND_001`

看消息键：`ai.provider.default_missing` 是配了多个 Provider 却没写 `XiHan:AI:DefaultProvider`，请求也没写 `Provider`；`ai.provider.not_found` 是名字拼错；`ai.provider.kind_unknown` 是 `Kind` 没有对应的工厂，通常是忘了装配 `OpenAIFeature`。

### 回答被截断了

先看是不是 `MaxOutputTokens` 太小：成功返回的回答由模型决定长度。框架自己的超时与取消不会交出截断的结果，而是返回 `AI_TIMEOUT_001` 或取消。

### 流式输出为什么不经过输出护栏

流式的内容一边生成一边推给调用方，推出去的收不回来，所以 `StreamAsync` 只做输入方向的检查。需要审查回答的场景用 `CompleteAsync`。

### 改了模型或密钥，调用 `Invalidate` 后没生效

`Invalidate` 只丢掉缓存的客户端，重建时用的仍是启动时读到的选项。AI 配置不热更新，改配置要重启应用；替换成自己的目录时，可以在目录里从数据库读最新的值再配合 `Invalidate`。

### 本地模型服务不需要密钥

`ApiKey` 留空即可，`AI.OpenAI` 会用占位凭据发请求，不校验密钥的本地端点照常应答。

## 延伸阅读

- [工具与知识库](/ai/tools)：把操作交给模型调用，按文档回答问题
- [AI.Abstractions](/packages/ai-abstractions)：目录、聊天入口、提示词、护栏、配置全集与错误码
- [AI.OpenAI](/packages/ai-openai)：OpenAI 兼容 Provider
- [AI.VectorData](/packages/ai-vectordata)：知识库存储适配
- [弹性与限流](/common/resilience)、[分区限流](/caching/rate-limiting)、[出站地址策略](/security/outbound)
- Microsoft.Extensions.AI 官方文档：[Microsoft.Extensions.AI 库](https://learn.microsoft.com/zh-cn/dotnet/ai/microsoft-extensions-ai)
