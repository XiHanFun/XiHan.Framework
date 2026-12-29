// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.AI.Abstractions.Knowledge;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.AI.Abstractions.Tests.Fixtures;
using XiHan.Framework.AI.Conformance.Embeddings;
using XiHan.Framework.Testing;

namespace XiHan.Framework.AI.Abstractions.Tests.Knowledge;

/// <summary>
/// 摄入按批生成嵌入
/// </summary>
/// <remarks>
/// 厂商限制一次嵌入的条数，长文档的块要分几次发（RFC-0022「知识库」，ADR-0399）
/// </remarks>
public sealed class KnowledgeEmbeddingBatchTests
{
    [Fact]
    public async Task LongDocument_IsEmbeddedTenChunksAtATime_ByDefault()
    {
        // 修之前 23 块一次发出，被只收 10 条的厂商拒绝，整篇摄入失败
        var generator = new LimitedEmbeddingGenerator(10, onCall: null);
        var store = new FakeKnowledgeStore();
        await using var host = await StartAsync(generator, store);

        Assert.Equal(23, await IngestAsync(host, 23));
        Assert.Equal([10, 10, 3], generator.Calls);

        // 各批的向量接起来仍与块一一对应
        var records = store.Records(KnowledgeOptions.DefaultCollection).OrderBy(static record => record.ChunkIndex).ToList();
        Assert.Equal(Enumerable.Range(0, 23), records.Select(static record => record.ChunkIndex));
        Assert.All(records, static record => Assert.Equal(record.ChunkIndex, record.Vector.Span[0]));
    }

    [Theory]
    [InlineData("4", 9, new[] { 4, 4, 1 })]
    [InlineData("3", 6, new[] { 3, 3 })]
    [InlineData("100", 23, new[] { 23 })]
    public async Task BatchSize_IsTheProvidersOwn(string batchSize, int chunks, int[] calls)
    {
        var generator = new LimitedEmbeddingGenerator(int.MaxValue, onCall: null);
        await using var host = await StartAsync(generator, new FakeKnowledgeStore(), batchSize);

        Assert.Equal(chunks, await IngestAsync(host, chunks));
        Assert.Equal(calls, generator.Calls);
    }

    [Fact]
    public async Task AFailedBatch_StopsTheRest_AndKeepsTheOldDocument()
    {
        // 前两次调用是第一次摄入的两批；重新摄入时第二批（总第四次）失败
        var generator = new LimitedEmbeddingGenerator(10, static call =>
        {
            if (call == 4)
            {
                throw new HttpRequestException("rate limited");
            }
        });
        var store = new FakeKnowledgeStore();
        await using var host = await StartAsync(generator, store);
        Assert.Equal(12, await IngestAsync(host, 12));

        await using var scope = host.Services.CreateAsyncScope();
        var again = await scope.ServiceProvider.GetRequiredService<IKnowledgeIngestor>().IngestAsync(Document(35), CancellationToken.None);

        Assert.Equal(AIErrors.ModelUnavailable, again.Error?.Code);
        Assert.Equal([10, 2, 10, 10], generator.Calls);
        Assert.Equal(12, store.Records(KnowledgeOptions.DefaultCollection).Count);
    }

    [Fact]
    public async Task Timeout_IsPerBatch_NotPerDocument()
    {
        // 每批用掉 20 秒，三批共 60 秒：时限 30 秒按批计，整篇照常完成
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero));
        var generator = new LimitedEmbeddingGenerator(10, _ => time.Advance(TimeSpan.FromSeconds(20)));
        await using var host = await StartAsync(generator, new FakeKnowledgeStore(), time: time);

        Assert.Equal(23, await IngestAsync(host, 23));
        Assert.Equal([10, 10, 3], generator.Calls);
    }

    /// <summary>
    /// 摄入一篇切成指定块数的文档
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="chunks">块数</param>
    /// <returns>写入的块数；摄入失败时抛出</returns>
    private static async Task<int> IngestAsync(TestHost host, int chunks)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IKnowledgeIngestor>().IngestAsync(Document(chunks), CancellationToken.None)).ValueOrThrow();
    }

    /// <summary>
    /// 每三个字符一块、内容是块序号的文档
    /// </summary>
    /// <param name="chunks">块数</param>
    /// <returns>摄入请求</returns>
    private static KnowledgeIngestRequest Document(int chunks)
        => new() { DocumentId = "manual", Text = string.Concat(Enumerable.Range(0, chunks).Select(static index => index.ToString("000", CultureInfo.InvariantCulture))) };

    /// <summary>
    /// 起宿主：一个 <c>limited</c> Provider，30 秒时限，知识库一维、三个字符一块
    /// </summary>
    /// <param name="generator">嵌入生成器</param>
    /// <param name="store">知识库存储</param>
    /// <param name="batchSize">Provider 的批大小；为 <see langword="null"/> 时不配置</param>
    /// <param name="time">时间源；为 <see langword="null"/> 时用系统时间</param>
    /// <returns>已启动的宿主</returns>
    private static Task<TestHost> StartAsync(LimitedEmbeddingGenerator generator, FakeKnowledgeStore store, string? batchSize = null, TimeProvider? time = null)
        => TestHost.StartAsync(
            static b => b.UseFeature<HashingEmbeddingFeature>(),
            [
                new("XiHan:AI:Providers:limited:Kind", LimitedEmbeddingGeneratorFactory.KindName),
                new("XiHan:AI:Providers:limited:TimeoutSeconds", "30"),
                new("XiHan:AI:Providers:limited:EmbeddingBatchSize", batchSize),
                new("XiHan:AI:Knowledge:Dimensions", "1"),
                new("XiHan:AI:Knowledge:ChunkSize", "3"),
                new("XiHan:AI:Knowledge:ChunkOverlap", "0"),
            ],
            services =>
            {
                services.AddSingleton(time ?? TimeProvider.System);
                services.AddSingleton<IEmbeddingGeneratorFactory>(new LimitedEmbeddingGeneratorFactory(generator));
                services.AddSingleton<IKnowledgeStore>(store);
            });
}
