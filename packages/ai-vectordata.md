来源：https://framework.docs.xihanfun.com/packages/ai-vectordata

# XiHan.Framework.AI.VectorData

AI 知识库的存储 Provider：把 `IKnowledgeStore` 映射到应用登记的 Microsoft.Extensions.VectorData 向量存储 `VectorStore`，任何连接器都可以用；提供 `ai.knowledge@1`，并自带向量库的健康项。

| 项 | 内容 |
| --- | --- |
| 包 ID | `XiHan.Framework.AI.VectorData` |
| 环层 | Ring 3（实现） |
| 能力 | 提供 `ai.knowledge@1`（`role: provider`）；依赖 `kernel.hosting@1`、`ai.embedding@1` |
| 特性入口 | `VectorDataKnowledgeFeature`（清单 `xihan.ai.vectordata`，`kind: provider`，`IHostedFeature`） |
| 配置节 | `XiHan:AI`（用到 `Knowledge:Dimensions`、`Knowledge:Collection`，本包自己的 `VectorData:HealthProbeIntervalSeconds`） |
| 健康项 | `ai.vectordata.store`（向量存储是否应答） |
| 依赖 | `XiHan.Framework.AI.Abstractions`；`Microsoft.Extensions.VectorData.Abstractions` |
| AOT | 不兼容（VectorData 的记录映射基于反射与表达式，csproj 设 `IsAotCompatible=false`） |
| 稳定性 | Preview |

## 概念

知识库流水线的切块、嵌入、检索与提示增强都在 [AI.Abstractions](./ai-abstractions) 里，与存储无关；本包只负责写入、按文档删除、裁剪与向量搜索这四个存储操作，翻译成 `VectorStore` 的集合操作。向量库本身由应用选连接器登记，换库只换连接器，一致性套件保证语义相同。

> 图：本包把 IKnowledgeStore 的四个操作翻成 VectorStore 的集合操作；文档过滤下推到向量库，元数据过滤多取几倍后在进程内完成

每个知识库集合对应一个向量集合，集合定义按 `XiHan:AI:Knowledge:Dimensions` 构造：

| 属性 | 类型 | 说明 |
| --- | --- | --- |
| `Key` | `Guid` | 键，由 `RecordId` 确定性推出（`KnowledgeVectorRecord.KeyOf`） |
| `RecordId` | `string` | 记录 ID，`<documentId>#<chunkIndex>`，也就是 `KnowledgeRecord.Id` 与 `RetrievedChunk.Id` |
| `DocumentId` | `string` | 带索引，按文档过滤与删除；摄入与删除之前已核对过不含孤立的代理项（ADR-0321），只差在它上面的两篇文档不会写进同一组向量键 |
| `ChunkIndex` | `int` | 带索引，块序号；再摄入按它删掉多出来的块 |
| `Text` | `string` | 块文本 |
| `Metadata` | `string` | 元数据序列化成的 JSON（源生成，不经反射） |
| `Vector` | `ReadOnlyMemory<float>` | 维度为 `Dimensions`，余弦相似度 |

### 选哪个连接器

| 场景 | 连接器 |
| --- | --- |
| 开发与测试 | 内存连接器 `CommunityToolkit.VectorData.InMemory`，进程重启即丢 |
| 已有 PostgreSQL | pgvector 连接器，向量与业务数据同库 |
| 专用向量库 | Qdrant、Redis、Azure AI Search 等对应的连接器 |

选 `CommunityToolkit.VectorData.*` 这一组连接器，它们与本包依赖的 VectorData 抽象一致；连接器要接受 `Guid` 键。本包不进 `Profiles.Full`，因为它需要应用登记向量存储。

## 快速开始

```bash
dotnet add package XiHan.Framework.AI.VectorData
dotnet add package CommunityToolkit.VectorData.InMemory
```

从源码或本地包源引用见[环境与安装](/getting-started/installation)。还需要一个提供 `ai.embedding@1` 的 Provider（如 [AI.OpenAI](./ai-openai)）。接在[第一个应用](/getting-started/first-app)的 `Program.cs` 上，只多下面几行：

```csharp
using CommunityToolkit.VectorData.InMemory;
using Microsoft.Extensions.VectorData;
using XiHan.Framework.AI.OpenAI;
using XiHan.Framework.AI.VectorData;

// 连接器由应用选择；这里用内存连接器，只适合开发
builder.Services.AddSingleton<VectorStore>(new InMemoryVectorStore());
builder.AddXiHan(xihan => xihan
    .UseStandardProfile()
    .UseFeature<OpenAIFeature>()
    .UseFeature<VectorDataKnowledgeFeature>());
```

```json
{ "XiHan": { "AI": { "Knowledge": { "Collection": "faq", "Dimensions": 1536 } } } }
```

`Dimensions` 必须等于嵌入模型输出的维度（`text-embedding-3-small` 缺省 1536，`nomic-embed-text` 是 768）。摄入与检索走 `AI.Abstractions` 的流水线，不直接调用本包：

```csharp
using XiHan.Framework.AI.Abstractions.Knowledge;
using XiHan.Framework.Primitives;

namespace MyApp.Assistants;

public sealed class HandbookSearch(IKnowledgeIngestor ingestor, IKnowledgeRetriever retriever)
{
    public ValueTask<Result<int>> ImportAsync(string chapterId, string title, string text, CancellationToken cancellationToken)
        => ingestor.IngestAsync(new KnowledgeIngestRequest
        {
            DocumentId = chapterId,
            Text = text,
            Collection = "handbook",
            Metadata = new Dictionary<string, string> { [KnowledgeMetadataKeys.Title] = title, ["lang"] = "en" },
        }, cancellationToken);

    public ValueTask<Result<IReadOnlyList<RetrievedChunk>>> SearchAsync(string question, CancellationToken cancellationToken)
        => retriever.RetrieveAsync(new KnowledgeQuery
        {
            Text = question,
            Collection = "handbook",
            Top = 5,
            // 文档过滤下推到向量库；元数据过滤在取回 top × 4 条后于进程内完成
            Filter = new RetrievalFilter { Metadata = new Dictionary<string, string> { ["lang"] = "en" } },
        }, cancellationToken);
}
```

完整的问答示例见[工具与知识库](/ai/tools#知识库)。

## 配置

知识库配置在装配时读一次、不热更新，改了要重启应用。本包自己的键只有一个：

| 键 | 类型 | 缺省 | 说明 |
| --- | --- | --- | --- |
| `XiHan:AI:VectorData:HealthProbeIntervalSeconds` | 数值 | 15 | 健康项的重探间隔（秒），也是单次探测的超时；不是有限的正数时启动失败 |

本包还读知识库的两个共用键：`XiHan:AI:Knowledge:Dimensions` 是向量集合的维度，必须等于嵌入模型输出的维度；`XiHan:AI:Knowledge:Collection` 是不指定集合时用的集合名，健康探针问的也是它。这两个键的缺省与切块、检索条数等其余键见 [AI.Abstractions](./ai-abstractions#配置)。

## 主要类型

| 类型 | 说明 |
| --- | --- |
| `VectorDataKnowledgeFeature` | 能力包入口；启动时检查容器里有 `VectorStore`；常量 `HealthName`（`ai.vectordata.store`） |
| `VectorDataKnowledgeOptions` | 本包自己的选项（`XiHan:AI:VectorData`）：`HealthProbeInterval` |
| `VectorDataKnowledgeStore` | `IKnowledgeStore` 的实现：`UpsertAsync`、`DeleteAsync`、`TrimAsync`、`SearchAsync` |
| `KnowledgeVectorRecord` | 向量记录；`Definition(dimensions)` 构造集合定义，`KeyOf(recordId)` 由记录 ID 推出向量键 |

## 行为与限制

### 装配

- 特性被选中为 `ai.knowledge` 的 Provider 时才登记 `VectorDataKnowledgeStore` 与健康项；能力图谱选了别的知识库 Provider 时本包什么都不登记。
- 启动时容器里没有 `VectorStore` 就以 `AI_UNAVAILABLE_002` 启动失败，装配错误不会拖到第一次检索才暴露。
- 启动时同样解析提示增强器，`Knowledge:PromptName` 的模板不合法即启动失败（规则见[工具与知识库](/ai/tools#提示增强)）。

### 存储操作

- 写入：先确保集合存在再批量 upsert；空列表直接成功。同一 ID 再次写入即替换：键由记录 ID 确定性推出（UTF-8 字节的 SHA-256 取前 16 字节，写上 RFC 9562 的版本 8 与变体位）。
- 键是 `Guid`（ADR-0111）：Qdrant 这类连接器不接受字符串键。键不是 `Guid` 的已有集合要重建：换集合，或删掉旧集合重新摄入。连接器不接受 `Guid` 键时，写入与搜索返回 `AI_UNAVAILABLE_002`。
- 删除与裁剪：集合不存在时直接成功；连接器不一定支持按条件删除，所以按条件分页取键（每页 500 个）再按键删除，直到取不满一页。删除的条件是 `DocumentId`，裁剪的条件是 `DocumentId` 加 `ChunkIndex >= 新块数`。
- `DocumentId` 与 `ChunkIndex` 在集合定义里都是可过滤字段。要求过滤字段在建集合时声明的向量库（如 Azure AI Search）上，已有集合没有把 `ChunkIndex` 声明为可过滤时，裁剪以 `AI_UNAVAILABLE_002` 失败，换集合或删掉旧集合重新摄入。
- 搜索：集合不存在返回空列表；`DocumentIds` 过滤以常量比较的 OR 表达式下推；有元数据过滤时向量库取 `top × 4` 条，在进程内按键值相等过滤后按 `Score` 降序取前 `top` 条，命中稀疏时可能少于 `top` 条。`MinScore` 逐条核对，连接器不给分数时按 0 处理。
- 向量集合的维度在创建后不能改：换嵌入模型时换 `Collection`，或删掉旧集合重新摄入。
- 存储本身不区分租户，按收到的集合名读写；默认集合名的租户派生（`<Collection>.<租户 ID>`）由 `AI.Abstractions` 的流水线完成。
- 存储操作里连接器抛出的异常转成 `AI_UNAVAILABLE_002`，`reason` 只写异常类型的全名（ADR-0112）：这个错误会返回给调用方，连接器的异常消息可能带地址或连接串。完整异常进日志（类别 `VectorDataKnowledgeStore`），每次失败一条 Warning，带操作名与集合名。取消照常抛出。

### 健康项

健康项 `ai.vectordata.store`（ADR-0030 的连接类写法，ADR-0110）：

- 启动时同步探一次，之后按 `HealthProbeIntervalSeconds` 在后台重探；探针只问默认集合在不在（`CollectionExistsAsync`，存在与否都算可达），不列集合、不建集合、不读写记录，连接器不理会取消令牌时也按时限结束等待。
- 应答为 Ready；连接器抛出为 Degraded（`AI_UNAVAILABLE_002`，与存储操作同一个错误）；超时为 Degraded（`KERNEL_UNAVAILABLE_005`）；没有 Failed，向量库不可达时应用照常启动与服务，`/health/ready` 仍通过。
- 条目不带数据与说明，不写端点或连接信息；`reason` 只写异常类型的全名。完整异常进日志（类别 `VectorDataKnowledgeStore`）：同一种失败第一次记 Warning，持续时记 Debug。

### 一致性

通过 `AI.Conformance` 的 `KnowledgeStoreConformance`（写入与排序、`top`、文档与元数据过滤、重写入替换、按文档删除、按块序号裁剪、集合隔离、空集合搜索、最低得分）。设置环境变量 `XIHAN_TEST_QDRANT`（gRPC 地址，如 `http://localhost:6334`）时，套件与摄入、检索用例另在真实 Qdrant 上跑，连接器是 `CommunityToolkit.VectorData.Qdrant`。

## 进阶与大型项目

- **集合规划**：一个嵌入模型一种维度一个集合。换模型的步骤是新建集合 → 全量重摄 → 切换 `Collection` → 删旧集合，切换前旧集合照常服务。
- **元数据过滤的代价**：元数据过滤在进程内完成，向量库多取四倍；过滤条件很选择性（只命中少数文档）时，改用按集合区分或 `DocumentIds` 过滤，它们在向量库里完成。
- **容量**：内存连接器只适合开发；生产选持久化的向量库，按「块数 × 维度 × 4 字节」估算向量占用，再加索引开销。
- **监控**：健康项只说明向量库可达；摄入与检索的失败以 `AI_UNAVAILABLE_002` 计数、看 Warning 日志。健康汇总见[生命周期与健康](/startup/lifecycle)。

## 扩展与二次开发

- 要用的向量库已有 VectorData 连接器时，不必写代码：登记它的 `VectorStore` 即可。
- 没有连接器、或要用向量库的原生能力（服务端元数据过滤、混合检索）时，直接实现 `IKnowledgeStore`，在自己的特性清单里提供 `ai.knowledge@1`，用 `KnowledgeStoreConformance` 验证；`KnowledgeSearch.Validate(supportedRevision)` 用来拒绝本实现不认识的检索修订。写 Provider 的总流程见[写一个 Provider](/extending/provider)。

## 常见问题

### 搜索时报找不到 `VectorSearchFilter` 类型

用的是与当前 VectorData 抽象不兼容的连接器包。换成 `CommunityToolkit.VectorData.*` 的对应连接器。

### 摄入返回 `AI_VALIDATION_002`

嵌入模型输出的维度不等于 `XiHan:AI:Knowledge:Dimensions`。改维度时连同集合一起换（已建的集合维度不能改）。

### 已有集合写入或裁剪报 `AI_UNAVAILABLE_002`

看日志里的完整异常：常见原因是旧集合的键不是 `Guid`，或没有把 `ChunkIndex` 声明为可过滤字段。换一个集合名或删掉旧集合重新摄入。

## 延伸阅读

- [工具与知识库](/ai/tools)
- [AI.Abstractions](./ai-abstractions)、[AI.OpenAI](./ai-openai)、[Conformance](./conformance)
- 规范：RFC-0022《AI：聊天、嵌入、工具与知识》
- 官方文档：[向量数据库](https://learn.microsoft.com/zh-cn/dotnet/ai/conceptual/vector-databases)
