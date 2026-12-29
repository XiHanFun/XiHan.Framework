// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using XiHan.Framework.Domain.Entities;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.InMemory;

/// <summary>
/// 内存存储
/// </summary>
/// <remarks>
/// 每种实体一张有界的表。单例。同时是健康项 <see cref="InMemoryPersistenceFeature.HealthName"/> 的贡献者：任一张表满即 Degraded
/// </remarks>
/// <param name="options">每种实体的容量上限</param>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class InMemoryStore(InMemoryPersistenceOptions options) : IHealthContributor
{
    /// <summary>
    /// 按实体类型索引的表
    /// </summary>
    /// <remarks>
    /// 值是对应的 <see cref="InMemoryTable{TEntity, TKey}"/>，并发创建由字典保证只保留一张
    /// </remarks>
    private readonly ConcurrentDictionary<Type, object> _tables = new();

    /// <summary>
    /// 最近分配的建表序号
    /// </summary>
    /// <remarks>
    /// 表的加锁次序；并发建表时落选的那张也会占一个序号，不影响次序的唯一性
    /// </remarks>
    private long _order;

    /// <summary>
    /// 选项
    /// </summary>
    public InMemoryPersistenceOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>
    /// 取实体的表
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TKey">标识类型</typeparam>
    /// <returns>该实体的表；第一次取用时建出，并分配一个递增的序号供多表加锁排序</returns>
    internal InMemoryTable<TEntity, TKey> Table<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull, IEquatable<TKey>
        => (InMemoryTable<TEntity, TKey>)_tables.GetOrAdd(typeof(TEntity), _ => new InMemoryTable<TEntity, TKey>(Options.MaxEntitiesPerType) { Order = Interlocked.Increment(ref _order) });

    /// <summary>
    /// 清空全部表
    /// </summary>
    public void Clear() => _tables.Clear();

    /// <inheritdoc />
    public IReadOnlyList<ContributorStatus> Check()
    {
        // 任一张表满即 Degraded：对该实体的新增会被 CapacityExceeded 拒绝；按实体名序数顺序取第一个，报告稳定
        var full = _tables.Values.OfType<IInMemoryTable>().Where(static table => table.Count >= table.Capacity).OrderBy(static table => table.EntityName, StringComparer.Ordinal).FirstOrDefault();
        return
        [
            full is null
                ? new ContributorStatus(InMemoryPersistenceFeature.HealthName, LifecycleState.Ready)
                : new ContributorStatus(InMemoryPersistenceFeature.HealthName, LifecycleState.Degraded)
                {
                    Error = Error.Unavailable(PersistenceErrors.CapacityExceeded, PersistenceMessages.CapacityExceeded, MessageArguments.Of(("entity", full.EntityName), ("capacity", full.Capacity))),
                },
        ];
    }
}
