// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.InMemory;

/// <summary>
/// 有容量上限的最小堆加一个计时器的延迟投递
/// </summary>
/// <remarks>
/// <c>messaging.delayed@1</c> 的默认实现（RFC-0009「延迟投递」，ADR-0366）：一个进程一份排期，按最早投递时刻的先后取出，到期按主题成批交给内存代理发布。排期满了（<see cref="InMemoryMessagingOptions.MaxScheduledMessages"/>）整批返回 <see cref="MessagingErrors.ScheduleFull"/>，不阻塞、不丢弃已排的。
/// 判定到期用宿主的时钟：计时器到点时只取不晚于此刻的，时钟回拨之后按新的差值重新定时，不提前；计时器一次最长等 <see cref="MaxWait"/> 就重新核对时钟。代理返回失败或抛出时消息留在排期里、占着容量，<see cref="RetryDelay"/> 后再试。没有持久性：进程退出时排期里的消息丢失
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class InMemoryMessageScheduler : IDelayedMessageBroker, IDisposable
{
    /// <summary>
    /// 计时器一次最长的等待
    /// </summary>
    /// <remarks>
    /// 时钟向前跳时，到期的消息最迟晚这么久发出
    /// </remarks>
    public static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);

    /// <summary>
    /// 到期交给代理失败之后再试的间隔
    /// </summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 一次交给代理的条数上限
    /// </summary>
    /// <remarks>
    /// 大量消息同时到期时按批发布，余下的接着发
    /// </remarks>
    public const int PublishBatchSize = 1000;

    /// <summary>
    /// 内存代理选项：排期的条目上限
    /// </summary>
    private readonly InMemoryMessagingOptions _options;

    /// <summary>
    /// 到期之后发布的目标代理
    /// </summary>
    private readonly IMessageBroker _broker;

    /// <summary>
    /// 时间源
    /// </summary>
    /// <remarks>
    /// 判定到期并驱动计时器
    /// </remarks>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 保护排期、计时器与状态位的锁
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 排期：按（最早投递时刻，排入序号）的最小堆
    /// </summary>
    /// <remarks>
    /// 同一时刻按排入的先后取出；只在 <see cref="_gate"/> 内读写
    /// </remarks>
    private readonly PriorityQueue<Entry, (DateTimeOffset Due, long Sequence)> _queue = new();

    /// <summary>
    /// 排入序号
    /// </summary>
    private long _sequence;

    /// <summary>
    /// 已经取出、正在交给代理的条数
    /// </summary>
    /// <remarks>
    /// 仍占着容量：失败的要放回排期，放回时不能因为别人占了空位而装不下
    /// </remarks>
    private int _inFlight;

    /// <summary>
    /// 唯一的计时器
    /// </summary>
    /// <remarks>
    /// 第一次排期时建出，指向堆顶的到期时刻
    /// </remarks>
    private ITimer? _timer;

    /// <summary>
    /// 是否正在发出到期的消息
    /// </summary>
    /// <remarks>
    /// 同一时刻只有一轮；这一轮结束时重新定时
    /// </remarks>
    private bool _draining;

    /// <summary>
    /// 是否已释放
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 创建排期
    /// </summary>
    /// <param name="options">内存代理选项</param>
    /// <param name="broker">到期之后发布的目标代理</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    public InMemoryMessageScheduler(InMemoryMessagingOptions options, IMessageBroker broker, TimeProvider timeProvider, ILoggerFactory loggerFactory)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _broker = broker ?? throw new ArgumentNullException(nameof(broker));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = (loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory))).CreateLogger<InMemoryMessageScheduler>();
    }

    /// <summary>
    /// 排期里的条数
    /// </summary>
    /// <remarks>
    /// 含正在交给代理的；与 <see cref="InMemoryMessagingOptions.MaxScheduledMessages"/> 比较的就是它
    /// </remarks>
    public int ScheduledCount
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count + _inFlight;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return (await ScheduleManyAsync(topic, [message], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    /// <remarks>
    /// 一次放进排期：装不下整批返回 <see cref="MessagingErrors.ScheduleFull"/>，一条都不放
    /// </remarks>
    public ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        TopicName.Validate(topic);
        // 空集合：不碰排期
        if (messages.Count == 0)
        {
            return ValueTask.FromResult<IReadOnlyList<Result>>([]);
        }

        foreach (var message in messages)
        {
            ArgumentNullException.ThrowIfNull(message);
        }

        var results = new Result[messages.Count];
        // 判定容量、排入与重新定时在同一把锁内：整批要么全排进去，要么一条不排
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // 先按剩余容量整批判定：装不下就一条都不放，调用方看到的是整批的错误而不是半批
            if (_options.MaxScheduledMessages - _queue.Count - _inFlight < messages.Count)
            {
                Array.Fill(results, ScheduleFull(topic));
                return ValueTask.FromResult<IReadOnlyList<Result>>(results);
            }

            foreach (var message in messages)
            {
                _queue.Enqueue(new Entry(topic, message.Envelope), (message.NotBefore.ToUniversalTime(), _sequence++));
            }

            Arm();
        }

        Array.Fill(results, Result.Success());
        return ValueTask.FromResult<IReadOnlyList<Result>>(results);
    }

    /// <inheritdoc />
    /// <remarks>
    /// 停止计时器并丢弃排期里的消息；可以重复调用
    /// </remarks>
    public void Dispose()
    {
        // 锁内标记释放并清空排期：正在发出的那一轮看到标记就停
        lock (_gate)
        {
            // 已经释放过：重复释放什么都不做
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _queue.Clear();
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>
    /// 按堆顶重新定时
    /// </summary>
    /// <remarks>
    /// 调用方持有 <see cref="_gate"/>。正在发出时不定时，那一轮结束时再定；等待不超过 <see cref="MaxWait"/>
    /// </remarks>
    private void Arm()
    {
        // 已释放不再定时；正在发出时不定时，由那一轮结束时统一定时
        if (_disposed || _draining)
        {
            return;
        }

        // 排期空了：停掉计时器，等下一次排入再定时
        if (!_queue.TryPeek(out _, out var head))
        {
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        // 差值按此刻的时钟算：回拨之后差值变大，计时器晚到，不会提前；向前跳时最多等 MaxWait 再核对一次
        var wait = head.Due - _timeProvider.GetUtcNow();
        wait = wait <= TimeSpan.Zero ? TimeSpan.Zero : wait > MaxWait ? MaxWait : wait;
        _timer ??= _timeProvider.CreateTimer(static state => ((InMemoryMessageScheduler)state!).OnTimer(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timer.Change(wait, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 计时器到点：起一轮发出
    /// </summary>
    private void OnTimer()
    {
        lock (_gate)
        {
            // 同一时刻只有一轮：上一轮还没结束时它结束时会重新定时
            if (_disposed || _draining)
            {
                return;
            }

            _draining = true;
        }

        _ = DrainAsync();
    }

    /// <summary>
    /// 发出全部已到期的消息
    /// </summary>
    /// <remarks>
    /// 每次至多取 <see cref="PublishBatchSize"/> 条，按主题成批发布，取满一批就接着取；失败的放回排期、<see cref="RetryDelay"/> 后再试。结束时按新的堆顶重新定时
    /// </remarks>
    private async Task DrainAsync()
    {
        try
        {
            // 一批一批地取，直到没有到期的消息
            while (true)
            {
                List<(Entry Entry, long Sequence)> due = [];
                DateTimeOffset now;
                lock (_gate)
                {
                    // 已经释放：排期已清空，不再发出
                    if (_disposed)
                    {
                        return;
                    }

                    // 到期以此刻的时钟判定：计时器按单调时间到点，时钟回拨之后这里取不到，不提前发出
                    now = _timeProvider.GetUtcNow();
                    while (due.Count < PublishBatchSize && _queue.TryPeek(out _, out var head) && head.Due <= now)
                    {
                        due.Add((_queue.Dequeue(), head.Sequence));
                    }

                    _inFlight += due.Count;
                }

                // 此刻没有到期的：结束这一轮
                if (due.Count == 0)
                {
                    return;
                }

                await PublishAsync(due, now).ConfigureAwait(false);
                // 没有取满一批：到期的已经取完
                if (due.Count < PublishBatchSize)
                {
                    return;
                }
            }
        }
        finally
        {
            // 不论怎么结束都放开「正在发出」的标记并按新的堆顶定时，否则计时器不会再响
            lock (_gate)
            {
                _draining = false;
                Arm();
            }
        }
    }

    /// <summary>
    /// 把一批到期的消息按主题交给代理
    /// </summary>
    /// <remarks>
    /// 主题按首次出现的顺序，组内保持取出的顺序。代理返回失败的、抛出的那一组放回排期，<see cref="RetryDelay"/> 后再试，不计投递尝试
    /// </remarks>
    /// <param name="due">已从排期取出的到期消息与各自的排入序号</param>
    /// <param name="now">当前时刻</param>
    private async Task PublishAsync(List<(Entry Entry, long Sequence)> due, DateTimeOffset now)
    {
        // 同一主题的一次批量发布，各组的成败互不影响
        foreach (var group in due.GroupBy(static item => item.Entry.Topic, StringComparer.Ordinal))
        {
            var items = group.ToList();
            List<(Entry Entry, long Sequence)> failed = [];
            string? code = null;
            try
            {
                var results = await _broker.PublishManyAsync(group.Key, [.. items.Select(static item => item.Entry.Envelope)], CancellationToken.None).ConfigureAwait(false);
                for (var index = 0; index < items.Count; index++)
                {
                    // 被代理拒绝的（如队列已满）留着重排，并记下第一个错误码供日志
                    if (results[index].IsFailure)
                    {
                        failed.Add(items[index]);
                        code ??= results[index].Error?.Code;
                    }
                }
            }
            catch (Exception exception)
            {
                // 代理抛出分不出是哪一条：整组放回，下一次再试；异常只进日志
                failed = items;
                LogPublishThrew(_logger, exception, items.Count, group.Key);
            }

            // 有被拒绝的才记；整组抛出的上面已经记过
            if (failed.Count > 0 && code is not null)
            {
                LogPublishFailed(_logger, failed.Count, group.Key, code, RetryDelay);
            }

            // 这一组不再算在途；失败的放回排期，重新占住容量
            lock (_gate)
            {
                _inFlight -= items.Count;
                // 期间已经释放：失败的也不再放回
                if (_disposed)
                {
                    continue;
                }

                // 放回的仍按原来的序号排：同一时刻再试时保持原来的先后
                foreach (var (entry, sequence) in failed)
                {
                    _queue.Enqueue(entry, (now + RetryDelay, sequence));
                }
            }
        }
    }

    /// <summary>
    /// 构造排期已满的错误
    /// </summary>
    /// <param name="topic">主题</param>
    /// <returns>不可用错误，带主题与容量</returns>
    private Error ScheduleFull(string topic) => Error.Unavailable(MessagingErrors.ScheduleFull, MessagingMessages.ScheduleFull, MessageArguments.Of(("topic", topic), ("capacity", _options.MaxScheduledMessages)));

    /// <summary>
    /// 记录到期的消息交给代理时被拒
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="count">被拒的条数</param>
    /// <param name="topic">主题</param>
    /// <param name="errorCode">错误码</param>
    /// <param name="delay">多久之后再试</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The in-memory broker rejected {Count} due delayed message(s) for topic '{Topic}' with {ErrorCode}; they stay scheduled and are retried in {Delay}.")]
    private static partial void LogPublishFailed(ILogger logger, int count, string topic, string errorCode, TimeSpan delay);

    /// <summary>
    /// 记录到期的消息交给代理时抛出
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="count">这一组的条数</param>
    /// <param name="topic">主题</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Handing {Count} due delayed message(s) for topic '{Topic}' to the in-memory broker threw; they stay scheduled and are retried.")]
    private static partial void LogPublishThrew(ILogger logger, Exception exception, int count, string topic);

    /// <summary>
    /// 排期里的一条：主题与信封
    /// </summary>
    /// <param name="Topic">到期之后发布到的主题</param>
    /// <param name="Envelope">要投递的信封</param>
    private sealed record Entry(string Topic, MessageEnvelope Envelope);
}
