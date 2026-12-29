// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.AI.Abstractions.Knowledge;
using XiHan.Framework.AI.Abstractions.Prompts;
using XiHan.Framework.AI.Abstractions.Tests.Fixtures;
using XiHan.Framework.AI.Conformance.Embeddings;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.AI.Abstractions.Tests.Knowledge;

/// <summary>
/// 知识库流水线
/// </summary>
/// <remarks>
/// 切块、摄入与重摄入（先写后删，失败不丢旧文档）、检索与过滤、删除、维度不一致、没有 Provider、提示增强
/// </remarks>
public sealed class KnowledgeTests
{
    /// <summary>
    /// 基础配置：哈希嵌入 Provider，64 维，小块
    /// </summary>
    private static readonly (string Key, string Value)[] _configuration =
    [
        ("XiHan:AI:Providers:hash:Kind", "hashing"),
        ("XiHan:AI:Providers:hash:EmbeddingDimensions", "64"),
        ("XiHan:AI:Knowledge:Dimensions", "64"),
        ("XiHan:AI:Knowledge:ChunkSize", "40"),
        ("XiHan:AI:Knowledge:ChunkOverlap", "10"),
        ("XiHan:AI:Knowledge:Top", "2"),
    ];

    /// <summary>
    /// 提示增强用例的两个检索结果
    /// </summary>
    private static readonly RetrievedChunk[] _chunks =
    [
        new RetrievedChunk { Id = "a#0", DocumentId = "a", ChunkIndex = 0, Text = "first", Score = 0.9 },
        new RetrievedChunk { Id = "b#1", DocumentId = "b", ChunkIndex = 1, Text = "second", Score = 0.5 },
    ];

    [Fact]
    public void FixedWindow_ChunksWithOverlap_AndNormalizesNewlines()
    {
        var strategy = new FixedWindowChunkingStrategy();
        Assert.Empty(strategy.Chunk("   ", new ChunkingOptions()));
        Assert.Equal(["abcde", "defgh", "ghij"], strategy.Chunk("abcdefghij", new ChunkingOptions { MaxChunkSize = 5, Overlap = 2 }));
        Assert.Equal(["ab", "cd"], strategy.Chunk("ab\r\ncd", new ChunkingOptions { MaxChunkSize = 3, Overlap = 0 }).Select(static chunk => chunk.Trim()));
        Assert.Equal(["abc", "bcd", "cde"], strategy.Chunk("abcde", new ChunkingOptions { MaxChunkSize = 3, Overlap = 9 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChunkingOptions { MaxChunkSize = 0 });
    }

    [Fact]
    public void FixedWindow_CountsCodePoints_AndNeverSplitsASurrogatePair()
    {
        // 规范 RFC-0022「知识库」（ADR-0286）：窗口按码位计。以前按 UTF-16 码元计，窗口为 2 时这段文本被切成 "a" 加半个表情、半个表情加 "b"
        var strategy = new FixedWindowChunkingStrategy();
        const string Grinning = "\ud83d\ude00";
        Assert.Equal(["a" + Grinning, "b" + Grinning, "c"], strategy.Chunk("a" + Grinning + "b" + Grinning + "c", new ChunkingOptions { MaxChunkSize = 2, Overlap = 0 }));
        Assert.Equal([Grinning + Grinning, Grinning + Grinning], strategy.Chunk(Grinning + Grinning + Grinning, new ChunkingOptions { MaxChunkSize = 2, Overlap = 1 }));

        // 只有基本多文种平面的文本，按码位与按码元是一回事
        Assert.Equal(["知识库", "检索增", "强"], strategy.Chunk("知识库检索增强", new ChunkingOptions { MaxChunkSize = 3, Overlap = 0 }));

        // 落单的代理项（不成对的半个字符）各算一个，原样留在块里，不丢也不替换
        Assert.Equal(["a\ud83d", "b\ude00"], strategy.Chunk("a\ud83db\ude00", new ChunkingOptions { MaxChunkSize = 2, Overlap = 0 }));
    }

    [Fact]
    public void FixedWindow_TrimsEveryChunkAfterCutting()
    {
        // 去空白在切分之后：只裁这一块的两端，后面的窗口仍按原文的位置算，去掉之后为空的不成块
        var strategy = new FixedWindowChunkingStrategy();
        Assert.Equal(["abc", "de", "f"], strategy.Chunk(" abc  def ", new ChunkingOptions { MaxChunkSize = 4, Overlap = 0 }));
        Assert.Equal(["x", "y", "y", "y", "z"], strategy.Chunk("x  y  z", new ChunkingOptions { MaxChunkSize = 3, Overlap = 2 }));
        Assert.Equal(["a", "b"], strategy.Chunk("a\u00a0\u3000b", new ChunkingOptions { MaxChunkSize = 1, Overlap = 0 }));
    }

    [Fact]
    public async Task DefaultCollection_IsPerTenant_InTenantCalls()
    {
        var store = new FakeKnowledgeStore();
        await using var host = await StartAsync(store);

        (await host.InvokeAsync(static async context =>
        {
            context.SetTenant(new TenantContext { Id = "acme" });
            var ingested = await context.Services.GetRequiredService<IKnowledgeIngestor>().IngestAsync([new KnowledgeIngestRequest { DocumentId = "cats", Text = "Cats purr when they are happy." }], context.CancellationToken);
            Assert.True(ingested.Single().IsSuccess, ingested.Single().ToString());
        })).ThrowIfFailure();

        // 修之前写进所有租户共享的 knowledge 集合，别的租户检索得到 acme 的内容（ADR-0210）
        Assert.Empty(store.Records(KnowledgeOptions.DefaultCollection));
        Assert.NotEmpty(store.Records("knowledge.acme"));
        (await host.InvokeAsync(static async context =>
        {
            context.SetTenant(new TenantContext { Id = "globex" });
            var found = await context.Services.GetRequiredService<IKnowledgeRetriever>().RetrieveAsync(new KnowledgeQuery { Text = "cats purr" }, context.CancellationToken);
            Assert.Empty(found.ValueOrThrow());
        })).ThrowIfFailure();
    }

    [Fact]
    public async Task Ingest_Retrieve_Replace_AndRemove()
    {
        var store = new FakeKnowledgeStore();
        await using var host = await StartAsync(store);
        var ingestor = host.Services.CreateScope().ServiceProvider.GetRequiredService<IKnowledgeIngestor>();
        var retriever = host.Services.CreateScope().ServiceProvider.GetRequiredService<IKnowledgeRetriever>();

        var results = await ingestor.IngestAsync(
        [
            new KnowledgeIngestRequest { DocumentId = "cats", Text = "Cats purr when they are happy. Kittens chase string all day long.", Metadata = new Dictionary<string, string> { ["topic"] = "pets" } },
            new KnowledgeIngestRequest { DocumentId = "cars", Text = "Cars need fuel and regular maintenance to run well.", Metadata = new Dictionary<string, string> { ["topic"] = "vehicles" } },
            new KnowledgeIngestRequest { DocumentId = "", Text = "x" },
            new KnowledgeIngestRequest { DocumentId = "empty", Text = "   " },
        ], CancellationToken.None);
        // 66 与 51 个字符，窗口 40、步长 30 → 各 2 块
        Assert.Equal(2, results[0].ValueOrThrow());
        Assert.Equal(2, results[1].ValueOrThrow());
        Assert.Equal(AIErrors.RequestInvalid, results[2].Error?.Code);
        Assert.Equal(0, results[3].ValueOrThrow());
        Assert.Equal(4, store.Records(KnowledgeOptions.DefaultCollection).Count);
        Assert.Contains(store.Records(KnowledgeOptions.DefaultCollection), static record => record.Id == "cats#1" && record.Metadata["topic"] == "pets" && record.Vector.Length == 64);

        var found = (await retriever.RetrieveAsync(new KnowledgeQuery { Text = "cats purr happy" }, CancellationToken.None)).ValueOrThrow();
        Assert.Equal(2, found.Count);
        Assert.Equal("cats", found[0].DocumentId);
        Assert.True(found[0].Score >= found[1].Score);
        var filtered = (await retriever.RetrieveAsync(new KnowledgeQuery { Text = "cats purr happy", Top = 5, Filter = new RetrievalFilter { Metadata = new Dictionary<string, string> { ["topic"] = "vehicles" } } }, CancellationToken.None)).ValueOrThrow();
        Assert.All(filtered, chunk => Assert.Equal("cars", chunk.DocumentId));
        Assert.Empty((await retriever.RetrieveAsync(new KnowledgeQuery { Text = "cats purr happy", MinScore = 1.5 }, CancellationToken.None)).ValueOrThrow());
        Assert.Equal(AIErrors.RequestInvalid, (await retriever.RetrieveAsync(new KnowledgeQuery { Text = " " }, CancellationToken.None)).Error?.Code);

        // 重新摄入替换旧块
        Assert.Equal(1, (await ingestor.IngestAsync(new KnowledgeIngestRequest { DocumentId = "cats", Text = "short" }, CancellationToken.None)).ValueOrThrow());
        Assert.Equal(["cars#0", "cars#1", "cats#0"], store.Records(KnowledgeOptions.DefaultCollection).Select(static record => record.Id).Order(StringComparer.Ordinal));
        Assert.True((await ingestor.RemoveAsync(null, "cars", CancellationToken.None)).IsSuccess);
        Assert.Equal(["cats#0"], store.Records(KnowledgeOptions.DefaultCollection).Select(static record => record.Id));

        Assert.Equal(1, (await ingestor.IngestAsync(new KnowledgeIngestRequest { DocumentId = "other", Text = "elsewhere", Collection = "second" }, CancellationToken.None)).ValueOrThrow());
        Assert.Single(store.Records("second"));
        Assert.Equal(AIErrors.ProviderNotFound, (await ingestor.IngestAsync(new KnowledgeIngestRequest { DocumentId = "x", Text = "y", Provider = "none" }, CancellationToken.None)).Error?.Code);
    }

    [Fact]
    public async Task Reingest_KeepsTheOldVersion_WhenEmbeddingOrWritingFails()
    {
        var store = new FakeKnowledgeStore();
        await using var host = await StartAsync(
            store,
            ("XiHan:AI:Providers:broken:Kind", FailingEmbeddingGeneratorFactory.KindName),
            ("XiHan:AI:Providers:narrow:Kind", "hashing"),
            ("XiHan:AI:Providers:narrow:EmbeddingDimensions", "32"),
            ("XiHan:AI:DefaultProvider", "hash"));
        var ingestor = host.Services.CreateScope().ServiceProvider.GetRequiredService<IKnowledgeIngestor>();
        var retriever = host.Services.CreateScope().ServiceProvider.GetRequiredService<IKnowledgeRetriever>();
        const string original = "Cats purr when they are happy. Kittens chase string all day long.";
        Assert.Equal(2, (await ingestor.IngestAsync(new KnowledgeIngestRequest { DocumentId = "cats", Text = original }, CancellationToken.None)).ValueOrThrow());
        var before = Snapshot(store);

        // 嵌入失败（端点不可达）与维度不一致：一条旧块都不删，旧文档照常可检索
        var unreachable = await ingestor.IngestAsync(new KnowledgeIngestRequest { DocumentId = "cats", Text = "Dogs bark.", Provider = "broken" }, CancellationToken.None);
        Assert.Equal(AIErrors.ModelUnavailable, unreachable.Error?.Code);
        Assert.Equal(before, Snapshot(store));
        var mismatched = await ingestor.IngestAsync(new KnowledgeIngestRequest { DocumentId = "cats", Text = "Dogs bark.", Provider = "narrow" }, CancellationToken.None);
        Assert.Equal(AIErrors.DimensionsMismatch, mismatched.Error?.Code);
        Assert.Equal(before, Snapshot(store));
        Assert.Equal("cats", (await retriever.RetrieveAsync(new KnowledgeQuery { Text = "cats purr happy" }, CancellationToken.None)).ValueOrThrow()[0].DocumentId);

        // 写入失败：同样不丢旧块
        store.FailUpserts = true;
        Assert.Equal(AIErrors.KnowledgeUnavailable, (await ingestor.IngestAsync(new KnowledgeIngestRequest { DocumentId = "cats", Text = "short" }, CancellationToken.None)).Error?.Code);
        Assert.Equal(before, Snapshot(store));
        Assert.Equal("cats", (await retriever.RetrieveAsync(new KnowledgeQuery { Text = "cats purr happy" }, CancellationToken.None)).ValueOrThrow()[0].DocumentId);

        // 裁剪失败：新块已写入，多余的旧块留着并如实报错；重试摄入后只剩新块
        store.FailUpserts = false;
        store.FailTrims = true;
        Assert.Equal(AIErrors.KnowledgeUnavailable, (await ingestor.IngestAsync(new KnowledgeIngestRequest { DocumentId = "cats", Text = "short" }, CancellationToken.None)).Error?.Code);
        Assert.Equal([("cats#0", "short"), ("cats#1", before[1].Text)], Snapshot(store));
        store.FailTrims = false;
        Assert.Equal(1, (await ingestor.IngestAsync(new KnowledgeIngestRequest { DocumentId = "cats", Text = "short" }, CancellationToken.None)).ValueOrThrow());
        Assert.Equal([("cats#0", "short")], Snapshot(store));
    }

    [Fact]
    public async Task DimensionMismatch_AndMissingStore_AreReported()
    {
        await using var mismatched = await StartAsync(new FakeKnowledgeStore(), ("XiHan:AI:Knowledge:Dimensions", "32"));
        Assert.Equal(AIErrors.DimensionsMismatch, (await mismatched.Services.CreateScope().ServiceProvider.GetRequiredService<IKnowledgeIngestor>().IngestAsync(new KnowledgeIngestRequest { DocumentId = "d", Text = "text" }, CancellationToken.None)).Error?.Code);
        Assert.Equal(AIErrors.DimensionsMismatch, (await mismatched.Services.CreateScope().ServiceProvider.GetRequiredService<IKnowledgeRetriever>().RetrieveAsync(new KnowledgeQuery { Text = "text" }, CancellationToken.None)).Error?.Code);

        await using var noStore = await StartAsync(null);
        Assert.Equal(AIErrors.KnowledgeUnavailable, (await noStore.Services.CreateScope().ServiceProvider.GetRequiredService<IKnowledgeIngestor>().IngestAsync(new KnowledgeIngestRequest { DocumentId = "d", Text = "text" }, CancellationToken.None)).Error?.Code);
        Assert.Equal(AIErrors.KnowledgeUnavailable, (await noStore.Services.CreateScope().ServiceProvider.GetRequiredService<IKnowledgeIngestor>().RemoveAsync(null, "d", CancellationToken.None)).Error?.Code);
        Assert.Equal(AIErrors.KnowledgeUnavailable, (await noStore.Services.CreateScope().ServiceProvider.GetRequiredService<IKnowledgeRetriever>().RetrieveAsync(new KnowledgeQuery { Text = "text" }, CancellationToken.None)).Error?.Code);
    }

    [Fact]
    public async Task Augmenter_UsesBuiltInTemplate_OrConfiguredPrompt()
    {
        await using var host = await StartAsync(new FakeKnowledgeStore(), ("XiHan:AI:Knowledge:PromptName", "rag"), ("XiHan:AI:Prompts:rag:Template", "CTX:{context}|Q:{question}"));
        var augmenter = host.Services.GetRequiredService<IRagPromptAugmenter>();
        var configured = augmenter.Augment("why?", _chunks);
        Assert.StartsWith("CTX:[1] Source: a\nfirst\n\n[2] Source: b\nsecond\n\n|Q:why?", configured, StringComparison.Ordinal);
        Assert.Equal("why?", augmenter.Augment("why?", []));

        await using var plain = await StartAsync(new FakeKnowledgeStore());
        var builtIn = plain.Services.GetRequiredService<IRagPromptAugmenter>().Augment("why?", _chunks);
        Assert.Contains("# Knowledge snippets\n[1] Source: a\nfirst", builtIn, StringComparison.Ordinal);
        Assert.EndsWith("# Question\nwhy?", builtIn, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfiguredPrompt_MissingOrUnrenderable_FailsAtStartup_InsteadOfFallingBack()
    {
        // 配置引用的模板不存在：装配了 AI 宿主特性时启动即失败，不退回内置模板
        var missing = AIFailure(await Assert.ThrowsAsync<FrameworkException>(() => StartWithToolsAsync(null, ("XiHan:AI:Knowledge:PromptName", "rag"))));
        Assert.Equal(AIErrors.PromptNotFound, missing.Code);
        Assert.Contains("'rag'", missing.Message, StringComparison.Ordinal);

        // 引用了 context 与 question 以外的占位符：代表性参数试渲染失败，启动即失败
        var broken = AIFailure(await Assert.ThrowsAsync<FrameworkException>(() => StartWithToolsAsync(null, ("XiHan:AI:Knowledge:PromptName", "rag"), ("XiHan:AI:Prompts:rag:Template", "Answer in {language}: {question}\n{context}"))));
        Assert.Equal(AIErrors.RequestInvalid, broken.Code);
        Assert.Contains("'language'", broken.Message, StringComparison.Ordinal);

        // 显式登记的模板同样可以被引用；校验通过后增强只用这份模板
        await using var registered = await StartWithToolsAsync(static services => services.AddAIPrompt(new AIPromptTemplate("rag", "Q:{question} C:{context}")), ("XiHan:AI:Knowledge:PromptName", "rag"));
        Assert.StartsWith("Q:why? C:[1] Source: a", registered.Services.GetRequiredService<IRagPromptAugmenter>().Augment("why?", _chunks), StringComparison.Ordinal);
    }

    /// <summary>
    /// 默认集合里的记录（ID 与文本，按 ID 排序）
    /// </summary>
    private static List<(string Id, string Text)> Snapshot(FakeKnowledgeStore store)
        => store.Records(KnowledgeOptions.DefaultCollection).OrderBy(static record => record.Id, StringComparer.Ordinal).Select(static record => (record.Id, record.Text)).ToList();

    /// <summary>
    /// 启动：哈希嵌入 Provider 与总是失败的嵌入工厂，可选的知识库存储与额外配置
    /// </summary>
    private static Task<TestHost> StartAsync(FakeKnowledgeStore? store, params (string Key, string Value)[] extra)
        => TestHost.StartAsync(
            static b => b.UseFeature<HashingEmbeddingFeature>(),
            _configuration.Concat(extra).GroupBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(static group => new KeyValuePair<string, string?>(group.Key, group.Last().Value)),
            services =>
            {
                services.AddAIEmbeddingGeneratorFactory<FailingEmbeddingGeneratorFactory>();
                if (store is not null)
                {
                    services.AddSingleton<IKnowledgeStore>(store);
                }
            });

    /// <summary>
    /// 另装 AI 工具特性启动：它的启动会解析提示增强器、校验配置引用的提示词
    /// </summary>
    private static Task<TestHost> StartWithToolsAsync(Action<IServiceCollection>? services, params (string Key, string Value)[] extra)
        => TestHost.StartAsync(
            static b => b.UseFeature<HashingEmbeddingFeature>().UseFeature<AIToolsFeature>(),
            _configuration.Concat(extra).GroupBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(static group => new KeyValuePair<string, string?>(group.Key, group.Last().Value)),
            collection =>
            {
                collection.AddSingleton<IKnowledgeStore>(new FakeKnowledgeStore());
                services?.Invoke(collection);
            });

    /// <summary>
    /// 启动失败链里第一个 AI 错误（宿主把特性启动失败包成内核错误）
    /// </summary>
    private static FrameworkException AIFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is FrameworkException framework && framework.Code.StartsWith("AI_", StringComparison.Ordinal))
            {
                return framework;
            }
        }

        throw new InvalidOperationException("No AI failure was found in the exception chain.", exception);
    }
}
