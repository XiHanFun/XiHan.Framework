// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.AI.Abstractions.Knowledge;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Tests.Fixtures;

/// <summary>
/// 进程内的知识库存储：按集合保存记录，余弦相似度搜索
/// </summary>
/// <remarks>
/// 可以让写入或裁剪失败，用来验证摄入在失败时不丢旧文档
/// </remarks>
internal sealed class FakeKnowledgeStore : IKnowledgeStore
{
    /// <summary>
    /// 集合 → 记录 ID → 记录
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, KnowledgeRecord>> _collections = new(StringComparer.Ordinal);

    /// <summary>
    /// 一个集合里的记录
    /// </summary>
    public IReadOnlyCollection<KnowledgeRecord> Records(string collection) => _collections.TryGetValue(collection, out var records) ? records.Values : [];

    /// <summary>
    /// 为真时写入一条不写、返回失败
    /// </summary>
    public bool FailUpserts { get; set; }

    /// <summary>
    /// 为真时裁剪一条不删、返回失败
    /// </summary>
    public bool FailTrims { get; set; }

    /// <inheritdoc />
    public ValueTask<Result> UpsertAsync(string collection, IReadOnlyList<KnowledgeRecord> records, CancellationToken cancellationToken)
    {
        if (FailUpserts)
        {
            return ValueTask.FromResult(Result.Failure(Unreachable()));
        }

        if (!_collections.TryGetValue(collection, out var table))
        {
            table = new Dictionary<string, KnowledgeRecord>(StringComparer.Ordinal);
            _collections[collection] = table;
        }

        foreach (var record in records)
        {
            table[record.Id] = record;
        }

        return ValueTask.FromResult(Result.Success());
    }

    /// <inheritdoc />
    public ValueTask<Result> DeleteAsync(string collection, IReadOnlyList<string> documentIds, CancellationToken cancellationToken)
    {
        if (_collections.TryGetValue(collection, out var table))
        {
            foreach (var id in table.Values.Where(record => documentIds.Contains(record.DocumentId, StringComparer.Ordinal)).Select(static record => record.Id).ToList())
            {
                table.Remove(id);
            }
        }

        return ValueTask.FromResult(Result.Success());
    }

    /// <inheritdoc />
    public ValueTask<Result> TrimAsync(string collection, IReadOnlyList<KnowledgeTrim> trims, CancellationToken cancellationToken)
    {
        if (FailTrims)
        {
            return ValueTask.FromResult(Result.Failure(Unreachable()));
        }

        if (_collections.TryGetValue(collection, out var table))
        {
            foreach (var trim in trims)
            {
                foreach (var id in table.Values.Where(record => record.DocumentId == trim.DocumentId && record.ChunkIndex >= trim.ChunkCount).Select(static record => record.Id).ToList())
                {
                    table.Remove(id);
                }
            }
        }

        return ValueTask.FromResult(Result.Success());
    }

    /// <inheritdoc />
    public ValueTask<Result<IReadOnlyList<RetrievedChunk>>> SearchAsync(string collection, KnowledgeSearch search, CancellationToken cancellationToken)
    {
        IReadOnlyList<RetrievedChunk> hits = _collections.TryGetValue(collection, out var table)
            ? table.Values
                .Where(record => search.Filter is null || search.Filter.Matches(record.DocumentId, record.Metadata))
                .Select(record => RetrievedChunk.From(record, Cosine(search.Vector.Span, record.Vector.Span)))
                .Where(chunk => search.MinScore is not { } minimum || chunk.Score >= minimum)
                .OrderByDescending(static chunk => chunk.Score)
                .Take(search.Top)
                .ToList()
            : [];
        return ValueTask.FromResult(Result.Success(hits));
    }

    /// <summary>
    /// 存储不可达的错误
    /// </summary>
    private static Error Unreachable() => Error.Unavailable(AIErrors.KnowledgeUnavailable, "fake.store.unreachable");

    /// <summary>
    /// 余弦相似度
    /// </summary>
    private static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length && i < b.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }

        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }
}
