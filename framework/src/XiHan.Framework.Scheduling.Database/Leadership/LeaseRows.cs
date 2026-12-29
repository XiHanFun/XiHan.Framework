// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Database.Entities;
using XiHan.Framework.Scheduling.Database.Storage;

namespace XiHan.Framework.Scheduling.Database.Leadership;

/// <summary>
/// 租约行的三个原子步骤
/// </summary>
/// <remarks>
/// 获取、续约、释放，每一步都在自己的工作单元里提交（返回即提交，别的节点立刻看得见）。获取与续约是独立的管道调用，只在应用处于服务状态时进行（引擎不在服务状态的周期不拿不续）；释放不经管道，排空与停止时也能删行（ADR-0091）。跨进程的原子性来自主键唯一约束（插入）与并发戳（接管、续约）：仓储更新先加行锁读当前行再比对戳，戳不同返回冲突
/// </remarks>
internal sealed partial class LeaseRows
{
    /// <summary>
    /// 管道执行（获取与续约）
    /// </summary>
    private readonly StoreInvocation _invocation;

    /// <summary>
    /// 根服务提供者：释放时开新作用域
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志
    /// </summary>
    /// <remarks>
    /// 记录租约表抛出的异常：错误本身不带异常的文本
    /// </remarks>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="app">应用，获取与续约经它的调用管道</param>
    /// <param name="clock">时钟</param>
    /// <param name="logger">日志</param>
    public LeaseRows(IServiceProvider services, App app, TimeProvider clock, ILogger logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _invocation = new StoreInvocation(services, app, logger);
    }

    /// <summary>
    /// 尝试获取
    /// </summary>
    /// <remarks>
    /// 行不存在就插入；存在且已过期就接管；拿到返回到期时刻，被占用（含插入或接管时撞上别的节点）返回成功的无值；其余失败原样返回
    /// </remarks>
    /// <param name="resource">资源名，即租约行的主键</param>
    /// <param name="holder">持有者标识</param>
    /// <param name="token">本次获取的令牌</param>
    /// <param name="timeToLive">存活时间</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>拿到时为到期时刻，被占用为无值；存储失败时为对应的错误</returns>
    public ValueTask<Result<Maybe<DateTimeOffset>>> TryAcquireAsync(string resource, string holder, string token, TimeSpan timeToLive, CancellationToken cancellationToken)
        => _invocation.RunAsync<Maybe<DateTimeOffset>>(async ctx =>
        {
            var repository = StoreInvocation.Repository<SchedulerLeaseEntity>(ctx);
            var now = _clock.GetUtcNow();
            var found = await repository.FindAsync(resource, ctx.CancellationToken).ConfigureAwait(false);
            // 还没有这一行：插入即取得租约
            if (!found.TryGetValue(out var row))
            {
                var expires = now + timeToLive;
                var added = await repository.AddAsync(new SchedulerLeaseEntity { Id = resource, Holder = holder, Token = token, ExpiresAt = expires }, ctx.CancellationToken).ConfigureAwait(false);
                return added.IsSuccess ? Until(expires) : Contended(added.Error!);
            }

            // 未过期的租约属于别人（或还没释放的自己）：不可重入，只能等
            if (row.ExpiresAt > now)
            {
                return Taken();
            }

            // 已过期：换成自己的持有者与令牌接管，原持有者的令牌从此失效
            row.Holder = holder;
            row.Token = token;
            row.ExpiresAt = now + timeToLive;
            var updated = await repository.UpdateAsync(row, ctx.CancellationToken).ConfigureAwait(false);
            return updated.IsSuccess ? Until(row.ExpiresAt) : Contended(updated.Error!);
        }, cancellationToken);

    /// <summary>
    /// 续约
    /// </summary>
    /// <remarks>
    /// 行仍带着 <paramref name="token"/> 时把到期时刻推到现在加存活时间并返回新的到期时刻；行没了、令牌变了或撞上别的节点返回成功的无值
    /// </remarks>
    /// <param name="resource">资源名，即租约行的主键</param>
    /// <param name="token">获取时的令牌</param>
    /// <param name="timeToLive">存活时间，从现在起算</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>续上时为新的到期时刻，已失去为无值；存储失败时为对应的错误</returns>
    public ValueTask<Result<Maybe<DateTimeOffset>>> RenewAsync(string resource, string token, TimeSpan timeToLive, CancellationToken cancellationToken)
        => _invocation.RunAsync<Maybe<DateTimeOffset>>(async ctx =>
        {
            var repository = StoreInvocation.Repository<SchedulerLeaseEntity>(ctx);
            var found = await repository.FindAsync(resource, ctx.CancellationToken).ConfigureAwait(false);
            // 行已被删或令牌变了：租约已归别人，不能续
            if (!found.TryGetValue(out var row) || !string.Equals(row.Token, token, StringComparison.Ordinal))
            {
                return Taken();
            }

            row.ExpiresAt = _clock.GetUtcNow() + timeToLive;
            var updated = await repository.UpdateAsync(row, ctx.CancellationToken).ConfigureAwait(false);
            return updated.IsSuccess ? Until(row.ExpiresAt) : Contended(updated.Error!);
        }, cancellationToken);

    /// <summary>
    /// 释放
    /// </summary>
    /// <remarks>
    /// 只删带着 <paramref name="token"/> 的行；行没了、令牌变了或撞上别的节点都视为已释放。不经管道：在根提供者的新作用域里开可写工作单元、删完即提交（<see cref="UnitOfWorkScope"/>，ADR-0259）；租约表抛出的异常归为存储不可达，调用方取消回滚后照常抛出
    /// </remarks>
    /// <param name="resource">资源名，即租约行的主键</param>
    /// <param name="token">获取时的令牌</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已释放（含行早就不是自己的）为成功；存储失败时为对应的错误</returns>
    public async ValueTask<Result> ReleaseAsync(string resource, string token, CancellationToken cancellationToken)
    {
        // 释放发生在应用不在服务状态的时候（排空中的周期、调度器停止），管道这时拒绝一切调用：经管道就删不掉行，
        // 另一个节点要等租约到期才能接手。租约行是平台数据，不需要 Tenant / Authorize 阶段，所以与健康探针一样直接开工作单元
        var released = await UnitOfWorkScope.RunAsync(
            _services,
            UnitOfWorkOptions.Default,
            async (services, ct) =>
            {
                var repository = services.GetRequiredService<IRepository<SchedulerLeaseEntity, string>>();
                var found = await repository.FindAsync(resource, ct).ConfigureAwait(false);
                // 行没了或已归别人：没有可删的，视为已释放
                if (!found.TryGetValue(out var row) || !string.Equals(row.Token, token, StringComparison.Ordinal))
                {
                    return Result.Success();
                }

                return await repository.RemoveAsync(row, ct).ConfigureAwait(false);
            },
            Unavailable,
            _logger,
            cancellationToken).ConfigureAwait(false);

        // 删行或提交时撞上别的节点（行已被接管或删除）同样视为已释放
        return released.IsSuccess || RecordQueries.IsRace(released.Error!) ? Result.Success() : released;
    }

    /// <summary>
    /// 把释放时抛出的异常归为存储不可达
    /// </summary>
    /// <remarks>
    /// 完整异常只进日志
    /// </remarks>
    /// <param name="exception">异常</param>
    /// <returns>存储不可达的错误</returns>
    private Error Unavailable(Exception exception)
    {
        LogReleaseThrew(_logger, exception);
        return StoreInvocation.Unavailable(exception);
    }

    /// <summary>
    /// 写入失败归类：与别的节点撞上（先插入、先接管、先删除）是被占用，其余原样返回
    /// </summary>
    /// <param name="error">写入失败的错误</param>
    /// <returns>被占用为成功的无值，其余为原错误</returns>
    private static Result<Maybe<DateTimeOffset>> Contended(Error error)
        => RecordQueries.IsRace(error) ? Taken() : Result.Failure<Maybe<DateTimeOffset>>(error);

    /// <summary>
    /// 拿到了，到期时刻是 <paramref name="expiresAt"/>
    /// </summary>
    /// <param name="expiresAt">到期时刻</param>
    /// <returns>带到期时刻的成功结果</returns>
    private static Result<Maybe<DateTimeOffset>> Until(DateTimeOffset expiresAt) => Result.Success(Maybe.Some(expiresAt));

    /// <summary>
    /// 被占用或已失去
    /// </summary>
    /// <remarks>
    /// 是成功的无值，不是失败：原语的成功结果不能携带 <see langword="null"/>
    /// </remarks>
    /// <returns>成功的无值</returns>
    private static Result<Maybe<DateTimeOffset>> Taken() => Result.Success(Maybe.None<DateTimeOffset>());

    /// <summary>
    /// 释放租约行时租约表抛出异常
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Releasing a leader lease row threw; the store is reported as unavailable and the row expires on its own.")]
    private static partial void LogReleaseThrew(ILogger logger, Exception exception);
}
