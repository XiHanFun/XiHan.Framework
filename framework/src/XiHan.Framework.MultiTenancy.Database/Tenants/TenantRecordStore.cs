// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.MultiTenancy.Abstractions;
using XiHan.Framework.MultiTenancy.Abstractions.Sharding;
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.MultiTenancy.Database.Tenants;

/// <summary>
/// 租户目录的批量读写
/// </summary>
/// <remarks>
/// 作用域服务，须在调用的 Transaction 阶段内使用，用调用方的工作单元。一次查询取回已有行，再用仓储的批量方法一次写入。写入后立即让 <see cref="DatabaseTenantStore"/>（所有共用缓存的实例，ADR-0229）与分片解析器（装配了才有）丢弃对应租户的缓存。
/// 写入在事务提交后才对别的调用可见，所以失效两次（ADR-0194）：写入时一次，作用域释放时（调用已提交或回滚）再一次；缓存按代数丢弃失效之前开始的读取，提交之前读回的旧租户不会留在缓存里。
/// 写入时的失效遇到缓存后端故障就抛出（携带 <c>CACHING_UNAVAILABLE_001</c>），调用失败、事务回滚：停用、迁库传不到别的实例时不报成功。释放时的失效遇到故障只记错误日志，已提交的写入在 <see cref="DatabaseMultiTenancyOptions.CacheTimeToLive"/> 内对所有实例生效
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class TenantRecordStore : ITenantAdministration, IAsyncDisposable, IDisposable
{
    /// <summary>
    /// 本作用域里写过的租户：作用域释放时（提交或回滚之后）再失效一次
    /// </summary>
    private readonly HashSet<string> _written = new(StringComparer.Ordinal);

    /// <summary>
    /// 仓储（调用方作用域里的）
    /// </summary>
    private readonly IRepository<TenantRecord, string> _repository;

    /// <summary>
    /// 单例目录
    /// </summary>
    /// <remarks>
    /// 写入后失效其缓存
    /// </remarks>
    private readonly DatabaseTenantStore _catalog;

    /// <summary>
    /// 分片解析器
    /// </summary>
    /// <remarks>
    /// 没有装配分片能力时为 <see langword="null"/>
    /// </remarks>
    private readonly ITenantShardResolver? _shards;

    /// <summary>
    /// 日志
    /// </summary>
    /// <remarks>
    /// 记释放时失效失败
    /// </remarks>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <paramref name="shards"/> 是可选依赖，容器里没有时为 <see langword="null"/>
    /// </remarks>
    /// <param name="repository">调用方作用域里的租户仓储，写入随调用方的工作单元提交</param>
    /// <param name="catalog">租户目录，写入后让它丢弃缓存</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="shards">分片解析器，写入后让它丢弃缓存的分片</param>
    public TenantRecordStore(IRepository<TenantRecord, string> repository, DatabaseTenantStore catalog, ILoggerFactory loggerFactory, ITenantShardResolver? shards = null)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _logger = loggerFactory.CreateLogger<TenantRecordStore>();
        _shards = shards;
    }

    /// <summary>
    /// 新增或整体覆盖，按顺序逐项返回
    /// </summary>
    /// <remarks>
    /// 同一租户在同一批里后者覆盖前者（同一行只写一次，各项结果相同）
    /// </remarks>
    /// <param name="tenants">要新增或覆盖的租户</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、按位对应的结果</returns>
    public async ValueTask<IReadOnlyList<Result>> UpsertAsync(IReadOnlyList<TenantInfo> tenants, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenants);
        // 空集合：不访问数据库
        if (tenants.Count == 0)
        {
            return [];
        }

        // 第一步：一次查回已有的行；没查到的 ID 再查一遍是不是已删除的
        var ids = tenants.Select(static t => t.Id).Distinct(StringComparer.Ordinal).ToList();
        var existing = (await _repository.FindManyAsync(ids, cancellationToken).ConfigureAwait(false)).ToDictionary(static r => r.Id, StringComparer.Ordinal);
        var retired = await RetiredAsync([.. ids.Where(id => !existing.ContainsKey(id))], cancellationToken).ConfigureAwait(false);
        // 第二步：给每一项分配槽位。非负数是 updates 的下标，按位取反的负数是 additions 的下标，int.MinValue 表示 ID 已退役
        // 同一租户在一批里只对应一行：已有的更新、没有的新增；后出现的项整份覆盖同一行，各项结果指向同一行的结果
        var rows = new Dictionary<string, int>(StringComparer.Ordinal);
        var updates = new List<TenantRecord>();
        var additions = new List<TenantRecord>();
        var slots = new int[tenants.Count];
        for (var index = 0; index < tenants.Count; index++)
        {
            var tenant = tenants[index];
            // 墓碑：按租户 ID 归属的数据不随删除清理，复用这个 ID 的新租户会接手它们（ADR-0225）
            if (retired.Contains(tenant.Id))
            {
                slots[index] = int.MinValue;
                continue;
            }

            // 同一批里前面出现过：在同一行上再覆盖一次，沿用它的槽位
            if (rows.TryGetValue(tenant.Id, out var slot))
            {
                TenantRecordMapping.Apply(slot >= 0 ? updates[slot] : additions[~slot], tenant);
                slots[index] = slot;
                continue;
            }

            // 库里已有：整份覆盖，归入更新
            if (existing.TryGetValue(tenant.Id, out var found))
            {
                TenantRecordMapping.Apply(found, tenant);
                updates.Add(found);
                slot = updates.Count - 1;
            }
            else
            {
                // 库里没有：新建一行，归入新增
                additions.Add(TenantRecordMapping.ToRecord(tenant));
                slot = ~(additions.Count - 1);
            }

            rows[tenant.Id] = slot;
            slots[index] = slot;
        }

        // 第三步：更新与新增各用一次批量写入
        var updated = updates.Count == 0 ? [] : await _repository.UpdateRangeAsync(updates, cancellationToken).ConfigureAwait(false);
        var added = additions.Count == 0 ? [] : await _repository.AddRangeAsync(additions, cancellationToken).ConfigureAwait(false);
        var results = new Result[tenants.Count];
        // 第四步：按槽位把批量写入的结果对应回入参的顺序
        for (var index = 0; index < tenants.Count; index++)
        {
            var slot = slots[index];
            results[index] = slot == int.MinValue
                ? Error.Conflict(MultiTenancyErrors.IdRetired, MultiTenancyMessages.TenantIdRetired, MessageArguments.Of(("tenantId", tenants[index].Id)))
                : slot >= 0 ? updated[slot] : added[~slot];
        }

        // 第五步：写入后立即失效缓存；失败即抛出，调用方的事务随之回滚
        await InvalidateAsync(ids, cancellationToken).ConfigureAwait(false);
        return results;
    }

    /// <summary>
    /// 在给定的 ID 里找出已删除的（墓碑）
    /// </summary>
    /// <remarks>
    /// 只查读不到的那些 ID；按查询的取出上限分段
    /// </remarks>
    /// <param name="ids">要核对的租户 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>其中已删除的租户 ID</returns>
    private async ValueTask<HashSet<string>> RetiredAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var retired = new HashSet<string>(StringComparer.Ordinal);
        // 每段不超过查询的取出上限，免得结果被截断
        foreach (var chunk in ids.Chunk(EntityQuery.DefaultMaxTake))
        {
            var query = EntityQuery.All<TenantRecord>().Where(new Specification<TenantRecord>(r => chunk.Contains(r.Id))).Page(0, chunk.Length) with { IncludeDeleted = true };
            // 查询带上已软删除的行，只有真正删除了的才算墓碑
            foreach (var row in await _repository.ListAsync(query, cancellationToken).ConfigureAwait(false))
            {
                if (row.IsDeleted)
                {
                    retired.Add(row.Id);
                }
            }
        }

        return retired;
    }

    /// <summary>
    /// 删除，按顺序逐项返回
    /// </summary>
    /// <remarks>
    /// 不存在 → <see cref="MultiTenancyErrors.NotFound"/>，同一批里同一 ID 第二次同样不存在。ID 不合法是编程错误，整批在触库前抛出。删除是软删除，行留作墓碑（ADR-0225）
    /// </remarks>
    /// <param name="tenantIds">要删除的租户 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与入参等长、按位对应的结果</returns>
    public async ValueTask<IReadOnlyList<Result>> RemoveAsync(IReadOnlyList<string> tenantIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantIds);
        // 空集合：不访问数据库
        if (tenantIds.Count == 0)
        {
            return [];
        }

        // 第一步：校验 ID 并一次查回已有的行
        var ids = tenantIds.Select(TenantIdentifier.Validate).Distinct(StringComparer.Ordinal).ToList();
        var existing = (await _repository.FindManyAsync(ids, cancellationToken).ConfigureAwait(false)).ToDictionary(static r => r.Id, StringComparer.Ordinal);
        // 第二步：挑出要删的行；槽位是 removals 的下标，-1 表示不存在
        var removals = new List<TenantRecord>();
        var slots = new int[tenantIds.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < tenantIds.Count; index++)
        {
            // 第一次出现且存在的 ID 进入批量删除；重复出现或不存在的直接记为 NotFound
            if (seen.Add(tenantIds[index]) && existing.TryGetValue(tenantIds[index], out var row))
            {
                removals.Add(row);
                slots[index] = removals.Count - 1;
            }
            else
            {
                slots[index] = -1;
            }
        }

        // 第三步：一次批量删除，再按槽位对应回入参的顺序
        var removed = removals.Count == 0 ? [] : await _repository.RemoveRangeAsync(removals, cancellationToken).ConfigureAwait(false);
        var results = new Result[tenantIds.Count];
        for (var index = 0; index < tenantIds.Count; index++)
        {
            Result outcome = slots[index] >= 0
                ? removed[slots[index]]
                : Error.NotFound(MultiTenancyErrors.NotFound, MultiTenancyMessages.TenantNotFound, MessageArguments.Of(("tenantId", tenantIds[index])));
            results[index] = outcome;
        }

        // 第四步：写入后立即失效缓存；失败即抛出，调用方的事务随之回滚
        await InvalidateAsync(ids, cancellationToken).ConfigureAwait(false);
        return results;
    }

    /// <summary>
    /// 让目录与分片解析器丢弃这些租户的缓存
    /// </summary>
    /// <remarks>
    /// 目录的失效遇到缓存后端故障时抛出：写入还没提交，调用失败即回滚
    /// </remarks>
    /// <param name="tenantIds">写过的租户 ID，可以重复</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async ValueTask InvalidateAsync(IReadOnlyList<string> tenantIds, CancellationToken cancellationToken)
    {
        // 先记下再失效：失效抛出时调用已失败，释放时的第二次失效对回滚无害
        _written.UnionWith(tenantIds);
        _shards?.Invalidate(tenantIds);
        await _catalog.InvalidateAsync(tenantIds, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 作用域释放：再让写过的租户失效一次
    /// </summary>
    /// <remarks>
    /// 管道里的调用先提交、后释放作用域：此后的读取看到的是提交之后的行。可以重复调用。缓存后端故障只记错误日志、不抛出：写入已经提交，作用域释放不能失败
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        // 这个作用域没写过租户，或已经释放过
        if (_written.Count == 0)
        {
            return;
        }

        // 先取走再清空：重复释放时不会再失效一遍
        string[] written = [.. _written];
        _written.Clear();
        _shards?.Invalidate(written);
        try
        {
            // 释放时没有调用方的取消令牌，也不应被取消：这一次失效决定已提交的写入多快对别的实例可见
            await _catalog.InvalidateAsync(written, CancellationToken.None).ConfigureAwait(false);
        }
        catch (FrameworkException exception) when (exception.Code == CachingErrors.StoreUnavailable)
        {
            // 缓存后端故障：只记日志，别的实例等缓存条目过期后看到变化
            LogInvalidationFailed(_logger, written.Length, exception);
        }
    }

    /// <summary>
    /// 同步释放：等待 <see cref="DisposeAsync"/> 完成
    /// </summary>
    /// <remarks>
    /// 容器同步释放作用域时走这里；内存缓存同步完成，跨进程缓存会阻塞到失效写完，应优先异步释放作用域
    /// </remarks>
    public void Dispose()
    {
        var pending = DisposeAsync();
        // 没有同步完成才需要阻塞等待
        if (!pending.IsCompletedSuccessfully)
        {
            pending.AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// 释放时失效失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="count">没能失效的租户数</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Invalidating the cached catalog entries of {Count} tenants after the write failed because the cache is unavailable; other instances see the change once their cached entries expire.")]
    private static partial void LogInvalidationFailed(ILogger logger, int count, Exception exception);
}
