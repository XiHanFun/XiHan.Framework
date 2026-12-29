// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 知识库里的一个块：ID 为 <c>&lt;documentId&gt;#&lt;chunkIndex&gt;</c>
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record KnowledgeRecord
{
    /// <summary>
    /// 记录 ID
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// 文档 ID
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// 块序号（从 0 起）
    /// </summary>
    public required int ChunkIndex { get; init; }

    /// <summary>
    /// 块文本
    /// </summary>
    public required string Text { get; init; }

    /// <summary>
    /// 元数据
    /// </summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 向量
    /// </summary>
    public required ReadOnlyMemory<float> Vector { get; init; }

    /// <summary>
    /// 记录 ID
    /// </summary>
    /// <param name="documentId">文档 ID，不能为空白</param>
    /// <param name="chunkIndex">块在文档里的序号，从 0 开始</param>
    /// <returns>记录 ID</returns>
    public static string IdOf(string documentId, int chunkIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        return documentId + "#" + chunkIndex.ToString(CultureInfo.InvariantCulture);
    }
}
