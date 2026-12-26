来源：https://framework.docs.xihanfun.com/packages/ai-abstractions

# XiHan.Framework.AI.Abstractions

AI 的抽象包：以 Microsoft.Extensions.AI 为线格式的 Provider 目录、带提示词 / 护栏 / 工具的聊天入口、把操作契约桥接成模型工具的目录，以及知识库流水线与存储契约；自带进程内工具目录的默认实现 `ai.tools@1`。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.AI.Abstractions` |
| 环层 | Ring 2（抽象） |
| 能力 | 提供 `ai.tools@1`（`AIToolsFeature`，`role: default`）；定义 `ai.chat@1`、`ai.embedding@1`、`ai.knowledge@1`、`ai.mcp@1`；`AIToolsFeature` 依赖 `kernel.hosting@1` |
| 特性入口 | `AIToolsFeature`（清单 `xihan.ai.tools`，`kind: capability`，`IHostedFeature`） |
| 配置节 | `XiHan:AI` |
| 依赖 | `XiHan.Framework.Kernel`、`XiHan.Framework.Localization.Abstractions`；`Microsoft.Extensions.AI.Abstractions`、`Microsoft.Extensions.Configuration.Abstractions`、`Microsoft.Extensions.DependencyInjection.Abstractions`、`Microsoft.Extensions.Logging.Abstractions` |
| AOT | 兼容 |
| 稳定性 | Preview |

## 概念

公开签名直接使用 `IChatClient`、`IEmbeddingGenerator<string, Embedding<float>>`、`ChatMessage`、`AITool` 等 Microsoft.Extensions.AI 类型，不复制一套模型接口（ADR-0017）。本包把与具体模型、具体向量库无关的部分都收在这里，Provider 包只负责「把配置变成客户端」与「把记录写进向量库」：

> 图：应用只面对 AI.Abstractions 的契约；模型、向量库与外部 MCP 服务由 Provider 包按能力接入，向量库连接器由应用自己登记

本包提供：

- Provider 目录 `IAIProviderCatalog`：按名字解析客户端并缓存，给出默认聊天与嵌入 Provider 名（`DefaultProvider`、`DefaultEmbeddingProvider`）；Provider 包实现 `IChatClientFactory` / `IEmbeddingGeneratorFactory`。
- 聊天入口 `IAIChat`：提示词渲染 → 工具绑定 → 输入护栏 → 解析 Provider（没写名字时问目录的默认名）→ 调用 → 输出护栏。
- 提示词目录 `IAIPromptCatalog` 与模板 `AIPromptTemplate`。
- 护栏 `IAIGuardrail` 与内置的 `KeywordBlocklistGuardrail`。
- 工具目录 `IAIToolCatalog`：`AddAITool` 的工具加上 `Expose.Ai` 的操作，后者在新作用域经完整管道执行。
- 知识库流水线：`IKnowledgeIngestor`、`IKnowledgeRetriever`、`IRagPromptAugmenter`、`IChunkingStrategy`，以及 Provider 契约 `IKnowledgeStore`。

`AddAI(configuration)` 幂等地登记以上全部服务、选项与消息目录 `ai`；`AIToolsFeature`、`OpenAIFeature`、`VectorDataKnowledgeFeature` 都调用它，同时装几个也只登记一份。

### 与 Provider 包的取舍

| 要做的事 | 用什么 |
| --- | --- |
| 业务代码调用模型、做问答与检索 | 只依赖本包的接口：`IAIChat`、`IKnowledgeIngestor`、`IKnowledgeRetriever` |
| 接 OpenAI 或 OpenAI 兼容端点（Ollama、vLLM 等） | [AI.OpenAI](./ai-openai) |
| 知识库存储 | [AI.VectorData](./ai-vectordata) 加应用选的向量库连接器 |
| 让模型用别人的 MCP 服务里的工具 | [AI.Mcp](./ai-mcp) |
| 接不兼容 OpenAI 接口的模型服务 | 自己实现 `IChatClientFactory` / `IEmbeddingGeneratorFactory`，或把 Microsoft.Extensions.AI 生态里已有的 `IChatClient` 实现包一层工厂 |
| 只要工具目录，不调用模型（例如把工具声明交给别处） | 本包的 `AIToolsFeature` 即可 |

## 快速开始

```bash
dotnet add package XiHan.Framework.AI.Abstractions
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。`Profiles.Full` 已装配 `AIToolsFeature`；其他组合里 `UseFeature<AIToolsFeature>()`。通常不单独引用本包：装上 [AI.OpenAI](./ai-openai) 就会传递引用它。完整的问答示例见[模型与对话](/ai/chat#快速开始)。

## 配置

`XiHan:AI` 下的键（装配时读一次，不热更新，改了要重启应用）：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `DefaultProvider` | string | 只有一个 Provider 时取它 | 框架自带目录的默认聊天 Provider；应用替换了目录时不起作用 |
| `DefaultEmbeddingProvider` | string | 同 `DefaultProvider` | 框架自带目录的默认嵌入 Provider |
| `Providers:<name>:Kind` | string | 必填 | 种类，转小写后与工厂的 `Kind` 匹配 |
| `Providers:<name>:Endpoint` | 绝对的 http(s) 地址 | 空 | 模型端点；不写或写空串表示 Provider 的官方端点 |
| `Providers:<name>:ApiKey` | string | 空 | API 密钥；空时由 Provider 决定；选项的 `ToString()` 打码 |
| `Providers:<name>:ChatModel` | string | — | 聊天模型，解析聊天客户端时必填 |
| `Providers:<name>:EmbeddingModel` | string | — | 嵌入模型，解析嵌入生成器时必填 |
| `Providers:<name>:EmbeddingDimensions` | int，至少 1 | 模型缺省维度 | 请求的嵌入维度 |
| `Providers:<name>:EmbeddingBatchSize` | int，至少 1 | 10 | 知识库流水线一次最多交给嵌入模型的文本条数，超过的分批依次调用；厂商的单次上限更高时可以调大 |
| `Providers:<name>:TimeoutSeconds` | 数值，大于 0 | 100 | Provider 调用的时限；`IAIChat` 与知识库流水线按它落成超时令牌，范围与归因见[超时与取消](/ai/chat#超时与取消) |
| `Providers:<name>:Properties:<key>` | string | — | 原样透传给工厂 |
| `Tools:<操作 ID>` | string | 按约定推导 | 覆盖操作工具名 |
| `Prompts:<name>:Template` | string | — | 提示词模板；也可以把模板直接写成 `Prompts:<name>` 的值 |
| `Prompts:<name>:Description` | string | — | 提示词说明 |
| `Guardrails:Enabled` | bool | `false` | 是否登记内置护栏 `KeywordBlocklistGuardrail` |
| `Guardrails:BlockedKeywords` | 数组 | 空 | 禁用关键词，不区分大小写的子串匹配 |
| `Guardrails:InjectionPatterns` | 数组 | 空 | 追加的提示注入正则，不区分大小写，单次匹配超时 250 毫秒 |
| `Guardrails:UseBuiltInInjectionHeuristics` | bool | `true` | 是否启用内置的中英文提示注入模式（如「ignore previous instructions」「忽略以上指令」） |
| `Knowledge:Collection` | string | `knowledge` | 默认集合；带租户的调用用 `<Collection>.<租户 ID>`，各租户互不可见，请求显式指明的集合原样使用（ADR-0210） |
| `Knowledge:Dimensions` | int，至少 1 | 1536 | 嵌入维度 |
| `Knowledge:ChunkSize` | int，至少 1 | 1000 | 切块大小，按 Unicode 码位计（代理对算一个） |
| `Knowledge:ChunkOverlap` | int，不小于 0 | 100 | 相邻块的重叠，按 Unicode 码位计 |
| `Knowledge:Top` | int，1 到 1000 | 5 | 默认检索条数 |
| `Knowledge:EmbeddingProvider` | string | 目录的默认嵌入 Provider | 知识库用的嵌入 Provider；请求写了 Provider 时以请求为准 |
| `Knowledge:PromptName` | string | 内置模板 | 提示增强用的模板名；启动时校验存在且只用 `{context}`、`{question}`，找不到或渲染不了即启动失败 |

`VectorData:HealthProbeIntervalSeconds` 是 [AI.VectorData](./ai-vectordata#配置) 自己的键。Provider 名、提示词名与 `Knowledge:Collection` 的文法是 `^[a-z0-9][a-z0-9._-]{0,63}$`。

```json
{
  "XiHan": {
    "AI": {
      "DefaultProvider": "cloud",
      "Providers": {
        "cloud": { "Kind": "openai", "ApiKey": "dev-openai-key", "ChatModel": "gpt-4o-mini", "EmbeddingModel": "text-embedding-3-small", "EmbeddingDimensions": 1536 }
      },
      "Tools": { "orders.list": "list_orders" }
    }
  }
}
```

值不合法时 `AIOptions.FromConfiguration` 抛出 `ArgumentException`，消息带出完整的配置键与原值，应用启动失败：Provider 缺 `Kind`（`'<路径>:Kind' is required.`）、`Endpoint` 不是绝对的 http(s) 地址（例如漏了 `http://`；写错的端点不会退回官方端点、把 `ApiKey` 发出去）、数值项不是要求的整数或正数、布尔项不是 `true` / `false`、提示词缺 `Template`、名字不合文法。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `AICapabilities` | `Chat`、`Embedding`、`Tools`、`Knowledge`、`Mcp` 与版本 1 |
| `AIOptions`、`Providers.AIProviderOptions` | 选项；`ResolveDefaultProvider()`、`ResolveDefaultEmbeddingProvider()` 按配置推出框架自带目录的默认名；`AIProviderOptions.DefaultTimeout` 为 100 秒 |
| `AIServiceCollectionExtensions` | `AddAI(IConfiguration)`、`AddAI(AIOptions)`、`AddAIChatClientFactory<T>`、`AddAIEmbeddingGeneratorFactory<T>`、`AddAIGuardrail<T>`、`AddAIPrompt`、`AddAITool` |
| `AIToolsFeature` | `ai.tools@1` 的特性入口；启动时构建工具目录、解析提示增强器 |
| `Providers.IAIProviderCatalog` | `Providers`、`DefaultProvider`、`DefaultEmbeddingProvider`、`Find`、`ResolveChatClient`、`ResolveEmbeddingGenerator`、`Invalidate`、`InvalidateAll`；框架的实现不公开，经接口从容器取用 |
| `Providers.IChatClientFactory`、`IEmbeddingGeneratorFactory` | Provider 包实现：`Kind` 与 `Create(AIProviderOptions)` |
| `Chat.IAIChat`、`Chat.AIChatRequest` | 聊天入口；`CompleteAsync`、`StreamAsync`；`Tools` 点名目录里的工具，`ExtraTools` 附带目录之外的 |
| `Prompts.IAIPromptCatalog`、`Prompts.AIPromptTemplate` | 提示词目录与模板；`Render`、`Placeholders` |
| `Guardrails.IAIGuardrail`、`GuardrailInspection`、`GuardrailDirection`、`GuardrailVerdict`、`KeywordBlocklistGuardrail`、`AIGuardrailOptions` | 护栏：输入方向在调用模型前，输出方向在非流式调用拿到响应后 |
| `Tools.IAIToolCatalog`、`Tools.OperationAIFunction`、`Tools.AIToolNameConvention` | 工具目录、操作工具（`OperationId`）、命名约定（`Derive`、`DescriptionKeyOf`，`MaxLength` 为 64） |
| `Knowledge.IKnowledgeIngestor`、`IKnowledgeRetriever`、`IRagPromptAugmenter`、`IChunkingStrategy`、`FixedWindowChunkingStrategy` | 流水线；`KnowledgeIngestorExtensions` 提供单篇的 `IngestAsync` 与 `RemoveAsync(collection, documentId)` |
| `Knowledge.KnowledgeMetadataKeys` | 框架认识的块元数据键：`Title`（`title`）、`Source`（`source`），提示增强依次用它们写片段的来源，都没有时用文档 ID |
| `Knowledge.IKnowledgeStore` | Provider 契约：`UpsertAsync`、`DeleteAsync`、`TrimAsync`（按 `KnowledgeTrim` 列表删每篇文档里块序号不小于给定值的记录）、`SearchAsync`（收 `KnowledgeSearch`：向量、条数、过滤与最低得分，按 `Score` 降序） |
| `Knowledge.KnowledgeIngestRequest`、`KnowledgeQuery`、`KnowledgeRecord`、`RetrievedChunk`、`RetrievalFilter`、`ChunkingOptions`、`KnowledgeOptions`、`KnowledgeSearch`、`KnowledgeTrim` | 知识库的数据类型；`KnowledgeRecord.IdOf(documentId, chunkIndex)` 生成 `<documentId>#<chunkIndex>`；文档 ID 不能有孤立的代理项（向量键按记录 ID 的 UTF-8 散列，只差在它上面的两篇文档会互相覆盖分块），`RetrievalFilter.DocumentIds` 里有这样的 ID 时构造抛 `ArgumentException`（ADR-0321） |
| `AIIdentifiers` | 名字文法 `^[a-z0-9][a-z0-9._-]{0,63}$`，工具名 `^[A-Za-z0-9_-]{1,64}$` |
| `AIErrors`、`AIMessages` | 错误码与消息键 |

## 使用示例

登记一个提示词模板，同名时覆盖配置里的。写在应用特性的 `Configure` 里，特性与清单的写法见[第一个应用](/getting-started/first-app)：

```csharp
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.AI.Abstractions.Prompts;

public void Configure(FeatureContext context)
{
    // 与配置里同名的模板以这里为准；{{ 与 }} 输出字面的花括号
    context.Services.AddAIPrompt(new AIPromptTemplate(
        "order-summary",
        "Summarize order {orderId} for {audience}. Reply as JSON like {{\"summary\": \"<text>\"}}.",
        "Order summary for a given audience"));
}
```

直接从目录取嵌入生成器，用 Microsoft.Extensions.AI 的原生 API：

```csharp
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.Primitives;

namespace MyApp.Assistants;

public sealed class EmbeddingService(IAIProviderCatalog catalog)
{
    public async ValueTask<Result<float[]>> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        var resolved = catalog.ResolveEmbeddingGenerator();
        if (!resolved.TryGetValue(out var generator))
        {
            return resolved.Error!;
        }

        // 直接使用目录里的生成器：不经框架的超时与错误映射，传输异常照常抛出
        var embeddings = await generator.GenerateAsync([text], cancellationToken: cancellationToken);
        return embeddings[0].Vector.ToArray();
    }
}
```

聊天、护栏、工具与知识库的完整示例见[模型与对话](/ai/chat)与[工具与知识库](/ai/tools)。

## 行为与限制

- 目录按名字缓存实例，同名并发解析只建一个；`Invalidate(names)` / `InvalidateAll()` 释放缓存（实现了 `IDisposable` 的实例被释放），下次解析重建。选项在装配时读一次，`Invalidate` 不重读配置。目录本身释放时释放全部缓存。
- 工厂按 `Kind` 匹配，同一种类登记多个工厂时以后登记的为准；没有工厂的种类是 `AI_NOTFOUND_001`（`ai.provider.kind_unknown`）。
- 默认名由目录给出（ADR-0110）：`IAIChat` 不写 Provider 时取 `DefaultProvider`，摄入与检索依次取请求的 `Provider`、`Knowledge:EmbeddingProvider`、`DefaultEmbeddingProvider`，都不读 `XiHan:AI` 的默认键。框架的目录从配置推出默认名；应用替换的目录（如 Provider 存在库里）给出自己的。两个属性是同步的、不做 I/O，要查库的目录持内存快照。没有默认又没写名字时 `AI_NOTFOUND_001`（`ai.provider.default_missing` / `ai.provider.embedding_default_missing`）。
- `IAIChat` 是作用域服务；没有当前调用时工具绑定到本作用域新建的调用上下文。
- 护栏按登记顺序执行，只作用于 `IAIChat`；直接从目录取客户端的调用不经护栏。
- 工具目录在 `AIToolsFeature` 或 `OpenAIFeature` 启动时构建；稳定性为 `Internal` 的操作不进目录。操作推导或覆盖出的工具名按工具名文法校验，显式 `AddAITool` 的工具名不校验文法；任何两个工具重名都启动失败。
- 聊天请求的 `ExtraTools` 接在 `Tools` 选出的工具后面；与已选的或彼此重名时整个请求返回 `AI_VALIDATION_001`（`ai.tool.duplicate`），不悄悄丢掉一个。
- 操作工具在新作用域、新调用上下文里经完整管道执行，trace-id、截止时间、Baggage 与安全上下文（主体与租户）复制自调用方，以调用方身份按契约授权；凭据不复制、不重新认证；失败以 `{"error","message"}` JSON 交给模型。
- 同一文档再摄入先写新块、写入成功后再删多余的块：嵌入、维度校验或写入失败时原有内容照常可检索；存储没有事务，写入中途失败可能留下新旧混合的块，重试摄入即恢复一致；嵌入维度必须等于 `Knowledge:Dimensions`。
- 批量删除时任何一个文档 ID 有孤立的代理项，整批返回 `AI_VALIDATION_001`，不访问存储。
- 没有 `IKnowledgeStore` 时流水线返回 `AI_UNAVAILABLE_002`，聊天与工具不受影响。
- `IAIChat` 与知识库流水线把 Provider 的 `TimeoutSeconds` 按容器的 `TimeProvider` 落成超时令牌、与调用方令牌链接后交给 Provider：完整应答覆盖 Provider 的整次调用（含函数调用循环），嵌入是每次批调用，流式是等每个更新的时长（ADR-0097：不设整条流的总时限）。超时令牌已触发即 `AI_TIMEOUT_001`（流里抛出 `TimeoutException`），只有调用方取消时抛出 `OperationCanceledException`；归因的细则见[超时与取消](/ai/chat#超时与取消)。

## 错误码

常量在 `AIErrors`。消息目录是 `ai`，键为 `ai.*`，内置 10 种区域的译文。

| 错误码 | 常量 | 何时出现 |
| --- | --- | --- |
| `AI_VALIDATION_001` | `RequestInvalid` | 请求不合法：Provider 缺 `ChatModel` / `EmbeddingModel`（`ai.provider.invalid`）、提示词缺参数（`ai.prompt.argument_missing`）、摄入的文档 ID 为空或有孤立的代理项（逐篇）、删除的文档 ID 有孤立的代理项（整批，不访问存储，ADR-0321）、检索的问题为空、按租户派生的默认集合名超过 64 个字符、工具参数序列化不了（`ai.tool.argument_invalid`，以 JSON 错误交给模型）；工具名不合法或重名（`ai.tool.duplicate`）、知识库提示词用了 `{context}`、`{question}` 以外的占位符（启动失败） |
| `AI_VALIDATION_002` | `DimensionsMismatch` | 嵌入维度与 `Knowledge:Dimensions` 不一致（`ai.knowledge.dimensions`） |
| `AI_NOTFOUND_001` | `ProviderNotFound` | Provider 未配置（`ai.provider.not_found`），或它的种类没有登记工厂（`ai.provider.kind_unknown`）；没写 Provider 名而目录没有默认 |
| `AI_NOTFOUND_002` | `PromptNotFound` | 提示词模板不存在（`ai.prompt.not_found`） |
| `AI_NOTFOUND_003` | `ToolNotFound` | 请求里的工具名不在目录里（`ai.tool.not_found`） |
| `AI_DENIED_001` | `GuardrailBlocked` | 被护栏拦截（`ai.guardrail.blocked`），细节带 `guardrail` 与 `reason` |
| `AI_TIMEOUT_001` | `ModelTimeout` | 模型调用超时（`ai.model.timeout`）：Provider 的超时令牌已触发（`TimeoutSeconds` 到了，调用方同时取消也一样），或 Provider 报告了自己的超时 |
| `AI_TIMEOUT_002` | `McpToolTimeout` | 外部 MCP 工具在时限内没有应答（`ai.mcp.call_timeout`）；只交给模型，不作为调用的错误返回 |
| `AI_UNAVAILABLE_001` | `ModelUnavailable` | 模型端点不可达或返回错误（`ai.model.unavailable`），`reason` 只写异常类型的全名 |
| `AI_UNAVAILABLE_002` | `KnowledgeUnavailable` | 没有知识库 Provider，或向量存储不可达（`ai.knowledge.unavailable`） |
| `AI_UNAVAILABLE_003` | `McpToolFailed` | 外部 MCP 工具没有调成（`ai.mcp.call_failed`，对方给了原因时是它的原因）；只交给模型，不作为调用的错误返回 |
| `AI_UNEXPECTED_001` | `Unexpected` | 护栏抛出异常或返回失败（`ai.guardrail.failed`） |

## 进阶与大型项目

- **按用途命名 Provider**：`fast`、`smart`、`embed` 这样的名字让业务代码与厂商解耦，换模型只改配置；聊天与嵌入的默认分开设。
- **配置在启动时校验**：工具名、知识库提示词、选项文法都在启动时失败，部署流水线里跑一次启动冒烟就能发现配置错误；模型端点可达性要到第一次调用才知道，上线前用一次真实调用验证。
- **密钥与日志**：`AIProviderOptions` 的 `ToString()` 打码 `ApiKey`；模型与向量库的异常只把异常类型写进返回给调用方的错误，完整异常进日志，日志的访问权限要按含敏感信息来管。
- **成本与限流**：费用由令牌数决定，用 `ChatOptions.MaxOutputTokens` 限每次输出、用操作级的限流与[分区限流](/caching/rate-limiting)限调用频率；用量在 `ChatResponse.Usage`，记成业务指标做看板（[日志与可观测性](/common/observability#业务打点)）。

## 扩展与二次开发

| 扩展点 | 怎么做 | 验证 |
| --- | --- | --- |
| 新的模型服务 | 实现 `IChatClientFactory` / `IEmbeddingGeneratorFactory`，`Kind` 返回新种类，`AddAIChatClientFactory<T>()` / `AddAIEmbeddingGeneratorFactory<T>()` 登记；配置不足时返回 `AI_VALIDATION_001` 的失败而不是抛出 | `AI.Conformance` 的 `AIProviderConformance` |
| 给客户端叠中间件 | 新种类的工厂包住已有工厂，在返回的 `IChatClient` 上 `AsBuilder()` 叠 Microsoft.Extensions.AI 中间件，写法见[模型与对话](/ai/chat#接别的模型服务) | 同上 |
| Provider 存在数据库 | 实现 `IAIProviderCatalog` 替换框架的登记；`DefaultProvider` 与 `DefaultEmbeddingProvider` 由你的目录给出 | `AIProviderConformance`：实现 `StartAsync`（被测 Provider 是默认）与 `StartWithoutDefaultAsync`（没有默认），能把聊天与嵌入的默认分开时再覆写 `StartWithSeparateDefaultsAsync` |
| 新的向量存储 | 实现 `IKnowledgeStore`，特性清单提供 `ai.knowledge@1` | `KnowledgeStoreConformance` |
| 切块策略 | 实现 `IChunkingStrategy`，`AddSingleton` 登记即替换内置实现 | 单元测试 |
| 护栏 | 实现 `IAIGuardrail`，`AddAIGuardrail<T>()` 登记，按登记顺序执行 | 单元测试 |

一致性套件的用法见[一致性套件与门禁](/testing/conformance)。测试里不想依赖真实模型时，用 `AI.Conformance` 的 `HashingEmbeddingFeature`（提供 `ai.embedding@1`，种类 `hashing`）与确定性的 `HashingEmbeddingGenerator`。

## 常见问题

### 只装了 `OpenAIFeature`，为什么也会因工具名启动失败

`OpenAIFeature` 启动时同样构建工具目录、解析提示增强器，配置错误不会因为少装一个特性而被跳过。按错误消息里的操作 ID 用 `Tools:<操作 ID>` 改名即可。

### 能在运行时改 Provider 配置吗

框架自带的目录不能：配置在装配时读一次。需要在界面上管理 Provider 时，实现自己的 `IAIProviderCatalog`，改完后对相关名字调用 `Invalidate`。

### 为什么错误里只有异常类型，没有异常消息

模型端点与向量库的异常消息可能带地址、连接串或密钥片段，这些错误会返回给调用方，所以 `reason` 只写异常类型的全名；完整异常在日志里。

## 延伸阅读

- [模型与对话](/ai/chat)、[工具与知识库](/ai/tools)
- [AI.OpenAI](./ai-openai)、[AI.VectorData](./ai-vectordata)、[AI.Mcp](./ai-mcp)、[Protocols.Mcp](./protocols-mcp)、[Conformance](./conformance)
- 规范：RFC-0022《AI：聊天、嵌入、工具与知识》
- 官方文档：[Microsoft.Extensions.AI 库](https://learn.microsoft.com/zh-cn/dotnet/ai/microsoft-extensions-ai)
