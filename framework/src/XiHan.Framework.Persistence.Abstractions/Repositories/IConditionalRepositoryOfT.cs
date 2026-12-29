// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Repositories;

/// <summary>
/// 仓储的可选能力：不取出实体，按条件更新与清除
/// </summary>
/// <remarks>
/// 应用经 <see cref="RepositoryExtensions"/> 的 <c>UpdateWhereAsync</c>、<c>PurgeWhereAsync</c> 使用，不直接调用本接口：条件是否合规由那里核对。Provider 让仓储类型一并实现它；没有实现时扩展方法返回 <see cref="PersistenceErrors.NotSupported"/>，不退回成逐行读写（RFC-0001「Provider 契约的演进」，ADR-0406）
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
[ApiLevel(Stability.Preview, "5.0")]
public interface IConditionalRepository<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 一条语句改掉满足条件的行
    /// </summary>
    /// <remarks>
    /// 在查询的条件之外加上租户、未删除与实体过滤器的条件，不可见的行改不到。算修改时在同一条语句里写修改时间、换并发戳，同一批行共用一个新戳。撞上唯一索引时数据库的异常原样抛出
    /// </remarks>
    /// <param name="query">只用其中的过滤条件与时间范围提示</param>
    /// <param name="update">要改的列与值</param>
    /// <param name="options">更新选项</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>改到的行数，没有匹配的行时为 0；只读工作单元里为 <see cref="PersistenceErrors.ReadOnly"/></returns>
    ValueTask<Result<long>> UpdateWhereAsync(EntityQuery<TEntity> query, EntityUpdate<TEntity> update, UpdateWhereOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// 一条语句物理删除满足条件的行
    /// </summary>
    /// <remarks>
    /// 不看软删除协议，已软删除的行一起删。租户与实体过滤器的条件照加，不可见的行删不掉
    /// </remarks>
    /// <param name="query">只用其中的过滤条件与时间范围提示</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删掉的行数，没有匹配的行时为 0；只读工作单元里为 <see cref="PersistenceErrors.ReadOnly"/></returns>
    ValueTask<Result<long>> PurgeWhereAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken);
}
