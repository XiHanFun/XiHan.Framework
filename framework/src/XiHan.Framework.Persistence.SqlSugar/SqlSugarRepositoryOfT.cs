// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Data.Common;
using System.Linq.Expressions;
using SqlSugar;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Filters;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.SqlSugar;

/// <summary>
/// SqlSugar 仓储
/// </summary>
/// <remarks>
/// 读在活动工作单元内进行，首次写入开启事务，每次写入立即执行，按协议维护审计字段、租户与软删除。实体落在哪个连接由工作单元的 <see cref="IEntityConnectionSelector"/> 决定（平台目录表走默认连接、租户表走分片连接），本仓储的全部操作都在所选连接上执行。批量方法用主键 <c>IN</c> 查询取回目标行、逐项校验后多行写入（<c>InsertableByObject(list)</c> / <c>UpdateableByObject(list)</c>）或按主键删除；主键与行多时按 <see cref="CommandBatches"/> 的行数分段，每段一条命令依次执行，都在同一事务里，不超过数据库的参数个数与 <c>IN</c> 列表上限。SqlSugar 没有变更跟踪：更新与删除先在事务内加行锁取回当前行（<c>TranLock</c>，SQLite 由数据库自身的写锁保证），比对并发戳后把调用方的实例整行写入，其中创建时间、租户与删除标记先换成当前行的值。新增撞上主键约束（检查之后别的事务提交了同一标识）时另开一个不在事务里的连接核对标识确已存在，就按标识重复报告；新增、更新与软删除撞上唯一索引（实体声明的 <c>[EntityIndex(IsUnique = true)]</c> 或唯一 <c>[SugarIndex]</c>）时同样另开连接核对，按唯一键重复报告；两种情况工作单元随后都只能回滚（PostgreSQL 系语句失败后事务已中止，不能在原事务里再查）。实体类型没有 <c>new()</c> 约束，所以写入经 SqlSugar 的按对象入口而不是泛型构建器。带 SqlSugar <c>[SplitTable]</c> 的实体自动走分表入口：查询按 <see cref="EntityQuery{T}.TimeRange"/> 限定扫描的表（没有提示就扫全部分表），写入按 <c>[SplitField]</c> 的值落表；更新与删除先跨分表找到行在哪张表，再在那张表上加行锁重读（ADR-0393）。<see cref="SqlSugarPersistenceOptions.DiffLog"/> 开启的实体，写入（含批量、软删除与分表）带 SqlSugar 差异日志，业务数据为 <see cref="SqlSugarDiffLogData"/>。实体过滤器（ADR-0367）与软删除、租户条件一起施加在查找、查询、计数与写入路径的取行上，范围外的行视为不存在。按条件写入（ADR-0406）不取行，同一套条件加在语句上；分表实体逐张表各发一条，开了差异日志的先锁行取主键再按主键写
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
/// <typeparam name="TKey">标识类型</typeparam>
/// <param name="unitOfWork">本作用域的工作单元</param>
/// <param name="timeProvider">审计字段使用的时间源</param>
/// <param name="options">Provider 选项；据此决定本实体是否带差异日志</param>
/// <param name="services">本作用域的服务提供器；随差异日志交给回调</param>
/// <param name="filters">本作用域的实体过滤器；应用没有登记过滤器时为 <see langword="null"/></param>
internal sealed class SqlSugarRepository<TEntity, TKey>(SqlSugarUnitOfWork unitOfWork, TimeProvider timeProvider, SqlSugarPersistenceOptions options, IServiceProvider services, EntityFilters? filters = null) : IRepository<TEntity, TKey>, IConditionalRepository<TEntity>, ILockingRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull, IEquatable<TKey>
{
    /// <summary>
    /// 实体是否带 SqlSugar <see cref="SplitTableAttribute"/>（分表）
    /// </summary>
    /// <remarks>
    /// 按闭合泛型只判断一次，读写据此切换到分表入口
    /// </remarks>
    private static readonly bool _isSplitTable = typeof(TEntity).IsDefined(typeof(SplitTableAttribute), inherit: false);

    /// <summary>
    /// 文本主键的参数名，后面接序号
    /// </summary>
    /// <remarks>
    /// SqlSugar 用属性名加序号给参数起名，这里取一个不会是属性名的
    /// </remarks>
    private const string KeyParameter = "xh_key_";

    /// <summary>
    /// 本实体带差异日志的写入入口
    /// </summary>
    /// <remarks>
    /// 按闭合泛型在首次需要时构造一次
    /// </remarks>
    private static IDiffLoggedWrites? _diffLoggedWrites;

    /// <summary>
    /// 本实体按条件的写入入口
    /// </summary>
    /// <remarks>
    /// 按闭合泛型在首次需要时构造一次
    /// </remarks>
    private static IConditionalWrites<TEntity>? _conditionalWrites;

    /// <summary>
    /// 本作用域的工作单元
    /// </summary>
    /// <remarks>
    /// 提供客户端、事务与当前租户
    /// </remarks>
    private readonly SqlSugarUnitOfWork _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));

    /// <summary>
    /// 审计字段使用的时间源
    /// </summary>
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <summary>
    /// 本作用域的实体过滤器
    /// </summary>
    private readonly EntityFilters? _filters = filters;

    /// <summary>
    /// 差异日志的业务数据
    /// </summary>
    /// <remarks>
    /// 本实体没有开启差异日志时为 <see langword="null"/>
    /// </remarks>
    private readonly SqlSugarDiffLogData? _diffLog = (options ?? throw new ArgumentNullException(nameof(options))).DiffLog(typeof(TEntity))
        ? new SqlSugarDiffLogData { EntityType = typeof(TEntity), Services = services ?? throw new ArgumentNullException(nameof(services)) }
        : null;

    /// <summary>
    /// 本实体所用的连接
    /// </summary>
    /// <remarks>
    /// 首次使用时由工作单元按落点规则选出，之后复用（同一工作单元内落点稳定）
    /// </remarks>
    private ISqlSugarClient? _connection;

    /// <summary>
    /// 本实体一条写入命令最多带的行数
    /// </summary>
    /// <remarks>
    /// 首次批量写入时按所用连接的数据库类型与实体的列数算出，之后复用
    /// </remarks>
    private int? _rowsPerWrite;

    /// <summary>
    /// 本实体的主键列
    /// </summary>
    /// <remarks>
    /// 首次用到时按所用连接的映射取出，之后复用
    /// </remarks>
    private List<EntityColumnInfo>? _keys;

    /// <inheritdoc />
    public async ValueTask<Maybe<TEntity>> FindAsync(TKey id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        var criteria = await FilterAsync(cancellationToken).ConfigureAwait(false);
        var entity = await Split(Visible(includeDeleted: false, criteria).Where(EntityExpressions.IdEquals<TEntity, TKey>(id))).FirstAsync(cancellationToken).ConfigureAwait(false);
        return entity is null ? default : Maybe.Some(entity);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TEntity>> FindManyAsync(IReadOnlyList<TKey> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        // 取一次 Client 只为校验：没有活动工作单元时空集合也照样抛出
        _ = Client;
        // 空集合：不必查库
        if (ids.Count == 0)
        {
            return [];
        }

        // 去重后按主键查回可见的行，再按标识索引
        var distinct = Distinct(ids);
        var criteria = await FilterAsync(cancellationToken).ConfigureAwait(false);
        var rows = await ByKeysAsync(distinct, keys => Matching(Visible(includeDeleted: false, criteria), keys).ToListAsync(cancellationToken)).ConfigureAwait(false);
        var byId = rows.ToDictionary(static e => e.Id);
        var found = new List<TEntity>(distinct.Count);
        // 按入参顺序收集；不存在或不可见的省略
        foreach (var id in distinct)
        {
            // 查到了才放进结果
            if (byId.TryGetValue(id, out var entity))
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
        var source = Split(Filtered(query, await FilterAsync(cancellationToken).ConfigureAwait(false)), query.TimeRange);
        // SqlSugar 的 OrderBy 可以叠加，多级排序按声明顺序追加；排序键重新包成不带可空标注的委托类型，表达式体不变
        foreach (var ordering in query.Orderings)
        {
            var key = Expression.Lambda<Func<TEntity, object>>(ordering.KeySelector.Body, ordering.KeySelector.Parameters);
            source = source.OrderBy(key, ordering.Descending ? OrderByType.Desc : OrderByType.Asc);
        }

        // 读全：不带分页，满足条件的行都返回
        if (!query.Unbounded)
        {
            source = source.Skip(query.Skip).Take(query.Take);
        }

        return await source.ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<long> CountAsync(EntityQuery<TEntity> query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 用到了本实现不认识的条件即失败：不读不认识的条件，也不给出放宽了的结果（ADR-0228）
        query.Validate(EntityQuery<TEntity>.Revision).ThrowIfFailure();
        return await Split(Filtered(query, await FilterAsync(cancellationToken).ConfigureAwait(false)), query.TimeRange).CountAsync(cancellationToken).ConfigureAwait(false);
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

        // 已存在的行（含已软删除、其他租户）都与新键冲突，所以不加可见性过滤
        if (await Split(Client.Queryable<TEntity>().Where(EntityExpressions.IdEquals<TEntity, TKey>(entity.Id))).AnyAsync(cancellationToken).ConfigureAwait(false))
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

        cancellationToken.ThrowIfCancellationRequested();
        // 写入时才撞上标识或唯一键：返回对应的错误，工作单元随后只能回滚
        if (await InsertCheckedAsync(entity, [entity]).ConfigureAwait(false) is { } duplicate)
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
        _ = Client;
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

        // 按主键 IN 查询拿到库里已存在的标识（含已软删除、其他租户）；之后每个通过校验的项把标识加进同一集合，批内重复就能被看见
        var taken = (await ByKeysAsync(Distinct(entities.Select(static e => e.Id)), keys => Matching(Client.Queryable<TEntity>(), keys).ToListAsync(EntityExpressions.Id<TEntity, TKey>())).ConfigureAwait(false)).ToHashSet();
        var now = _timeProvider.GetUtcNow();
        var results = new Result[entities.Count];
        var pending = new List<TEntity>(entities.Count);
        var pendingIndexes = new List<int>(entities.Count);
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
            pending.Add(entity);
            pendingIndexes.Add(index);
        }

        // 没有一项通过校验：不必写库
        if (pending.Count == 0)
        {
            return results;
        }

        // 通过校验的项多行插入（行多时分成几条命令，同一事务）；写入阶段才撞上的标识重复或唯一键重复对这些项统一报告
        cancellationToken.ThrowIfCancellationRequested();
        if (await InsertCheckedAsync(pending, pending).ConfigureAwait(false) is { } duplicate)
        {
            foreach (var index in pendingIndexes)
            {
                results[index] = duplicate;
            }

            return results;
        }

        // 全部写入成功：逐项给出成功，并登记领域事件
        foreach (var index in pendingIndexes)
        {
            results[index] = Result.Success();
            _unitOfWork.DomainEvents.Track(entities[index]);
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

        // 取当前行并加行锁，事务结束前别人改不了它；SQLite 不加行锁，写事务开着时别人本来就写不进去
        var existing = await FindLockedAsync(entity.Id, cancellationToken).ConfigureAwait(false);
        // 行不存在，或对当前调用不可见：都按不存在返回
        if (existing is null)
        {
            return NotFound(entity.Id);
        }

        // 两边的并发戳不同：调用方读出之后这一行已被别人改过
        if (Stale(existing, entity))
        {
            return StaleStamp(entity.Id);
        }

        // 分表字段改成了别的周期：按它定位的表里没有这一行
        if (LeavesTable(existing, entity))
        {
            return SplitFieldChanged();
        }

        // 主键里的时间对齐到库里的值；别的主键列改了时一行也更新不到，下面按影响行数报出来
        _ = AlignKeys(existing, entity);
        // 创建时间、租户与删除标记沿用当前行：调用方实例上的值不写入
        PersistenceConventions.ApplyOnUpdate(entity, existing, _timeProvider.GetUtcNow());
        cancellationToken.ThrowIfCancellationRequested();
        // 行已在本事务内加锁，按主键整行写入；影响 0 行只可能是行在锁定前已被删除，按冲突报告
        var updated = await UpdateCheckedAsync(entity, [entity]).ConfigureAwait(false);
        // 撞上唯一索引：返回唯一键重复，工作单元随后只能回滚
        if (!updated.TryGetValue(out var affected))
        {
            return updated.Error!;
        }

        // 一行都没更新到：按并发冲突返回
        if (affected == 0)
        {
            return Error.Conflict(PersistenceErrors.Concurrency, PersistenceMessages.ConcurrencyConflict, MessageArguments.Of(("entity", typeof(TEntity).Name), ("reason", "the row changed after it was read")));
        }

        // 写入成功才登记聚合，它的领域事件在提交前派发
        _unitOfWork.DomainEvents.Track(entity);
        return Result.Success();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> UpdateRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entities);
        _ = Client;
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

        // 一次加锁取回全部目标行，之后在内存里逐项校验
        var rows = await LoadLockedAsync(Distinct(entities.Select(static e => e.Id)), cancellationToken).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();
        var results = new Result[entities.Count];
        var pending = new List<TEntity>(entities.Count);
        var pendingIndexes = new List<int>(entities.Count);
        // 逐项校验：通过的记下位置，不通过的当场给出该项的错误
        for (var index = 0; index < entities.Count; index++)
        {
            var entity = entities[index];
            ArgumentNullException.ThrowIfNull(entity);
            // 行不存在或不可见：该项按不存在返回，不影响其他项
            if (!rows.TryGetValue(entity.Id, out var existing))
            {
                results[index] = NotFound(entity.Id);
                continue;
            }

            // 前一项已刷新同一标识的戳：同一标识的第二个游离实例在这里因戳过期而冲突
            if (Stale(existing, entity))
            {
                results[index] = StaleStamp(entity.Id);
                continue;
            }

            // 分表字段改成了别的周期：写下去一行也更新不到，不能报成功
            if (LeavesTable(existing, entity))
            {
                results[index] = SplitFieldChanged();
                continue;
            }

            // 主键里别的列改了：同样一行也更新不到，几行一起写时看不出是哪一行
            if (!AlignKeys(existing, entity))
            {
                results[index] = KeyChanged();
                continue;
            }

            PersistenceConventions.ApplyOnUpdate(entity, existing, now);
            // 把当前行换成这一项，批内后面的同一标识就与它比对
            rows[entity.Id] = entity;
            pending.Add(entity);
            pendingIndexes.Add(index);
        }

        // 没有一项通过校验：不必写库
        if (pending.Count == 0)
        {
            return results;
        }

        // 通过校验的项按主键批量更新（行多时分成几条命令，同一事务）；写入阶段撞上的唯一键重复对这些项统一报告
        cancellationToken.ThrowIfCancellationRequested();
        var written = await UpdateCheckedAsync(pending, pending).ConfigureAwait(false);
        foreach (var index in pendingIndexes)
        {
            // 写入失败：对通过校验的项统一报告同一个错误
            if (written.IsFailure)
            {
                results[index] = written.Error!;
                continue;
            }

            results[index] = Result.Success();
            _unitOfWork.DomainEvents.Track(entities[index]);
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

        // 取当前行并加行锁，事务结束前别人改不了它；SQLite 不加行锁，写事务开着时别人本来就写不进去
        var existing = await FindLockedAsync(entity.Id, cancellationToken).ConfigureAwait(false);
        // 行不存在，或对当前调用不可见：都按不存在返回
        if (existing is null)
        {
            return NotFound(entity.Id);
        }

        cancellationToken.ThrowIfCancellationRequested();
        // 软删除在取回的当前行上打标并整行写回，调用方的实例再同步审计字段；不支持软删除的实体按主键真正删除
        if (PersistenceConventions.TrySoftDelete(existing, _timeProvider.GetUtcNow()))
        {
            // 软删除的行带着删除标记进唯一索引：同一业务键已有一行已删除时撞上，按唯一键重复报告
            if ((await UpdateCheckedAsync(existing, [existing]).ConfigureAwait(false)).Error is { } conflict)
            {
                return conflict;
            }

            CopyAuditBack(existing, entity);
        }
        else
        {
            // 不支持软删除：真正删掉这一行
            await DeleteAsync(existing).ConfigureAwait(false);
        }

        // 调用方的实例持有领域事件；登记它而不是取回的当前行
        _unitOfWork.DomainEvents.Track(entity);
        return Result.Success();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> RemoveRangeAsync(IReadOnlyList<TEntity> entities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entities);
        _ = Client;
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

        // 一次加锁取回全部目标行，之后逐项分成软删除与物理删除两组
        var rows = await LoadLockedAsync(Distinct(entities.Select(static e => e.Id)), cancellationToken).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();
        var results = new Result[entities.Count];
        var tombstones = new List<(int Index, TEntity Existing)>(entities.Count);
        var deletions = new List<TEntity>(entities.Count);
        var deletionIndexes = new List<int>(entities.Count);
        // 同一实体第二次出现时已从行集合移除，自然成为 NotFound
        for (var index = 0; index < entities.Count; index++)
        {
            var entity = entities[index];
            ArgumentNullException.ThrowIfNull(entity);
            // 行不存在、不可见，或批内已经删过一次：该项按不存在返回
            if (!rows.Remove(entity.Id, out var existing))
            {
                results[index] = NotFound(entity.Id);
                continue;
            }

            // 支持软删除：打上标记，留到后面批量更新
            if (PersistenceConventions.TrySoftDelete(existing, now))
            {
                tombstones.Add((index, existing));
            }
            else
            {
                // 不支持软删除：留到后面批量删除
                deletions.Add(existing);
                deletionIndexes.Add(index);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        // 软删除的行批量更新，物理删除的行按主键批量删除（行多时各分成几条命令，同一事务）
        if (tombstones.Count > 0)
        {
            var marked = tombstones.Select(static t => t.Existing).ToList();
            var written = await UpdateCheckedAsync(marked, marked).ConfigureAwait(false);
            foreach (var (index, existing) in tombstones)
            {
                // 写入失败：这一组统一报告同一个错误
                if (written.IsFailure)
                {
                    results[index] = written.Error!;
                    continue;
                }

                // 写入成功：把删除标记等同步回调用方的实例，并登记领域事件
                results[index] = Result.Success();
                CopyAuditBack(existing, entities[index]);
                _unitOfWork.DomainEvents.Track(entities[index]);
            }
        }

        // 物理删除：按命令分段依次执行
        if (deletions.Count > 0)
        {
            foreach (var command in Commands(deletions))
            {
                await DeleteAsync(command).ConfigureAwait(false);
            }

            // 删除语句都执行完：逐项给出成功，并登记领域事件
            foreach (var index in deletionIndexes)
            {
                results[index] = Result.Success();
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

        // 不算修改的（计数、最近使用时间）不记差异日志，一条语句写完
        var diffLog = options.AsModification ? _diffLog : null;
        // 列先备好：有不能设置的列时，不管有没有满足条件的行都报出来
        var assignments = Conditional.Assign(Client, update, options.AsModification ? _timeProvider.GetUtcNow() : null);
        var conditions = SqlSugarVisibility.Conditions(_unitOfWork.TenantId, query.IncludeDeleted, await FilterAsync(cancellationToken).ConfigureAwait(false));
        // 什么都看不到（多租户实体而没有租户）：不必发语句
        return conditions is null
            ? 0L
            : await WriteWhereAsync(query, conditions, diffLog, (table, matching) => Conditional.UpdateAsync(Client, assignments, table, matching, diffLog), cancellationToken).ConfigureAwait(false);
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

        // 清除不看软删除：已打标的行也算匹配
        var conditions = SqlSugarVisibility.Conditions(_unitOfWork.TenantId, includeDeleted: true, await FilterAsync(cancellationToken).ConfigureAwait(false));
        return conditions is null
            ? 0L
            : await WriteWhereAsync(query, conditions, _diffLog, (table, matching) => Conditional.DeleteAsync(Client, table, matching, _diffLog), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TEntity>> FindManyForUpdateAsync(IReadOnlyList<TKey> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        _ = Client;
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

        // 与更新、删除同一条取行路径，锁留到事务结束
        var distinct = Distinct(ids);
        var rows = await LoadLockedAsync(distinct, cancellationToken).ConfigureAwait(false);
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
    /// 本实体在活动工作单元里的连接
    /// </summary>
    /// <remarks>
    /// 工作单元不活动时抛出 <see cref="PersistenceErrors.NoActiveUnitOfWork"/>，每个操作都经此校验
    /// </remarks>
    private ISqlSugarClient Client => _unitOfWork.State == UnitOfWorkState.Active
        ? _connection ??= _unitOfWork.ConnectionFor(typeof(TEntity))
        : throw new FrameworkException(PersistenceErrors.NoActiveUnitOfWork, $"The unit of work is in state '{_unitOfWork.State}'; repositories must be used within the Transaction stage.");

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
    /// 构造并发戳过期的错误
    /// </summary>
    /// <param name="id">并发戳已过期的实体的标识</param>
    /// <returns>并发冲突的错误，带实体名与标识</returns>
    private static Error StaleStamp(TKey id) => Error.Conflict(PersistenceErrors.Concurrency, PersistenceMessages.StaleStamp, MessageArguments.Of(("entity", typeof(TEntity).Name), ("id", id)));

    /// <summary>
    /// 调用方实例的并发戳是否与当前行不同
    /// </summary>
    /// <remarks>
    /// 同一实例或不带并发戳的实体不算过期
    /// </remarks>
    /// <param name="existing">库里的当前行</param>
    /// <param name="entity">调用方传入的实例</param>
    /// <returns>两边的并发戳不同为真</returns>
    private static bool Stale(TEntity existing, TEntity entity)
        => !ReferenceEquals(existing, entity)
            && existing is IHasConcurrencyStamp current && entity is IHasConcurrencyStamp incoming
            && !string.Equals(current.ConcurrencyStamp, incoming.ConcurrencyStamp, StringComparison.Ordinal);

    /// <summary>
    /// 构造分表字段被改动的错误
    /// </summary>
    /// <returns>并发冲突的错误，带实体名与原因</returns>
    private static Error SplitFieldChanged() => Error.Conflict(PersistenceErrors.Concurrency, PersistenceMessages.ConcurrencyConflict, MessageArguments.Of(("entity", typeof(TEntity).Name), ("reason", "the split field points to another table than the stored row")));

    /// <summary>
    /// 构造主键里标识以外的列被改动的错误
    /// </summary>
    /// <returns>并发冲突的错误，带实体名与原因</returns>
    private static Error KeyChanged() => Error.Conflict(PersistenceErrors.Concurrency, PersistenceMessages.ConcurrencyConflict, MessageArguments.Of(("entity", typeof(TEntity).Name), ("reason", "a key column differs from the stored row")));

    /// <summary>
    /// 本实体的主键列
    /// </summary>
    private List<EntityColumnInfo> Keys => _keys ??= Client.EntityMaintenance.GetEntityInfo<TEntity>().Columns.FindAll(static column => column.IsPrimarykey);

    /// <summary>
    /// 把实例主键里的时间对齐到当前行，并看各列是否都相同
    /// </summary>
    /// <remarks>
    /// 更新按全部主键列找行，有一列不同就一行也更新不到。库里的时间只到微秒（ADR-0231），<see cref="DateTime"/> 到 100 纳秒：差不到一微秒的是同一个值，换成库里的，按它才找得到行
    /// </remarks>
    /// <param name="existing">库里的当前行</param>
    /// <param name="entity">调用方传入的实例</param>
    /// <returns>各列都相同为真</returns>
    private bool AlignKeys(TEntity existing, TEntity entity)
    {
        foreach (var key in Keys)
        {
            var (stored, given) = (key.PropertyInfo.GetValue(existing), key.PropertyInfo.GetValue(entity));
            if (Equals(stored, given))
            {
                continue;
            }

            var sameTime = (stored, given) switch
            {
                (DateTime left, DateTime right) => Math.Abs(left.Ticks - right.Ticks) < TimeSpan.TicksPerMicrosecond,
                (DateTimeOffset left, DateTimeOffset right) => Math.Abs(left.UtcTicks - right.UtcTicks) < TimeSpan.TicksPerMicrosecond,
                _ => false,
            };
            // 不只是精度的差别：调用方改了主键
            if (!sameTime)
            {
                return false;
            }

            key.PropertyInfo.SetValue(entity, stored);
        }

        return true;
    }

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
        // 按出现顺序逐个检查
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
    /// 把当前行上由协议写入的修改时间、并发戳与软删除标记复制到调用方的实例
    /// </summary>
    /// <param name="source">已写入的当前行</param>
    /// <param name="target">调用方的实例</param>
    private static void CopyAuditBack(TEntity source, TEntity target)
    {
        // 传入的就是当前行：值已经在上面
        if (ReferenceEquals(source, target))
        {
            return;
        }

        // 两边同一类型，实现了哪个协议就复制哪些字段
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
    /// 在本事务内加锁取回一个标识对应的可见行
    /// </summary>
    /// <param name="id">标识</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>当前行；不存在或不可见时为 <see langword="null"/></returns>
    private async Task<TEntity?> FindLockedAsync(TKey id, CancellationToken cancellationToken)
    {
        var criteria = await FilterAsync(cancellationToken).ConfigureAwait(false);
        var row = await Locked(Split(Visible(includeDeleted: false, criteria).Where(EntityExpressions.IdEquals<TEntity, TKey>(id)))).FirstAsync(cancellationToken).ConfigureAwait(false);
        // 分表实体取到的行还没加锁：到它所在的表上加锁重读，这时已被删掉的就没有了
        return row is not null && NeedsRelock ? (await RelockAsync([row], criteria, cancellationToken).ConfigureAwait(false)).SingleOrDefault() : row;
    }

    /// <summary>
    /// 按主键 <c>IN</c> 查询在本事务内加锁取回可见的行，按标识索引
    /// </summary>
    /// <remarks>
    /// 按标识排序取：几个事务锁同一批行时次序相同，免得互相等待
    /// </remarks>
    /// <param name="ids">去重后的标识</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>标识到行的映射；不存在或不可见的不在其中</returns>
    private async Task<Dictionary<TKey, TEntity>> LoadLockedAsync(List<TKey> ids, CancellationToken cancellationToken)
    {
        // 多到要分几段取时先排好再分，段与段之间也按标识的次序；标识的类型不能比较时照原来的次序
        var ordered = ids.Count > CommandBatches.MaxRows && typeof(TKey).IsAssignableTo(typeof(IComparable)) ? ids.Order().ToList() : ids;
        var criteria = await FilterAsync(cancellationToken).ConfigureAwait(false);
        var rows = await ByKeysAsync(ordered, keys => Locked(Matching(Visible(includeDeleted: false, criteria), keys)).OrderBy(EntityExpressions.IdOrder<TEntity, TKey>(), OrderByType.Asc).ToListAsync(cancellationToken)).ConfigureAwait(false);
        // 分表实体取到的行还没加锁：到各自所在的表上加锁重读
        if (NeedsRelock)
        {
            rows = await RelockAsync(rows, criteria, cancellationToken).ConfigureAwait(false);
        }

        return rows.ToDictionary(static e => e.Id);
    }

    /// <summary>
    /// 跨分表取到的行是否还要到所在的表上加锁重读
    /// </summary>
    /// <remarks>
    /// SQLite 整库只有一个写者，写事务开着时读到的就是最新的行，不必再读一遍
    /// </remarks>
    private bool NeedsRelock => _isSplitTable && Client.CurrentConnectionConfig.DbType != DbType.Sqlite;

    /// <summary>
    /// 到每一行所在的分表上加行锁重读
    /// </summary>
    /// <remarks>
    /// 跨分表的查询是多表 <c>UNION ALL</c>，加不了行锁：取到之后、写入之前别的事务可能改了或删了这一行并提交。分表字段写入后不变，所以按取到的行就能定位它在哪张表；加锁后读到的是最新提交的值，比对并发戳与写回都以它为准（ADR-0393）
    /// </remarks>
    /// <param name="rows">跨分表取到的行，只用到标识与分表字段</param>
    /// <param name="criteria">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>加好锁的当前行；重读时已不存在或不可见的不在其中</returns>
    private async Task<List<TEntity>> RelockAsync(List<TEntity> rows, ISpecification<TEntity>? criteria, CancellationToken cancellationToken)
    {
        var locked = new List<TEntity>(rows.Count);
        // 各事务按同一次序锁各张表，免得互相等待
        foreach (var table in rows.GroupBy(TableOf).OrderBy(static group => group.Key, StringComparer.Ordinal))
        {
            locked.AddRange(await ByKeysAsync(
                table.Select(static row => row.Id).ToList(),
                keys => Matching(Visible(includeDeleted: false, criteria).AS(table.Key), keys, split: false).TranLock(DbLockType.Wait).OrderBy(EntityExpressions.IdOrder<TEntity, TKey>(), OrderByType.Asc).ToListAsync(cancellationToken)).ConfigureAwait(false));
        }

        return locked;
    }

    /// <summary>
    /// 到每张表上执行一次按条件的写入
    /// </summary>
    /// <remarks>
    /// 不分表的实体一条语句。开了差异日志时 SqlSugar 用同一条件在写入前后各查一次：更新改了条件里的列，写后就查不到原来那些行；两次查询之间别的事务也可能改了它们。所以先锁行取主键，再按主键分段写，日志里的正好是写到的那些行
    /// </remarks>
    /// <param name="query">查询，取其中的过滤条件与时间范围提示</param>
    /// <param name="conditions">可见性条件，查询的条件加在后面</param>
    /// <param name="diffLog">这次写入的差异日志业务数据；不记时为 <see langword="null"/></param>
    /// <param name="write">对一张表执行写入：表名（不分表时为 <see langword="null"/>）与条件，返回影响的行数</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>各条语句影响的行数之和</returns>
    private async Task<long> WriteWhereAsync(EntityQuery<TEntity> query, List<Expression<Func<TEntity, bool>>> conditions, SqlSugarDiffLogData? diffLog, Func<string?, IReadOnlyList<Expression<Func<TEntity, bool>>>, Task<int>> write, CancellationToken cancellationToken)
    {
        if (query.Filter is { } filter)
        {
            conditions.Add(NullableComparisonRewriter.Rewrite(filter.Criteria));
        }

        // 分表实体给了时间范围：与查询一样限定分表字段，查得到的行与写到的行才一致
        if (_isSplitTable && query.TimeRange is { } range && SplitTableScan.Within<TEntity>(range) is { } within)
        {
            conditions.Add(within);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var affected = 0L;
        foreach (var table in _isSplitTable ? SplitTableScan.Tables(Client, typeof(TEntity), query.TimeRange) : (IEnumerable<string?>)[null])
        {
            // 没有差异日志：条件直接写在语句上
            if (diffLog is null)
            {
                affected += await write(table, conditions).ConfigureAwait(false);
                continue;
            }

            var keys = await LockKeysAsync(table, conditions, cancellationToken).ConfigureAwait(false);
            // 这张表里没有满足条件的行：不发语句，也就没有日志
            if (keys.Count == 0)
            {
                continue;
            }

            foreach (var segment in CommandBatches.Split(keys, CommandBatches.MaxRows))
            {
                affected += await write(table, [EntityExpressions.IdIn<TEntity, TKey>(segment)]).ConfigureAwait(false);
            }
        }

        return affected;
    }

    /// <summary>
    /// 锁住一张表里满足条件的行，取回它们的主键
    /// </summary>
    /// <param name="table">分表的表名；不分表时为 <see langword="null"/></param>
    /// <param name="conditions">全部要满足的条件</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>按标识排序的主键</returns>
    private async Task<List<TKey>> LockKeysAsync(string? table, List<Expression<Func<TEntity, bool>>> conditions, CancellationToken cancellationToken)
    {
        var source = Client.Queryable<TEntity>();
        if (table is not null)
        {
            source = source.AS(table);
        }

        foreach (var condition in conditions)
        {
            source = source.Where(condition);
        }

        // SQLite 不支持行锁，写事务开着时别人本来就写不进去
        if (Client.CurrentConnectionConfig.DbType != DbType.Sqlite)
        {
            source = source.TranLock(DbLockType.Wait);
        }

        return await source.OrderBy(EntityExpressions.IdOrder<TEntity, TKey>(), OrderByType.Asc).Select(EntityExpressions.Id<TEntity, TKey>()).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 一行按分表字段的值落在哪张表
    /// </summary>
    /// <param name="row">分表实体</param>
    /// <returns>分表的表名</returns>
    private string TableOf(TEntity row) => SplitTableCreation.TableOf(Client.SplitHelper(typeof(TEntity)), typeof(TEntity), row);

    /// <summary>
    /// 写入会不会落到当前行以外的分表
    /// </summary>
    /// <param name="existing">库里的当前行</param>
    /// <param name="entity">调用方传入的实例</param>
    /// <returns>分表字段改到了别的表为真；不分表的实体总为假</returns>
    private bool LeavesTable(TEntity existing, TEntity entity)
        => _isSplitTable && !ReferenceEquals(existing, entity) && !string.Equals(TableOf(existing), TableOf(entity), StringComparison.Ordinal);

    /// <summary>
    /// 按主键分段 <c>IN</c> 查询并合并结果
    /// </summary>
    /// <remarks>
    /// 每段不超过 <see cref="CommandBatches.MaxRows"/> 个主键：Oracle 19c 及以前的 <c>IN</c> 列表最多 1000 项，文本主键一个值一个参数，SQL Server 一次请求最多 2100 个。各段在同一连接上依次执行，加锁的查询各段的行锁都留到事务结束
    /// </remarks>
    /// <typeparam name="TResult">查询结果的类型</typeparam>
    /// <param name="ids">去重后的主键</param>
    /// <param name="query">按一段主键查询</param>
    /// <returns>各段结果合并后的列表</returns>
    private static async Task<List<TResult>> ByKeysAsync<TResult>(List<TKey> ids, Func<List<TKey>, Task<List<TResult>>> query)
    {
        // 一段装得下：查一次即可
        if (ids.Count <= CommandBatches.MaxRows)
        {
            return await query(ids).ConfigureAwait(false);
        }

        // 主键太多：分段依次查，结果接在一起
        var results = new List<TResult>(ids.Count);
        foreach (var keys in CommandBatches.Split(ids, CommandBatches.MaxRows))
        {
            results.AddRange(await query(keys).ConfigureAwait(false));
        }

        return results;
    }

    /// <summary>
    /// 把单个实体或实体列表分成依次执行的写入命令
    /// </summary>
    /// <remarks>
    /// 单个实体是一条命令；列表按 <see cref="CommandBatches.RowsPerWrite"/> 分段（按所用连接的数据库类型与实体的列数算），每段一条命令
    /// </remarks>
    /// <param name="entityOrList">单个实体或实体列表</param>
    /// <returns>依次执行的命令，每一项是单个实体或一段列表</returns>
    private IEnumerable<object> Commands(object entityOrList)
    {
        // 不是列表：单个实体就是一条命令
        if (entityOrList is not List<TEntity> list)
        {
            return [entityOrList];
        }

        // 首次用到时算出一条命令能带的行数，之后复用
        _rowsPerWrite ??= CommandBatches.RowsPerWrite(Client.CurrentConnectionConfig.DbType, Client.EntityMaintenance.GetEntityInfo<TEntity>().Columns.Count(static c => !c.IsIgnore));
        return CommandBatches.Split(list, _rowsPerWrite.Value);
    }

    /// <summary>
    /// 另开一个读主库的连接
    /// </summary>
    /// <remarks>
    /// 写入撞上约束后事务已中止，要另开连接查是谁撞了。副本上带着从库，不钉住就读到还没复制到的从库，把冲突判断错
    /// </remarks>
    /// <returns>新的客户端，读固定走主库，由调用方释放</returns>
    private SqlSugarClient FreshOnPrimary()
    {
        var fresh = Client.CopyNew();
        fresh.Ado.IsDisableMasterSlaveSeparation = true;
        return fresh;
    }

    /// <summary>
    /// 写入路径的读取
    /// </summary>
    /// <remarks>
    /// 加事务内行锁（<c>FOR UPDATE</c> / <c>UPDLOCK</c>），读取与写入之间别人改不了这些行。SQLite 不支持行锁，由其数据库级写锁保证；分表实体的查询是多表 <c>UNION ALL</c>，不能加行锁，取到之后由 <see cref="RelockAsync"/> 到所在的表上加锁重读
    /// </remarks>
    /// <param name="source">条件都已加好、分表实体已切到分表入口的查询</param>
    /// <returns>加好行锁的查询，还没有执行；分表实体的没有加锁</returns>
    private ISugarQueryable<TEntity> Locked(ISugarQueryable<TEntity> source)
        => _isSplitTable || Client.CurrentConnectionConfig.DbType == DbType.Sqlite ? source : source.TranLock(DbLockType.Wait);

    /// <summary>
    /// 只取一段主键对应的行
    /// </summary>
    /// <remarks>
    /// 文本主键自己写条件、一个值一个参数：SqlSugar 的 <c>In(…)</c> 把它们拼成只转义单引号的字面量，MySQL 上带反斜杠的主键能逃出引号改写语句，SQL Server 上汉字主键漏行（ADR-0100）。其余类型拼出来没有歧义，照用 <c>In(…)</c>，但要给出列名：不给时它只认一列主键的实体
    /// </remarks>
    /// <param name="source">其余条件都已加好的查询</param>
    /// <param name="keys">一段主键，不超过 <see cref="CommandBatches.MaxRows"/> 个</param>
    /// <param name="split">分表实体是否切到分表入口；已指定了表名时为假</param>
    /// <returns>加上主键条件的查询</returns>
    private static ISugarQueryable<TEntity> Matching(ISugarQueryable<TEntity> source, List<TKey> keys, bool split = true)
    {
        var column = source.Context.EntityMaintenance.GetEntityInfo<TEntity>().Columns.Single(static column => string.Equals(column.PropertyName, nameof(IEntity<>.Id), StringComparison.Ordinal));
        // 不是文本主键：交给 SqlSugar
        if (typeof(TKey) != typeof(string))
        {
            var selected = source.In(column.DbColumnName, keys);
            return split ? Split(selected) : selected;
        }

        var parameters = keys.Select((key, index) => new SugarParameter($"{source.SqlBuilder.SqlParameterKeyWord}{KeyParameter}{index}", key)).ToList();
        var matched = source.Where($"{source.SqlBuilder.GetTranslationColumnName(column.DbColumnName)} IN ({string.Join(",", parameters.Select(static parameter => parameter.ParameterName))})");
        // 参数在切到分表之后才挂上，各张表的查询共用一份：挂早了 SqlSugar 给每张表各复制一份，表一多就超过参数个数上限
        return (split ? Split(matched) : matched).AddParameters(parameters);
    }

    /// <summary>
    /// 分表实体的查询在全部过滤条件之后切到分表入口
    /// </summary>
    /// <remarks>
    /// 有时间范围提示只扫范围内的表（按 UTC 时刻），没有就扫全部分表；不分表的实体原样返回。必须在 <c>Where</c> / <c>In</c> 之后、排序与分页之前调用，SqlSugar 把它之前的条件下推到每张分表再 <c>UNION ALL</c>
    /// </remarks>
    /// <param name="source">条件都已加好的查询</param>
    /// <param name="range">时间范围提示；为 <see langword="null"/> 时扫全部分表</param>
    /// <returns>分表实体为跨分表的查询，其余为原查询</returns>
    private static ISugarQueryable<TEntity> Split(ISugarQueryable<TEntity> source, TimeRange? range = null)
    {
        // 不分表的实体：原样返回
        if (!_isSplitTable)
        {
            return source;
        }

        return range is null ? source.SplitTable() : source.SplitTable(range.From.UtcDateTime, range.To.UtcDateTime);
    }

    /// <summary>
    /// 插入单个实体或实体列表，写入失败时核对是否为并发新增的同一标识或撞上了唯一索引
    /// </summary>
    /// <remarks>
    /// 新增前已核对过标识，写入仍可能撞上主键约束：检查之后另一个事务插入并提交了同一标识（PostgreSQL 等在插入时等对方事务结束再报错）。PostgreSQL 系语句失败后整个事务进入中止状态，不能在原事务里再查，所以另开一个不在事务里的连接（<c>CopyNew</c>，同一份连接配置）查这些标识：有已存在的就返回标识重复（<c>id</c> 是按入参顺序第一个撞上的标识）；没有就核对唯一索引（同一批里两项同键、已提交的另一行同键，见 <see cref="UniqueKeyConflicts"/>），撞上即返回唯一键重复（<c>index</c> 是第一个撞上的索引）。两种都把工作单元标为失败，提交时回滚并返回同一错误；都不是说明是别的原因，异常原样抛出。列表分成几条命令时（<see cref="Commands"/>）任何一条失败都这样核对这次写入的全部项，前面几条命令写入的行随工作单元一起回滚。成功返回 <see langword="null"/>
    /// </remarks>
    /// <param name="entityOrList">要插入的单个实体或实体列表</param>
    /// <param name="written">这次写入的全部实体，失败时用来核对</param>
    /// <returns>写入成功时为 <see langword="null"/>；标识重复或唯一键重复时为对应的错误</returns>
    private async Task<Error?> InsertCheckedAsync(object entityOrList, IReadOnlyList<TEntity> written)
    {
        try
        {
            // 命令之间不检查取消：写入阶段是一步，开始写之前已检查过
            foreach (var command in Commands(entityOrList))
            {
                await InsertAsync(command).ConfigureAwait(false);
            }

            return null;
        }
        catch (DbException)
        {
            // 核对这次写入的全部项而不只是失败的那条命令：前面几条命令写入的行没有提交，另开的连接看不到，不会误报；分在两条命令里的同键两项照样看得见
            var ids = Distinct(written.Select(static e => e.Id));
            Error conflict;
            using (var fresh = FreshOnPrimary())
            {
                // 第一步：查这些标识是否已有提交的行
                var taken = await ByKeysAsync(ids, keys => Matching(fresh.Queryable<TEntity>(), keys).ToListAsync(EntityExpressions.Id<TEntity, TKey>())).ConfigureAwait(false);
                var collided = ids.FindIndex(taken.Contains);
                // 有已存在的：是并发新增撞上了同一标识
                if (collided >= 0)
                {
                    conflict = Duplicate(ids[collided]);
                }
                else if (!_isSplitTable && await UniqueKeyConflicts.FindAsync<TEntity, TKey>(Client, fresh, written).ConfigureAwait(false) is { } index)
                {
                    // 第二步：标识都不存在，撞上的是唯一索引（分表实体不核对索引）
                    conflict = UniqueKeyConflict(index);
                }
                else
                {
                    // 两样都不是：写入失败另有原因，异常原样抛出
                    throw;
                }
            }

            // 确认是重复：把工作单元标为失败，之后提交也返回这个错误
            _unitOfWork.Fail(conflict);
            return conflict;
        }
    }

    /// <summary>
    /// 按主键整行更新单个实体或实体列表，写入失败时核对是否撞上了唯一索引
    /// </summary>
    /// <remarks>
    /// 更新可能把业务键改成别的行已有的值，软删除可能撞上同一业务键已删除的那一行（唯一索引带删除标记）。核对方式与 <see cref="InsertCheckedAsync"/> 相同（列表分成几条命令时同样核对这次写入的全部项）：另开不在事务里的连接查已提交的行；撞上即返回唯一键重复并把工作单元标为失败，否则异常原样抛出。成功返回各条命令影响的行数之和
    /// </remarks>
    /// <param name="entityOrList">要更新的单个实体或实体列表</param>
    /// <param name="written">这次写入的全部实体，失败时用来核对</param>
    /// <returns>影响的行数；撞上唯一索引时为唯一键重复的错误</returns>
    private async Task<Result<int>> UpdateCheckedAsync(object entityOrList, IReadOnlyList<TEntity> written)
    {
        try
        {
            // 逐条执行命令，累计影响的行数
            var affected = 0;
            foreach (var command in Commands(entityOrList))
            {
                affected += await UpdateAsync(command).ConfigureAwait(false);
            }

            return affected;
        }
        catch (DbException)
        {
            // 写入失败：另开连接核对是不是撞上了唯一索引；分表实体不核对
            string? index;
            using (var fresh = FreshOnPrimary())
            {
                index = _isSplitTable ? null : await UniqueKeyConflicts.FindAsync<TEntity, TKey>(Client, fresh, written).ConfigureAwait(false);
            }

            // 没撞上：是别的原因，异常原样抛出
            if (index is null)
            {
                throw;
            }

            // 确认是唯一键重复：把工作单元标为失败，之后提交也返回这个错误
            var conflict = UniqueKeyConflict(index);
            _unitOfWork.Fail(conflict);
            return conflict;
        }
    }

    /// <summary>
    /// 插入单个实体或实体列表
    /// </summary>
    /// <remarks>
    /// 分表实体按 <c>[SplitField]</c> 的值落表（列表按表分组，缺少的分表由 SqlSugar 建出）
    /// </remarks>
    /// <param name="entityOrList">单个实体或实体列表</param>
    /// <returns>影响的行数</returns>
    private Task<int> InsertAsync(object entityOrList) => TextAsParametersAsync(entityOrList, () =>
    {
        // 本实体开了差异日志：改走带日志的入口
        if (_diffLog is { } diffLog)
        {
            return DiffLogged.InsertAsync(Client, entityOrList, _isSplitTable, diffLog);
        }

        return _isSplitTable ? Client.InsertableByObject(entityOrList).SplitTable().ExecuteCommandAsync() : Client.InsertableByObject(entityOrList).ExecuteCommandAsync();
    });

    /// <summary>
    /// 按主键整行更新单个实体或实体列表
    /// </summary>
    /// <remarks>
    /// 分表实体按 <c>[SplitField]</c> 的值定位所在的表，所以分表字段写入后不要再改
    /// </remarks>
    /// <param name="entityOrList">单个实体或实体列表</param>
    /// <returns>影响的行数</returns>
    private Task<int> UpdateAsync(object entityOrList) => TextAsParametersAsync(entityOrList, () =>
    {
        // 几列主键里有带转换器的（约定的 DateTimeOffset 列等）：SqlSugar 更新单个实体时给每一列主键都找转换器，没有的那列就空引用
        if (entityOrList is TEntity row && Keys.Count > 1 && Keys.Exists(static key => key.SqlParameterDbType is Type))
        {
            return Conditional.UpdateRowAsync(Client, row, _diffLog);
        }

        // 本实体开了差异日志：改走带日志的入口
        if (_diffLog is { } diffLog)
        {
            return DiffLogged.UpdateAsync(Client, entityOrList, _isSplitTable, diffLog);
        }

        return _isSplitTable ? Client.UpdateableByObject(entityOrList).SplitTable().ExecuteCommandAsync() : Client.UpdateableByObject(entityOrList).ExecuteCommandAsync();
    });

    /// <summary>
    /// 执行一次写入，SqlSugar 会拼成字面量的文本改按参数传
    /// </summary>
    /// <param name="entityOrList">单个实体或实体列表</param>
    /// <param name="write">写入</param>
    /// <returns>影响的行数</returns>
    private static Task<int> TextAsParametersAsync(object entityOrList, Func<Task<int>> write)
        // 不分表的单个实体本来就逐列按参数传；分表时单个实体也按列表更新
        => entityOrList is TEntity && !_isSplitTable ? write() : TextParameters.WriteAsync(entityOrList, write);

    /// <summary>
    /// 按主键物理删除单个实体或实体列表
    /// </summary>
    /// <remarks>
    /// 分表实体按 <c>[SplitField]</c> 的值定位所在的表；开了差异日志的一并记下。要删的行都已加锁取到，语句却少删了，说明条件没对上或被数据库的触发器拦下，抛出 <see cref="InvalidOperationException"/>，不当成删掉了
    /// </remarks>
    /// <param name="entityOrList">单个实体或实体列表</param>
    private async Task DeleteAsync(object entityOrList)
    {
        var rows = entityOrList as List<TEntity> ?? [(TEntity)entityOrList];
        var deleted = await Conditional.DeleteRowsAsync(Client, rows, _diffLog).ConfigureAwait(false);
        // 负数是数据库没有报行数（SQL Server 开了 NOCOUNT），无从核对
        if (deleted >= 0 && deleted < rows.Count)
        {
            throw new InvalidOperationException($"Deleting {rows.Count} locked row(s) of '{typeof(TEntity).Name}' removed only {deleted}; the rows are still in the database.");
        }
    }

    /// <summary>
    /// 本实体带差异日志的写入入口
    /// </summary>
    /// <remarks>
    /// 按闭合类型构造 <see cref="DiffLoggedWrites{T}"/>，实体没有公开无参构造函数时抛出（SqlSugar 的按对象入口同样要求）
    /// </remarks>
    private static IDiffLoggedWrites DiffLogged
        => _diffLoggedWrites ??= (IDiffLoggedWrites)Activator.CreateInstance(typeof(DiffLoggedWrites<>).MakeGenericType(typeof(TEntity)))!;

    /// <summary>
    /// 本实体按条件的写入入口
    /// </summary>
    /// <remarks>
    /// 按闭合类型构造 <see cref="ConditionalWrites{T}"/>，实体没有公开无参构造函数时抛出
    /// </remarks>
    private static IConditionalWrites<TEntity> Conditional
        => _conditionalWrites ??= (IConditionalWrites<TEntity>)Activator.CreateInstance(typeof(ConditionalWrites<>).MakeGenericType(typeof(TEntity)))!;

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
        // 读取 Client 即完成“必须有活动工作单元”的校验
        _ = Client;
        if (_unitOfWork.IsReadOnly)
        {
            var rejected = Error.Unexpected(PersistenceErrors.ReadOnly, PersistenceMessages.ReadOnly);
            _unitOfWork.Fail(rejected);
            return rejected;
        }

        // 可以写：确保事务已开启，写入都落在同一个事务里
        await _unitOfWork.EnsureTransactionAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// 在可见性过滤之上追加查询自身的过滤规约
    /// </summary>
    /// <remarks>
    /// 规约先经 <see cref="NullableComparisonRewriter"/>，可空值类型与 null 的比较按 <c>IS NULL</c> 语义翻译
    /// </remarks>
    /// <param name="query">查询，取其中的过滤条件与是否包含已软删除</param>
    /// <param name="criteria">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>施加了可见性与查询过滤的查询，还没有执行</returns>
    private ISugarQueryable<TEntity> Filtered(EntityQuery<TEntity> query, ISpecification<TEntity>? criteria)
    {
        var source = Visible(query.IncludeDeleted, criteria);
        return query.Filter is null ? source : source.Where(NullableComparisonRewriter.Rewrite(query.Filter.Criteria));
    }

    /// <summary>
    /// 软删除、租户与实体过滤器的条件显式施加在查询上
    /// </summary>
    /// <remarks>
    /// 与写入路径对取回行的判定一致，与直查入口 <see cref="SqlSugarVisibility.VisibleAsync{TEntity}"/> 同一套条件；无租户（null）的调用匹配不到任何多租户实体
    /// </remarks>
    /// <param name="includeDeleted">为真时不排除已软删除的行</param>
    /// <param name="criteria">实体过滤器合并后的条件；不限制时为 <see langword="null"/></param>
    /// <returns>只含当前调用可见的行的查询，还没有执行</returns>
    private ISugarQueryable<TEntity> Visible(bool includeDeleted, ISpecification<TEntity>? criteria)
        => SqlSugarVisibility.Apply(Client.Queryable<TEntity>(), _unitOfWork.TenantId, includeDeleted, criteria);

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
