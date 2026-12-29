// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Repositories;

/// <summary>
/// 仓储的可选能力：先锁住行再读
/// </summary>
/// <remarks>
/// 应用经 <see cref="RepositoryExtensions"/> 的 <c>FindForUpdateAsync</c>、<c>FindManyForUpdateAsync</c> 使用。Provider 让仓储类型一并实现它；没有实现时扩展方法抛出携带 <see cref="PersistenceErrors.NotSupported"/> 的 <see cref="FrameworkException"/>（RFC-0001「Provider 契约的演进」，ADR-0406）
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
/// <typeparam name="TKey">标识类型</typeparam>
[ApiLevel(Stability.Preview, "5.0")]
public interface ILockingRepository<TEntity, in TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull, IEquatable<TKey>
{
    /// <summary>
    /// 锁住这些行再读
    /// </summary>
    /// <remarks>
    /// 读到的是锁住之后的最新值，到工作单元结束之前别的工作单元改不了它们。关系型 Provider 一经调用即开启数据库事务；内存实现不排队，后提交的一方以并发冲突结束。只读工作单元里抛出携带 <see cref="PersistenceErrors.ReadOnly"/> 的 <see cref="FrameworkException"/>
    /// </remarks>
    /// <param name="ids">实体标识，允许重复；为空时不触后端、不开事务</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>存在且可见的实体，顺序按入参；重复的标识只返回一次</returns>
    ValueTask<IReadOnlyList<TEntity>> FindManyForUpdateAsync(IReadOnlyList<TKey> ids, CancellationToken cancellationToken);
}
