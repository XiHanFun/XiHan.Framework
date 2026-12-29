// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 单篇文档的便捷重载（批量方法的特例）
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class KnowledgeIngestorExtensions
{
    /// <summary>
    /// 摄入一篇文档，返回块数
    /// </summary>
    /// <param name="ingestor">知识库摄入</param>
    /// <param name="request">要摄入的文档</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入的块数；失败时为对应的错误</returns>
    public static async ValueTask<Result<int>> IngestAsync(this IKnowledgeIngestor ingestor, KnowledgeIngestRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ingestor);
        ArgumentNullException.ThrowIfNull(request);
        // 转调批量方法，只有一项，取第一个结果
        var results = await ingestor.IngestAsync([request], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 删除一篇文档
    /// </summary>
    /// <param name="ingestor">知识库摄入</param>
    /// <param name="collection">集合名；为 <see langword="null"/> 时取默认集合</param>
    /// <param name="documentId">要删除的文档 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删除完为成功；失败时为对应的错误</returns>
    public static ValueTask<Result> RemoveAsync(this IKnowledgeIngestor ingestor, string? collection, string documentId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ingestor);
        ArgumentNullException.ThrowIfNull(documentId);
        return ingestor.RemoveAsync(collection, [documentId], cancellationToken);
    }
}
