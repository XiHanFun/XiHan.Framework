// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// <see cref="IKnowledgeIngestor"/> 的实现（单例）
/// </summary>
/// <remarks>
/// 每篇文档的块按嵌入 Provider 的批大小分几次生成嵌入，每批各受它的超时令牌约束（RFC-0022「超时与取消」）。重新摄入先写后删：新块写入成功之后才裁掉旧版本多出来的块，嵌入或写入失败时旧文档照常可检索
/// </remarks>
internal sealed class KnowledgeIngestor : IKnowledgeIngestor
{
    /// <summary>
    /// 选项
    /// </summary>
    private readonly KnowledgeOptions _options;

    /// <summary>
    /// Provider 目录
    /// </summary>
    private readonly IAIProviderCatalog _providers;

    /// <summary>
    /// 切块策略
    /// </summary>
    private readonly IChunkingStrategy _chunking;

    /// <summary>
    /// 时间源
    /// </summary>
    /// <remarks>
    /// 嵌入 Provider 的超时令牌按它计时
    /// </remarks>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 存储（没有 Provider 时为空）
    /// </summary>
    private readonly IKnowledgeStore? _store;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 当前调用：请求没有指明集合时据它的租户选集合
    /// </summary>
    private readonly IInvocationAccessor? _invocation;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">AI 子系统选项，只用其中的知识库部分</param>
    /// <param name="providers">Provider 目录</param>
    /// <param name="chunking">切块策略</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="store">知识库存储；没有 <c>ai.knowledge</c> Provider 时为 <see langword="null"/>，摄入与删除返回错误</param>
    /// <param name="invocation">当前调用的访问器；为 <see langword="null"/> 时按不带租户处理</param>
    public KnowledgeIngestor(AIOptions options, IAIProviderCatalog providers, IChunkingStrategy chunking, TimeProvider timeProvider, ILoggerFactory loggerFactory, IKnowledgeStore? store = null, IInvocationAccessor? invocation = null)
    {
        _invocation = invocation;
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _logger = loggerFactory.CreateLogger<KnowledgeIngestor>();
        _options = options.Knowledge;
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _chunking = chunking ?? throw new ArgumentNullException(nameof(chunking));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _store = store;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result<int>>> IngestAsync(IReadOnlyList<KnowledgeIngestRequest> requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var results = new List<Result<int>>(requests.Count);
        // 逐篇摄入，一篇失败不影响后面的；取消在两篇之间生效，已写入的不回退
        foreach (var request in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await IngestOneAsync(request, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    /// <inheritdoc />
    public ValueTask<Result> RemoveAsync(string? collection, IReadOnlyList<string> documentIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documentIds);

        // 删除按文档 ID 拼成存储的条件：宽松编码之后有孤立代理项的 ID 指向另一篇文档，整批拒绝、不访问存储（ADR-0321）
        if (documentIds.Any(static id => id is not null && UnicodeText.HasLoneSurrogate(id)))
        {
            return ValueTask.FromResult(Result.Failure(Error.Validation(AIErrors.RequestInvalid, AIMessages.RequestInvalid, MessageArguments.Of(("reason", "a document id has a lone surrogate")))));
        }

        // 没有知识库 Provider：没有地方可删
        if (_store is null)
        {
            return ValueTask.FromResult(Result.Failure(KnowledgeErrors.NoStore()));
        }

        // 与摄入同一规则：没有指明集合时删的是这次调用的租户集合，删不到别的租户的文档（ADR-0210）
        var resolved = KnowledgeErrors.CollectionFor(collection, _options, _invocation);
        return resolved.TryGetValue(out var name)
            ? _store.DeleteAsync(name, documentIds, cancellationToken)
            : ValueTask.FromResult(Result.Failure(resolved.Error!));
    }

    /// <summary>
    /// 摄入一篇
    /// </summary>
    /// <param name="request">要摄入的文档</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入的块数；失败时为对应的错误</returns>
    private async ValueTask<Result<int>> IngestOneAsync(KnowledgeIngestRequest request, CancellationToken cancellationToken)
    {
        // 第一步：校验文档 ID，再定下存储与集合
        if (string.IsNullOrWhiteSpace(request.DocumentId))
        {
            return Error.Validation(AIErrors.RequestInvalid, AIMessages.RequestInvalid, MessageArguments.Of(("reason", "the document id is empty")));
        }

        // 记录 ID 与向量键由文档 ID 推出，向量键是记录 ID 的 UTF-8 的 SHA-256：宽松编码之后只差在孤立代理项上的两篇文档写进同一组键（ADR-0321）
        if (UnicodeText.HasLoneSurrogate(request.DocumentId))
        {
            return Error.Validation(AIErrors.RequestInvalid, AIMessages.RequestInvalid, MessageArguments.Of(("reason", "the document id has a lone surrogate")));
        }

        // 没有知识库 Provider：没有地方可写
        if (_store is null)
        {
            return KnowledgeErrors.NoStore();
        }

        var resolved = KnowledgeErrors.CollectionFor(request.Collection, _options, _invocation);
        // 按租户派生不出合法的集合名：要求调用方显式指明
        if (!resolved.TryGetValue(out var collection))
        {
            return resolved.Error!;
        }

        // 第二步：切块。请求没带切块选项时用知识库配置的
        var chunks = _chunking.Chunk(request.Text, request.Chunking ?? _options.Chunking);
        if (chunks.Count == 0)
        {
            // 新文本切不出块：这篇文档不再有内容，整篇删除
            var removed = await _store.DeleteAsync(collection, [request.DocumentId], cancellationToken).ConfigureAwait(false);
            return removed.IsSuccess ? 0 : removed.Error!;
        }

        // 第三步：定下嵌入 Provider，生成整篇的嵌入，按它的批大小分批
        // 请求 → 知识库配置 → 目录的默认嵌入名；默认名问目录而不是读 AI 配置，应用替换的目录有自己的默认名
        var provider = request.Provider ?? _options.EmbeddingProvider ?? _providers.DefaultEmbeddingProvider;
        if (provider is null)
        {
            return AIProviderCatalog.DefaultEmbeddingMissing();
        }

        var generated = await KnowledgeErrors.EmbedAsync(_providers, provider, chunks, _timeProvider, _logger, cancellationToken).ConfigureAwait(false);
        // 嵌入失败：还没碰过存储，旧块原样保留
        if (!generated.TryGetValue(out var vectors))
        {
            return generated.Error!;
        }

        // 第四步：把每块文本与它的向量组成记录
        var records = new List<KnowledgeRecord>(chunks.Count);
        // 嵌入按输入顺序返回，下标一一对应
        for (var index = 0; index < chunks.Count; index++)
        {
            var vector = vectors[index].Vector;
            // 模型的维度与知识库配置不一致：写进去也检索不到，整篇失败
            if (vector.Length != _options.Dimensions)
            {
                return KnowledgeErrors.Dimensions(vector.Length, _options.Dimensions);
            }

            records.Add(new KnowledgeRecord
            {
                Id = KnowledgeRecord.IdOf(request.DocumentId, index),
                DocumentId = request.DocumentId,
                ChunkIndex = index,
                Text = chunks[index],
                Metadata = request.Metadata ?? new Dictionary<string, string>(StringComparer.Ordinal),
                Vector = vector,
            });
        }

        // 第五步：写入新块，再裁掉多余的旧块
        // 先写后删：同 ID 的块由写入覆盖，写入成功之后才裁掉旧版本多出来的块。之前任何一步失败都不碰旧块，旧文档照常可检索
        var written = await _store.UpsertAsync(collection, records, cancellationToken).ConfigureAwait(false);
        if (!written.IsSuccess)
        {
            return written.Error!;
        }

        var trimmed = await _store.TrimAsync(collection, [new KnowledgeTrim(request.DocumentId, records.Count)], cancellationToken).ConfigureAwait(false);
        return trimmed.IsSuccess ? records.Count : trimmed.Error!;
    }
}
