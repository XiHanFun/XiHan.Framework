// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 一次检索：问题文本、集合、条数、过滤、嵌入 Provider 与最低得分
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record KnowledgeQuery
{
    /// <summary>
    /// 问题文本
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
    /// 条数
    /// </summary>
    /// <remarks>
    /// 空取 <see cref="KnowledgeOptions.Top"/>；给了就在 1 到 <see cref="KnowledgeSearch.MaxTop"/> 之间
    /// </remarks>
    public int? Top
    {
        get => field;
        init => field = value is null or >= 1 and <= KnowledgeSearch.MaxTop ? value : throw new ArgumentOutOfRangeException(nameof(value), value, $"Top must be between 1 and {KnowledgeSearch.MaxTop}.");
    }

    /// <summary>
    /// 过滤
    /// </summary>
    public RetrievalFilter? Filter { get; init; }

    /// <summary>
    /// 嵌入 Provider
    /// </summary>
    /// <remarks>
    /// 空取 <see cref="KnowledgeOptions.EmbeddingProvider"/>，它也为空时取目录的默认嵌入 Provider（<see cref="Providers.IAIProviderCatalog.DefaultEmbeddingProvider"/>），都没有即 <c>AI_NOTFOUND_001</c>
    /// </remarks>
    public string? Provider { get; init; }

    /// <summary>
    /// 最低得分
    /// </summary>
    /// <remarks>
    /// 低于它的命中被丢弃
    /// </remarks>
    public double? MinScore { get; init; }
}
