// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 摄入
/// </summary>
/// <remarks>
/// 切块 → 嵌入 → 写入存储。没有 <c>ai.knowledge</c> Provider → <see cref="AIErrors.KnowledgeUnavailable"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IKnowledgeIngestor
{
    /// <summary>
    /// 摄入多篇文档
    /// </summary>
    /// <remarks>
    /// 逐项结果是该文档的块数（空文本为 0，且清掉旧块）。文档 ID 只有空白或有孤立的代理项时这一项是 <see cref="AIErrors.RequestInvalid"/>（ADR-0321）
    /// </remarks>
    /// <param name="requests">要摄入的文档</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、按位对应的结果：成功为写入的块数，失败为这一篇的错误</returns>
    ValueTask<IReadOnlyList<Result<int>>> IngestAsync(IReadOnlyList<KnowledgeIngestRequest> requests, CancellationToken cancellationToken);

    /// <summary>
    /// 删除文档
    /// </summary>
    /// <remarks>
    /// <paramref name="collection"/> 为空取默认集合。有一个文档 ID 有孤立的代理项即整批返回 <see cref="AIErrors.RequestInvalid"/>，不访问存储（ADR-0321）
    /// </remarks>
    /// <param name="collection">集合名；为 <see langword="null"/> 时取默认集合</param>
    /// <param name="documentIds">要删除的文档 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>整批成功为成功；ID 不合法、没有存储或存储不可达时为对应的错误</returns>
    ValueTask<Result> RemoveAsync(string? collection, IReadOnlyList<string> documentIds, CancellationToken cancellationToken);
}
