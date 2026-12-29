// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Repositories;

/// <summary>
/// 仓储的常用读取、按条件写入与锁行读取
/// </summary>
/// <remarks>
/// 常用读取由 <see cref="IRepository{TEntity, TKey}"/> 的方法拼出，任何 Provider 都能用。按条件写入与锁行读取是可选能力（<see cref="IConditionalRepository{TEntity}"/>、<see cref="ILockingRepository{TEntity, TKey}"/>），框架的三个 Provider 都实现（ADR-0406）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class RepositoryExtensions
{
    /// <summary>
    /// 取出满足条件的全部行
    /// </summary>
    /// <remarks>
    /// 只查一次，不受一次最多 <see cref="EntityQuery.DefaultMaxTake"/> 行的限制，按标识排。行数由条件决定，条件要足够窄：全部结果都会放进内存
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="criteria">过滤条件</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部匹配且可见的实体</returns>
    public static ValueTask<IReadOnlyList<TEntity>> ListAllAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, Expression<Func<TEntity, bool>> criteria, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
        => repository.ListAllAsync(EntityQuery.All<TEntity>().Where(criteria), cancellationToken);

    /// <summary>
    /// 取出满足查询的全部行
    /// </summary>
    /// <remarks>
    /// 先按查询的排序，末尾再按标识排，次序总是稳定的。查询带了 <c>Skip</c> 或 <c>Take</c> 时抛出 <see cref="ArgumentException"/>：要分页用 <see cref="IRepository{TEntity, TKey}.ListAsync"/>
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="query">查询，用来带排序、时间范围与是否包含已软删除</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部匹配且可见的实体</returns>
    public static ValueTask<IReadOnlyList<TEntity>> ListAllAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, EntityQuery<TEntity> query, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        // 已经按标识排过就不再追加：SQL Server 不接受同一列在 ORDER BY 里出现两次
        var ordered = query.Orderings.Any(static ordering => IsId(ordering.KeySelector)) ? query : query.OrderBy(static entity => entity.Id);
        return repository.ListAsync(ordered with { Unbounded = true }, cancellationToken);
    }

    /// <summary>
    /// 取满足条件的第一行，按标识排
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="criteria">过滤条件</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>第一个匹配且可见的实体；没有匹配的时没有值</returns>
    public static ValueTask<Maybe<TEntity>> FirstAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, Expression<Func<TEntity, bool>> criteria, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
        => repository.FirstAsync(EntityQuery.All<TEntity>().Where(criteria), cancellationToken);

    /// <summary>
    /// 按查询的排序取第一行
    /// </summary>
    /// <remarks>
    /// 查询没有写排序时按标识排
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="query">查询，其中的 <c>Take</c> 不起作用</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>第一个匹配且可见的实体；没有匹配的时没有值</returns>
    public static async ValueTask<Maybe<TEntity>> FirstAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, EntityQuery<TEntity> query, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        var ordered = query.Orderings.Count > 0 ? query : query.OrderBy(static entity => entity.Id);
        var rows = await repository.ListAsync(ordered with { Unbounded = false, Take = 1 }, cancellationToken).ConfigureAwait(false);
        return rows.Count > 0 ? Maybe.Some(rows[0]) : default;
    }

    /// <summary>
    /// 有没有满足条件的行
    /// </summary>
    /// <remarks>
    /// 至多取一行，不数完全部匹配的行；只想知道有没有时用它，不用计数和 0 比
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="criteria">过滤条件</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>有匹配且可见的行为真</returns>
    public static ValueTask<bool> AnyAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, Expression<Func<TEntity, bool>> criteria, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
        => repository.AnyAsync(EntityQuery.All<TEntity>().Where(criteria), cancellationToken);

    /// <summary>
    /// 有没有满足查询的行
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="query">查询，其中的排序与 <c>Take</c> 不起作用</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>有匹配且可见的行为真</returns>
    public static async ValueTask<bool> AnyAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, EntityQuery<TEntity> query, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        // 只看有没有，排序是白花的
        var rows = await repository.ListAsync(query with { Orderings = [], Unbounded = false, Take = 1 }, cancellationToken).ConfigureAwait(false);
        return rows.Count > 0;
    }

    /// <summary>
    /// 数满足条件的行
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="criteria">过滤条件</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>匹配且可见的行数</returns>
    public static ValueTask<long> CountAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, Expression<Func<TEntity, bool>> criteria, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(repository);
        return repository.CountAsync(EntityQuery.All<TEntity>().Where(criteria), cancellationToken);
    }

    /// <summary>
    /// 按标识集合取成字典，一次往返
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="ids">实体标识，允许重复</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>标识到实体的映射；不存在或不可见的不在其中</returns>
    public static async ValueTask<IReadOnlyDictionary<TKey, TEntity>> FindMapAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, IReadOnlyList<TKey> ids, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(repository);
        var rows = await repository.FindManyAsync(ids, cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(static entity => entity.Id);
    }

    /// <summary>
    /// 改掉满足条件的行
    /// </summary>
    /// <remarks>
    /// 算一次修改：写修改时间、换并发戳。其余规则见收查询与选项的重载
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="criteria">过滤条件</param>
    /// <param name="set">逐列给出要改的值</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>改到的行数，没有匹配的行时为 0；不支持或只读时为对应的错误</returns>
    public static ValueTask<Result<long>> UpdateWhereAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, Expression<Func<TEntity, bool>> criteria, Action<EntityUpdate<TEntity>> set, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
        => repository.UpdateWhereAsync(EntityQuery.All<TEntity>().Where(criteria), set, UpdateWhereOptions.Default, cancellationToken);

    /// <summary>
    /// 按选项改掉满足条件的行
    /// </summary>
    /// <remarks>
    /// 规则见收查询与选项的重载
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="criteria">过滤条件</param>
    /// <param name="set">逐列给出要改的值</param>
    /// <param name="options">更新选项</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>改到的行数，没有匹配的行时为 0；不支持或只读时为对应的错误</returns>
    public static ValueTask<Result<long>> UpdateWhereAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, Expression<Func<TEntity, bool>> criteria, Action<EntityUpdate<TEntity>> set, UpdateWhereOptions options, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
        => repository.UpdateWhereAsync(EntityQuery.All<TEntity>().Where(criteria), set, options, cancellationToken);

    /// <summary>
    /// 改掉满足查询的行
    /// </summary>
    /// <remarks>
    /// 算一次修改：写修改时间、换并发戳。其余规则见收选项的重载
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="query">查询，只能带过滤条件与时间范围提示</param>
    /// <param name="set">逐列给出要改的值</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>改到的行数，没有匹配的行时为 0；不支持或只读时为对应的错误</returns>
    public static ValueTask<Result<long>> UpdateWhereAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, EntityQuery<TEntity> query, Action<EntityUpdate<TEntity>> set, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
        => repository.UpdateWhereAsync(query, set, UpdateWhereOptions.Default, cancellationToken);

    /// <summary>
    /// 按选项改掉满足查询的行
    /// </summary>
    /// <remarks>
    /// 不取出实体，一次调用改完。租户、未删除与实体过滤器的条件由仓储加上，不可见的行改不到；一行都没改到是成功、值为 0，是不是冲突由调用方判断。不产生领域事件；撞上唯一索引时数据库的异常原样抛出，改业务键用 <see cref="IRepository{TEntity, TKey}.UpdateAsync"/>。没有过滤条件、一列都没设，或查询带了排序、分页、已软删除的行时抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="query">查询，只能带过滤条件与时间范围提示；按时间分表的实体据后者选表</param>
    /// <param name="set">逐列给出要改的值</param>
    /// <param name="options">更新选项</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>改到的行数，没有匹配的行时为 0；不支持或只读时为对应的错误</returns>
    public static ValueTask<Result<long>> UpdateWhereAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, EntityQuery<TEntity> query, Action<EntityUpdate<TEntity>> set, UpdateWhereOptions options, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(options);
        RequireCriteriaOnly(query);
        // 更新只看得到未删除的行，要求包含已删除的行是写错了
        if (query.IncludeDeleted)
        {
            throw new ArgumentException("A conditional update never touches deleted rows; 'IncludeDeleted' must be false.", nameof(query));
        }

        var update = new EntityUpdate<TEntity>();
        set(update);
        // 一列都没设：拼不出更新语句
        if (update.Properties.Count == 0)
        {
            throw new ArgumentException("The update sets no property.", nameof(set));
        }

        return repository is IConditionalRepository<TEntity> conditional
            ? conditional.UpdateWhereAsync(query, update, options, cancellationToken)
            : ValueTask.FromResult<Result<long>>(NotSupported<TEntity>(nameof(IConditionalRepository<>)));
    }

    /// <summary>
    /// 物理删除满足条件的行
    /// </summary>
    /// <remarks>
    /// 规则见收查询的重载
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="criteria">过滤条件</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删掉的行数，没有匹配的行时为 0；不支持或只读时为对应的错误</returns>
    public static ValueTask<Result<long>> PurgeWhereAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, Expression<Func<TEntity, bool>> criteria, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
        => repository.PurgeWhereAsync(EntityQuery.All<TEntity>().Where(criteria), cancellationToken);

    /// <summary>
    /// 物理删除满足查询的行
    /// </summary>
    /// <remarks>
    /// 用来清理过期数据：不看软删除协议，已软删除的行一起删，删掉就找不回来。租户与实体过滤器的条件由仓储加上，不可见的行删不掉。不产生领域事件。要软删除的先 <c>ListAllAsync</c> 再 <see cref="IRepository{TEntity, TKey}.RemoveRangeAsync"/>。没有过滤条件，或查询带了排序、分页时抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="query">查询，只能带过滤条件与时间范围提示；按时间分表的实体据后者选表</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>删掉的行数，没有匹配的行时为 0；不支持或只读时为对应的错误</returns>
    public static ValueTask<Result<long>> PurgeWhereAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, EntityQuery<TEntity> query, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(repository);
        RequireCriteriaOnly(query);
        return repository is IConditionalRepository<TEntity> conditional
            ? conditional.PurgeWhereAsync(query, cancellationToken)
            : ValueTask.FromResult<Result<long>>(NotSupported<TEntity>(nameof(IConditionalRepository<>)));
    }

    /// <summary>
    /// 锁住一行再读
    /// </summary>
    /// <remarks>
    /// 读到的是锁住之后的最新值，到工作单元结束之前别的工作单元改不了它。用在先读后算、又不能靠并发冲突重试的地方，如发号。只读工作单元里抛出携带 <see cref="PersistenceErrors.ReadOnly"/> 的 <see cref="FrameworkException"/>
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="id">实体标识</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>锁住的实体；不存在或不可见时没有值</returns>
    public static async ValueTask<Maybe<TEntity>> FindForUpdateAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, TKey id, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(id);
        var rows = await repository.FindManyForUpdateAsync([id], cancellationToken).ConfigureAwait(false);
        return rows.Count > 0 ? Maybe.Some(rows[0]) : default;
    }

    /// <summary>
    /// 锁住这些行再读
    /// </summary>
    /// <remarks>
    /// 语义同 <c>FindForUpdateAsync</c>，一次往返锁住全部
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <param name="repository">仓储</param>
    /// <param name="ids">实体标识，允许重复；为空时不触后端、不开事务</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>存在且可见的实体，顺序按入参；重复的标识只返回一次</returns>
    public static ValueTask<IReadOnlyList<TEntity>> FindManyForUpdateAsync<TEntity, TKey>(this IRepository<TEntity, TKey> repository, IReadOnlyList<TKey> ids, CancellationToken cancellationToken)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(ids);
        // 读取没有结果可返回错误，Provider 不支持时只能抛出
        if (repository is not ILockingRepository<TEntity, TKey> locking)
        {
            var error = NotSupported<TEntity>(nameof(ILockingRepository<,>));
            throw new FrameworkException(error.Code, error.Message);
        }

        return locking.FindManyForUpdateAsync(ids, cancellationToken);
    }

    /// <summary>
    /// 按条件写入的查询只能带过滤条件与时间范围提示
    /// </summary>
    /// <remarks>
    /// 没有过滤条件多半是漏写了，照做会改掉或删掉整张表；排序与分页在一条更新或删除语句里没有意义
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="query">要核对的查询</param>
    private static void RequireCriteriaOnly<TEntity>(EntityQuery<TEntity> query)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Filter is null)
        {
            throw new ArgumentException("A conditional write requires a filter; write 'e => true' to touch every visible row on purpose.", nameof(query));
        }

        if (query.Orderings.Count > 0 || query.Skip > 0 || query.Take < EntityQuery.DefaultMaxTake)
        {
            throw new ArgumentException("A conditional write takes no ordering, 'Skip' or 'Take'.", nameof(query));
        }
    }

    /// <summary>
    /// 排序键是不是实体的标识
    /// </summary>
    /// <param name="keySelector">排序键</param>
    /// <returns>直接取标识时为真</returns>
    private static bool IsId(LambdaExpression keySelector)
    {
        var body = keySelector.Body;
        // 值类型的标识装箱成 object，外面包着一层转换
        while (body is UnaryExpression { NodeType: ExpressionType.Convert } convert)
        {
            body = convert.Operand;
        }

        return body is MemberExpression { Member.Name: nameof(IEntity<>.Id), Expression: ParameterExpression or UnaryExpression { NodeType: ExpressionType.Convert, Operand: ParameterExpression } };
    }

    /// <summary>
    /// 构造仓储没有实现某项可选能力的错误
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <param name="capability">没有实现的接口名</param>
    /// <returns>不支持该能力的错误，带实体名与接口名</returns>
    private static Error NotSupported<TEntity>(string capability)
        => Error.Unavailable(PersistenceErrors.NotSupported, PersistenceMessages.RepositoryCapabilityNotSupported, MessageArguments.Of(("entity", typeof(TEntity).Name), ("capability", capability)));
}
