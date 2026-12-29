// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// 只实现 <see cref="IRepository{TEntity, TKey}"/> 的仓储：没有按条件写入与锁行读取，记下收到的查询
/// </summary>
/// <typeparam name="TEntity">实体类型</typeparam>
/// <param name="rows">列表与批量查找都返回的行</param>
internal class PlainRepository<TEntity>(params IReadOnlyList<TEntity> rows) : IRepository<TEntity, Guid>
    where TEntity : class, IEntity<Guid>
{
    /// <summary>
    /// 收到的查询，按先后
    /// </summary>
    public List<EntityQuery<TEntity>> Queries { get; } = [];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<TEntity>> ListAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return ValueTask.FromResult<IReadOnlyList<TEntity>>([.. rows.Take(query.Take)]);
    }

    /// <inheritdoc />
    public ValueTask<long> CountAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return ValueTask.FromResult((long)rows.Count);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<TEntity>> FindManyAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<TEntity>>([.. rows.Where(row => ids.Contains(row.Id))]);

    /// <inheritdoc />
    public ValueTask<Maybe<TEntity>> FindAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <inheritdoc />
    public ValueTask<Result> AddAsync(TEntity entity, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> AddRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <inheritdoc />
    public ValueTask<Result> UpdateAsync(TEntity entity, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> UpdateRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <inheritdoc />
    public ValueTask<Result> RemoveAsync(TEntity entity, CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> RemoveRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken) => throw new NotSupportedException();
}
