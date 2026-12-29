// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Repositories;

/// <summary>
/// 仓储
/// </summary>
/// <remarks>
/// 聚合的集合视图。实现按实体实现的协议维护创建时间、修改时间、租户、并发戳与软删除。可恢复失败以 <see cref="Result"/> 返回。在 Transaction 阶段之外使用（没有活动的工作单元）是装配错误，每个操作都抛出携带 <see cref="PersistenceErrors.NoActiveUnitOfWork"/> 的 <see cref="FrameworkException"/>。批量方法按 <c>spec/conventions/batch-first.md</c>：单条是批量的特例，逐项结果与入参顺序一一对应，通过校验的项一次写入，批内重复项按入参顺序逐项施加语义，空集合不触后端但仍要求活动的工作单元
/// <para>
/// 异步方法都返回 <see cref="ValueTask{TResult}"/>，与缓存、对象存储等存储契约一致（ADR-0265）：同步完成的路径（内存实现、只读工作单元拒绝写入、空集合的批量）不分配任务对象。一个返回值只能消费一次：直接等待即可；要与别的任务组合（<c>Task.WhenAll</c>）、存起来稍后等待或等待多次时，在调用点先 <c>AsTask()</c>
/// </para>
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
/// <typeparam name="TKey">标识类型</typeparam>
[ApiLevel(Stability.Stable, "5.0")]
public interface IRepository<TEntity, in TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull, IEquatable<TKey>
{
    /// <summary>
    /// 按标识查找
    /// </summary>
    /// <remarks>
    /// 已软删除或不属于当前租户的实体视为不存在
    /// </remarks>
    /// <param name="id">实体标识</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>找到的实体；不存在或不可见时没有值</returns>
    ValueTask<Maybe<TEntity>> FindAsync(TKey id, CancellationToken cancellationToken);

    /// <summary>
    /// 按标识集合查找，一次往返
    /// </summary>
    /// <remarks>
    /// 只返回存在且可见的实体，顺序按入参，缺失省略，重复标识只返回一次
    /// </remarks>
    /// <param name="ids">实体标识集合，允许重复</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>找到的实体，数量可能少于入参</returns>
    ValueTask<IReadOnlyList<TEntity>> FindManyAsync(IReadOnlyList<TKey> ids, CancellationToken cancellationToken);

    /// <summary>
    /// 查询
    /// </summary>
    /// <param name="query">过滤、排序与分页</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>满足条件的实体，不超过查询的取出条数</returns>
    ValueTask<IReadOnlyList<TEntity>> ListAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken);

    /// <summary>
    /// 计数
    /// </summary>
    /// <remarks>
    /// 忽略查询的排序与分页
    /// </remarks>
    /// <param name="query">过滤条件；排序与分页不参与</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>满足条件的实体数</returns>
    ValueTask<long> CountAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken);

    /// <summary>
    /// 新增
    /// </summary>
    /// <remarks>
    /// 标识重复返回 <see cref="PersistenceErrors.Duplicate"/>；多租户实体没有当前租户返回 <see cref="PersistenceErrors.TenantRequired"/>
    /// </remarks>
    /// <param name="entity">要新增的实体；审计字段与租户会写在它上面</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功；标识重复或缺少租户时为对应的错误</returns>
    ValueTask<Result> AddAsync(TEntity entity, CancellationToken cancellationToken);

    /// <summary>
    /// 批量新增
    /// </summary>
    /// <remarks>
    /// 逐项同 <see cref="AddAsync"/>，通过校验的项一次写入。结果与入参顺序一一对应；批内同一标识第二次返回 <see cref="PersistenceErrors.Duplicate"/>；写入阶段的失败对本次写入的全部项统一报告
    /// </remarks>
    /// <param name="entities">要新增的实体</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、按位对应的结果</returns>
    ValueTask<IReadOnlyList<Result>> AddRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken);

    /// <summary>
    /// 更新
    /// </summary>
    /// <remarks>
    /// 实体不存在返回 <see cref="PersistenceErrors.NotFound"/>；游离实例的并发戳与当前值不同返回 <see cref="PersistenceErrors.Concurrency"/>
    /// </remarks>
    /// <param name="entity">要更新的实体，可以是查出来的，也可以是按标识构造的游离实例</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功；不存在或并发冲突时为对应的错误</returns>
    ValueTask<Result> UpdateAsync(TEntity entity, CancellationToken cancellationToken);

    /// <summary>
    /// 批量更新
    /// </summary>
    /// <remarks>
    /// 逐项同 <see cref="UpdateAsync"/>，通过校验的项一次写入。结果与入参顺序一一对应；批内同一标识的游离实例第二次会因并发戳已刷新而返回 <see cref="PersistenceErrors.Concurrency"/>
    /// </remarks>
    /// <param name="entities">要更新的实体</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、按位对应的结果</returns>
    ValueTask<IReadOnlyList<Result>> UpdateRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken);

    /// <summary>
    /// 删除
    /// </summary>
    /// <remarks>
    /// 实现 <see cref="ISoftDeletable"/> 的实体改为打标。实体不存在返回 <see cref="PersistenceErrors.NotFound"/>
    /// </remarks>
    /// <param name="entity">要删除的实体</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功；不存在时为对应的错误</returns>
    ValueTask<Result> RemoveAsync(TEntity entity, CancellationToken cancellationToken);

    /// <summary>
    /// 批量删除
    /// </summary>
    /// <remarks>
    /// 逐项同 <see cref="RemoveAsync"/>，通过校验的项一次写入。结果与入参顺序一一对应；批内同一实体第二次返回 <see cref="PersistenceErrors.NotFound"/>
    /// </remarks>
    /// <param name="entities">要删除的实体</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、按位对应的结果</returns>
    ValueTask<IReadOnlyList<Result>> RemoveRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken);
}
