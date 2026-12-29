// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Filters;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.InMemory;

/// <summary>
/// 内存仓储
/// </summary>
/// <remarks>
/// 在活动工作单元的覆盖层上读写，按协议维护审计字段、租户与软删除。读写都复制：查找与查询交出的是副本，写入存的是调用方实例的副本，调用方在读出的实例上的修改不经仓储写回就碰不到表与覆盖层。更新沿用当前行的创建时间、租户与删除标记，软删除在当前行的副本上打标。批量方法在同一次调用里逐项进入覆盖层，提交时由工作单元校验后原子应用。只读工作单元里的写入在进入覆盖层之前以 <see cref="PersistenceErrors.ReadOnly"/> 拒绝（批量逐项都是它，空集合仍返回空列表），并把工作单元记为失败。实体过滤器（ADR-0367）在查找、查询、计数与更新、删除取行时内存判定，不满足的行视为不存在。按条件写入逐行进覆盖层，锁行读取与按条件写入都记下所依据的行对象，提交时那一行被别的工作单元换过即以 <see cref="PersistenceErrors.Concurrency"/> 失败（ADR-0406）
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
/// <typeparam name="TKey">标识类型</typeparam>
/// <param name="store">已提交数据所在的存储</param>
/// <param name="unitOfWork">本作用域的工作单元</param>
/// <param name="timeProvider">审计字段使用的时间源</param>
/// <param name="filters">本作用域的实体过滤器；应用没有登记过滤器时为 <see langword="null"/></param>
internal sealed class InMemoryRepository<TEntity, TKey>(InMemoryStore store, InMemoryUnitOfWork unitOfWork, TimeProvider timeProvider, EntityFilters? filters = null) : IRepository<TEntity, TKey>, IConditionalRepository<TEntity>, ILockingRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull, IEquatable<TKey>
{
    /// <summary>
    /// 已提交数据所在的存储
    /// </summary>
    private readonly InMemoryStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>
    /// 本作用域的工作单元
    /// </summary>
    /// <remarks>
    /// 提供覆盖层与当前租户
    /// </remarks>
    private readonly InMemoryUnitOfWork _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));

    /// <summary>
    /// 审计字段使用的时间源
    /// </summary>
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <summary>
    /// 本作用域的实体过滤器
    /// </summary>
    private readonly EntityFilters? _filters = filters;

    /// <inheritdoc />
    public async ValueTask<Maybe<TEntity>> FindAsync(TKey id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        var changes = Active.Changes<TEntity, TKey>();
        var filter = await FilterAsync(cancellationToken).ConfigureAwait(false);
        return Lookup(changes, id, out _).TryGetValue(out var entity) && IsVisible(entity, includeDeleted: false, filter) ? Maybe.Some(EntityCopy.Of(entity)) : default;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TEntity>> FindManyAsync(IReadOnlyList<TKey> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var changes = Active.Changes<TEntity, TKey>();
        var filter = await FilterAsync(cancellationToken).ConfigureAwait(false);
        var found = new List<TEntity>(ids.Count);
        var seen = new HashSet<TKey>();
        // 逐个标识：先查覆盖层再查表，不可见的省略，交出的是副本
        foreach (var id in ids)
        {
            ArgumentNullException.ThrowIfNull(id);
            // 重复标识只返回一次，顺序按入参
            if (seen.Add(id) && Lookup(changes, id, out _).TryGetValue(out var entity) && IsVisible(entity, includeDeleted: false, filter))
            {
                found.Add(EntityCopy.Of(entity));
            }
        }

        return found;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TEntity>> ListAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 用到了本实现不认识的条件即失败：不读不认识的条件，也不给出放宽了的结果（ADR-0228）
        query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure();
        _ = Active;
        IEnumerable<TEntity> items = Visible(query, await FilterAsync(cancellationToken).ConfigureAwait(false));
        // 第一项排序用 OrderBy，后续用 ThenBy 叠加，保证多级排序按声明顺序生效而不是互相覆盖
        foreach (var ordering in query.Orderings)
        {
            var key = ordering.KeySelector.Compile();
            items = items is IOrderedEnumerable<TEntity> ordered
                ? (ordering.Descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key))
                : (ordering.Descending ? items.OrderByDescending(key) : items.OrderBy(key));
        }

        // 过滤、排序、分页都在表与覆盖层自己的对象上做，只复制最终交出的那一页；不限条数时没有分页
        return (query.Unbounded ? items : items.Skip(query.Skip).Take(query.Take)).Select(EntityCopy.Of).ToList();
    }

    /// <inheritdoc />
    public async ValueTask<long> CountAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 用到了本实现不认识的条件即失败：不读不认识的条件，也不给出放宽了的结果（ADR-0228）
        query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure();
        _ = Active;
        return Visible(query, await FilterAsync(cancellationToken).ConfigureAwait(false)).LongCount();
    }

    /// <inheritdoc />
    public ValueTask<Result> AddAsync(TEntity entity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var changes = Active.Changes<TEntity, TKey>();
        return ValueTask.FromResult(PrepareWrite() is { } rejected ? rejected : Add(changes, entity, _timeProvider.GetUtcNow()));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> AddRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var changes = Active.Changes<TEntity, TKey>();
        cancellationToken.ThrowIfCancellationRequested();
        // 写入前置条件不满足（只读工作单元）：整批返回同一错误；空集合不触发拒绝
        if (entities.Count > 0 && PrepareWrite() is { } rejected)
        {
            return ValueTask.FromResult<IReadOnlyList<Result>>(Repeat(rejected, entities.Count));
        }

        var now = _timeProvider.GetUtcNow();
        var results = new Result[entities.Count];
        // 逐项进入覆盖层：前一项已写入，后一项的同键判定就能看见它，批内重复自然成为 Duplicate
        for (var index = 0; index < entities.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(entities[index]);
            results[index] = Add(changes, entities[index], now);
        }

        return ValueTask.FromResult<IReadOnlyList<Result>>(results);
    }

    /// <inheritdoc />
    public async ValueTask<Result> UpdateAsync(TEntity entity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var changes = Active.Changes<TEntity, TKey>();
        // 写入前置条件不满足（只读工作单元）：原样返回错误，覆盖层不变
        if (PrepareWrite() is { } rejected)
        {
            return rejected;
        }

        return Update(changes, entity, _timeProvider.GetUtcNow(), await FilterAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> UpdateRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var changes = Active.Changes<TEntity, TKey>();
        cancellationToken.ThrowIfCancellationRequested();
        // 写入前置条件不满足（只读工作单元）：整批返回同一错误；空集合不触发拒绝
        if (entities.Count > 0 && PrepareWrite() is { } rejected)
        {
            return Repeat(rejected, entities.Count);
        }

        var filter = entities.Count == 0 ? null : await FilterAsync(cancellationToken).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();
        var results = new Result[entities.Count];
        // 逐项更新：某一项不存在或冲突不影响其他项
        for (var index = 0; index < entities.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(entities[index]);
            results[index] = Update(changes, entities[index], now, filter);
        }

        return results;
    }

    /// <inheritdoc />
    public async ValueTask<Result> RemoveAsync(TEntity entity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var changes = Active.Changes<TEntity, TKey>();
        // 写入前置条件不满足（只读工作单元）：原样返回错误，覆盖层不变
        if (PrepareWrite() is { } rejected)
        {
            return rejected;
        }

        return Remove(changes, entity, _timeProvider.GetUtcNow(), await FilterAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> RemoveRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var changes = Active.Changes<TEntity, TKey>();
        cancellationToken.ThrowIfCancellationRequested();
        // 写入前置条件不满足（只读工作单元）：整批返回同一错误；空集合不触发拒绝
        if (entities.Count > 0 && PrepareWrite() is { } rejected)
        {
            return Repeat(rejected, entities.Count);
        }

        var filter = entities.Count == 0 ? null : await FilterAsync(cancellationToken).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();
        var results = new Result[entities.Count];
        // 逐项施加：软删除的实体打标后立即不可见，物理删除的进入删除集合，同一实体第二次就是 NotFound
        for (var index = 0; index < entities.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(entities[index]);
            results[index] = Remove(changes, entities[index], now, filter);
        }

        return results;
    }

    /// <inheritdoc />
    public async ValueTask<Result<long>> UpdateWhereAsync(EntityQuery<TEntity> query, EntityUpdate<TEntity> update, UpdateWhereOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(options);
        query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure();
        var changes = Active.Changes<TEntity, TKey>();
        // 写入前置条件不满足（只读工作单元）：原样返回错误，覆盖层不变
        if (PrepareWrite() is { } rejected)
        {
            return rejected;
        }

        // 先取全匹配的行再改：边改边枚举会把改过的行又算一遍
        var rows = Visible(query, await FilterAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var assignments = new InMemoryAssignments<TEntity>(update);
        // 同一批行共用一个修改时间与一个新戳，与关系型 Provider 的一条语句一致
        var now = _timeProvider.GetUtcNow();
        var stamp = PersistenceConventions.NewStamp();
        foreach (var row in rows)
        {
            var next = EntityCopy.Of(row);
            // 取值一律看改之前的行，写到副本上
            assignments.Apply(row, next);
            // 算修改：写修改时间、换并发戳；没有这些字段的实体跳过
            if (options.AsModification && next is IHasModificationTime modification)
            {
                modification.ModifiedAt = now;
            }

            if (options.AsModification && next is IHasConcurrencyStamp stamped)
            {
                stamped.ConcurrencyStamp = stamp;
            }

            Hold(changes, row);
            changes.Upsert(next, row);
        }

        return (long)rows.Count;
    }

    /// <inheritdoc />
    public async ValueTask<Result<long>> PurgeWhereAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure();
        var changes = Active.Changes<TEntity, TKey>();
        // 写入前置条件不满足（只读工作单元）：原样返回错误，覆盖层不变
        if (PrepareWrite() is { } rejected)
        {
            return rejected;
        }

        // 清除不看软删除：已打标的行也算匹配；先取全再删，枚举期间覆盖层不变
        var rows = Visible(query with { IncludeDeleted = true }, await FilterAsync(cancellationToken).ConfigureAwait(false)).ToList();
        foreach (var row in rows)
        {
            Hold(changes, row);
            changes.Remove(row.Id, row);
        }

        return (long)rows.Count;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TEntity>> FindManyForUpdateAsync(IReadOnlyList<TKey> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var changes = Active.Changes<TEntity, TKey>();
        // 没有要锁的：不开事务，只读工作单元里也不拒绝
        if (ids.Count == 0)
        {
            return [];
        }

        // 只读工作单元：读取没有结果可返回错误，抛出后由 Transaction 阶段转为同码结果
        if (PrepareWrite() is { } rejected)
        {
            throw new FrameworkException(rejected.Code, rejected.Message);
        }

        var filter = await FilterAsync(cancellationToken).ConfigureAwait(false);
        var found = new List<TEntity>(ids.Count);
        var seen = new HashSet<TKey>();
        foreach (var id in ids)
        {
            ArgumentNullException.ThrowIfNull(id);
            // 重复标识只返回一次，顺序按入参；不可见的省略，也不锁
            if (seen.Add(id) && Lookup(changes, id, out _).TryGetValue(out var entity) && IsVisible(entity, includeDeleted: false, filter))
            {
                Hold(changes, entity);
                found.Add(EntityCopy.Of(entity));
            }
        }

        return found;
    }

    /// <summary>
    /// 记下这次读写所依据的行，提交时它必须还是表里的那一行
    /// </summary>
    /// <remarks>
    /// 内存实现没有行锁，用提交时的核对代替：表里的行提交时整行换成新对象，对象变了就说明别的工作单元写过。已在覆盖层里的行依据的是首次写入时读到的状态，不再另记
    /// </remarks>
    /// <param name="changes">本工作单元对该实体的覆盖层</param>
    /// <param name="row">读到的行：表里的行本身，或覆盖层自己的对象</param>
    private static void Hold(InMemoryUnitOfWork.PendingChanges<TEntity, TKey> changes, TEntity row)
    {
        // 本工作单元写过的标识，读到的是覆盖层里的对象，不是表里的行
        if (!changes.Lookup(row.Id).Found)
        {
            changes.Hold(row);
        }
    }

    /// <summary>
    /// 处于活动状态的工作单元
    /// </summary>
    /// <remarks>
    /// 不活动时抛出 <see cref="PersistenceErrors.NoActiveUnitOfWork"/>，每个操作都经此校验
    /// </remarks>
    private InMemoryUnitOfWork Active => _unitOfWork.State == UnitOfWorkState.Active
        ? _unitOfWork
        : throw new FrameworkException(PersistenceErrors.NoActiveUnitOfWork, $"The unit of work is in state '{_unitOfWork.State}'; repositories must be used within the Transaction stage.");

    /// <summary>
    /// 新增一项
    /// </summary>
    /// <remarks>
    /// 重复判定不做可见性过滤（已软删除或属于其他租户的同键行同样与新键冲突），通过后写入审计字段并把副本放进覆盖层。别的工作单元在此之后提交了同一标识，由提交时的校验报告重复
    /// </remarks>
    /// <param name="changes">本工作单元对该实体的覆盖层</param>
    /// <param name="entity">要新增的实体，审计字段与租户会写在它上面</param>
    /// <param name="now">当前时刻</param>
    /// <returns>成功；标识重复或缺少租户时为对应的错误</returns>
    private Result Add(InMemoryUnitOfWork.PendingChanges<TEntity, TKey> changes, TEntity entity, DateTimeOffset now)
    {
        // 覆盖层或表里已有这个标识
        if (Lookup(changes, entity.Id, out var committed).HasValue)
        {
            return Error.Conflict(PersistenceErrors.Duplicate, PersistenceMessages.Duplicate, MessageArguments.Of(("entity", typeof(TEntity).Name), ("id", entity.Id)));
        }

        // 写入创建时间、租户与并发戳
        var applied = PersistenceConventions.ApplyOnAdd(entity, _unitOfWork.TenantId, now);
        // 多租户实体却没有当前租户：不写入
        if (applied.IsFailure)
        {
            return applied;
        }

        // 存副本：调用方之后再改手里的实例，碰不到覆盖层
        changes.Upsert(EntityCopy.Of(entity), committed);
        _unitOfWork.DomainEvents.Track(entity);
        return Result.Success();
    }

    /// <summary>
    /// 更新一项
    /// </summary>
    /// <remarks>
    /// 目标须存在且可见（含满足实体过滤器）；调用方实例的并发戳与当前值不同即冲突。之后沿用当前行的创建时间、租户与删除标记，刷新修改时间与并发戳，把副本放进覆盖层
    /// </remarks>
    /// <param name="changes">本工作单元对该实体的覆盖层</param>
    /// <param name="entity">调用方的实例，新的审计字段会写在它上面</param>
    /// <param name="now">当前时刻</param>
    /// <param name="filter">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>成功；不存在或并发冲突时为对应的错误</returns>
    private Result Update(InMemoryUnitOfWork.PendingChanges<TEntity, TKey> changes, TEntity entity, DateTimeOffset now, ISpecification<TEntity>? filter)
    {
        // 行不存在，或对当前调用不可见：都按不存在返回
        if (!Lookup(changes, entity.Id, out var committed).TryGetValue(out var current) || !IsVisible(current, includeDeleted: false, filter))
        {
            return NotFound(entity.Id);
        }

        // 调用方手里的总是副本（读出时复制过），一律比对并发戳，与 SqlSugar 实现一致
        if (current is IHasConcurrencyStamp stored && entity is IHasConcurrencyStamp incoming
            && !string.Equals(stored.ConcurrencyStamp, incoming.ConcurrencyStamp, StringComparison.Ordinal))
        {
            return Error.Conflict(PersistenceErrors.Concurrency, PersistenceMessages.StaleStamp, MessageArguments.Of(("entity", typeof(TEntity).Name), ("id", entity.Id)));
        }

        // 沿用当前行的创建时间、租户与删除标记，再写修改时间与新的并发戳
        PersistenceConventions.ApplyOnUpdate(entity, current, now);
        changes.Upsert(EntityCopy.Of(entity), committed);
        _unitOfWork.DomainEvents.Track(entity);
        return Result.Success();
    }

    /// <summary>
    /// 删除一项
    /// </summary>
    /// <remarks>
    /// 目标须存在且可见（含满足实体过滤器）。软删除在当前行的副本上打标（调用方实例上的其他改动不写入），作为一次更新进覆盖层，删除标记再同步回调用方实例；物理删除才进入覆盖层的删除集合
    /// </remarks>
    /// <param name="changes">本工作单元对该实体的覆盖层</param>
    /// <param name="entity">调用方的实例，删除标记会同步到它上面</param>
    /// <param name="now">当前时刻</param>
    /// <param name="filter">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>成功；不存在时为对应的错误</returns>
    private Result Remove(InMemoryUnitOfWork.PendingChanges<TEntity, TKey> changes, TEntity entity, DateTimeOffset now, ISpecification<TEntity>? filter)
    {
        // 行不存在，或对当前调用不可见：都按不存在返回
        if (!Lookup(changes, entity.Id, out var committed).TryGetValue(out var current) || !IsVisible(current, includeDeleted: false, filter))
        {
            return NotFound(entity.Id);
        }

        // 在当前行的副本上打标，调用方对实例的其他改动不会混进来
        var tombstone = EntityCopy.Of(current);
        // 支持软删除：当作一次更新放进覆盖层
        if (PersistenceConventions.TrySoftDelete(tombstone, now))
        {
            changes.Upsert(tombstone, committed);
            // 把删除标记与删除时间同步回调用方的实例
            if (tombstone is ISoftDeletable marked && entity is ISoftDeletable target)
            {
                target.IsDeleted = marked.IsDeleted;
                target.DeletedAt = marked.DeletedAt;
            }
        }
        else
        {
            // 不支持软删除：记进删除集合，提交时真正移除
            changes.Remove(entity.Id, committed);
        }

        _unitOfWork.DomainEvents.Track(entity);
        return Result.Success();
    }

    /// <summary>
    /// 写入前：拒绝只读、记下事务已开启
    /// </summary>
    /// <remarks>
    /// 只读时返回 <see cref="PersistenceErrors.ReadOnly"/> 并把工作单元记为失败（处理器忽略这次失败而返回成功时，提交返回同一错误）；可写时把工作单元记为已开事务（<see cref="IUnitOfWork.HasTransaction"/>）并返回 <see langword="null"/>。在进入覆盖层之前判定，只读工作单元的覆盖层始终为空
    /// </remarks>
    /// <returns>可以写入时为 <see langword="null"/>；只读工作单元里为只读错误</returns>
    private Error? PrepareWrite()
    {
        if (!_unitOfWork.IsReadOnly)
        {
            // 可写：从这次写入调用起覆盖层可能有未提交的变更，与关系型 Provider 写入前开事务同一时机，不论这次写入的结果
            _unitOfWork.EnsureTransaction();
            return null;
        }

        // 只读工作单元：拒绝写入，并记为失败，之后提交也返回这个错误
        var error = Error.Unexpected(PersistenceErrors.ReadOnly, PersistenceMessages.ReadOnly);
        _unitOfWork.Fail(error);
        return error;
    }

    /// <summary>
    /// 同一结果给每一项
    /// </summary>
    /// <param name="result">每一项都要给的结果</param>
    /// <param name="count">项数</param>
    /// <returns>长度为 <paramref name="count"/> 的结果数组</returns>
    private static Result[] Repeat(Result result, int count)
    {
        var results = new Result[count];
        Array.Fill(results, result);
        return results;
    }

    /// <summary>
    /// 构造实体不存在的错误
    /// </summary>
    /// <param name="id">没有找到的标识</param>
    /// <returns>实体不存在的错误，带实体名与标识</returns>
    private static Error NotFound(TKey id) => Error.NotFound(PersistenceErrors.NotFound, PersistenceMessages.NotFound, MessageArguments.Of(("entity", typeof(TEntity).Name), ("id", id)));

    /// <summary>
    /// 先查覆盖层，再查表
    /// </summary>
    /// <remarks>
    /// 覆盖层标记为删除的视为不存在。返回的是覆盖层或表自己的对象，只用于判定，交给调用方之前必须复制。<paramref name="committed"/> 是从表里读到的行（标识已在覆盖层里时为 <see langword="null"/>）：写入以它为依据，提交时据此校验
    /// </remarks>
    /// <param name="changes">本工作单元对该实体的覆盖层</param>
    /// <param name="id">实体标识</param>
    /// <param name="committed">从表里读到的已提交行；标识已在覆盖层里或表里没有时为 <see langword="null"/></param>
    /// <returns>本工作单元看到的当前行；没有或已标记删除时没有值</returns>
    private Maybe<TEntity> Lookup(InMemoryUnitOfWork.PendingChanges<TEntity, TKey> changes, TKey id, out TEntity? committed)
    {
        var (found, removed, pending) = changes.Lookup(id);
        // 本工作单元写过这个标识：以覆盖层为准，不再看表
        if (found)
        {
            committed = null;
            return removed ? default : Maybe.From(pending);
        }

        // 没写过：取已提交的行，同时交给调用方作为提交时校验的依据
        committed = _store.Table<TEntity, TKey>().Row(id);
        return Maybe.From(committed);
    }

    /// <summary>
    /// 把覆盖层合并到表的行上，再施加可见性与查询过滤
    /// </summary>
    /// <remarks>
    /// 排序与分页由调用方处理。返回的是覆盖层与表自己的对象
    /// </remarks>
    /// <param name="query">查询，取其中的过滤条件与是否包含已软删除</param>
    /// <param name="filter">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>满足条件的行，边枚举边过滤</returns>
    private IEnumerable<TEntity> Visible(EntityQuery<TEntity> query, ISpecification<TEntity>? filter)
    {
        var items = Active.Changes<TEntity, TKey>().Overlay(_store.Table<TEntity, TKey>().Rows())
            .Where(entity => IsVisible(entity, query.IncludeDeleted, filter));
        return query.Filter is null ? items : items.Where(query.Filter.IsSatisfiedBy);
    }

    /// <summary>
    /// 实体是否对当前调用可见
    /// </summary>
    /// <remarks>
    /// 租户必须匹配，除非显式包含、已软删除的不可见，还要满足实体过滤器；<c>IncludeDeleted</c> 不放开过滤器
    /// </remarks>
    /// <param name="entity">要判定的实体</param>
    /// <param name="includeDeleted">为真时已软删除的也算可见</param>
    /// <param name="filter">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>可见为真</returns>
    private bool IsVisible(TEntity entity, bool includeDeleted, ISpecification<TEntity>? filter)
        => PersistenceConventions.IsVisibleTo(entity, _unitOfWork.TenantId) && (includeDeleted || !PersistenceConventions.IsDeleted(entity)) && (filter is null || filter.IsSatisfiedBy(entity));

    /// <summary>
    /// 本实体当前生效的过滤条件
    /// </summary>
    /// <remarks>
    /// 没有登记过滤器或都不限制时为 <see langword="null"/>
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>合并后的过滤条件；不限制时为 <see langword="null"/></returns>
    private ValueTask<ISpecification<TEntity>?> FilterAsync(CancellationToken cancellationToken)
        => _filters is null ? ValueTask.FromResult<ISpecification<TEntity>?>(null) : _filters.CriteriaAsync<TEntity>(cancellationToken);
}
