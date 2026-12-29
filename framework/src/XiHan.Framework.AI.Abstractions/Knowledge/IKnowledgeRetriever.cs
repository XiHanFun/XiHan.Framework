// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 检索：问题嵌入 → 向量搜索 → 按最低得分过滤
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public interface IKnowledgeRetriever
{
    /// <summary>
    /// 检索
    /// </summary>
    /// <param name="query">检索条件：问题文本、集合、条数与过滤</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>命中的块，按得分降序，没有命中时为空列表；失败时为对应的错误</returns>
    ValueTask<Result<IReadOnlyList<RetrievedChunk>>> RetrieveAsync(KnowledgeQuery query, CancellationToken cancellationToken);
}
