// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 摄入一篇文档
/// </summary>
/// <remarks>
/// 切块、嵌入、写入集合；同一文档再次摄入先删后写
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record KnowledgeIngestRequest
{
    /// <summary>
    /// 文档 ID
    /// </summary>
    /// <remarks>
    /// 不能只有空白，也不能有孤立的代理项（ADR-0321）：记录 ID 与向量键由它推出
    /// </remarks>
    public required string DocumentId { get; init; }

    /// <summary>
    /// 正文
    /// </summary>
    public required string Text { get; init; }

    /// <summary>
    /// 集合
    /// </summary>
    /// <remarks>
    /// 空取 <see cref="KnowledgeOptions.Collection"/>
    /// </remarks>
    public string? Collection { get; init; }

    /// <summary>
    /// 随每个块保存的元数据（可按键值相等过滤）
    /// </summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }

    /// <summary>
    /// 嵌入 Provider
    /// </summary>
    /// <remarks>
    /// 空取 <see cref="KnowledgeOptions.EmbeddingProvider"/>，它也为空时取目录的默认嵌入 Provider（<see cref="Providers.IAIProviderCatalog.DefaultEmbeddingProvider"/>），都没有即 <c>AI_NOTFOUND_001</c>
    /// </remarks>
    public string? Provider { get; init; }

    /// <summary>
    /// 切块选项
    /// </summary>
    /// <remarks>
    /// 空取 <see cref="KnowledgeOptions.Chunking"/>
    /// </remarks>
    public ChunkingOptions? Chunking { get; init; }
}
