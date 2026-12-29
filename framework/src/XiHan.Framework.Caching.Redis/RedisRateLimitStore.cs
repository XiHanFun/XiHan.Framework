// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using StackExchange.Redis;
using XiHan.Framework.Caching.Abstractions;
using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Redis;

/// <summary>
/// 基于 Redis 的限流存储
/// </summary>
/// <remarks>
/// 一次 Lua 脚本原子完成 GCRA 的判定与写回，多实例共用一份额度（RFC-0006「限流」）。时间取 Redis 服务端的 <c>TIME</c>，各实例的时钟偏差不影响判定。键是 <see cref="RedisCachingOptions.KeyPrefix"/> 加分区，值与 <see cref="RedisCacheStore"/> 的编码相同（头部 0 加十进制的理论到达时刻），存活时间到额度补满为止，键管理能列出、查看与删除它。连接断开、命令发不出去或出错、超时都抛出携带 <see cref="CachingErrors.StoreUnavailable"/> 的 <see cref="FrameworkException"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class RedisRateLimitStore : IRateLimitStore
{
    /// <summary>
    /// 服务端的 GCRA 脚本
    /// </summary>
    /// <remarks>
    /// <c>ARGV</c>：补充间隔（微秒）、Burst、许可数，可选的现在时刻（微秒，只有测试给出）。返回放行与否、剩余许可、重试与补满的等待（微秒）。时刻在 2^53 微秒（约 285 年）以内，Lua 的双精度数能精确表示，四则运算不丢精度
    /// </remarks>
    private const string AcquireScript = """
        local now
        if ARGV[4] then
          now = tonumber(ARGV[4])
        else
          local time = redis.call('TIME')
          now = tonumber(time[1]) * 1000000 + tonumber(time[2])
        end
        local interval = tonumber(ARGV[1])
        local tolerance = interval * tonumber(ARGV[2])
        local start = now
        local stored = redis.call('GET', KEYS[1])
        if stored and string.byte(stored, 1) == 0 then
          local arrival = tonumber(string.sub(stored, 2))
          if arrival and arrival > now then start = arrival end
        end
        local arrival = start + tonumber(ARGV[3]) * interval
        if arrival - now > tolerance then
          return {0, math.floor((tolerance - (start - now)) / interval), arrival - now - tolerance, start - now}
        end
        redis.call('SET', KEYS[1], '\0' .. string.format('%.0f', arrival), 'PX', math.ceil((arrival - now) / 1000))
        return {1, math.floor((tolerance - (arrival - now)) / interval), 0, arrival - now}
        """;

    /// <summary>
    /// 由能力包管理生命周期的 Redis 连接
    /// </summary>
    private readonly IConnectionMultiplexer _connection;

    /// <summary>
    /// 键前缀
    /// </summary>
    private readonly RedisCachingOptions _options;

    /// <summary>
    /// 代替服务端 <c>TIME</c> 的时钟
    /// </summary>
    /// <remarks>
    /// 只有测试给出，用来按向量的时刻回放判定序列；为 <see langword="null"/> 时用服务端时间
    /// </remarks>
    private readonly TimeProvider? _clock;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="connection">由能力包管理生命周期的 Redis 连接，本存储不关闭它</param>
    /// <param name="options">Redis 选项，从中取键前缀</param>
    public RedisRateLimitStore(IConnectionMultiplexer connection, RedisCachingOptions options)
        : this(connection, options, null)
    {
    }

    /// <summary>
    /// 创建，可以用给定的时钟代替服务端时间
    /// </summary>
    /// <param name="connection">由能力包管理生命周期的 Redis 连接，本存储不关闭它</param>
    /// <param name="options">Redis 选项，从中取键前缀</param>
    /// <param name="clock">时钟</param>
    internal RedisRateLimitStore(IConnectionMultiplexer connection, RedisCachingOptions options, TimeProvider? clock)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock;
    }

    /// <inheritdoc />
    public async ValueTask<RateLimitDecision> AcquireAsync(CacheKey partition, RateLimit limit, int permits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limit);
        limit.ValidatePermits(permits);
        cancellationToken.ThrowIfCancellationRequested();
        // 没给时钟时由脚本取服务端时间，各实例用同一个钟；给了时钟就把当前的微秒数作为第四个参数
        RedisValue[] arguments = _clock is null
            ? [limit.IntervalMicroseconds, limit.Burst, permits]
            : [limit.IntervalMicroseconds, limit.Burst, permits, (_clock.GetUtcNow().UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / TimeSpan.TicksPerMicrosecond];
        RedisResult result;
        try
        {
            result = await _connection.GetDatabase().ScriptEvaluateAsync(AcquireScript, [(RedisKey)(_options.KeyPrefix + partition.Value)], arguments).ConfigureAwait(false);
        }
        catch (Exception exception) when (RedisFailures.IsUnavailable(exception))
        {
            // 连接断开、命令出错或超时：按存储不可用抛出，由调用方决定放行还是拒绝
            throw new FrameworkException(CachingErrors.StoreUnavailable, $"The Redis operation failed: {exception.Message}", exception);
        }

        // 脚本应当返回四个整数，回的是别的就没法判定：按存储不可用抛出
        if ((long[]?)result is not [var allowed, var remaining, var retryAfter, var resetAfter])
        {
            throw new FrameworkException(CachingErrors.StoreUnavailable, "The Redis rate limit script returned an unexpected reply.");
        }

        return new RateLimitDecision
        {
            IsAllowed = allowed == 1,
            Remaining = (int)remaining,
            RetryAfter = TimeSpan.FromTicks(retryAfter * TimeSpan.TicksPerMicrosecond),
            ResetAfter = TimeSpan.FromTicks(resetAfter * TimeSpan.TicksPerMicrosecond),
        };
    }
}
