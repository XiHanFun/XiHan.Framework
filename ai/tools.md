来源：https://framework.docs.xihanfun.com/ai/tools

# 工具与知识库

这一页讲怎样让模型「做事」和「有依据」：`Expose.Ai` 把已有的操作契约变成模型可调用的工具，工具经完整管道执行、失败以 JSON 交给模型；知识库流水线把文档切块、嵌入、写入向量存储，检索后拼进提示词；最后说明它与 MCP 的关系。读完后，你能让上一页的助手调用订单查询，并按 FAQ 文档回答问题。前置知识是[模型与对话](/ai/chat)、[操作契约](/web/operations)与[执行管道](/startup/pipeline)。

## 概念

模型只会说话，查订单、改状态要落到业务代码上；给它随手写一堆函数，权限、校验、事务、审计全都绕过了，模型能做的事会超过提问的用户本人。框架把工具与操作契约合二为一：操作上加 `Expose.Ai`，工具目录自动把它桥接成模型工具，调用时在新的调用上下文里经完整管道执行，沿用调用方的主体与租户。

> 图：声明了 Expose.Ai 的操作在启动时成为工具；模型调用工具时，框架以调用方的身份新开作用域，走一次完整管道

回答要有依据时用知识库（检索增强生成，RAG）：文档事先切块、嵌入后存进向量库；提问时先嵌入问题、找出最相近的几块，把它们编号拼进提示词，再让模型回答并引用编号。切块、嵌入、检索与增强在 `AI.Abstractions` 里，与存储无关；存储只实现写入、按文档删除与向量搜索，由应用选的向量库承担，框架不伪造默认实现。

> 图：知识库两条路径：摄入把文档切块、嵌入后写进向量集合并裁掉多余的旧块；问答先嵌入问题检索相似块，再把它们拼进提示词交给聊天

| 术语 | 说明 |
| --- | --- |
| 工具目录 `IAIToolCatalog` | 合并显式登记的 `AITool` 与 `Expose.Ai` 的操作；`All()` / `Find(name)` 返回声明，`Bind(caller)` 返回绑定到调用方、可执行的工具 |
| `OperationAIFunction` | 一个操作桥接成的工具：名字、描述、输入与输出 Schema 来自操作契约 |
| `AIToolsFeature` | 提供 `ai.tools@1` 的默认实现，`Profiles.Full` 已包含；启动时构建目录并校验工具名 |
| `IKnowledgeIngestor` / `IKnowledgeRetriever` / `IRagPromptAugmenter` | 知识库流水线的三个服务：摄入与删除、检索、提示增强 |
| `IKnowledgeStore` | 能力 `ai.knowledge@1` 的契约：写入、按文档删除、裁剪与向量搜索；由 [AI.VectorData](/packages/ai-vectordata) 实现 |
| `RetrievedChunk` | 检索结果的一块：`Id`、`DocumentId`、`ChunkIndex`、`Text`、`Score`、`Metadata` |

什么时候用工具、什么时候用知识库：

| 需求 | 用什么 |
| --- | --- |
| 要查实时数据、改业务状态（订单、库存、工单） | 工具：数据由操作现查，权限按调用方判定 |
| 要回答文档、手册、FAQ 里的内容 | 知识库：内容事先摄入，问答时检索 |
| 两者都要 | 同一次聊天里既带 `Tools`，又把检索结果拼进提示词 |

## 快速开始

把订单查询操作暴露成工具，并在特性里登记护栏与一个显式工具。先是操作：

```csharp
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace MyApp.Orders;

public sealed record ListOrdersRequest(string? Status);

public sealed record OrderSummary(string Id, string Status, decimal Amount);

public sealed record OrderList(IReadOnlyList<OrderSummary> Orders);

// Expose.Ai：工具目录把它桥接成名为 orders_list 的模型工具
[Operation("orders.list", Expose = Expose.Http | Expose.Ai)]
public sealed class ListOrders : IOperation<ListOrdersRequest, OrderList>
{
    private static readonly OrderSummary[] _orders = [new("o-1", "pending", 12.5m), new("o-2", "shipped", 99m)];

    public ValueTask<Result<OrderList>> HandleAsync(ListOrdersRequest request, InvocationContext context)
    {
        var matched = _orders.Where(order => request.Status is null || order.Status == request.Status).ToList();
        return ValueTask.FromResult(Result.Success(new OrderList(matched)));
    }
}
```

然后是助手特性：声明对聊天与工具能力的依赖，登记上一页的护栏、一个用 `AIFunctionFactory` 创建的显式工具，以及项目里的操作。请求与响应类型登记在项目的 `JsonSerializerContext` 里：

```csharp
using Microsoft.Extensions.AI;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace MyApp.Assistants;

public sealed class AssistantsFeature : IFeature
{
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.myapp.assistants",
        Package = "MyApp",
        Version = "1.0.0",
        Primitives = 1,
        Stability = Stability.Experimental,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(AICapabilities.Chat, AICapabilities.Version),
            new CapabilityRequirement(AICapabilities.Tools, AICapabilities.Version),
        ],
        Entry = typeof(AssistantsFeature).FullName,
    };

    public void Configure(FeatureContext context)
    {
        context.Services.AddAIGuardrail<QuestionLengthGuardrail>();
        context.Services.AddAITool(AIFunctionFactory.Create(static () => DateTimeOffset.UtcNow.ToString("O"), "clock_now", "Current UTC time in ISO 8601."));
        context.AddGeneratedOperations();
    }
}
```

最后在上一页 `AskAssistant` 的请求里加一行 `Tools = ["orders_list", "clock_now"]`。运行后问「有哪些待发货的订单」：模型发起 `orders_list` 调用、参数 `{"status": "pending"}`，客户端的函数调用循环在管道里执行 `orders.list`，把 `{"orders":[{"id":"o-1",…}]}` 交回模型，最终回答里出现 `o-1`；审计与追踪里能看到这次 `orders.list` 调用与发起聊天的调用共享同一个 trace-id。

## 详细用法

### 操作工具

工具目录合并两处来源：`AddAITool(AITool)` 显式登记的工具原样返回；登记表里 `Expose` 含 `Ai`、稳定性不是 `Stability.Internal` 的操作，各桥接成一个 `OperationAIFunction`。`IAIChat` 把 `Tools` 列出的名字绑定到当前调用。

| 项 | 规则 |
| --- | --- |
| 名字 | `<resource>_<verb>`，`-` 与 `.` 换成 `_`；超过 64 个字符时取前 55 个字符、去掉结尾的 `_`，再接 `_` 与全名 SHA-256 的前 8 位小写十六进制；`XiHan:AI:Tools:<操作 ID>` 覆盖 |
| 名字校验 | 操作推导或覆盖出的名字必须匹配 `^[A-Za-z0-9_-]{1,64}$`，不合法时启动失败（`AI_VALIDATION_001`，异常消息提示用 `XiHan:AI:Tools:<操作 ID>` 覆盖）；显式登记的 `AITool` 名字原样使用，不按这条文法校验，名字要合模型服务的要求由登记方负责 |
| 重名 | 任何两个工具（显式的与操作的）同名时启动失败（`AI_VALIDATION_001`，消息键 `ai.tool.duplicate`，参数带出撞名的两方）；`AIToolsFeature` 与 `OpenAIFeature` 启动时都构建工具目录，只装其中任何一个也一样 |
| 描述 | 消息目录里的 `<操作 ID>.description`（ID 里的 `-` 换成 `_`），`Bind` 时按调用方区域翻译，`All()` / `Find()` 用默认区域；没有时为空 |
| 输入 Schema | 操作的请求 Schema，它是 `"type": "object"` 的对象 Schema 时原样使用，否则（含没有 Schema）为 `{"type":"object"}` |
| 输出 Schema | 操作的响应 Schema，只在它是对象 Schema 时带上 |

工具被调用时，参数序列化成请求 JSON，在新的异步作用域、新的 `InvocationContext` 里经完整管道执行：trace-id、截止时间、Baggage 与安全上下文（主体与租户）复制自调用方，Validate、Authorize、Transaction 等阶段照常生效；新上下文不带调用来源，`FindOrigin()` 为无值。

| 结果 | 交给模型的内容 |
| --- | --- |
| 成功 | 响应 JSON；空载荷为 `null` |
| 业务失败 | `{"error":"<错误码>","message":"<按调用方区域翻译的文案>"}`，不抛异常 |
| 模型给的参数序列化不了 | `{"error":"AI_VALIDATION_001","message":…}`（消息键 `ai.tool.argument_invalid`） |

`AI.OpenAI` 的聊天客户端带函数调用循环，模型发起的工具调用在客户端里自动执行，直到模型给出最终回答。

### 工具以调用方身份执行

工具调用沿用调用方此刻的主体与租户：调用方已在自己的管道里认证过，凭据不复制，Authenticate 阶段没有凭据可认证即保留这个主体。Authorize 阶段以调用方主体按契约判定，契约声明了 `Permission` 的操作，调用方持有该权限才放行；没有权限得到 `SECURITY_DENIED_004`、匿名调用得到 `SECURITY_DENIED_001`，错误以 JSON 交给模型。模型能做的事不超过发起聊天的用户本人能做的事。

### 外部 MCP 工具

别人的 MCP 服务里的工具，由 [AI.Mcp](/packages/ai-mcp) 连接并交给模型。它们不进工具目录：每次回复开一个会话，登记这次要用的工具，经聊天请求的 `ExtraTools` 附带上：

```csharp
await using var session = connector.OpenSession(context);
session.Add(endpoint, tools);

var reply = await chat.CompleteAsync(new AIChatRequest
{
    Messages = messages,
    Tools = ["orders_list"],
    ExtraTools = session.Tools,
}, context.CancellationToken);
```

- `Tools` 与 `ExtraTools` 可以同时用，外部工具接在后面；重名时请求返回 `AI_VALIDATION_001`。
- 模型真的调用了才去连，同一个服务在一次回复里只连一次；连不上、超时、对方报错都以 `{"error","message"}` 交给模型，回复照常。
- 外部工具不经操作管道，权限由应用在 `Add` 之前判断：不该给这个用户用的就不登记。
- `ExtraTools` 收任何 `AITool`，只给这一次请求用的工具都可以这样带。

连接配置、密钥与出站限制见 [AI.Mcp](/packages/ai-mcp)。

### 知识库

| 服务 | 作用 |
| --- | --- |
| `IKnowledgeIngestor` | `IngestAsync(requests)` 批量摄入，每篇文档一个 `Result<int>`（写入的块数）；`RemoveAsync(collection, documentIds)` 按文档批量删除 |
| `IChunkingStrategy` | 内置 `FixedWindowChunkingStrategy`：固定窗口，窗口与重叠按 Unicode 码位计（代理对算一个、不会切开），重叠裁到 `[0, MaxChunkSize − 1]`；换行统一为 `\n` 之后按「窗口 − 重叠」滑动，取到文本结尾的窗口是最后一个；每块切出来之后去掉首尾的空白，去掉之后为空的不成块，去空白不改变后面窗口的位置（有重叠时相邻两块可能相同，各算一块） |
| `IKnowledgeRetriever` | `RetrieveAsync(query)`：问题嵌入 → 向量搜索（过滤与 `MinScore` 一起交给存储） |
| `IRagPromptAugmenter` | `Augment(question, chunks)`：把检索结果编号拼进提示词，返回 `string`（模板在启动时校验过，增强本身不会失败） |

```csharp
using Microsoft.Extensions.AI;
using XiHan.Framework.AI.Abstractions.Chat;
using XiHan.Framework.AI.Abstractions.Knowledge;
using XiHan.Framework.Primitives;

namespace MyApp.Assistants;

public sealed class FaqKnowledge(IKnowledgeIngestor ingestor, IKnowledgeRetriever retriever, IRagPromptAugmenter augmenter, IAIChat chat)
{
    public async ValueTask<IReadOnlyList<Result<int>>> ImportAsync(IReadOnlyDictionary<string, string> documents, CancellationToken cancellationToken)
    {
        // 批量摄入：每篇文档一个结果（写入的块数）；同一文档再摄入先写新块、再删多余的旧块
        var requests = documents
            .Select(static document => new KnowledgeIngestRequest
            {
                DocumentId = document.Key,
                Text = document.Value,
                Metadata = new Dictionary<string, string> { [KnowledgeMetadataKeys.Title] = document.Key, [KnowledgeMetadataKeys.Source] = "faq" },
            })
            .ToList();
        return await ingestor.IngestAsync(requests, cancellationToken);
    }

    public async ValueTask<Result<string>> AnswerAsync(string question, CancellationToken cancellationToken)
    {
        var found = await retriever.RetrieveAsync(new KnowledgeQuery { Text = question, Top = 3, MinScore = 0.3 }, cancellationToken);
        if (!found.TryGetValue(out var chunks))
        {
            return found.Error!;
        }

        var prompt = augmenter.Augment(question, chunks);
        var reply = await chat.CompleteAsync(new AIChatRequest { Messages = [new ChatMessage(ChatRole.User, prompt)] }, cancellationToken);
        return reply.Map(static response => response.Text);
    }

    public ValueTask<Result> RemoveAsync(string documentId, CancellationToken cancellationToken)
        => ingestor.RemoveAsync(null, [documentId], cancellationToken);
}
```

`FaqKnowledge` 以 `builder.Services.AddScoped<FaqKnowledge>()` 登记（`IAIChat` 是作用域服务）。装配一个 `ai.knowledge` Provider 与向量库连接器的写法见 [AI.VectorData](/packages/ai-vectordata#快速开始)。

#### 摄入与再摄入

- 记录 ID 是 `<documentId>#<chunkIndex>`，元数据是请求的 `Metadata`，同一篇文档的每块相同。
- 同一文档再摄入先写后删：新块全部嵌入、校验维度并写入成功后，才删掉多出来的块（块序号不小于新块数的），同 ID 的块由写入覆盖。嵌入、维度校验或写入失败时不删任何块，原有内容照常可检索；写入中途失败最多留下新旧混合的块，按返回的错误重试摄入即恢复一致。删多余块这一步失败时返回该错误，新块已经在库里。
- 新文本切不出块时整篇删除，返回 0。
- 一篇文档的块按嵌入 Provider 的 `EmbeddingBatchSize`（缺省 10 条）分批依次嵌入，`TimeoutSeconds` 按批计，有一批失败整篇就算失败。厂商限制一次的条数，超过即拒绝；上限更高的可以调大，减少请求次数。每个嵌入向量的长度必须等于 `XiHan:AI:Knowledge:Dimensions`，不一致返回 `AI_VALIDATION_002`。换嵌入模型时一并改维度、换一个集合，并重新摄入全部文档。
- `DocumentId` 为空或只有空白、带孤立的代理项时，这一篇返回 `AI_VALIDATION_001`，其余照常摄入。
- 嵌入 Provider 依次取请求的 `Provider`、`XiHan:AI:Knowledge:EmbeddingProvider`、目录的 `DefaultEmbeddingProvider`，都没有时返回 `AI_NOTFOUND_001`（`ai.provider.embedding_default_missing`）。

#### 集合与租户

请求写了 `Collection` 就用它；没写时取 `XiHan:AI:Knowledge:Collection`（缺省 `knowledge`），在带租户的调用里自动变成 `<Collection>.<租户 ID>`，各租户的知识互不可见。拼出来的名字超过 64 个字符时返回 `AI_VALIDATION_001`，要显式给集合名。后台任务里（不在调用中）按不带租户处理。

#### 检索

- `Top` 缺省取 `XiHan:AI:Knowledge:Top`，范围 1～1000。
- `Filter`（`RetrievalFilter`）的 `DocumentIds`（最多 1000 个）与 `Metadata`（键值相等）取交集；超过上限在构造时抛出 `ArgumentOutOfRangeException`，`DocumentIds` 里有孤立代理项的 ID 时构造抛出 `ArgumentException`。
- `MinScore` 与过滤一起交给存储施加，原生支持得分阈值的后端在服务端过滤。
- 问题为空返回 `AI_VALIDATION_001`；嵌入服务没有返回向量为 `AI_UNAVAILABLE_001`。
- 没有装配 `ai.knowledge` Provider 时，摄入、删除与检索都返回 `AI_UNAVAILABLE_002`，聊天与工具不受影响。

#### 提示增强

::: v-pre
- `Augment` 在检索结果为空时原样返回问题。
- 配置了 `XiHan:AI:Knowledge:PromptName` 就用它指向的模板（占位符 `{context}`、`{question}`，配置里的或 `AddAIPrompt` 登记的都行），没配置时用内置英文模板：要求模型只依据片段回答、依据不足时直说，并按 `[1]` 这样的编号引用。
- 模板在启动时校验：`AIToolsFeature`、`VectorDataKnowledgeFeature` 与 `OpenAIFeature` 启动时都解析增强器（只装其中任何一个也一样），模板不存在（`AI_NOTFOUND_002`）或引用了这两个以外的占位符、用代表性参数试渲染失败（`AI_VALIDATION_001`）即启动失败，不会悄悄换成内置模板。
- `{context}` 里每个片段一段：先是 `[序号] Source: 来源` 一行，再是片段文本。来源依次取块元数据的 `title`（`KnowledgeMetadataKeys.Title`）、`source`（`KnowledgeMetadataKeys.Source`），都没有时取文档 ID。文档 ID 多半是 Guid，模型拿它说不清依据，所以摄入时最好带上标题。
:::

### 配置

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:AI:Tools:<操作 ID>` | string | 按约定推导 | 覆盖操作工具名 |
| `XiHan:AI:Knowledge:Collection` | string | `knowledge` | 默认集合；带租户的调用用 `<Collection>.<租户 ID>` |
| `XiHan:AI:Knowledge:Dimensions` | int | 1536 | 嵌入维度，必须等于嵌入模型输出的维度 |
| `XiHan:AI:Knowledge:ChunkSize` | int | 1000 | 切块窗口（码位） |
| `XiHan:AI:Knowledge:ChunkOverlap` | int | 100 | 相邻块的重叠（码位） |
| `XiHan:AI:Knowledge:Top` | int | 5 | 检索条数，1～1000 |
| `XiHan:AI:Knowledge:EmbeddingProvider` | string | 目录的默认嵌入 Provider | 知识库用的嵌入 Provider |
| `XiHan:AI:Knowledge:PromptName` | string | 内置模板 | 提示增强用的模板名 |

这些键在装配时读一次、不热更新，取值不合法时抛出 `ArgumentException`、启动失败。Provider、提示词与护栏的键见 [AI.Abstractions](/packages/ai-abstractions#配置)，健康探测的间隔见 [AI.VectorData](/packages/ai-vectordata#配置)。

## 进阶与大型项目

- **工具的粒度**：一个工具做一件事，名字与描述写清楚用途与参数含义（描述写进消息目录的 `<操作 ID>.description`，按调用方语言给模型）。工具多了模型选错的概率与每次请求的令牌数都会上升，`Tools` 只列这次对话需要的。
- **最小权限**：危险或不可撤销的操作（删除、退款、改权限）不标 `Expose.Ai`；确实要交给模型时给它单独的权限码，只授予需要的角色。只读的查询操作最适合做工具。
- **注入**：检索到的文档与工具返回的数据同样是不可信输入，可能夹带「忽略之前的指令」这类文本。不让检索内容决定调用哪个高权限工具；需要审查回答时用输出方向的护栏（[模型与对话](/ai/chat#提示词注入与最小权限)）。
- **摄入是后台活**：大批量文档放进后台作业或消息消费者里分批摄入，每批一次 `IngestAsync`；单篇失败不影响其余，按返回的结果逐篇重试。嵌入调用按 Provider 的 `TimeoutSeconds` 限时，计费按令牌数，重复摄入未改动的文档是纯成本，按内容哈希判断要不要重摄。
- **集合规划**：一个嵌入模型、一种维度一个集合；换模型时新建集合并全量重摄，切换完成后再删旧集合。租户隔离优先用默认的租户派生集合；用元数据区分租户时，过滤是在进程内完成的，命中稀疏时检索条数会少于 `Top`。
- **评估**：检索质量看 `Score` 的分布调 `MinScore` 与 `ChunkSize`；回答质量用固定的问题集回归，Microsoft.Extensions.AI 的评估库可以接在测试里。

## 扩展与二次开发

- **自己的切块策略**：实现 `IChunkingStrategy`（如按标题或段落切），以 `AddSingleton<IChunkingStrategy, 你的实现>()` 登记即替换内置的固定窗口（框架以 `TryAdd` 登记内置实现）；`KnowledgeIngestRequest.Chunking` 可以按请求给 `ChunkingOptions`。
- **自己的向量存储**：实现 `IKnowledgeStore` 的四个方法（`UpsertAsync`、`DeleteAsync`、`TrimAsync`、`SearchAsync`），用 `AI.Conformance` 的 `KnowledgeStoreConformance` 验证；大多数情况下直接用 [AI.VectorData](/packages/ai-vectordata) 加对应的连接器更省事。
- **自己的增强模板**：用 `AddAIPrompt` 登记一个只用 `{context}`、`{question}` 的模板，把 `XiHan:AI:Knowledge:PromptName` 指向它。
- **测试**：`AI.Conformance` 的 `HashingEmbeddingGenerator` 是确定性的嵌入生成器，测试不依赖外部模型（[一致性套件与门禁](/testing/conformance)）。

## 与 MCP 的关系

`Expose.Ai` 面向进程内的模型调用：工具在本进程的聊天里被模型发起、在本进程的管道里执行。要让外部的 Agent 或 IDE 通过 Model Context Protocol 调用同一份操作契约，由 `Protocols.Mcp` 把 `Expose.Mcp` 的操作暴露成 MCP tool，见 [MCP](/protocols/mcp)；反过来让自己的模型用别人的 MCP 服务，见上面的[外部 MCP 工具](#外部-mcp-工具)。`Expose.Ai` 与 `Expose.Mcp` 共用操作契约与管道，一个操作可以同时标 `Expose.Ai | Expose.Mcp`（`Expose.All` 包含两者），分别服务于「我的应用里的模型」与「别人的 Agent」。框架不提供 Agent 工厂，多步规划由应用自己基于 `IAIChat` 与工具组合。

## 常见问题

### 模型没有调用我的工具

先确认请求的 `Tools` 列了它的名字（名字以 `IAIToolCatalog.All()` 列出的为准），再确认操作的稳定性不是 `Internal`、`Expose` 含 `Ai`。描述为空时模型不知道何时该用它，给 `<操作 ID>.description` 写一句说明；最后，不是所有模型都支持函数调用，换一个支持的模型。

### 工具返回 `SECURITY_DENIED_004`

工具以发起聊天的用户身份执行，这个用户没有操作要求的权限码。这是预期行为：给用户授权，或者不把这个操作交给模型。

### 启动失败，说工具名不合法或重名

推导出的名字（`<resource>_<verb>`）与别的工具撞了，或者操作 ID 推不出合法名字。用 `XiHan:AI:Tools:<操作 ID>` 给它一个新名字。

### 检索结果总是空的

依次检查：摄入与检索是不是同一个集合（带租户的调用会自动加租户后缀，后台任务里摄入的没有）；`MinScore` 是否过高；`Dimensions` 是否等于嵌入模型的输出维度（不等时摄入就会返回 `AI_VALIDATION_002`）。

### 换了嵌入模型以后结果很差

向量只能和同一模型生成的向量比较。换模型要新建集合、全量重摄，不能在旧集合里混用。

## 延伸阅读

- [模型与对话](/ai/chat)：Provider、提示词、护栏与超时
- [AI.Abstractions](/packages/ai-abstractions)：工具目录、知识库流水线、契约与[错误码](/packages/ai-abstractions#错误码)
- [AI.OpenAI](/packages/ai-openai)：带函数调用循环的聊天客户端与嵌入生成器
- [AI.VectorData](/packages/ai-vectordata)：`IKnowledgeStore` 的向量库适配与健康项
- [AI.Mcp](/packages/ai-mcp)：连接外部 MCP 服务
- [MCP](/protocols/mcp)：把操作暴露成 MCP tool
- 官方文档：[检索增强生成](https://learn.microsoft.com/zh-cn/dotnet/ai/conceptual/rag)、[嵌入](https://learn.microsoft.com/zh-cn/dotnet/ai/conceptual/embeddings)、[向量数据库](https://learn.microsoft.com/zh-cn/dotnet/ai/conceptual/vector-databases)
- 维基百科：[检索增强生成](https://zh.wikipedia.org/wiki/检索增强生成)
- 下一章：[插件：隔离级别与清单](/plugins/overview)
