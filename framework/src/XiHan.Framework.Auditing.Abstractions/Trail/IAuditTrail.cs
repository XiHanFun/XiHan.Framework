// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Auditing.Abstractions.Trail;

/// <summary>
/// 审计查询（RFC-0015）
/// </summary>
/// <remarks>
/// Provider 同时实现 <c>IAuditSink</c>（写入）与本接口（读取）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IAuditTrail
{
    /// <summary>
    /// 按条件分页查询，按写入顺序升序
    /// </summary>
    /// <remarks>
    /// 不合法的查询 → <see cref="AuditingErrors.QueryInvalid"/>；存储不可达 → <see cref="AuditingErrors.TrailUnavailable"/>
    /// </remarks>
    /// <param name="query">过滤条件、页大小与续页令牌</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>一页事件与续页令牌；查询不合法或存储不可达时返回错误</returns>
    ValueTask<Result<AuditPage>> QueryAsync(AuditQuery query, CancellationToken cancellationToken);
}
