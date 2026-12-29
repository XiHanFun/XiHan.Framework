// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Identifiers;

/// <summary>
/// 经 <see cref="IDistributedLock"/> 租约分配的机器位
/// </summary>
/// <remarks>
/// 启动时从 0 起逐个尝试锁 <c>persistence:snowflake:worker:&lt;n&gt;</c>，取得第一个空位。租约是带选项获取的锁句柄：句柄每三分之一存活时间经 <see cref="LockHandle.TryExtendAsync"/> 原子续约，锁条目一直在、别的实例拿不到这个机器位（ADR-0215）；
/// 续约失败、存储不可达或到了本地到期还没续上，句柄触发 <see cref="LockHandle.Lost"/>，本类随即重新分配（ADR-0369）。有效以句柄的本地到期判定：到期未续上即没有机器位，宁可拒绝生成也不冒重复的风险。同时是健康项 <see cref="HealthName"/> 的贡献者
/// </remarks>
internal sealed partial class LeasedWorkerIdSource : IWorkerIdSource, IHealthContributor, IAsyncDisposable
{
    /// <summary>
    /// 健康项名：是否持有机器位租约
    /// </summary>
    public const string HealthName = "persistence.snowflake.worker";

    /// <summary>
    /// 锁资源的前缀，后接机器位
    /// </summary>
    public const string ResourcePrefix = "persistence:snowflake:worker:";

    /// <summary>
    /// 分布式锁
    /// </summary>
    private readonly IDistributedLock _lock;

    /// <summary>
    /// 租约的获取选项：存活时间与每三分之一存活时间一次的自动续约
    /// </summary>
    private readonly LockOptions _leaseOptions;

    /// <summary>
    /// 时钟：本地有效期、续约与重新分配的计时都按它
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 日志工厂：租约句柄的续约日志也用它
    /// </summary>
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 串行化分配与释放：重新分配的循环与停止可能同时碰租约
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 当前租约
    /// </summary>
    /// <remarks>
    /// 整体替换，<see cref="Current"/> 读它不加锁
    /// </remarks>
    private volatile Lease? _lease;

    /// <summary>
    /// 失锁后重新分配的后台循环
    /// </summary>
    private readonly BackgroundLoop _loop;

    /// <summary>
    /// 是否已释放：容器按本类型与它实现的每个接口各释放一次，只有第一次生效
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="distributedLock">分布式锁；<c>caching.distributed</c> 的 Provider 注册</param>
    /// <param name="options">选项；取 <see cref="SnowflakeOptions.LeaseTimeToLive"/></param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    public LeasedWorkerIdSource(IDistributedLock distributedLock, SnowflakeOptions options, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(distributedLock);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _lock = distributedLock;
        _leaseOptions = new LockOptions(options.LeaseTimeToLive) { RenewInterval = options.LeaseTimeToLive / 3 };
        _clock = clock;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<LeasedWorkerIdSource>();
        _loop = BackgroundLoop.Continuous("persistence.snowflake.lease", RunAsync, loggerFactory);
    }

    /// <inheritdoc />
    public Maybe<int> Current
    {
        get
        {
            // 过期判定用句柄的本地到期：取在请求发出之前，不晚于存储侧到期，别的实例拿到同一机器位时本实例已经不再用它。
            // 失锁通知由计时器触发、可能晚到几毫秒，所以另按时钟比一次
            var lease = _lease;
            return lease is not null && !lease.Handle.Lost.IsCancellationRequested && lease.Handle.ExpiresAt is { } expiresAt && _clock.GetUtcNow() < expiresAt
                ? Maybe.Some(lease.WorkerId)
                : Maybe.None<int>();
        }
    }

    /// <summary>
    /// 当前租约的本地到期时刻
    /// </summary>
    /// <remarks>
    /// 没有租约为 <see langword="null"/>
    /// </remarks>
    public DateTimeOffset? ExpiresAt => _lease?.Handle.ExpiresAt;

    /// <summary>
    /// 续约间隔：存活时间的三分之一
    /// </summary>
    public TimeSpan RenewInterval => _leaseOptions.RenewInterval!.Value;

    /// <summary>
    /// 分配机器位并起重新分配的循环
    /// </summary>
    /// <remarks>
    /// 1024 个机器位都被占用时抛出携带 <see cref="PersistenceErrors.WorkerIdUnavailable"/> 的 <see cref="FrameworkException"/>。重复调用不再起第二个循环
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // 循环已在运行：重复启动什么都不做
        if (_loop.IsRunning)
        {
            return;
        }

        // 先同步分到一个机器位，启动完成时就能生成标识
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 从 0 到上限都被占用：启动失败，不用随机机器位冒充
            if (!await AcquireAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new FrameworkException(PersistenceErrors.WorkerIdUnavailable, $"All {SnowflakeId.MaxWorkerId + 1} snowflake worker IDs are leased; no worker ID could be allocated.");
            }
        }
        finally
        {
            _gate.Release();
        }

        // 之后由后台循环盯着，租约丢了就重新分配
        _loop.Start();
    }

    /// <summary>
    /// 停止重新分配并释放租约
    /// </summary>
    /// <remarks>
    /// 释放租约时句柄先停止续约，只在 <paramref name="cancellationToken"/> 内等进行中的一次续约结束
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 已经释放过：租约与循环都已收拾，不再重复
        if (_disposed)
        {
            return;
        }

        // 先停循环，再放租约，否则循环会把放掉的租约当成丢失重新去抢
        await _loop.StopAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var lease = _lease;
            _lease = null;
            // 手里有租约才主动释放，别的实例马上可以用这个机器位
            if (lease is not null)
            {
                await lease.Handle.ReleaseAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 没有租约或租约已丢失时重新分配
    /// </summary>
    /// <remarks>
    /// 租约仍有效时什么也不做。丢失的句柄已停止续约，不去删它的锁条目：确认不了条目还是自己的，留给存储侧到期，所以新机器位可能与原来不同。锁存储不可达或机器位已满时记日志、没有机器位，下一次再试
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    public async ValueTask ReallocateAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var lease = _lease;
            // 手里有过租约：先看它是不是还有效
            if (lease is not null)
            {
                // 仍然有效：不用重新分配
                if (!lease.Handle.Lost.IsCancellationRequested)
                {
                    return;
                }

                // 已丢失：先放弃旧机器位，从这一刻起不再用它生成标识
                _lease = null;
                LogLost(_logger, lease.WorkerId);
            }

            // 全部被占：记日志，保持没有机器位，等下一次再试
            if (!await AcquireAsync(cancellationToken).ConfigureAwait(false))
            {
                LogUnavailable(_logger);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 锁存储不可达等异常：只记日志，后台循环隔一个续约间隔再试；取消照常抛出
            LogReallocateFailed(_logger, exception);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ContributorStatus> Check() =>
    [
        Current.HasValue
            ? new ContributorStatus(HealthName, LifecycleState.Ready)
            : new ContributorStatus(HealthName, LifecycleState.Degraded)
            {
                Error = Error.Unavailable(PersistenceErrors.WorkerIdUnavailable, PersistenceMessages.WorkerIdUnavailable),
            },
    ];

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // 容器会按不同的服务类型多次释放，只有第一次生效
        if (_disposed)
        {
            return;
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _disposed = true;
        await _loop.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    /// <summary>
    /// 等失锁或停止信号，谁先到算谁
    /// </summary>
    /// <param name="lost">失锁信号</param>
    /// <param name="stopping">停止令牌</param>
    private static async Task WhenEitherAsync(CancellationToken lost, CancellationToken stopping)
    {
        // 合并两个信号，任一触发就从无限期的等待里醒来；等待被取消不算异常
        using var either = CancellationTokenSource.CreateLinkedTokenSource(lost, stopping);
        await Task.Delay(Timeout.InfiniteTimeSpan, either.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>
    /// 机器位对应的锁资源
    /// </summary>
    /// <param name="workerId">机器位，0 到 1023</param>
    /// <returns>锁资源键</returns>
    private static CacheKey Resource(int workerId) => new(ResourcePrefix + workerId);

    /// <summary>
    /// 重新分配的循环
    /// </summary>
    /// <remarks>
    /// 持有期间续约由租约句柄自己做，这里只等它失锁；失锁即重新分配，分不到时隔一个续约间隔再试
    /// </remarks>
    /// <param name="stopping">停止令牌</param>
    private async Task RunAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            // 持有有效租约：只等失锁或停止，醒来后回到循环开头再判断
            if (_lease is { } lease && !lease.Handle.Lost.IsCancellationRequested)
            {
                await WhenEitherAsync(lease.Handle.Lost, stopping).ConfigureAwait(false);
                continue;
            }

            // 没有租约或已丢失：重新分配
            await ReallocateAsync(stopping).ConfigureAwait(false);
            // 没分到：等一个续约间隔再试，不空转
            if (_lease is null)
            {
                await Task.Delay(RenewInterval, _clock, stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>
    /// 从 0 起逐个尝试，取得第一个空位
    /// </summary>
    /// <remarks>
    /// 全部被占返回 <see langword="false"/>。调用方持有 <see cref="_gate"/>
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>分到机器位为真；全部被占为假</returns>
    private async Task<bool> AcquireAsync(CancellationToken cancellationToken)
    {
        for (var workerId = 0; workerId <= SnowflakeId.MaxWorkerId; workerId++)
        {
            // 带选项获取：句柄记下本地到期（取在请求发出之前，不晚于存储侧）并按三分之一存活时间自动续约
            var acquired = await _lock.TryAcquireAsync(Resource(workerId), _leaseOptions, _clock, _loggerFactory, cancellationToken).ConfigureAwait(false);
            // 抢到这个机器位的锁：记下租约，不再往后试
            if (acquired.TryGetValue(out var handle))
            {
                _lease = new Lease(workerId, handle);
                LogAcquired(_logger, workerId, handle.ExpiresAt!.Value);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 取得机器位
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="workerId">机器位</param>
    /// <param name="expiresAt">租约的本地到期时刻</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Snowflake worker ID {WorkerId} leased until {ExpiresAt}.")]
    private static partial void LogAcquired(ILogger logger, int workerId, DateTimeOffset expiresAt);

    /// <summary>
    /// 机器位租约丢失
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="workerId">丢失的机器位</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Snowflake worker ID {WorkerId} lease was lost; a new worker ID will be allocated.")]
    private static partial void LogLost(ILogger logger, int workerId);

    /// <summary>
    /// 没有空闲机器位
    /// </summary>
    /// <param name="logger">日志</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "No snowflake worker ID could be allocated: all worker IDs are leased; ID generation fails until one is available.")]
    private static partial void LogUnavailable(ILogger logger);

    /// <summary>
    /// 重新分配时锁存储不可达
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Snowflake worker ID allocation failed; there is no worker ID until the next attempt.")]
    private static partial void LogReallocateFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 一份租约：机器位与锁句柄
    /// </summary>
    /// <param name="WorkerId">机器位</param>
    /// <param name="Handle">锁句柄；带选项获取，自动续约</param>
    private sealed record Lease(int WorkerId, LockHandle Handle);
}
