// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Database.Entities;
using XiHan.Framework.Workflow.Database.Storage;

namespace XiHan.Framework.Workflow.Database.Locking;

/// <summary>
/// 租约行的三个原子步骤
/// </summary>
/// <remarks>
/// 每一步都在根提供者的新作用域里开自己的可写工作单元、返回即提交（<see cref="UnitOfWorkScope"/>，ADR-0259），别的节点立刻看得见——与调用方的事务无关：引擎在调用方事务里取锁时，锁行仍走独立的连接与事务，既不等调用方事务里的行锁，也不随它回滚。不经 <c>App.InvokeAsync</c>：锁是平台数据，不受调用租户、管道各阶段与应用是否在服务状态的影响；新作用域里没有调用，也就没有分片，租约表在默认连接（平台库），或 <see cref="DatabaseWorkflowOptions.LockConnection"/> 指定的命名连接——那时工作单元绑定这个连接，事务只开在租约库上，SQLite 上不去等调用方事务占着的业务库写锁。跨进程的原子性来自主键唯一约束（插入）与并发戳（接管、续约）：仓储更新先加行锁读当前行再比对戳，戳不同返回 <see cref="PersistenceErrors.Concurrency"/>
/// </remarks>
internal sealed partial class LeaseTable
{
    /// <summary>
    /// 根服务提供者：每一步开新作用域
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 每一步开工作单元的选项：可写，绑定 <see cref="DatabaseWorkflowOptions.LockConnection"/>（未配置为缺省落点）
    /// </summary>
    private readonly UnitOfWorkOptions _unitOfWork;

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
    /// <param name="services">根服务提供者</param>
    /// <param name="clock">时钟</param>
    /// <param name="lockConnection">租约表的命名连接；<see langword="null"/> 为缺省落点</param>
    /// <param name="logger">日志，记在使用租约表的组件的类别下</param>
    public LeaseTable(IServiceProvider services, TimeProvider clock, string? lockConnection, ILogger logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _unitOfWork = new UnitOfWorkOptions { Connection = lockConnection };
    }

    /// <summary>
    /// 尝试一次
    /// </summary>
    /// <remarks>
    /// 行不存在就插入；存在且已过期就接管；否则 <see cref="LeaseAttempt.Held"/>。持久化冲突归为 <see cref="LeaseAttempt.Contended"/>，其余失败原样返回
    /// </remarks>
    /// <param name="id">租约行的标识：实例 ID 或领导权的资源名</param>
    /// <param name="holder">本次获取的持有者标记</param>
    /// <param name="lease">租约时长</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>这次尝试的结果；存储失败时为对应的错误</returns>
    public ValueTask<Result<LeaseAttempt>> TryAcquireAsync(string id, string holder, TimeSpan lease, CancellationToken cancellationToken)
        => RunAsync<LeaseAttempt>(async (repository, ct) =>
        {
            var now = _clock.GetUtcNow();
            var found = await repository.FindAsync(id, ct).ConfigureAwait(false);
            // 还没有这一行：插入即取得租约
            if (!found.TryGetValue(out var row))
            {
                var added = await repository.AddAsync(new WorkflowLockRecord { Id = id, Holder = holder, ExpiresAt = now + lease }, ct).ConfigureAwait(false);
                // 插入成功即拿到；标识重复说明别人先插入了，算撞上
                if (added.IsSuccess)
                {
                    return LeaseAttempt.Acquired;
                }

                return string.Equals(added.Error!.Code, PersistenceErrors.Duplicate, StringComparison.Ordinal) ? LeaseAttempt.Contended : added.Error;
            }

            // 未过期的租约属于别人（或还没释放的自己）：不可重入，只能等
            if (row.ExpiresAt > now)
            {
                return LeaseAttempt.Held;
            }

            // 已过期：换上自己的标记与到期时刻来接管
            row.Holder = holder;
            row.ExpiresAt = now + lease;
            var updated = await repository.UpdateAsync(row, ct).ConfigureAwait(false);
            // 更新成功即接管；并发戳冲突或行没了说明别人抢先，算撞上
            if (updated.IsSuccess)
            {
                return LeaseAttempt.Acquired;
            }

            return IsRace(updated.Error!) ? LeaseAttempt.Contended : updated.Error!;
        }, cancellationToken);

    /// <summary>
    /// 续约
    /// </summary>
    /// <remarks>
    /// 行仍由 <paramref name="holder"/> 持有时把到期时间推到现在加租约并返回 <see langword="true"/>；行没了或持有者变了返回 <see langword="false"/>
    /// </remarks>
    /// <param name="id">租约行的标识：实例 ID 或领导权的资源名</param>
    /// <param name="holder">获取时的持有者标记</param>
    /// <param name="lease">租约时长，从现在起算</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>续上为真，租约已归别人为假；存储失败时为对应的错误</returns>
    public ValueTask<Result<bool>> RenewAsync(string id, string holder, TimeSpan lease, CancellationToken cancellationToken)
        => RunAsync<bool>(async (repository, ct) =>
        {
            var found = await repository.FindAsync(id, ct).ConfigureAwait(false);
            // 行没了或换了持有者：租约已归别人，不能续
            if (!found.TryGetValue(out var row) || !string.Equals(row.Holder, holder, StringComparison.Ordinal))
            {
                return false;
            }

            row.ExpiresAt = _clock.GetUtcNow() + lease;
            var updated = await repository.UpdateAsync(row, ct).ConfigureAwait(false);
            // 更新成功即续上；写入时撞上别人，视为已经失去
            if (updated.IsSuccess)
            {
                return true;
            }

            return IsRace(updated.Error!) ? false : updated.Error!;
        }, cancellationToken);

    /// <summary>
    /// 释放
    /// </summary>
    /// <remarks>
    /// 只删自己持有的行；行没了或持有者变了视为已释放
    /// </remarks>
    /// <param name="id">租约行的标识：实例 ID 或领导权的资源名</param>
    /// <param name="holder">获取时的持有者标记</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已释放（含行早就不是自己的）为成功；存储失败时为对应的错误</returns>
    public async ValueTask<Result> ReleaseAsync(string id, string holder, CancellationToken cancellationToken)
    {
        var released = await RunAsync<bool>(async (repository, ct) =>
        {
            var found = await repository.FindAsync(id, ct).ConfigureAwait(false);
            // 行没了或已归别人：没有可删的，视为已释放
            if (!found.TryGetValue(out var row) || !string.Equals(row.Holder, holder, StringComparison.Ordinal))
            {
                return true;
            }

            var removed = await repository.RemoveAsync(row, ct).ConfigureAwait(false);
            return removed.IsSuccess || IsRace(removed.Error!) ? true : removed.Error!;
        }, cancellationToken).ConfigureAwait(false);
        return released.ToResult();
    }

    /// <summary>
    /// 在新作用域的可写工作单元里执行一步：成功即提交，失败或异常即回滚
    /// </summary>
    /// <remarks>
    /// 步骤返回的失败与提交返回的失败（写入阶段的标识重复、并发戳冲突）如实返回，由调用方按竞争处理。异常（连接中断、跨节点同时插入在驱动里抛出的唯一约束冲突）归为存储不可达，由实例锁当作可重试的失败直到等锁超时；调用方取消回滚后照常抛出
    /// </remarks>
    /// <typeparam name="T">步骤返回值的类型</typeparam>
    /// <param name="step">要执行的步骤，参数是租约行的仓储与取消令牌</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>步骤的结果；提交失败或抛出异常时为失败</returns>
    private ValueTask<Result<T>> RunAsync<T>(Func<IRepository<WorkflowLockRecord, string>, CancellationToken, ValueTask<Result<T>>> step, CancellationToken cancellationToken)
        => UnitOfWorkScope.RunAsync(
            _services,
            _unitOfWork,
            (services, ct) => step(services.GetRequiredService<IRepository<WorkflowLockRecord, string>>(), ct),
            Unavailable,
            _logger,
            cancellationToken);

    /// <summary>
    /// 把租约步骤抛出的异常归为存储不可达
    /// </summary>
    /// <remarks>
    /// 完整异常只进日志
    /// </remarks>
    /// <param name="exception">异常</param>
    /// <returns>存储不可达的错误</returns>
    private Error Unavailable(Exception exception)
    {
        LogStepThrew(_logger, exception);
        return StorePartition.Unavailable(exception);
    }

    /// <summary>
    /// 是否是与别的节点的竞争：并发戳冲突或行已被删
    /// </summary>
    /// <param name="error">写入失败的错误</param>
    /// <returns>是竞争造成的为真</returns>
    private static bool IsRace(Error error)
        => error.Code is PersistenceErrors.Concurrency or PersistenceErrors.NotFound;

    /// <summary>
    /// 租约步骤里租约表抛出异常
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "A workflow lease step threw; the store is reported as unavailable.")]
    private static partial void LogStepThrew(ILogger logger, Exception exception);
}
