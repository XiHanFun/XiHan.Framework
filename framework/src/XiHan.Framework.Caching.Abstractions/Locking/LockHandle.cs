// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Locking;

/// <summary>
/// 已获取的锁
/// </summary>
/// <remarks>
/// 释放一次；释放或到期后再释放返回 <see langword="false"/>。抽象基类：锁的实现派生它并实现 <see cref="ReleaseCoreAsync"/>，包外也能实现 <see cref="IDistributedLock"/>；以后加续约只加虚成员，不破坏已有实现（ADR-0165）。
/// 失锁通知 <see cref="Lost"/>、本地到期 <see cref="ExpiresAt"/> 与自动续期由本基类实现，任何锁实现不用改动就获得（ADR-0369）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public abstract class LockHandle : IAsyncDisposable
{
    /// <summary>
    /// 是否已经调用过释放
    /// </summary>
    /// <remarks>
    /// 0 未释放、1 已释放；原子交换保证并发释放也只执行一次
    /// </remarks>
    private int _released;

    /// <summary>
    /// 是否已经失锁
    /// </summary>
    /// <remarks>
    /// 0 持有、1 已失锁；原子交换保证失锁通知只触发一次
    /// </remarks>
    private int _lost;

    /// <summary>
    /// 失锁通知的来源
    /// </summary>
    /// <remarks>
    /// 不释放：不登记计时器、不取等待句柄，没有非托管资源；持有方释放句柄之后可能还拿着它的令牌
    /// </remarks>
    private readonly CancellationTokenSource _lostSignal = new();

    /// <summary>
    /// 带选项获取时的本地到期与自动续期
    /// </summary>
    /// <remarks>
    /// 不带选项获取的句柄为 <see langword="null"/>；只在交给持有方之前设置一次
    /// </remarks>
    private LockKeeper? _keeper;

    /// <summary>
    /// 由锁实现创建句柄
    /// </summary>
    /// <remarks>
    /// 调用方只通过 <see cref="IDistributedLock.TryAcquireAsync"/> 获得
    /// </remarks>
    /// <param name="resource">被锁的资源</param>
    /// <param name="token">本次持有的唯一令牌，不能为空白</param>
    protected LockHandle(CacheKey resource, string token)
    {
        if (resource == default)
        {
            throw new ArgumentException("The locked resource must not be the default value.", nameof(resource));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        Resource = resource;
        Token = token;
    }

    /// <summary>
    /// 被锁的资源
    /// </summary>
    public CacheKey Resource { get; }

    /// <summary>
    /// 本次持有的唯一令牌
    /// </summary>
    /// <remarks>
    /// 只有令牌匹配才能释放
    /// </remarks>
    public string Token { get; }

    /// <summary>
    /// 失锁通知
    /// </summary>
    /// <remarks>
    /// 句柄失锁时取消，至多一次，持有方据此停下手上的工作。失锁是指：<see cref="TryExtendAsync"/>（自动续期或手动）返回 <see langword="false"/>，或抛出（调用方的取消引起的除外）；带选项获取的句柄到了 <see cref="ExpiresAt"/> 还没续上。
    /// 释放不触发，开始释放之后也不再触发。登记的回调在线程池上执行，不在续期或续约的调用里同步执行，回调里可以释放句柄（RFC-0006「等待获取、自动续期与失锁通知」，ADR-0369）
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public CancellationToken Lost => _lostSignal.Token;

    /// <summary>
    /// 本地到期时刻
    /// </summary>
    /// <remarks>
    /// 带选项获取的句柄为取得锁的那次尝试发出请求之前的时刻加存活时间，每次成功续约改为那次续约发出请求之前的时刻加它的存活时间，不晚于存储侧的到期；失锁或释放之后不再更新。不带选项获取的句柄为 <see langword="null"/>
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public DateTimeOffset? ExpiresAt => Volatile.Read(ref _keeper)?.ExpiresAt;

    /// <summary>
    /// 释放
    /// </summary>
    /// <remarks>
    /// 仍持有并成功删除返回 <see langword="true"/>；只执行一次，之后返回 <see langword="false"/>。自动续期的句柄先停止续期、在 <paramref name="cancellationToken"/> 内等进行中的一次续约结束，再删除，释放之后不再续期
    /// </remarks>
    public async ValueTask<bool> ReleaseAsync(CancellationToken cancellationToken)
    {
        // 先置位再释放：即使释放失败（锁已到期、令牌不再匹配）也不重试，句柄从此视为无效
        if (Interlocked.Exchange(ref _released, 1) == 1)
        {
            return false;
        }

        if (Volatile.Read(ref _keeper) is { } keeper)
        {
            // 先停续期再删条目：释放之后不再续期；置位在前，停止期间续约的失败也不再算作失锁
            await keeper.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        return await ReleaseCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 续约
    /// </summary>
    /// <remarks>
    /// 仍持有时把到期时刻重设为现在加 <paramref name="timeToLive"/> 并返回 <see langword="true"/>；已到期、被他人持有、已调用过释放或已失锁返回 <see langword="false"/>。原子，锁在续约期间一直被持有（ADR-0215）。
    /// 返回 <see langword="false"/> 或抛出（调用方的取消引起的除外）时句柄失锁，触发 <see cref="Lost"/>，不重试；带选项获取的句柄的续约一次只进行一个，成功后更新 <see cref="ExpiresAt"/>（ADR-0369）
    /// </remarks>
    public async ValueTask<bool> TryExtendAsync(TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeToLive, TimeSpan.Zero);
        var keeper = Volatile.Read(ref _keeper);
        if (keeper is null)
        {
            return await ExtendOnceAsync(null, timeToLive, cancellationToken).ConfigureAwait(false);
        }

        // 自动与手动的续约串行：本地到期按完成的先后更新，只有这样才不晚于存储侧
        var turn = await keeper.EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExtendOnceAsync(keeper, timeToLive, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            LockKeeper.Exit(turn);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 交给持有方之前开始本地到期与自动续期
    /// </summary>
    /// <remarks>
    /// 由带 <see cref="LockOptions"/> 的获取在取得锁之后调用一次
    /// </remarks>
    /// <param name="options">获取选项</param>
    /// <param name="expiresAt">本地到期时刻</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <exception cref="InvalidOperationException">句柄已经由另一次带选项的获取守着</exception>
    internal void Keep(LockOptions options, DateTimeOffset expiresAt, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        var keeper = new LockKeeper(this, options, expiresAt, clock, loggerFactory);
        if (Interlocked.CompareExchange(ref _keeper, keeper, null) is not null)
        {
            throw new InvalidOperationException("The lock handle is already kept by another acquisition with options.");
        }

        keeper.Start();
    }

    /// <summary>
    /// 失锁
    /// </summary>
    /// <remarks>
    /// 已开始释放或已失锁时什么也不做、返回 <see langword="false"/>；否则停掉本地到期与续期，触发 <see cref="Lost"/>，返回 <see langword="true"/>
    /// </remarks>
    internal bool TrySignalLost()
    {
        // 释放是持有方主动放手，不算失锁
        if (Volatile.Read(ref _released) == 1 || Interlocked.Exchange(ref _lost, 1) == 1)
        {
            return false;
        }

        var keeper = Volatile.Read(ref _keeper);
        keeper?.Close();
        // 回调放到线程池上：回调里释放句柄会等续期循环退出，而失锁可能就发生在续期的周期里
        var cancelled = _lostSignal.CancelAsync();
        if (!cancelled.IsCompletedSuccessfully)
        {
            _ = cancelled.ContinueWith(
                static (task, state) =>
                {
                    // 读出异常即算观察过：没有日志可记（不带选项获取）时也不留给终结器报未观察的异常
                    var exception = task.Exception!;
                    ((LockKeeper?)state)?.LogCallbackFailed(exception);
                },
                keeper,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return true;
    }

    /// <summary>
    /// 按令牌比较后删除锁
    /// </summary>
    /// <remarks>
    /// 由 <see cref="ReleaseAsync"/> 至多调用一次；仍持有并删除返回 <see langword="true"/>，已到期或令牌不再匹配返回 <see langword="false"/>
    /// </remarks>
    protected abstract ValueTask<bool> ReleaseCoreAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 按令牌比较后重设到期时刻
    /// </summary>
    /// <remarks>
    /// 由 <see cref="TryExtendAsync"/> 在未释放、未失锁时调用；仍持有并重设返回 <see langword="true"/>，已到期或令牌不再匹配返回 <see langword="false"/>
    /// </remarks>
    protected abstract ValueTask<bool> ExtendCoreAsync(TimeSpan timeToLive, CancellationToken cancellationToken);

    /// <summary>
    /// 续约一次
    /// </summary>
    /// <remarks>
    /// 带选项获取时调用方已进入 <paramref name="keeper"/> 的串行区
    /// </remarks>
    private async ValueTask<bool> ExtendOnceAsync(LockKeeper? keeper, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        // 释放过或失锁的句柄不再代表持有：即使存储里的条目恰好还在（释放失败、本地先到期），也不能续回来
        if (Volatile.Read(ref _released) == 1 || Volatile.Read(ref _lost) == 1)
        {
            return false;
        }

        // 开始时刻取在请求发出之前：本地到期不晚于存储侧到期
        var startedAt = keeper?.Now;
        bool extended;
        try
        {
            extended = await ExtendCoreAsync(timeToLive, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // 存储不可达：确认不了仍持有，存储侧可能已经到期，按失锁处理、不重试
            if (TrySignalLost())
            {
                keeper?.LogExtendFailed(exception);
            }

            throw;
        }

        if (!extended)
        {
            if (TrySignalLost())
            {
                keeper?.LogNotHeld();
            }

            return false;
        }

        if (startedAt is { } started)
        {
            keeper!.Extended(started + timeToLive);
        }

        // 续约进行时本地先到期：存储里续上了也不改变失锁
        return Volatile.Read(ref _lost) == 0;
    }
}
