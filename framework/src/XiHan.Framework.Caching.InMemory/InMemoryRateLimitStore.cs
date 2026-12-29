// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Caching.Abstractions.RateLimiting;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.InMemory;

/// <summary>
/// 进程内的限流存储
/// </summary>
/// <remarks>
/// 每个分区一个理论到达时刻，判定按 <see cref="RateLimit.Acquire"/> 在一把锁内完成。分区表与缓存条目分开，数量上限是 <see cref="InMemoryCachingOptions.RateLimitPartitions"/>，满时淘汰最久没有取过许可的分区，被淘汰的分区重新从满额开始（RFC-0006「限流」）。按 <see cref="TimeProvider.GetTimestamp"/> 计时，不受系统时钟回拨影响；单实例下正确，多实例各算各的
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class InMemoryRateLimitStore : IRateLimitStore
{
    /// <summary>
    /// 分区数上限
    /// </summary>
    private readonly int _capacity;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 计时的起点
    /// </summary>
    /// <remarks>
    /// 时刻按距它的微秒数计，数值小，乘上许可数也不会溢出
    /// </remarks>
    private readonly long _origin;

    /// <summary>
    /// 保护分区表与最近使用次序的锁
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 分区键到链表节点的索引
    /// </summary>
    private readonly Dictionary<string, LinkedListNode<Partition>> _partitions = new(StringComparer.Ordinal);

    /// <summary>
    /// 按最近取许可排序的分区：头部最新，满时从尾部淘汰
    /// </summary>
    private readonly LinkedList<Partition> _recency = new();

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">内存缓存选项，从中取限流的分区数上限</param>
    /// <param name="timeProvider">时间源</param>
    public InMemoryRateLimitStore(InMemoryCachingOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        _capacity = options.RateLimitPartitions;
        _clock = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _origin = _clock.GetTimestamp();
    }

    /// <summary>
    /// 当前的分区数
    /// </summary>
    /// <remarks>
    /// 含已经补满、尚未被淘汰的分区
    /// </remarks>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _partitions.Count;
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<RateLimitDecision> AcquireAsync(CacheKey partition, RateLimit limit, int permits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limit);
        limit.ValidatePermits(permits);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            // 时刻在锁内读：同一分区的判定按取锁的次序，时刻也随之不减
            var now = _clock.GetElapsedTime(_origin).Ticks / TimeSpan.TicksPerMicrosecond;
            _partitions.TryGetValue(partition.Value, out var node);
            var decision = limit.Acquire(node?.Value.TheoreticalArrival, now, permits, out var next);
            if (node is not null)
            {
                // 不放行也算一次使用：正在被限流的分区若被淘汰，就会重新从满额开始，等于给超额的调用方放行
                _recency.Remove(node);
                _recency.AddFirst(node);
                if (next is { } arrival)
                {
                    node.Value.TheoreticalArrival = arrival;
                }
            }
            else if (next is { } arrival)
            {
                // 没有记录的分区一定放行（许可数不超过 Burst）；满了先淘汰最久没用的分区，表不会超过上限
                if (_partitions.Count >= _capacity && _recency.Last is { } oldest)
                {
                    _recency.RemoveLast();
                    _partitions.Remove(oldest.Value.Key);
                }

                _partitions[partition.Value] = _recency.AddFirst(new Partition(partition.Value) { TheoreticalArrival = arrival });
            }

            return ValueTask.FromResult(decision);
        }
    }

    /// <summary>
    /// 一个分区的状态
    /// </summary>
    /// <param name="key">分区键的文本，淘汰时据此从索引里移除</param>
    private sealed class Partition(string key)
    {
        /// <summary>
        /// 分区键
        /// </summary>
        public string Key { get; } = key;

        /// <summary>
        /// 理论到达时刻（距计时起点的微秒数）
        /// </summary>
        public long TheoreticalArrival { get; set; }
    }
}
