// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 检索过滤：限定文档，或元数据键值相等（全部满足）
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record RetrievalFilter
{
    /// <summary>
    /// 文档过滤最多的文档数
    /// </summary>
    /// <remarks>
    /// 文档 ID 常由调用方的输入而来，向量存储把它们拼成过滤表达式交给后端（ADR-0190）
    /// </remarks>
    public const int MaxDocumentIds = 1000;

    /// <summary>
    /// 只在这些文档里找
    /// </summary>
    /// <remarks>
    /// 空表示不限；最多 <see cref="MaxDocumentIds"/> 个，超过抛出 <see cref="ArgumentOutOfRangeException"/>；有孤立代理项的 ID 抛出 <see cref="ArgumentException"/>：存储把文档 ID 编进过滤条件，宽松编码之后它指向另一篇文档（ADR-0321）。保存的是副本，之后改传入的列表不影响过滤
    /// </remarks>
    public IReadOnlyList<string>? DocumentIds
    {
        get => field;
        // 为 null 表示不限文档；个数超限或有孤立代理项的直接抛出；合格的存一份副本
        init => field = value switch
        {
            null => null,
            { Count: > MaxDocumentIds } => throw new ArgumentOutOfRangeException(nameof(value), value.Count, $"A filter may name at most {MaxDocumentIds} documents."),
            _ when value.Any(static id => id is not null && UnicodeText.HasLoneSurrogate(id)) => throw new ArgumentException("A document ID in the filter has a lone surrogate.", nameof(value)),
            _ => [.. value],
        };
    }

    /// <summary>
    /// 元数据必须等于这些键值
    /// </summary>
    /// <remarks>
    /// 空表示不限
    /// </remarks>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }

    /// <summary>
    /// 没有任何条件
    /// </summary>
    public bool IsEmpty => (DocumentIds is null || DocumentIds.Count == 0) && (Metadata is null || Metadata.Count == 0);

    /// <summary>
    /// 一条记录是否满足（供 Provider 与测试在进程内过滤）
    /// </summary>
    /// <param name="documentId">记录的文档 ID</param>
    /// <param name="metadata">记录的元数据</param>
    /// <returns>文档与元数据条件全部满足为真；没设的条件视为满足</returns>
    public bool Matches(string documentId, IReadOnlyDictionary<string, string> metadata)
    {
        ArgumentNullException.ThrowIfNull(documentId);
        ArgumentNullException.ThrowIfNull(metadata);
        // 限定了文档，而这条不在其中
        if (DocumentIds is { Count: > 0 } && !DocumentIds.Contains(documentId, StringComparer.Ordinal))
        {
            return false;
        }

        // 限定了元数据：每个键都要存在且值相等
        if (Metadata is { Count: > 0 })
        {
            foreach (var (key, value) in Metadata)
            {
                // 缺这个键或值不同：不满足
                if (!metadata.TryGetValue(key, out var actual) || !string.Equals(actual, value, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
