// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Filters;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.EntityFrameworkCore;

/// <summary>
/// EF Core 仓储
/// </summary>
/// <remarks>
/// 读在活动工作单元内进行，首次写入开启事务，每次写入立即保存（读己之写），按协议维护审计字段、租户与软删除。更新与删除时创建时间、租户与删除标记回到跟踪实例的原值（调用方改了也不生效）。新增撞上主键约束（检查之后别的事务提交了同一标识）时，<c>SaveChanges</c> 已回到自动建的保存点，在同一事务里核对标识确已存在就按标识重复报告；新增、更新与软删除撞上唯一索引（实体声明的 <c>[EntityIndex(IsUnique = true)]</c> 或模型里别的唯一索引）时同样在保存点之后核对，按唯一键重复报告；两种情况工作单元随后都只能回滚。批量方法用一次 <c>IN</c> 查询取回目标行、逐项校验后一次 <c>SaveChanges</c>。实体过滤器（ADR-0367）在查询上翻译成 SQL，对已跟踪的实体在内存里判定：读取看当前值，写入路径看存储的原值。按条件写入用 <c>ExecuteUpdate</c> 与 <c>ExecuteDelete</c>，锁行读取先用一条不改值的更新占住行再读（ADR-0406）
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
/// <typeparam name="TKey">标识类型</typeparam>
/// <param name="unitOfWork">本作用域的工作单元</param>
/// <param name="timeProvider">审计字段使用的时间源</param>
/// <param name="filters">本作用域的实体过滤器；应用没有登记过滤器时为 <see langword="null"/></param>
internal sealed class EntityFrameworkCoreRepository<TEntity, TKey>(EntityFrameworkCoreUnitOfWork unitOfWork, TimeProvider timeProvider, EntityFilters? filters = null) : IRepository<TEntity, TKey>, IConditionalRepository<TEntity>, ILockingRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull, IEquatable<TKey>
{
    /// <summary>
    /// 实体是否实现 <see cref="ISoftDeletable"/>
    /// </summary>
    /// <remarks>
    /// 按闭合泛型只判断一次，查询过滤据此决定是否追加删除标记条件
    /// </remarks>
    private static readonly bool _isSoftDeletable = typeof(ISoftDeletable).IsAssignableFrom(typeof(TEntity));

    /// <summary>
    /// 实体是否实现 <see cref="IMultiTenant"/>
    /// </summary>
    /// <remarks>
    /// 按闭合泛型只判断一次，查询过滤据此决定是否追加租户条件
    /// </remarks>
    private static readonly bool _isMultiTenant = typeof(IMultiTenant).IsAssignableFrom(typeof(TEntity));

    /// <summary>
    /// 实体是否实现 <see cref="IHasCreationTime"/>
    /// </summary>
    /// <remarks>
    /// 按闭合泛型只判断一次，更新时据此决定是否把创建时间恢复为原值
    /// </remarks>
    private static readonly bool _hasCreationTime = typeof(IHasCreationTime).IsAssignableFrom(typeof(TEntity));

    /// <summary>
    /// 实体是否实现 <see cref="IHasModificationTime"/>
    /// </summary>
    /// <remarks>
    /// 按闭合泛型只判断一次，按条件更新时据此决定是否写修改时间
    /// </remarks>
    private static readonly bool _hasModificationTime = typeof(IHasModificationTime).IsAssignableFrom(typeof(TEntity));

    /// <summary>
    /// 实体是否实现 <see cref="IHasConcurrencyStamp"/>
    /// </summary>
    /// <remarks>
    /// 按闭合泛型只判断一次，按条件更新时据此决定是否换戳，锁行时据此选列
    /// </remarks>
    private static readonly bool _hasConcurrencyStamp = typeof(IHasConcurrencyStamp).IsAssignableFrom(typeof(TEntity));

    /// <summary>
    /// <see cref="KeepValue{TProperty}"/> 的泛型定义
    /// </summary>
    private static readonly MethodInfo _keepValue = ((Action<UpdateSettersBuilder<TEntity>, string>)KeepValue<object>).Method.GetGenericMethodDefinition();

    /// <summary>
    /// 本作用域的工作单元
    /// </summary>
    /// <remarks>
    /// 提供 DbContext、事务与当前租户
    /// </remarks>
    private readonly EntityFrameworkCoreUnitOfWork _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));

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
        // DbSet.FindAsync 先查变更跟踪器再查数据库，天然读己之写；可见性在内存里判定，与查询路径的过滤保持一致
        var entity = await Set.FindAsync([id], cancellationToken).ConfigureAwait(false);
        return entity is not null && IsVisible(entity, includeDeleted: false, await FilterAsync(cancellationToken).ConfigureAwait(false)) ? Maybe.Some(entity) : default;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TEntity>> FindManyAsync(IReadOnlyList<TKey> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        // 取一次 Context 只为校验：没有活动工作单元时空集合也照样抛出
        _ = Context;
        // 空集合：不必查库
        if (ids.Count == 0)
        {
            return [];
        }

        // 去重后一次查回全部行，再在内存里判定可见性
        var distinct = Distinct(ids);
        var rows = await LoadAsync(distinct, cancellationToken).ConfigureAwait(false);
        var filter = await FilterAsync(cancellationToken).ConfigureAwait(false);
        var found = new List<TEntity>(distinct.Count);
        // 按入参顺序收集；不存在、已软删除、别的租户或被过滤器挡住的省略
        foreach (var id in distinct)
        {
            if (rows.TryGetValue(id, out var entity) && IsVisible(entity, includeDeleted: false, filter))
            {
                found.Add(entity);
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
        var source = Filtered(query, await FilterAsync(cancellationToken).ConfigureAwait(false));
        // 第一项排序用 OrderBy，后续用 ThenBy 叠加，保证多级排序按声明顺序翻译成 SQL
        IOrderedQueryable<TEntity>? ordered = null;
        foreach (var ordering in query.Orderings)
        {
            ordered = ordered is null
                ? (ordering.Descending ? source.OrderByDescending(ordering.KeySelector) : source.OrderBy(ordering.KeySelector))
                : (ordering.Descending ? ordered.ThenByDescending(ordering.KeySelector) : ordered.ThenBy(ordering.KeySelector));
        }

        IQueryable<TEntity> rows = ordered ?? source;
        // 不限条数时不加分页，一次取回全部
        return await (query.Unbounded ? rows : rows.Skip(query.Skip).Take(query.Take)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<long> CountAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 用到了本实现不认识的条件即失败：不读不认识的条件，也不给出放宽了的结果（ADR-0228）
        query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure();
        return await Filtered(query, await FilterAsync(cancellationToken).ConfigureAwait(false)).LongCountAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<Result> AddAsync(TEntity entity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        // 写入前置条件不满足（只读工作单元）：原样返回错误，不碰数据库
        if (await PrepareWriteAsync(cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            return rejected;
        }

        // 已存在的行（含已软删除、其他租户）都与新键冲突
        if (await Set.FindAsync([entity.Id], cancellationToken).ConfigureAwait(false) is not null)
        {
            return Duplicate(entity.Id);
        }

        // 写入创建时间、租户与并发戳
        var applied = PersistenceConventions.ApplyOnAdd(entity, _unitOfWork.TenantId, _timeProvider.GetUtcNow());
        // 多租户实体却没有当前租户：不写入
        if (applied.IsFailure)
        {
            return applied;
        }

        // 立即保存：同一工作单元内后续的 Find 与查询都能看到新行，事务提交前对其他连接不可见
        Set.Add(entity);
        if (await SaveAddedAsync([entity], cancellationToken).ConfigureAwait(false) is { } duplicate)
        {
            return duplicate;
        }

        // 写入成功才登记聚合，它的领域事件在提交前派发
        _unitOfWork.DomainEvents.Track(entity);
        return Result.Success();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> AddRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entities);
        _ = Context;
        // 空集合：没有要写的，也不开事务
        if (entities.Count == 0)
        {
            return [];
        }

        // 写入前置条件不满足：整批返回同一错误
        if (await PrepareWriteAsync(cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            return Repeat(rejected, entities.Count);
        }

        // 一次 IN 查询拿到库里已存在的标识（含已软删除、其他租户）；之后每个通过校验的项把标识加进同一集合，批内重复就能被看见
        var taken = (await LoadAsync(Distinct(entities.Select(static e => e.Id)), cancellationToken).ConfigureAwait(false)).Keys.ToHashSet();
        var now = _timeProvider.GetUtcNow();
        var results = new Result[entities.Count];
        var pending = new List<int>(entities.Count);
        // 逐项校验：通过的记下位置，不通过的当场给出该项的错误，不影响其他项
        for (var index = 0; index < entities.Count; index++)
        {
            var entity = entities[index];
            ArgumentNullException.ThrowIfNull(entity);
            // 标识已被库里的行或批内前面的项占用
            if (taken.Contains(entity.Id))
            {
                results[index] = Duplicate(entity.Id);
                continue;
            }

            var applied = PersistenceConventions.ApplyOnAdd(entity, _unitOfWork.TenantId, now);
            // 多租户实体却没有当前租户：该项不写入
            if (applied.IsFailure)
            {
                results[index] = applied;
                continue;
            }

            taken.Add(entity.Id);
            pending.Add(index);
        }

        // 没有一项通过校验：不必保存
        if (pending.Count == 0)
        {
            return results;
        }

        // 通过校验的项一次写入：写入阶段的失败对这些项统一报告
        var added = pending.Select(index => entities[index]).ToList();
        Set.AddRange(added);
        Result saved = await SaveAddedAsync(added, cancellationToken).ConfigureAwait(false) is { } duplicate ? duplicate : Result.Success();
        foreach (var index in pending)
        {
            results[index] = saved;
            // 写入成功才登记聚合，它的领域事件在提交前派发
            if (saved.IsSuccess)
            {
                _unitOfWork.DomainEvents.Track(entities[index]);
            }
        }

        return results;
    }

    /// <inheritdoc />
    public async ValueTask<Result> UpdateAsync(TEntity entity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        // 写入前置条件不满足（只读工作单元）：原样返回错误，不碰数据库
        if (await PrepareWriteAsync(cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            return rejected;
        }

        // 取当前行：先看跟踪器再查库
        var existing = await Set.FindAsync([entity.Id], cancellationToken).ConfigureAwait(false);
        // 行不存在，或对当前调用不可见：都按不存在返回，不透露别的租户有没有这一行
        if (existing is null || !IsStoredVisible(existing, await FilterAsync(cancellationToken).ConfigureAwait(false)))
        {
            return NotFound(entity.Id);
        }

        // 把改动准备到跟踪实例上；游离实例的并发戳已过期时返回冲突
        if (Stage(existing, entity, _timeProvider.GetUtcNow()) is { } conflict)
        {
            return conflict;
        }

        var saved = await SaveAsync([existing], cancellationToken).ConfigureAwait(false);
        // 审计字段写在跟踪实例上，保存成功后同步回调用方的游离实例，让它拿到新的修改时间与并发戳
        if (saved.IsSuccess)
        {
            if (!ReferenceEquals(existing, entity))
            {
                CopyAuditBack(existing, entity);
            }

            // 调用方的实例持有领域事件；登记它而不是跟踪的当前行
            _unitOfWork.DomainEvents.Track(entity);
        }

        return saved;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> UpdateRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entities);
        _ = Context;
        // 空集合：没有要写的，也不开事务
        if (entities.Count == 0)
        {
            return [];
        }

        // 写入前置条件不满足：整批返回同一错误
        if (await PrepareWriteAsync(cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            return Repeat(rejected, entities.Count);
        }

        // 一次 IN 查询把目标行装进跟踪器（已跟踪的按标识解析为同一实例），之后逐项比对并发戳、复制值、刷新审计字段
        var rows = await LoadAsync(Distinct(entities.Select(static e => e.Id)), cancellationToken).ConfigureAwait(false);
        var filter = await FilterAsync(cancellationToken).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();
        var results = new Result[entities.Count];
        var pending = new List<(int Index, TEntity Existing)>(entities.Count);
        for (var index = 0; index < entities.Count; index++)
        {
            var entity = entities[index];
            ArgumentNullException.ThrowIfNull(entity);
            // 行不存在或不可见：该项按不存在返回，不影响其他项
            if (!rows.TryGetValue(entity.Id, out var existing) || !IsStoredVisible(existing, filter))
            {
                results[index] = NotFound(entity.Id);
                continue;
            }

            // 前一项已刷新跟踪实例的并发戳：同一标识的第二个游离实例在这里因戳过期而冲突
            if (Stage(existing, entity, now) is { } conflict)
            {
                results[index] = conflict;
                continue;
            }

            pending.Add((index, existing));
        }

        // 没有一项通过校验：不必保存
        if (pending.Count == 0)
        {
            return results;
        }

        // 通过校验的项一次保存：成功或失败对这些项统一报告
        var saved = await SaveAsync(pending.ConvertAll(static p => p.Existing), cancellationToken).ConfigureAwait(false);
        foreach (var (index, existing) in pending)
        {
            results[index] = saved;
            // 写入成功：把新的审计字段同步回游离实例，并登记它的领域事件
            if (saved.IsSuccess)
            {
                if (!ReferenceEquals(existing, entities[index]))
                {
                    CopyAuditBack(existing, entities[index]);
                }

                _unitOfWork.DomainEvents.Track(entities[index]);
            }
        }

        return results;
    }

    /// <inheritdoc />
    public async ValueTask<Result> RemoveAsync(TEntity entity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        // 写入前置条件不满足（只读工作单元）：原样返回错误，不碰数据库
        if (await PrepareWriteAsync(cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            return rejected;
        }

        // 取当前行：先看跟踪器再查库
        var existing = await Set.FindAsync([entity.Id], cancellationToken).ConfigureAwait(false);
        // 行不存在，或对当前调用不可见：都按不存在返回
        if (existing is null || !IsStoredVisible(existing, await FilterAsync(cancellationToken).ConfigureAwait(false)))
        {
            return NotFound(entity.Id);
        }

        // 支持软删除的只打标，否则标为删除；真正写库在下面的保存
        StageRemoval(existing, _timeProvider.GetUtcNow());
        var saved = await SaveAsync([existing], cancellationToken).ConfigureAwait(false);
        // 写入成功：把删除标记等同步回游离实例
        if (saved.IsSuccess)
        {
            if (!ReferenceEquals(existing, entity))
            {
                CopyAuditBack(existing, entity);
            }

            // 调用方的实例持有领域事件；登记它而不是跟踪的当前行
            _unitOfWork.DomainEvents.Track(entity);
        }

        return saved;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> RemoveRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entities);
        _ = Context;
        // 空集合：没有要写的，也不开事务
        if (entities.Count == 0)
        {
            return [];
        }

        // 写入前置条件不满足：整批返回同一错误
        if (await PrepareWriteAsync(cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            return Repeat(rejected, entities.Count);
        }

        // 一次查回目标行，之后逐项判定与打标，最后一次保存
        var rows = await LoadAsync(Distinct(entities.Select(static e => e.Id)), cancellationToken).ConfigureAwait(false);
        var filter = await FilterAsync(cancellationToken).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();
        var results = new Result[entities.Count];
        var pending = new List<(int Index, TEntity Existing)>(entities.Count);
        // 可见性按原值判定，批内打过标、标过删除的行在保存前仍判为可见：用已删除集合让同一实体第二次成为 NotFound
        var removed = new HashSet<TKey>();
        for (var index = 0; index < entities.Count; index++)
        {
            var entity = entities[index];
            ArgumentNullException.ThrowIfNull(entity);
            // 行不存在、不可见，或批内已经删过一次：该项按不存在返回
            if (!rows.TryGetValue(entity.Id, out var existing) || !IsStoredVisible(existing, filter) || !removed.Add(entity.Id))
            {
                results[index] = NotFound(entity.Id);
                continue;
            }

            StageRemoval(existing, now);
            pending.Add((index, existing));
        }

        // 没有一项通过校验：不必保存
        if (pending.Count == 0)
        {
            return results;
        }

        var saved = await SaveAsync(pending.ConvertAll(static p => p.Existing), cancellationToken).ConfigureAwait(false);
        foreach (var (index, existing) in pending)
        {
            results[index] = saved;
            // 写入成功：把删除标记等同步回游离实例，并登记它的领域事件
            if (saved.IsSuccess)
            {
                if (!ReferenceEquals(existing, entities[index]))
                {
                    CopyAuditBack(existing, entities[index]);
                }

                _unitOfWork.DomainEvents.Track(entities[index]);
            }
        }

        return results;
    }

    /// <inheritdoc />
    public async ValueTask<Result<long>> UpdateWhereAsync(EntityQuery<TEntity> query, EntityUpdate<TEntity> update, UpdateWhereOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(options);
        // 用到了本实现不认识的条件即失败：放宽了条件会多改行（ADR-0228）
        query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure();
        // 写入前置条件不满足（只读工作单元）：原样返回错误，不碰数据库
        if (await PrepareWriteAsync(cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            return rejected;
        }

        // 语句绕过跟踪器直接发给数据库：先把跟踪器里还没保存的改动写进去，条件才看得到它们
        if (await FlushAsync(cancellationToken).ConfigureAwait(false) is { } failed)
        {
            return failed;
        }

        var target = Filtered(query, await FilterAsync(cancellationToken).ConfigureAwait(false));
        var now = _timeProvider.GetUtcNow();
        var changed = await target.ExecuteUpdateAsync(setters =>
        {
            update.Accept(new EntityUpdateSetters<TEntity>(setters));
            // 算修改：同一条语句里写修改时间、换并发戳，这批行共用一个新戳
            if (options.AsModification && _hasModificationTime)
            {
                setters.SetProperty(static e => EF.Property<DateTimeOffset?>(e, nameof(IHasModificationTime.ModifiedAt)), _ => now);
            }

            if (options.AsModification && _hasConcurrencyStamp)
            {
                var stamp = PersistenceConventions.NewStamp();
                setters.SetProperty(static e => EF.Property<string>(e, nameof(IHasConcurrencyStamp.ConcurrencyStamp)), _ => stamp);
            }
        }, cancellationToken).ConfigureAwait(false);
        Forget(changed);
        return (long)changed;
    }

    /// <inheritdoc />
    public async ValueTask<Result<long>> PurgeWhereAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 用到了本实现不认识的条件即失败：放宽了条件会多删行（ADR-0228）
        query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure();
        // 写入前置条件不满足（只读工作单元）：原样返回错误，不碰数据库
        if (await PrepareWriteAsync(cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            return rejected;
        }

        // 同按条件更新：先保存跟踪器里的改动
        if (await FlushAsync(cancellationToken).ConfigureAwait(false) is { } failed)
        {
            return failed;
        }

        // 清除不看软删除：已打标的行也算匹配
        var target = Filtered(query with { IncludeDeleted = true }, await FilterAsync(cancellationToken).ConfigureAwait(false));
        var purged = await target.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        Forget(purged);
        return (long)purged;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TEntity>> FindManyForUpdateAsync(IReadOnlyList<TKey> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        _ = Context;
        // 没有要锁的：不开事务，只读工作单元里也不拒绝
        if (ids.Count == 0)
        {
            return [];
        }

        // 只读工作单元：读取没有结果可返回错误，抛出后由 Transaction 阶段转为同码结果
        if (await PrepareWriteAsync(cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            throw new FrameworkException(rejected.Code, rejected.Message);
        }

        // 跟踪器里的改动保存时撞上了别人的写入：同样只能抛出
        if (await FlushAsync(cancellationToken).ConfigureAwait(false) is { } failed)
        {
            throw new FrameworkException(failed.Code, failed.Message);
        }

        var distinct = Distinct(ids);
        var target = Visible(includeDeleted: false, await FilterAsync(cancellationToken).ConfigureAwait(false)).Where(e => distinct.Contains(EF.Property<TKey>(e, nameof(IEntity<TKey>.Id))));
        // 第一步：把一列设成它自己。各数据库的锁行写法不同，更新占住行直到事务结束却是都一样的；别的工作单元占着时在这里等
        var locked = await target.ExecuteUpdateAsync(LockColumn, cancellationToken).ConfigureAwait(false);
        // 第二步：移出跟踪再查，读到的才是锁住之后的值，而不是跟踪器里先前读出的
        Forget(locked);
        var rows = locked == 0 ? [] : await target.ToDictionaryAsync(static e => e.Id, cancellationToken).ConfigureAwait(false);
        var found = new List<TEntity>(rows.Count);
        // 按入参顺序收集，不存在或不可见的省略
        foreach (var id in distinct)
        {
            if (rows.TryGetValue(id, out var entity))
            {
                found.Add(entity);
            }
        }

        return found;
    }

    /// <summary>
    /// 把跟踪器里还没保存的改动写进数据库
    /// </summary>
    /// <remarks>
    /// 仓储每次写入都已保存，剩下的只有调用方直接改在跟踪实例上的；提交时本来也会写入，这里提前
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>没有要保存的或保存成功时为 <see langword="null"/>；并发冲突或唯一键重复时为对应的错误</returns>
    private async ValueTask<Error?> FlushAsync(CancellationToken cancellationToken)
    {
        // 没有残余改动是常态：不必保存
        if (!_unitOfWork.StageLeftovers())
        {
            return null;
        }

        var written = Context.ChangeTracker.Entries<TEntity>().Where(static entry => entry.State is not EntityState.Unchanged).Select(static entry => entry.Entity).ToList();
        return (await SaveAsync(written, cancellationToken).ConfigureAwait(false)).Error;
    }

    /// <summary>
    /// 语句改过或删过行之后，把这种实体全部移出跟踪
    /// </summary>
    /// <remarks>
    /// 语句绕过跟踪器，跟踪器不知道哪些行变了：留着的话之后的查找拿到的还是旧值。调用方手里的实例随之成为游离实例，再更新时按并发戳核对
    /// </remarks>
    /// <param name="affected">语句影响的行数；一行都没影响时跟踪器里的仍是最新值，不动</param>
    private void Forget(int affected)
    {
        if (affected > 0)
        {
            Detach([.. Context.ChangeTracker.Entries<TEntity>().Select(static entry => entry.Entity)]);
        }
    }

    /// <summary>
    /// 锁行用的赋值：一列设成它自己
    /// </summary>
    /// <remarks>
    /// 有并发戳的用并发戳；没有的取第一个不由数据库生成的普通列；只有主键的实体用主键
    /// </remarks>
    /// <param name="setters">正在拼的更新</param>
    private void LockColumn(UpdateSettersBuilder<TEntity> setters)
    {
        // 常见情形不走反射
        if (_hasConcurrencyStamp)
        {
            KeepValue<string>(setters, nameof(IHasConcurrencyStamp.ConcurrencyStamp));
            return;
        }

        // 列的类型只有模型知道，按它闭合泛型方法
        var entityType = Set.EntityType;
        var property = entityType.GetProperties().FirstOrDefault(static p => !p.IsPrimaryKey() && p.ValueGenerated == ValueGenerated.Never && p.GetComputedColumnSql() is null)
            ?? entityType.FindProperty(nameof(IEntity<TKey>.Id))!;
        _keepValue.MakeGenericMethod(property.ClrType).Invoke(null, [setters, property.Name]);
    }

    /// <summary>
    /// 把一列设成它自己
    /// </summary>
    /// <typeparam name="TProperty">列的类型</typeparam>
    /// <param name="setters">正在拼的更新</param>
    /// <param name="name">属性名</param>
    private static void KeepValue<TProperty>(UpdateSettersBuilder<TEntity> setters, string name)
        => setters.SetProperty(e => EF.Property<TProperty>(e, name), e => EF.Property<TProperty>(e, name));

    /// <summary>
    /// 活动工作单元的 DbContext
    /// </summary>
    /// <remarks>
    /// 工作单元不活动时抛出 <see cref="PersistenceErrors.NoActiveUnitOfWork"/>，实体的落点与工作单元的连接不一致时抛出落点错误（见 <see cref="EntityFrameworkCoreUnitOfWork.ContextFor"/>），每个操作都经此校验
    /// </remarks>
    private DbContext Context => _unitOfWork.State == UnitOfWorkState.Active
        ? _unitOfWork.ContextFor(typeof(TEntity))
        : throw new FrameworkException(PersistenceErrors.NoActiveUnitOfWork, $"The unit of work is in state '{_unitOfWork.State}'; repositories must be used within the Transaction stage.");

    /// <summary>
    /// 实体对应的 DbSet
    /// </summary>
    private DbSet<TEntity> Set => Context.Set<TEntity>();

    /// <summary>
    /// 构造实体不存在的错误
    /// </summary>
    /// <param name="id">没有找到的标识</param>
    /// <returns>实体不存在的错误，带实体名与标识</returns>
    private static Error NotFound(TKey id) => Error.NotFound(PersistenceErrors.NotFound, PersistenceMessages.NotFound, MessageArguments.Of(("entity", typeof(TEntity).Name), ("id", id)));

    /// <summary>
    /// 构造标识重复的错误
    /// </summary>
    /// <param name="id">重复的标识</param>
    /// <returns>标识重复的错误，带实体名与标识</returns>
    private static Error Duplicate(TKey id) => Error.Conflict(PersistenceErrors.Duplicate, PersistenceMessages.Duplicate, MessageArguments.Of(("entity", typeof(TEntity).Name), ("id", id)));

    /// <summary>
    /// 构造唯一键重复的错误
    /// </summary>
    /// <param name="index">撞上的唯一索引名</param>
    /// <returns>唯一键重复的错误，带实体名与索引名</returns>
    private static Error UniqueKeyConflict(string index) => Error.Conflict(PersistenceErrors.UniqueKeyConflict, PersistenceMessages.UniqueKeyConflict, MessageArguments.Of(("entity", typeof(TEntity).Name), ("index", index)));

    /// <summary>
    /// 同一结果重复给每一项（写入前置条件不满足时整批同一错误）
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
    /// 去重并保持首次出现的顺序
    /// </summary>
    /// <param name="ids">标识集合，允许重复，不允许有 <see langword="null"/></param>
    /// <returns>去重后的标识</returns>
    private static List<TKey> Distinct(IEnumerable<TKey> ids)
    {
        var seen = new HashSet<TKey>();
        var distinct = new List<TKey>();
        foreach (var id in ids)
        {
            ArgumentNullException.ThrowIfNull(id);
            // 集合里还没有它才收进结果
            if (seen.Add(id))
            {
                distinct.Add(id);
            }
        }

        return distinct;
    }

    /// <summary>
    /// 一次 <c>IN</c> 查询取回这些标识对应的行
    /// </summary>
    /// <remarks>
    /// 不做可见性过滤，与 <see cref="FindAsync"/> 一样在内存里判定。按标识索引。已跟踪的行由 EF 解析为同一实例
    /// </remarks>
    /// <param name="ids">去重后的标识</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>标识到行的映射；库里没有的标识不在其中</returns>
    private async Task<Dictionary<TKey, TEntity>> LoadAsync(List<TKey> ids, CancellationToken cancellationToken)
    {
        // 用 EF.Property 按名字访问主键列，表达式树里不需要把 TEntity 转成接口；标识列表作为参数翻译成 IN
        var rows = await Set.Where(e => ids.Contains(EF.Property<TKey>(e, nameof(IEntity<TKey>.Id)))).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(static e => e.Id);
    }

    /// <summary>
    /// 在跟踪实例上准备一次更新
    /// </summary>
    /// <remarks>
    /// 传入的是跟踪实例时直接改它；否则先比对并发戳（不同即返回冲突），再把值复制到跟踪实例。之后创建时间、租户与删除标记回到原值，最后刷新审计字段
    /// </remarks>
    /// <param name="existing">跟踪实例，代表存储里的当前行</param>
    /// <param name="entity">调用方传入的实例，可能就是跟踪实例</param>
    /// <param name="now">当前时刻</param>
    /// <returns>可以保存时为 <see langword="null"/>；并发戳已过期时为冲突错误</returns>
    private Error? Stage(TEntity existing, TEntity entity, DateTimeOffset now)
    {
        var entry = Context.Entry(existing);
        // 传入的是游离实例：先核对并发戳，再把它的值整体复制过来
        if (!ReferenceEquals(existing, entity))
        {
            // 两边的并发戳不同：调用方读出之后这一行已被别人改过
            if (existing is IHasConcurrencyStamp current && entity is IHasConcurrencyStamp incoming
                && !string.Equals(current.ConcurrencyStamp, incoming.ConcurrencyStamp, StringComparison.Ordinal))
            {
                return Error.Conflict(PersistenceErrors.Concurrency, PersistenceMessages.StaleStamp, MessageArguments.Of(("entity", typeof(TEntity).Name), ("id", entity.Id)));
            }

            entry.CurrentValues.SetValues(entity);
        }

        // 把调用方无权改的字段换回原值，再写修改时间与新的并发戳
        KeepStored(entry);
        PersistenceConventions.ApplyOnUpdate(existing, now);
        return null;
    }

    /// <summary>
    /// 在跟踪实例上准备一次删除
    /// </summary>
    /// <remarks>
    /// 创建时间与租户先回到原值（调用方改过跟踪实例也不生效）。软删除只打标，由 SaveChanges 当作更新；不支持软删除的实体才真正删除
    /// </remarks>
    /// <param name="existing">跟踪实例，代表存储里的当前行</param>
    /// <param name="now">当前时刻</param>
    private void StageRemoval(TEntity existing, DateTimeOffset now)
    {
        KeepStored(Context.Entry(existing));
        // 不支持软删除：标为删除，保存时真正删掉这一行
        if (!PersistenceConventions.TrySoftDelete(existing, now))
        {
            Set.Remove(existing);
        }
    }

    /// <summary>
    /// 把创建时间、租户与删除标记恢复为跟踪实例的原值
    /// </summary>
    /// <remarks>
    /// 原值是最近一次从数据库读出或保存时的值，即存储里的当前值：这些字段只在新增与删除时由协议写入，调用方实例上的值（游离实例复制过来的，或直接改在跟踪实例上的）一律不生效
    /// </remarks>
    /// <param name="entry">跟踪实例的条目，原值从它读取</param>
    private static void KeepStored(EntityEntry<TEntity> entry)
    {
        // 实体实现了哪个协议就恢复哪些字段
        if (_hasCreationTime)
        {
            Restore(entry, nameof(IHasCreationTime.CreatedAt));
        }

        if (_isMultiTenant)
        {
            Restore(entry, nameof(IMultiTenant.TenantId));
        }

        if (_isSoftDeletable)
        {
            Restore(entry, nameof(ISoftDeletable.IsDeleted));
            Restore(entry, nameof(ISoftDeletable.DeletedAt));
        }

        // 按属性名访问映射的列，与查询里的 EF.Property 一致
        static void Restore(EntityEntry<TEntity> entry, string name)
        {
            var property = entry.Property(name);
            property.CurrentValue = property.OriginalValue;
        }
    }

    /// <summary>
    /// 把跟踪实例上的协议字段复制到调用方的游离实例
    /// </summary>
    /// <remarks>
    /// 修改时间、并发戳与软删除标记是这次写入的结果，创建时间与租户是存储里的值：写入成功后调用方实例与存储一致
    /// </remarks>
    /// <param name="source">已保存的跟踪实例</param>
    /// <param name="target">调用方的游离实例</param>
    private static void CopyAuditBack(TEntity source, TEntity target)
    {
        // 两边同一类型，实现了哪个协议就复制哪些字段
        if (source is IHasCreationTime sourceCreated && target is IHasCreationTime targetCreated)
        {
            targetCreated.CreatedAt = sourceCreated.CreatedAt;
        }

        if (source is IMultiTenant sourceTenant && target is IMultiTenant targetTenant)
        {
            targetTenant.TenantId = sourceTenant.TenantId;
        }

        if (source is IHasModificationTime sourceModified && target is IHasModificationTime targetModified)
        {
            targetModified.ModifiedAt = sourceModified.ModifiedAt;
        }

        if (source is IHasConcurrencyStamp sourceStamp && target is IHasConcurrencyStamp targetStamp)
        {
            targetStamp.ConcurrencyStamp = sourceStamp.ConcurrencyStamp;
        }

        if (source is ISoftDeletable sourceDeleted && target is ISoftDeletable targetDeleted)
        {
            targetDeleted.IsDeleted = sourceDeleted.IsDeleted;
            targetDeleted.DeletedAt = sourceDeleted.DeletedAt;
        }
    }

    /// <summary>
    /// 写入前：要求活动工作单元、拒绝只读、确保事务已开启
    /// </summary>
    /// <remarks>
    /// 只读工作单元里返回 <see cref="PersistenceErrors.ReadOnly"/>、不触后端，并把工作单元记为失败：处理器忽略这次失败而返回成功时，提交返回同一错误
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>可以写入时为 <see langword="null"/>；只读工作单元里为只读错误</returns>
    private async ValueTask<Error?> PrepareWriteAsync(CancellationToken cancellationToken)
    {
        // 读取 Context 即完成“必须有活动工作单元”的校验
        _ = Context;
        if (_unitOfWork.IsReadOnly)
        {
            var rejected = Error.Unexpected(PersistenceErrors.ReadOnly, PersistenceMessages.ReadOnly);
            _unitOfWork.Fail(rejected);
            return rejected;
        }

        await _unitOfWork.EnsureTransactionAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// 保存一次更新或删除
    /// </summary>
    /// <remarks>
    /// 并发令牌不匹配时把 <see cref="DbUpdateConcurrencyException"/> 转为 <see cref="PersistenceErrors.Concurrency"/> 结果，并把这些实体移出跟踪：留着的话重读拿到的还是旧值，之后的每次保存都会再撞一次；工作单元不标为失败，调用方可以重读再写。其余保存失败时核对 <paramref name="written"/> 是否撞上了唯一索引（更新把业务键改成别的行已有的值；软删除只在唯一索引的列里显式写了删除标记时撞上同一业务键已删除的行，部分唯一索引不约束已删除的行）：SaveChanges 已回到它自动建的保存点，在同一事务里查（见 <see cref="UniqueKeyConflicts"/>）；撞上就把这些实体移出跟踪（它们的改动没有写进去，之后的保存不再带上），返回唯一键重复并把工作单元标为失败，提交时返回同一错误；没撞上异常原样抛出
    /// </remarks>
    /// <param name="written">这次保存涉及的跟踪实例，用来核对撞上了哪个唯一索引</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功；并发冲突或唯一键重复时为对应的错误</returns>
    private async Task<Result> SaveAsync(IReadOnlyList<TEntity> written, CancellationToken cancellationToken)
    {
        try
        {
            await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException exception)
        {
            // 保存影响的行数与预期不符：并发戳对不上或行已被删，按并发冲突返回
            // SaveChanges 已回到保存点，这些改动都没有写进去；移出跟踪后重读才能看到对方写入的行
            Detach(written);
            return Error.Conflict(PersistenceErrors.Concurrency, PersistenceMessages.ConcurrencyConflict, MessageArguments.Of(("entity", typeof(TEntity).Name), ("reason", exception.Message)));
        }
        catch (DbUpdateException exception) when (exception is not DbUpdateConcurrencyException)
        {
            // 先核对是不是撞上了唯一索引
            if (await UniqueKeyConflicts.FindAsync<TEntity, TKey>(Context, written, cancellationToken).ConfigureAwait(false) is not { } index)
            {
                // 没撞上：是别的原因，异常原样抛出
                throw;
            }

            // 这些实体的改动没有写进去，移出跟踪，免得之后的保存又带上它们
            Detach(written);

            // 确认是唯一键重复：把工作单元标为失败，之后提交也返回这个错误
            var conflict = UniqueKeyConflict(index);
            _unitOfWork.Fail(conflict);
            return conflict;
        }
    }

    /// <summary>
    /// 把没有写进去的实体移出跟踪
    /// </summary>
    /// <param name="entities">这次保存涉及的跟踪实例</param>
    private void Detach(IReadOnlyList<TEntity> entities)
    {
        foreach (var entity in entities)
        {
            Context.Entry(entity).State = EntityState.Detached;
        }
    }

    /// <summary>
    /// 保存一次新增
    /// </summary>
    /// <remarks>
    /// 新增前已核对过标识，写入仍可能撞上主键约束：检查之后另一个事务插入并提交了同一标识（PostgreSQL 等在插入时等对方事务结束再报错）。这时 SaveChanges 已回到它自动建的保存点，事务仍可用：把这次新增的实体移出跟踪，在同一事务里查这些标识，有已存在的就返回标识重复（<c>id</c> 是按入参顺序第一个撞上的标识）；没有就核对唯一索引（同一批里两项同键、库里另一行同键，见 <see cref="UniqueKeyConflicts"/>），撞上即返回唯一键重复（<c>index</c> 是第一个撞上的索引）。两种都把工作单元标为失败，提交时返回同一错误；都不是说明是别的原因，异常原样抛出。成功返回 <see langword="null"/>
    /// </remarks>
    /// <param name="added">这次新增的实体</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>写入成功时为 <see langword="null"/>；标识重复或唯一键重复时为对应的错误</returns>
    private async Task<Error?> SaveAddedAsync(IReadOnlyList<TEntity> added, CancellationToken cancellationToken)
    {
        try
        {
            await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateException exception) when (exception is not DbUpdateConcurrencyException)
        {
            // 第一步：这些实体没有写进去，先移出跟踪
            Detach(added);

            // 第二步：查这些标识在库里是否已经存在
            var ids = Distinct(added.Select(static e => e.Id));
            // 不跟踪、只取主键列：对方的行只用来判定，不进本工作单元的跟踪器
            var taken = (await Set.AsNoTracking().Where(e => ids.Contains(EF.Property<TKey>(e, nameof(IEntity<TKey>.Id)))).Select(e => EF.Property<TKey>(e, nameof(IEntity<TKey>.Id))).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
            var collided = ids.FindIndex(taken.Contains);
            Error conflict;
            // 有已存在的：是并发新增撞上了同一标识
            if (collided >= 0)
            {
                conflict = Duplicate(ids[collided]);
            }
            else if (await UniqueKeyConflicts.FindAsync<TEntity, TKey>(Context, added, cancellationToken).ConfigureAwait(false) is { } index)
            {
                // 第三步：标识都不存在，再核对是不是撞上了唯一索引
                conflict = UniqueKeyConflict(index);
            }
            else
            {
                // 两样都不是：写入失败另有原因，异常原样抛出
                throw;
            }

            // 确认是重复：把工作单元标为失败，之后提交也返回这个错误
            _unitOfWork.Fail(conflict);
            return conflict;
        }
    }

    /// <summary>
    /// 在可见性过滤之上追加查询自身的过滤规约
    /// </summary>
    /// <param name="query">查询，取其中的过滤条件与是否包含已软删除</param>
    /// <param name="filter">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>施加了可见性与查询过滤的查询，还没有执行</returns>
    private IQueryable<TEntity> Filtered(EntityQuery<TEntity> query, ISpecification<TEntity>? filter)
    {
        var source = Visible(query.IncludeDeleted, filter);
        return query.Filter is null ? source : source.Where(query.Filter.Criteria);
    }

    /// <summary>
    /// 软删除、租户与实体过滤器的条件显式施加在查询上
    /// </summary>
    /// <remarks>
    /// 与 <see cref="IsVisible"/> 对跟踪实体的判定一致
    /// </remarks>
    /// <param name="includeDeleted">为真时不排除已软删除的行</param>
    /// <param name="filter">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>只含当前调用可见的行的查询，还没有执行</returns>
    private IQueryable<TEntity> Visible(bool includeDeleted, ISpecification<TEntity>? filter)
    {
        IQueryable<TEntity> source = Set;
        // 用 EF.Property 按名字访问列，表达式树里不需要把 TEntity 转成接口，任何 Provider 都能翻译
        if (_isSoftDeletable && !includeDeleted)
        {
            source = source.Where(static e => !EF.Property<bool>(e, nameof(ISoftDeletable.IsDeleted)));
        }

        if (_isMultiTenant)
        {
            // 先取到局部变量再捕获，EF 会把它作为参数而不是常量，查询计划可以复用；无租户（null）的调用匹配不到任何行
            var tenantId = _unitOfWork.TenantId;
            source = source.Where(e => EF.Property<string>(e, nameof(IMultiTenant.TenantId)) == tenantId);
        }

        return filter is null ? source : source.Where(filter.Criteria);
    }

    /// <summary>
    /// 写入路径上判定跟踪实例对当前调用是否可见：按存储里的租户、删除标记与实体过滤器
    /// </summary>
    /// <remarks>
    /// 跟踪实例可能已被调用方改过（查找拿到的就是它），所以读原值（最近一次读出或保存时的值）而不是当前值；实体过滤器在原值拼出的副本上判定，不修改实例
    /// </remarks>
    /// <param name="existing">跟踪实例</param>
    /// <param name="filter">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>存储里的那一行对当前调用可见为真</returns>
    private bool IsStoredVisible(TEntity existing, ISpecification<TEntity>? filter)
    {
        var entry = Context.Entry(existing);
        // 先看租户：属于别的租户就不可见
        if (_isMultiTenant && !string.Equals((string?)entry.Property(nameof(IMultiTenant.TenantId)).OriginalValue, _unitOfWork.TenantId, StringComparison.Ordinal))
        {
            return false;
        }

        // 再看删除标记：已软删除的不能再更新或删除
        if (_isSoftDeletable && entry.Property(nameof(ISoftDeletable.IsDeleted)).OriginalValue is true)
        {
            return false;
        }

        // 调用方改过跟踪实例（例如把归属改到了范围外）不影响判定：写入能不能做，看的是存储里那一行在不在范围里
        return filter is null || filter.IsSatisfiedBy((TEntity)entry.OriginalValues.ToObject());
    }

    /// <summary>
    /// 实体是否对当前调用可见
    /// </summary>
    /// <remarks>
    /// 租户必须匹配，除非显式包含、已软删除的不可见，还要满足实体过滤器；<c>IncludeDeleted</c> 不放开过滤器
    /// </remarks>
    /// <param name="entity">要判定的实体，按它的当前值判断</param>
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
