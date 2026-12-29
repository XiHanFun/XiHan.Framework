// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Locking;

/// <summary>
/// 分布式锁的结果式获取与带选项的获取
/// </summary>
/// <remarks>
/// 要把「锁被占用」当作调用失败返回给调用方时用 <c>AcquireAsync</c>，得到登记好的错误码与可本地化的消息；只想知道拿没拿到用 <see cref="IDistributedLock.TryAcquireAsync"/>。
/// 带 <see cref="LockOptions"/> 的重载另外提供等待获取、本地到期、自动续期与失锁通知，建立在 <see cref="IDistributedLock.TryAcquireAsync"/> 与 <see cref="LockHandle.TryExtendAsync"/> 之上，任何锁实现都能用（ADR-0369）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class DistributedLockExtensions
{
    /// <summary>
    /// 获取锁，被占用时返回 <see cref="CachingErrors.LockHeld"/>
    /// </summary>
    /// <remarks>
    /// 冲突的消息键是 <see cref="CachingMessages.LockHeld"/>，参数 <c>resource</c>；其余语义同 <see cref="IDistributedLock.TryAcquireAsync"/>，存储不可达照样抛出携带 <see cref="CachingErrors.StoreUnavailable"/> 的异常
    /// </remarks>
    /// <param name="locks">分布式锁</param>
    /// <param name="resource">被锁的资源</param>
    /// <param name="timeToLive">锁的存活时间，必须为正；到期没有续约即自动释放</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>锁的句柄，用完必须释放；被占用时返回冲突错误</returns>
    public static async ValueTask<Result<LockHandle>> AcquireAsync(this IDistributedLock locks, CacheKey resource, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(locks);
        var acquired = await locks.TryAcquireAsync(resource, timeToLive, cancellationToken).ConfigureAwait(false);
        return acquired.TryGetValue(out var handle) ? Result.Success(handle) : Held(resource);
    }

    /// <summary>
    /// 按选项获取锁，被占用时可等待
    /// </summary>
    /// <remarks>
    /// 先试一次；被占用且没到截止时刻（开始时刻加 <see cref="LockOptions.WaitTime"/>）时隔 <see cref="LockOptions.RetryInterval"/> 再试，最后一次在截止时刻，仍被占用时无值。
    /// 取得的句柄记下本地到期 <see cref="LockHandle.ExpiresAt"/>，到了还没续上即触发 <see cref="LockHandle.Lost"/>；给了 <see cref="LockOptions.RenewInterval"/> 时按间隔自动续期，续期失败不重试、直接失锁，释放后不再续期。
    /// 等待与续期都按 <paramref name="clock"/> 计时；存储不可达照样抛出携带 <see cref="CachingErrors.StoreUnavailable"/> 的异常、不重试，<paramref name="cancellationToken"/> 取消即中止等待。句柄必须释放，不释放的一直续期到进程退出
    /// </remarks>
    /// <param name="locks">分布式锁</param>
    /// <param name="resource">被锁的资源</param>
    /// <param name="options">存活时间、等待与续期</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂；失锁与续期的日志用它</param>
    /// <param name="cancellationToken">中止等待</param>
    /// <returns>锁的句柄，用完必须释放；到截止时刻仍被占用时无值</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public static async ValueTask<Maybe<LockHandle>> TryAcquireAsync(this IDistributedLock locks, CacheKey resource, LockOptions options, TimeProvider clock, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(locks);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        var deadline = clock.GetUtcNow() + options.WaitTime;
        while (true)
        {
            // 取在请求发出之前：本地到期不晚于存储侧到期，下一次尝试也从这里起算
            var attemptedAt = clock.GetUtcNow();
            var remaining = deadline - attemptedAt;
            if (remaining <= TimeSpan.Zero)
            {
                // 截止时刻：最后一次，不再计时
                var last = await locks.TryAcquireAsync(resource, options.TimeToLive, cancellationToken).ConfigureAwait(false);
                return Kept(last, options, attemptedAt, clock, loggerFactory);
            }

            // 下一次尝试的计时在这次请求之前开始：间隔从这次尝试算起，存储慢不拉长重试的节奏
            using var pause = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var next = Task.Delay(remaining < options.RetryInterval ? remaining : options.RetryInterval, clock, pause.Token);
            var waiting = false;
            try
            {
                var acquired = await locks.TryAcquireAsync(resource, options.TimeToLive, cancellationToken).ConfigureAwait(false);
                // 取得了：记下本地到期、按选项开始续期后交出
                if (acquired.HasValue)
                {
                    return Kept(acquired, options, attemptedAt, clock, loggerFactory);
                }

                // 被占用：等到下一次尝试的时刻再回到开头
                waiting = true;
                await next.ConfigureAwait(false);
            }
            finally
            {
                if (!waiting)
                {
                    // 取得了或抛出了：停掉还在计时的这次停顿，不留一个空等的计时器
                    await pause.CancelAsync().ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>
    /// 按选项获取锁，等待之后仍被占用时返回错误
    /// </summary>
    /// <remarks>
    /// 语义同带 <see cref="LockOptions"/> 的 <c>TryAcquireAsync</c>。仍被占用时：<see cref="LockOptions.WaitTime"/> 为 0 返回 <see cref="CachingErrors.LockHeld"/>，与不带选项时相同；大于 0 返回 <see cref="CachingErrors.LockWaitTimedOut"/>（消息键 <see cref="CachingMessages.LockWaitTimedOut"/>，参数 <c>resource</c>、<c>waitTime</c> 毫秒数）
    /// </remarks>
    /// <param name="locks">分布式锁</param>
    /// <param name="resource">被锁的资源</param>
    /// <param name="options">存活时间、等待与续期</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂；失锁与续期的日志用它</param>
    /// <param name="cancellationToken">中止等待</param>
    /// <returns>锁的句柄，用完必须释放；等待之后仍被占用时返回冲突错误</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public static async ValueTask<Result<LockHandle>> AcquireAsync(this IDistributedLock locks, CacheKey resource, LockOptions options, TimeProvider clock, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        var acquired = await locks.TryAcquireAsync(resource, options, clock, loggerFactory, cancellationToken).ConfigureAwait(false);
        // 取得了：直接交出句柄
        if (acquired.TryGetValue(out var handle))
        {
            return Result.Success(handle);
        }

        // 没取得：没打算等的报「被占用」，等过的报「等待超时」
        return options.WaitTime == TimeSpan.Zero
            ? Held(resource)
            : Error.Conflict(CachingErrors.LockWaitTimedOut, CachingMessages.LockWaitTimedOut, MessageArguments.Of(("resource", resource.Value), ("waitTime", (long)options.WaitTime.TotalMilliseconds)));
    }

    /// <summary>
    /// 锁被占用的错误
    /// </summary>
    /// <param name="resource">被锁的资源</param>
    /// <returns>冲突错误，参数带资源名</returns>
    private static Error Held(CacheKey resource)
        => Error.Conflict(CachingErrors.LockHeld, CachingMessages.LockHeld, MessageArguments.Of(("resource", resource.Value)));

    /// <summary>
    /// 取得时开始本地到期与自动续期
    /// </summary>
    /// <param name="acquired">获取的结果；没有取得时无值</param>
    /// <param name="options">存活时间与续期间隔</param>
    /// <param name="attemptedAt">这次获取的请求发出之前的时刻，本地到期从它起算</param>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <returns>原样返回 <paramref name="acquired"/></returns>
    private static Maybe<LockHandle> Kept(Maybe<LockHandle> acquired, LockOptions options, DateTimeOffset attemptedAt, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        // 取得了才需要守着；没取得的原样交还
        if (acquired.TryGetValue(out var handle))
        {
            handle.Keep(options, attemptedAt + options.TimeToLive, clock, loggerFactory);
        }

        return acquired;
    }
}
