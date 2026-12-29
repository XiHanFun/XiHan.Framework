// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using Error = XiHan.Framework.Primitives.Error;

namespace XiHan.Framework.Messaging.Kafka;

/// <summary>
/// Kafka 消息代理
/// </summary>
/// <remarks>
/// 主题映射为 <c>&lt;TopicPrefix&gt;&lt;topic&gt;</c>，信封按 CloudEvents 结构化 JSON 编码为消息值，分区键取扩展属性 <c>xihankey</c>。生产者幂等且 <c>acks=all</c>；每个订阅（主题加方式）一个消费者，单线程按分区顺序派发，失败在原位重试到 <see cref="MessagingOptions.MaxAttempts"/>。竞争订阅在消费组 <see cref="KafkaMessagingOptions.ConsumerGroup"/> 里分摊，重试耗尽后发布到死信主题，投递完成后提交位点；广播订阅用本实例独占的消费组 <c>&lt;ConsumerGroup&gt;@&lt;InstanceId&gt;</c>，从最新位点开始、不提交位点，重试耗尽或无法解码时丢弃并记日志（RFC-0009「订阅方式」）；死信发布没有得到确认（或投递因异常没有完成）时不提交、回退到这条消息，等 <see cref="KafkaMessagingOptions.RedeliveryDelay"/> 后重新投递，消费循环只在停止时退出。重放用独立消费组从指定时刻的位点读到调用时的高水位，再投递一遍。
/// 延迟投递（ADR-0366）：按档位写进延迟主题 <c>&lt;TopicPrefix&gt;_delay.&lt;毫秒数&gt;</c>，各实例以消费组 <c>&lt;ConsumerGroup&gt;:delay</c> 按正则订阅全部延迟主题，档位消息在时间戳加档位之前暂停它的分区，到了按剩余延迟转发到目标主题或下一个档位；剩余延迟按应用的时钟算。档位主题同样要预建（ADR-0085）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class KafkaMessageBroker : IMessageBroker, IMessageReplayer, IDelayedMessageBroker, IAsyncDisposable
{
    /// <summary>
    /// 延迟消息携带主题的消息头
    /// </summary>
    private const string TopicHeader = "x-xihan-topic";

    /// <summary>
    /// 延迟消息携带最早投递时刻（Unix 毫秒数的十进制文本）的消息头
    /// </summary>
    private const string NotBeforeHeader = "x-xihan-not-before";

    /// <summary>
    /// 延迟主题名里前缀之后的标记
    /// </summary>
    private const string DelayTopicMarker = "_delay.";

    /// <summary>
    /// 转发循环一次取消息的最长等待
    /// </summary>
    /// <remarks>
    /// 停止信号与暂停分区的恢复至多晚这么久生效
    /// </remarks>
    private static readonly TimeSpan _maxForwardWait = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 尝试次数的消息头（重新发布到死信时携带最后一次的次数）
    /// </summary>
    private const string AttemptHeader = "x-xihan-attempt";

    /// <summary>
    /// 内容类型的消息头
    /// </summary>
    private const string ContentTypeHeader = "content-type";

    /// <summary>
    /// 元数据、位点查询等同步调用的超时
    /// </summary>
    private static readonly TimeSpan _operationTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 选项
    /// </summary>
    private readonly KafkaMessagingOptions _options;

    /// <summary>
    /// 重试次数与死信后缀
    /// </summary>
    private readonly MessagingOptions _messaging;

    /// <summary>
    /// 本实例的标识
    /// </summary>
    /// <remarks>
    /// 广播订阅的消费组名里带它
    /// </remarks>
    private readonly MessagingInstance _instance;

    /// <summary>
    /// 应用：进入服务状态前不派发
    /// </summary>
    private readonly App _app;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 时间源
    /// </summary>
    /// <remarks>
    /// 驱动重新投递前的等待
    /// </remarks>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 确认集群可达并创建生产者
    /// </summary>
    /// <remarks>
    /// 缺省按选项取一次元数据再用 Confluent 的构建器创建；测试换成打桩的生产者
    /// </remarks>
    private readonly Func<IProducer<string?, byte[]>> _connect;

    /// <summary>
    /// 按消费者配置创建消费者
    /// </summary>
    /// <remarks>
    /// 配置里带消费组与没有已提交位点时从哪里开始；缺省用 Confluent 的构建器创建，测试换成打桩的消费者
    /// </remarks>
    private readonly Func<ConsumerConfig, IConsumer<string?, byte[]>> _createConsumer;

    /// <summary>
    /// 按消费者配置创建转发延迟主题的消费者
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 时不转发：只测订阅消费的打桩代理不必另备一个延迟消费者
    /// </remarks>
    private readonly Func<ConsumerConfig, IConsumer<string?, byte[]>>? _createDelayConsumer;

    /// <summary>
    /// 每个订阅的消费者与它的消费循环
    /// </summary>
    private readonly List<(IConsumer<string?, byte[]> Consumer, Task Loop)> _consumers = [];

    /// <summary>
    /// 生产者
    /// </summary>
    /// <remarks>
    /// <see cref="ConnectAsync"/> 创建
    /// </remarks>
    private IProducer<string?, byte[]>? _producer;

    /// <summary>
    /// 停止信号
    /// </summary>
    private CancellationTokenSource? _stopping;

    /// <summary>
    /// 运行时交来的派发委托
    /// </summary>
    /// <remarks>
    /// 重放也经它投递
    /// </remarks>
    private MessageDispatch? _dispatch;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">Kafka 选项：连接、主题前缀、消费组与延迟档位</param>
    /// <param name="messaging">消息选项：最多投递次数与死信后缀</param>
    /// <param name="instance">本实例的标识，用在广播订阅的消费组名里</param>
    /// <param name="app">应用，进入服务状态之前不派发</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    public KafkaMessageBroker(KafkaMessagingOptions options, MessagingOptions messaging, MessagingInstance instance, App app, TimeProvider timeProvider, ILoggerFactory loggerFactory)
        : this(options, messaging, instance, app, timeProvider, loggerFactory, null, null, static config => new ConsumerBuilder<string?, byte[]>(config).Build())
    {
    }

    /// <summary>
    /// 创建，生产者与消费者由给定的委托建立
    /// </summary>
    /// <remarks>
    /// 委托为 <see langword="null"/> 时按选项连接与创建
    /// </remarks>
    /// <param name="options">Kafka 选项：连接、主题前缀、消费组与延迟档位</param>
    /// <param name="messaging">消息选项：最多投递次数与死信后缀</param>
    /// <param name="instance">本实例的标识，用在广播订阅的消费组名里</param>
    /// <param name="app">应用，进入服务状态之前不派发</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="connect">建立生产者的委托；为 <see langword="null"/> 时按选项连接</param>
    /// <param name="createConsumer">创建订阅消费者的委托；为 <see langword="null"/> 时按给出的配置创建</param>
    internal KafkaMessageBroker(KafkaMessagingOptions options, MessagingOptions messaging, MessagingInstance instance, App app, TimeProvider timeProvider, ILoggerFactory loggerFactory, Func<IProducer<string?, byte[]>>? connect, Func<ConsumerConfig, IConsumer<string?, byte[]>>? createConsumer)
        : this(options, messaging, instance, app, timeProvider, loggerFactory, connect, createConsumer, null)
    {
    }

    /// <summary>
    /// 创建，生产者、订阅的消费者与转发延迟主题的消费者都由给定的委托建立
    /// </summary>
    /// <remarks>
    /// 生产者与订阅消费者的委托为 <see langword="null"/> 时按选项连接与创建；延迟消费者的委托为 <see langword="null"/> 时不转发延迟主题
    /// </remarks>
    /// <param name="options">Kafka 选项：连接、主题前缀、消费组与延迟档位</param>
    /// <param name="messaging">消息选项：最多投递次数与死信后缀</param>
    /// <param name="instance">本实例的标识，用在广播订阅的消费组名里</param>
    /// <param name="app">应用，进入服务状态之前不派发</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="connect">建立生产者的委托；为 <see langword="null"/> 时按选项连接</param>
    /// <param name="createConsumer">创建订阅消费者的委托；为 <see langword="null"/> 时按给出的配置创建</param>
    /// <param name="createDelayConsumer">创建转发延迟主题的消费者的委托；为 <see langword="null"/> 时不转发</param>
    internal KafkaMessageBroker(KafkaMessagingOptions options, MessagingOptions messaging, MessagingInstance instance, App app, TimeProvider timeProvider, ILoggerFactory loggerFactory, Func<IProducer<string?, byte[]>>? connect, Func<ConsumerConfig, IConsumer<string?, byte[]>>? createConsumer, Func<ConsumerConfig, IConsumer<string?, byte[]>>? createDelayConsumer)
    {
        _createDelayConsumer = createDelayConsumer;
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _messaging = messaging ?? throw new ArgumentNullException(nameof(messaging));
        _instance = instance ?? throw new ArgumentNullException(nameof(instance));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = loggerFactory.CreateLogger<KafkaMessageBroker>();
        _connect = connect ?? ConnectProducer;
        _createConsumer = createConsumer ?? (static config => new ConsumerBuilder<string?, byte[]>(config).Build());
    }

    /// <summary>
    /// 是否已建立生产者并确认过集群可达
    /// </summary>
    internal bool IsConnected => _producer is not null;

    /// <summary>
    /// 连通性探针（健康项）
    /// </summary>
    /// <remarks>
    /// 以生产者的句柄建一个从属管理客户端描述集群——复用生产者已有的连接，只取节点与控制器，不拉主题元数据。生产者还没建立时返回 <see cref="MessagingErrors.BrokerUnavailable"/>；集群不可达时抛出 <see cref="KafkaException"/>，由探针宿主记成 Degraded
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>集群可达为成功；生产者还没有建立时为不可用错误</returns>
    internal async ValueTask<Result> ProbeAsync(CancellationToken cancellationToken)
    {
        // 生产者还没有建立：没有连接可探，直接报不可用
        if (_producer is not { } producer)
        {
            return Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", "The producer has not been created.")));
        }

        using var admin = new DependentAdminClientBuilder(producer.Handle).Build();
        await admin.DescribeClusterAsync(new DescribeClusterOptions { RequestTimeout = _operationTimeout }).WaitAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// 创建生产者并向集群取一次元数据确认可达
    /// </summary>
    /// <remarks>
    /// 连不上视为失败，不降级运行。可重复调用
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    internal Task ConnectAsync(CancellationToken cancellationToken)
    {
        // 已经连上：不重复建生产者
        if (_producer is not null)
        {
            return Task.CompletedTask;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _producer = _connect();
        }
        catch (KafkaException exception)
        {
            // 连不上：转成代理不可用的框架异常抛出，不降级运行
            throw Unavailable("Failed to connect to Kafka", exception);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask<Result> PublishAsync(string topic, MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        TopicName.Validate(topic);
        await ProduceAsync(TopicOf(topic), ToMessage(envelope, CloudEventsFormat.Encode(envelope), attempt: 1), cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Result>> PublishManyAsync(string topic, IReadOnlyList<MessageEnvelope> envelopes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelopes);
        TopicName.Validate(topic);
        // 空集合：不触代理
        if (envelopes.Count == 0)
        {
            return [];
        }

        // 先把全部信封编码好：任一信封为空在触及代理前就失败
        var messages = new Message<string?, byte[]>[envelopes.Count];
        for (var index = 0; index < envelopes.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(envelopes[index]);
            messages[index] = ToMessage(envelopes[index], CloudEventsFormat.Encode(envelopes[index]), attempt: 1);
        }

        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        var kafkaTopic = TopicOf(topic);
        var reports = new TaskCompletionSource<DeliveryReport<string?, byte[]>>[messages.Length];
        try
        {
            // 客户端的原生批量：连续交给本地队列，librdkafka 合并成批次发出，再一次等待全部投递报告；
            // 幂等生产者保证主题内顺序与不重复，任一失败整批抛出
            for (var index = 0; index < messages.Length; index++)
            {
                var completion = new TaskCompletionSource<DeliveryReport<string?, byte[]>>(TaskCreationOptions.RunContinuationsAsynchronously);
                reports[index] = completion;
                _producer!.Produce(kafkaTopic, messages[index], report => completion.TrySetResult(report));
            }

            _producer!.Flush(cancellationToken);
            // 逐条等投递报告：有一条出错就让整批失败，已经落盘的收不回来
            foreach (var report in reports)
            {
                var delivered = await report.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (delivered.Error.IsError)
                {
                    // 框架异常的消息会进发件箱行与错误：只写错误码，代理给的原文只进日志
                    LogDeliveryFailed(_logger, kafkaTopic, delivered.Error.Code.ToString(), delivered.Error.Reason);
                    throw new FrameworkException(MessagingErrors.BrokerUnavailable, $"Failed to publish to topic '{kafkaTopic}': {delivered.Error.Code}.");
                }
            }
        }
        catch (KafkaException exception)
        {
            // 交给本地队列时就失败（如队列已满）：同样整批失败
            throw Unavailable($"Failed to publish to topic '{kafkaTopic}'", exception);
        }

        var results = new Result[envelopes.Count];
        Array.Fill(results, Result.Success());
        return results;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 竞争订阅的消费者在消费组 <see cref="KafkaMessagingOptions.ConsumerGroup"/> 里，没有已提交位点时从最早位点开始；广播订阅的消费者在本实例独占的消费组 <c>&lt;ConsumerGroup&gt;@&lt;InstanceId&gt;</c> 里，从最新位点开始。分区分配是异步的：广播订阅要等消费组分到分区（通常几秒）才开始收
    /// </remarks>
    public async Task StartAsync(IReadOnlyCollection<MessageSubscription> subscriptions, MessageDispatch dispatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(dispatch);
        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        _dispatch = dispatch;
        _stopping = new CancellationTokenSource();
        // 每个订阅一个消费者与一条消费循环，订阅方式决定消费组与起始位点
        foreach (var subscription in subscriptions)
        {
            try
            {
                // 广播：组内只有本实例，分到全部分区，每个实例各读一份；从最新位点开始、不提交位点（见消费循环），
                // 消费组空了不留位点，重启的实例标识不同、是新的消费组，不回放历史。竞争：全部实例共用一个消费组分摊分区
                var consumer = _createConsumer(subscription.Mode == SubscriptionMode.Broadcast
                    ? ConsumerConfig($"{_options.ConsumerGroup}@{_instance.Id}", AutoOffsetReset.Latest)
                    : ConsumerConfig(_options.ConsumerGroup, AutoOffsetReset.Earliest));
                consumer.Subscribe(TopicOf(subscription.Topic));
                // 每个订阅一条专用线程：Consume 是阻塞调用，不占线程池
                var stopping = _stopping.Token;
                var loop = Task.Factory.StartNew(() => ConsumeLoopAsync(consumer, subscription, dispatch, stopping), stopping, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
                _consumers.Add((consumer, loop));
            }
            catch (KafkaException exception)
            {
                // 有一个订阅失败即启动失败，不带着缺失的订阅运行
                throw Unavailable($"Failed to subscribe to topic '{subscription.Topic}' ({subscription.Mode})", exception);
            }
        }

        // 每个实例都转发延迟主题：档位到期的消息不论排期的是哪个实例，都有人接着转发
        StartForwarding(_stopping.Token);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 先发停止信号，各个循环同时开始退出
        if (_stopping is not null)
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
        }

        // 逐个等循环退出、离开消费组并释放消费者
        foreach (var (consumer, loop) in _consumers)
        {
            try
            {
                await loop.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // 循环以异常结束只记日志，接着停其余的；调用方自己等不及时照常抛出取消
                LogStopFailed(_logger, exception);
            }

            try
            {
                // 离开消费组；已处理的位点都在投递完成时提交过了
                consumer.Close();
            }
            catch (KafkaException exception)
            {
                // 离开消费组失败只记日志，消费者照样释放
                LogStopFailed(_logger, exception);
            }

            consumer.Dispose();
        }

        _consumers.Clear();
        _stopping?.Dispose();
        _stopping = null;
    }

    /// <inheritdoc />
    public async ValueTask<Result> ReplayAsync(string topic, DateTimeOffset since, CancellationToken cancellationToken)
    {
        TopicName.Validate(topic);
        // 代理还没有启动：没有派发委托，读到了也无处投递
        if (_dispatch is null)
        {
            return Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", "the broker has not been started")));
        }

        var kafkaTopic = TopicOf(topic);
        try
        {
            List<TopicPartition> partitions;
            using (var admin = new AdminClientBuilder(ClientConfig()).Build())
            {
                var metadata = admin.GetMetadata(kafkaTopic, _operationTimeout);
                var described = metadata.Topics.FirstOrDefault(t => t.Topic == kafkaTopic);
                if (described is null || described.Error.IsError || described.Partitions.Count == 0)
                {
                    // 主题不存在就没有可重放的消息
                    return Result.Success();
                }

                partitions = [.. described.Partitions.Select(p => new TopicPartition(kafkaTopic, p.PartitionId))];
            }

            // 独立消费组：不提交位点，不影响正常消费
            using var consumer = _createConsumer(ConsumerConfig($"{_options.ConsumerGroup}.replay.{Guid.NewGuid():N}", AutoOffsetReset.Earliest));
            var ends = partitions.ToDictionary(static p => p, p => consumer.QueryWatermarkOffsets(p, _operationTimeout).High);
            var starts = consumer.OffsetsForTimes(partitions.Select(p => new TopicPartitionTimestamp(p, new Timestamp(since.UtcDateTime))), _operationTimeout);
            // 该时刻之后没有消息的分区（Offset.End）与高水位之前没有消息的分区都不用读
            var pending = starts
                .Where(start => start.Offset != Offset.End && start.Offset.Value < ends[start.TopicPartition].Value)
                .ToDictionary(static start => start.TopicPartition, start => ends[start.TopicPartition].Value);
            if (pending.Count == 0)
            {
                return Result.Success();
            }

            consumer.Assign(starts.Where(start => pending.ContainsKey(start.TopicPartition)));
            // 逐条读出并投递，直到每个分区都读到调用时的高水位
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var consumed = consumer.Consume(_operationTimeout);
                // 这段等待里没有取到消息：接着取
                if (consumed?.Message is null)
                {
                    continue;
                }

                // 重放只投给竞争订阅：广播订阅是尽力而为的实时通知，不回放历史
                await DeliverAsync(new MessageSubscription(topic, SubscriptionMode.Competing), consumed, _dispatch, cancellationToken).ConfigureAwait(false);
                // 读到调用时的高水位就不再读该分区：重放期间新到的消息由正常消费投递
                if (consumed.Offset.Value + 1 >= pending[consumed.TopicPartition])
                {
                    pending.Remove(consumed.TopicPartition);
                }
            }

            consumer.Close();
            return Result.Success();
        }
        catch (KafkaException exception)
        {
            // 代理的异常消息可能带主机与端口：reason 只写类型，完整异常只进日志
            LogReplayFailed(_logger, topic, exception);
            var type = exception.GetType();
            return Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", type.FullName ?? type.Name)));
        }
        catch (FrameworkException exception) when (exception.Code == MessagingErrors.BrokerUnavailable)
        {
            // 重放中的死信发布没有得到确认：与代理不可达一样作为失败结果返回，不以异常抛给调用方
            return Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", exception.Message)));
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        // 先把本地队列里剩下的消息发出去再释放生产者，至多等一个操作超时
        if (_producer is not null)
        {
            try
            {
                _producer.Flush(_operationTimeout);
            }
            catch (KafkaException exception)
            {
                // 没能发完只记日志，生产者照样释放
                LogStopFailed(_logger, exception);
            }

            _producer.Dispose();
            _producer = null;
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
    /// 按应用的时钟算剩余延迟：已到期的照发布；其余写进所选档位的延迟主题 <c>&lt;TopicPrefix&gt;_delay.&lt;毫秒数&gt;</c>（键是分区键，消息头带主题与最早投递时刻，时间戳是此刻），连续交给生产者后一次等待全部投递报告，任一失败整批抛出（ADR-0366）
    /// </remarks>
    public async ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        TopicName.Validate(topic);
        // 空集合：不触代理
        if (messages.Count == 0)
        {
            return [];
        }

        foreach (var message in messages)
        {
            ArgumentNullException.ThrowIfNull(message);
        }

        var results = new Result[messages.Count];
        var now = _timeProvider.GetUtcNow();
        var due = new List<int>();
        var delayed = new List<(string KafkaTopic, Message<string?, byte[]> Message)>();
        // 分成两拨：已经到期的走普通发布，没到期的写进档位对应的延迟主题
        for (var index = 0; index < messages.Count; index++)
        {
            // 选得出档位即还没到期；先记成功，后面落盘失败会整批抛出，这个结果不会返回
            if (MessageDelayTiers.Select(_options.DelayTiers, messages[index].NotBefore - now) is { } tier)
            {
                var envelope = messages[index].Envelope;
                delayed.Add((DelayTopicOf(tier), DelayedMessage(envelope.Extension(EnvelopeExtensions.PartitionKey).TryGetValue(out var key) ? key : null, CloudEventsFormat.Encode(envelope), topic, UnixMillisecondsCeiling(messages[index].NotBefore), now)));
                results[index] = Result.Success();
            }
            else
            {
                due.Add(index);
            }
        }

        // 到期的一次批量发布，结果放回各自在入参里的位置
        if (due.Count > 0)
        {
            var published = await PublishManyAsync(topic, [.. due.Select(index => messages[index].Envelope)], cancellationToken).ConfigureAwait(false);
            for (var position = 0; position < due.Count; position++)
            {
                results[due[position]] = published[position];
            }
        }

        if (delayed.Count > 0)
        {
            await ConnectAsync(cancellationToken).ConfigureAwait(false);
            // 全部交给生产者再一次等待投递报告：librdkafka 合并成批次发出；没有落盘的整批抛出
            var reports = delayed.Select(item => ProduceAsync(item.KafkaTopic, item.Message, cancellationToken)).ToList();
            await Task.WhenAll(reports).ConfigureAwait(false);
        }

        return results;
    }

    /// <summary>
    /// 延迟主题上的一条消息
    /// </summary>
    /// <remarks>
    /// 键与值原样，消息头带内容类型、主题与最早投递时刻；时间戳是写入时应用的时钟，档位里的停留从它算起
    /// </remarks>
    /// <param name="key">分区键；没有为 <see langword="null"/></param>
    /// <param name="body">编码后的信封</param>
    /// <param name="topic">到期之后要进的主题（不带前缀）</param>
    /// <param name="notBefore">最早投递时刻的 Unix 毫秒数</param>
    /// <param name="now">当前时刻</param>
    /// <returns>可以写进延迟主题的消息</returns>
    private static Message<string?, byte[]> DelayedMessage(string? key, byte[] body, string topic, long notBefore, DateTimeOffset now) => new()
    {
        Key = key,
        Value = body,
        Timestamp = new Timestamp(now),
        Headers = new Headers
        {
            { ContentTypeHeader, Encoding.UTF8.GetBytes(CloudEventsFormat.ContentType) },
            { TopicHeader, Encoding.UTF8.GetBytes(topic) },
            { NotBeforeHeader, Encoding.UTF8.GetBytes(notBefore.ToString(CultureInfo.InvariantCulture)) },
        },
    };

    /// <summary>
    /// 时刻的 Unix 毫秒数，不足一毫秒向上取整
    /// </summary>
    /// <remarks>
    /// 消息头按毫秒携带最早投递时刻：向上取整之后只会晚到、不会早到
    /// </remarks>
    /// <param name="instant">要换算的时刻</param>
    /// <returns>从 Unix 纪元起的毫秒数</returns>
    internal static long UnixMillisecondsCeiling(DateTimeOffset instant)
    {
        var ticks = instant.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        var milliseconds = ticks / TimeSpan.TicksPerMillisecond;
        return ticks % TimeSpan.TicksPerMillisecond > 0 ? milliseconds + 1 : milliseconds;
    }

    /// <summary>
    /// 一个档位的延迟主题
    /// </summary>
    /// <remarks>
    /// 主题文法不以 <c>_</c> 开头，不会与应用的主题重名
    /// </remarks>
    /// <param name="tier">档位</param>
    /// <returns>带前缀的 Kafka 主题名</returns>
    internal string DelayTopicOf(TimeSpan tier) => _options.TopicPrefix + DelayTopicMarker + ((long)tier.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// 延迟主题的订阅正则
    /// </summary>
    /// <remarks>
    /// 按正则订阅：不存在的档位主题不报错，建出之后在下一次元数据刷新时加入；主题名里只有 <c>.</c> 要转义
    /// </remarks>
    internal string DelayTopicPattern => "^" + _options.TopicPrefix.Replace(".", "\\.", StringComparison.Ordinal) + DelayTopicMarker.Replace(".", "\\.", StringComparison.Ordinal) + "[0-9]+$";

    /// <summary>
    /// 开始转发延迟主题上到期的消息
    /// </summary>
    /// <remarks>
    /// 每个实例一个消费者，消费组 <c>&lt;ConsumerGroup&gt;:delay</c>（竞争），没有已提交位点时从最早位点开始；没有给出创建延迟消费者的委托时不转发
    /// </remarks>
    /// <param name="stopping">停止令牌</param>
    private void StartForwarding(CancellationToken stopping)
    {
        // 没有创建延迟消费者的委托：本实例不转发
        if (_createDelayConsumer is null)
        {
            return;
        }

        try
        {
            var config = ConsumerConfig($"{_options.ConsumerGroup}:delay", AutoOffsetReset.Earliest);
            config.AllowAutoCreateTopics = false;
            // 档位主题第一次被写入时才自动建出：缩短元数据刷新间隔，新建的主题半分钟内就被正则订阅接上
            if (!_options.Properties.ContainsKey("topic.metadata.refresh.interval.ms"))
            {
                config.TopicMetadataRefreshIntervalMs = 30_000;
            }

            var consumer = _createDelayConsumer(config);
            consumer.Subscribe(DelayTopicPattern);
            var loop = Task.Factory.StartNew(() => ForwardLoopAsync(consumer, stopping), stopping, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            _consumers.Add((consumer, loop));
        }
        catch (KafkaException exception)
        {
            // 订阅延迟主题失败即启动失败，不带着没人转发的排期运行
            throw Unavailable("Failed to subscribe to the delay topics", exception);
        }
    }

    /// <summary>
    /// 延迟主题的转发循环
    /// </summary>
    /// <remarks>
    /// 一条档位消息在 <c>时间戳 + 档位</c> 之前不处理：暂停它所在的分区、把位点退回这条，到时恢复，别的分区照常走。到了时间按剩余延迟转发，得到投递报告之后才提交位点；没有完成时回退到这条，等 <see cref="KafkaMessagingOptions.RedeliveryDelay"/> 再来。只有停止信号让它退出
    /// </remarks>
    /// <param name="consumer">订阅了全部延迟主题的消费者</param>
    /// <param name="stopping">停止令牌</param>
    private async Task ForwardLoopAsync(IConsumer<string?, byte[]> consumer, CancellationToken stopping)
    {
        var paused = new Dictionary<TopicPartition, DateTimeOffset>();
        // 每一圈：恢复到时间的分区，取一条；没到时间就停下它的分区，到了就转发并提交
        while (!stopping.IsCancellationRequested)
        {
            var now = _timeProvider.GetUtcNow();
            ResumeDue(consumer, paused, now);
            // 取消息至多等到最早暂停的分区该恢复的时候（且不超过 1 秒）：停止信号与恢复都按时生效
            var wait = paused.Count == 0 ? _maxForwardWait : paused.Values.Min() - now;
            wait = wait <= TimeSpan.Zero ? TimeSpan.Zero : wait > _maxForwardWait ? _maxForwardWait : wait;
            ConsumeResult<string?, byte[]>? consumed;
            try
            {
                consumed = consumer.Consume(wait);
            }
            catch (ConsumeException exception)
            {
                // 这一次取消息出错：记日志，接着取
                LogConsumeFailed(_logger, DelayTopicPattern, exception);
                continue;
            }
            catch (KafkaException exception)
            {
                // 消费者本身的错误：等一会儿再取，等待期间收到停止信号就退出
                LogConsumeFailed(_logger, DelayTopicPattern, exception);
                if (!await WaitAsync(stopping).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            // 等待时间内没有消息：回到开头，恢复到时间的分区
            if (consumed?.Message is null)
            {
                continue;
            }

            // 档位里的停留按时间戳算：没到就停下这个分区，后面的消息时间戳不早于它，一起等
            if (TierOf(consumed.Topic) is { } tier && consumed.Message.Timestamp.Type != TimestampType.NotAvailable && consumed.Message.Timestamp.UtcDateTime + tier > _timeProvider.GetUtcNow().UtcDateTime)
            {
                try
                {
                    consumer.Pause([consumed.TopicPartition]);
                    consumer.Seek(consumed.TopicPartitionOffset);
                    paused[consumed.TopicPartition] = new DateTimeOffset(consumed.Message.Timestamp.UtcDateTime, TimeSpan.Zero) + tier;
                }
                catch (KafkaException exception)
                {
                    // 分区已被再均衡收回：位点没有提交，分区的新主人会从上次提交处接着读
                    LogConsumeFailed(_logger, consumed.Topic, exception);
                }

                continue;
            }

            try
            {
                await ForwardAsync(consumed, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // 转发途中收到停止信号：不提交，重启后重新转发
                break;
            }
            catch (Exception exception)
            {
                // 转发没有完成：不提交，回退到这条消息，等一会儿再来
                LogRedelivering(_logger, consumed.TopicPartitionOffset.ToString(), consumed.Topic, _options.RedeliveryDelay, exception);
                // 等待期间收到停止信号：退出循环
                if (!await RewindAsync(consumer, consumed, consumed.Topic, stopping).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            try
            {
                consumer.Commit(consumed);
            }
            catch (KafkaException exception)
            {
                // 提交失败不重转：分区的新主人从上次提交处重新转发，仍是至少一次
                LogConsumeFailed(_logger, consumed.Topic, exception);
            }
        }
    }

    /// <summary>
    /// 恢复到了时间的分区
    /// </summary>
    /// <remarks>
    /// 分区已被再均衡收回时恢复失败：记日志、不再跟踪它，新的主人会重新判定
    /// </remarks>
    /// <param name="consumer">订阅了全部延迟主题的消费者</param>
    /// <param name="paused">暂停中的分区与各自的恢复时刻；到时间的从中移除</param>
    /// <param name="now">当前时刻</param>
    private void ResumeDue(IConsumer<string?, byte[]> consumer, Dictionary<TopicPartition, DateTimeOffset> paused, DateTimeOffset now)
    {
        List<TopicPartition> ready = [.. paused.Where(pair => pair.Value <= now).Select(static pair => pair.Key)];
        // 没有到时间的分区
        if (ready.Count == 0)
        {
            return;
        }

        foreach (var partition in ready)
        {
            paused.Remove(partition);
        }

        try
        {
            consumer.Resume(ready);
        }
        catch (KafkaException exception)
        {
            // 分区已不归本实例：只记日志，不再跟踪
            LogConsumeFailed(_logger, DelayTopicPattern, exception);
        }
    }

    /// <summary>
    /// 按剩余延迟转发一条到了时间的档位消息
    /// </summary>
    /// <remarks>
    /// 到期即写进目标主题（尝试号 1，键与值原样），没到写进下一个档位；缺少主题或最早投递时刻的消息记 Error 后丢弃，由调用方提交过去
    /// </remarks>
    /// <param name="consumed">一条停留时间已到的档位消息</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task ForwardAsync(ConsumeResult<string?, byte[]> consumed, CancellationToken cancellationToken)
    {
        var headers = consumed.Message.Headers;
        // 从消息头取目标主题与最早投递时刻；时刻解析不了或超出可表示的范围视为没有
        var topic = headers is not null && headers.TryGetLastBytes(TopicHeader, out var topicBytes) ? Encoding.UTF8.GetString(topicBytes) : null;
        long? notBefore = headers is not null && headers.TryGetLastBytes(NotBeforeHeader, out var notBeforeBytes) && long.TryParse(Encoding.UTF8.GetString(notBeforeBytes), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() ? parsed : null;
        // 不知道转到哪个主题、什么时候投递：记 Error 后按处理完返回，位点照常提交
        if (topic is null || !TopicName.IsValid(topic) || notBefore is not { } due)
        {
            LogUnroutable(_logger, consumed.TopicPartitionOffset.ToString());
            return;
        }

        var now = _timeProvider.GetUtcNow();
        // 还没到最早投递时刻：写进下一个档位接着等
        if (MessageDelayTiers.Select(_options.DelayTiers, DateTimeOffset.FromUnixTimeMilliseconds(due) - now) is { } tier)
        {
            await ProduceAsync(DelayTopicOf(tier), DelayedMessage(consumed.Message.Key, consumed.Message.Value, topic, due, now), cancellationToken).ConfigureAwait(false);
            return;
        }

        // 已经到期：写进目标主题，尝试号从 1 起，与直接发布的消息相同
        var message = new Message<string?, byte[]>
        {
            Key = consumed.Message.Key,
            Value = consumed.Message.Value,
            Headers = new Headers
            {
                { ContentTypeHeader, Encoding.UTF8.GetBytes(CloudEventsFormat.ContentType) },
                { AttemptHeader, Encoding.UTF8.GetBytes("1") },
            },
        };
        await ProduceAsync(TopicOf(topic), message, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 延迟主题名里的档位
    /// </summary>
    /// <remarks>
    /// 不是本前缀下的延迟主题时为空
    /// </remarks>
    /// <param name="kafkaTopic">带前缀的 Kafka 主题名</param>
    /// <returns>档位；不是延迟主题的名字时为 <see langword="null"/></returns>
    private TimeSpan? TierOf(string kafkaTopic)
    {
        var prefix = _options.TopicPrefix + DelayTopicMarker;
        return kafkaTopic.StartsWith(prefix, StringComparison.Ordinal) && long.TryParse(kafkaTopic.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds) && milliseconds <= (long)TimeSpan.MaxValue.TotalMilliseconds
            ? TimeSpan.FromMilliseconds(milliseconds)
            : null;
    }

    /// <summary>
    /// 一个订阅的消费循环
    /// </summary>
    /// <remarks>
    /// 取消息、投递、提交（广播订阅不提交）；投递没有完成时不提交、回退到这条消息，等待后重新投递；只有停止信号让它退出
    /// </remarks>
    /// <param name="consumer">这个订阅的消费者</param>
    /// <param name="subscription">主题与订阅方式</param>
    /// <param name="dispatch">把一次投递交给处理器的委托</param>
    /// <param name="stopping">停止令牌</param>
    private async Task ConsumeLoopAsync(IConsumer<string?, byte[]> consumer, MessageSubscription subscription, MessageDispatch dispatch, CancellationToken stopping)
    {
        var topic = subscription.Topic;
        // 每一圈处理一条：取出，投递到有了结论，再提交位点
        while (!stopping.IsCancellationRequested)
        {
            ConsumeResult<string?, byte[]> consumed;
            try
            {
                consumed = consumer.Consume(stopping);
            }
            catch (OperationCanceledException)
            {
                // 停止信号打断了等待：退出循环
                break;
            }
            catch (ConsumeException exception)
            {
                // 分区暂时不可用、协调器变更等由客户端自行恢复；记日志后继续
                LogConsumeFailed(_logger, topic, exception);
                continue;
            }
            catch (KafkaException exception)
            {
                // 消费者本身的错误（不是某条消息的）：记日志，等一会儿再取，循环不退出
                LogConsumeFailed(_logger, topic, exception);
                if (!await WaitAsync(stopping).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            // 没有取到消息：接着取
            if (consumed?.Message is null)
            {
                continue;
            }

            try
            {
                await DeliverAsync(subscription, consumed, dispatch, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // 停止：不提交，重启后重新投递
                break;
            }
            catch (Exception exception)
            {
                // 投递没有完成（死信发布没有得到确认、代理不可达或意外异常）：不能提交，也不能让循环退出——
                // 退出后这个主题再也没人消费。回退到这条消息，等一会儿重新投递，分区内顺序不变
                LogRedelivering(_logger, consumed.TopicPartitionOffset.ToString(), topic, _options.RedeliveryDelay, exception);
                if (!await RewindAsync(consumer, consumed, topic, stopping).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            if (subscription.Mode == SubscriptionMode.Broadcast)
            {
                // 广播不提交位点：消费组是本实例独占的，重启后标识变了、位点也用不上；不提交就不在集群里留下位点，
                // 空了的消费组随之消失。组内再均衡同样从最新位点续上，尽力而为
                continue;
            }

            try
            {
                // 投递完成（成功、死信）才提交：停止时未完成的消息重启后重新投递
                consumer.Commit(consumed);
            }
            catch (KafkaException exception)
            {
                // 提交失败（再均衡中等）不重投：位点没提交，分区的新主人从上次提交处重新投递，仍是至少一次
                LogConsumeFailed(_logger, topic, exception);
            }
        }
    }

    /// <summary>
    /// 回退到没有投递完成的消息并等待重新投递
    /// </summary>
    /// <remarks>
    /// 回退失败（分区已被再均衡收回）时记日志：位点没有提交，分区的新主人会从上次提交处重新投递。停止信号到来返回 <see langword="false"/>
    /// </remarks>
    /// <param name="consumer">消费者</param>
    /// <param name="consumed">没有投递完成的消息</param>
    /// <param name="topic">主题，只用于日志</param>
    /// <param name="stopping">停止令牌</param>
    /// <returns>等够了、可以接着取为真；收到停止信号为假</returns>
    private async Task<bool> RewindAsync(IConsumer<string?, byte[]> consumer, ConsumeResult<string?, byte[]> consumed, string topic, CancellationToken stopping)
    {
        try
        {
            consumer.Seek(consumed.TopicPartitionOffset);
        }
        catch (KafkaException exception)
        {
            // 分区已不归本实例：只记日志，由新的主人重新投递
            LogConsumeFailed(_logger, topic, exception);
        }

        return await WaitAsync(stopping).ConfigureAwait(false);
    }

    /// <summary>
    /// 等 <see cref="KafkaMessagingOptions.RedeliveryDelay"/>，按注入的时间源计时
    /// </summary>
    /// <remarks>
    /// 停止信号到来返回 <see langword="false"/>。续体总在线程池上异步执行：计时器到点或停止信号到来时，循环不在触发它们的线程上继续，之后的阻塞 <c>Consume</c> 不会占住那个线程
    /// </remarks>
    /// <param name="stopping">停止令牌</param>
    /// <returns>等够了为真；收到停止信号为假</returns>
    private async Task<bool> WaitAsync(CancellationToken stopping)
    {
        // 计时器与停止信号谁先到谁决定结果
        var elapsed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var timer = _timeProvider.CreateTimer(static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), elapsed, _options.RedeliveryDelay, Timeout.InfiniteTimeSpan);
        await using var registration = stopping.Register(static state => ((TaskCompletionSource<bool>)state!).TrySetResult(false), elapsed);
        return await elapsed.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// 投递一条消息
    /// </summary>
    /// <remarks>
    /// 解码失败进死信；否则在原位重试到上限，仍失败进死信。广播订阅没有死信：两种情况都丢弃并记日志。每次尝试之前都等应用进入服务状态；被停止打断的投递以 <see cref="OperationCanceledException"/> 抛出，不重试、不进死信、不提交位点
    /// </remarks>
    /// <param name="subscription">消息来自的订阅：主题与订阅方式</param>
    /// <param name="consumed">收到的消息</param>
    /// <param name="dispatch">把一次投递交给处理器的委托</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task DeliverAsync(MessageSubscription subscription, ConsumeResult<string?, byte[]> consumed, MessageDispatch dispatch, CancellationToken cancellationToken)
    {
        var topic = subscription.Topic;
        var decoded = CloudEventsFormat.Decode(consumed.Message.Value);
        if (!decoded.TryGetValue(out var envelope))
        {
            // 无法解码的消息不派发、不重试；怎么了结由 MessageDeliveryAttempt 判定，这里只翻译成死信上的动作（ADR-0275）
            var undecodable = MessageDeliveryAttempt.Undecodable(subscription, decoded.Error, _logger);
            if (undecodable.Disposition == DeliveryDisposition.DeadLetter)
            {
                // 竞争订阅：收到的消息原样（键、值与头）发布到死信主题，落盘后由消费循环提交位点
                await ProduceAsync(TopicOf(topic) + _messaging.DeadLetterSuffix, new Message<string?, byte[]> { Key = consumed.Message.Key, Value = consumed.Message.Value, Headers = consumed.Message.Headers }, cancellationToken).ConfigureAwait(false);
            }

            // 广播订阅没有死信：丢弃，投递完成
            return;
        }

        // 原位重试：不重新入队，分区内顺序不变。等服务状态、派发与归类在 MessageDeliveryAttempt，这里只把结论翻译成位点与死信上的动作（ADR-0261）
        for (var attempt = 1; ; attempt++)
        {
            var outcome = await MessageDeliveryAttempt.RunAsync(
                dispatch,
                new MessageDelivery
                {
                    Topic = topic,
                    Envelope = envelope,
                    Attempt = attempt,
                    Mode = subscription.Mode,
                },
                _messaging,
                _app,
                _logger,
                cancellationToken).ConfigureAwait(false);
            switch (outcome.Disposition)
            {
                case DeliveryDisposition.Abandon:
                    // 停止打断了这次投递：以取消抛出，消费循环不提交、退出，重启后重新投递；重放则把取消交还调用方
                    throw new OperationCanceledException(cancellationToken);
                case DeliveryDisposition.Retry:
                    continue;
                case DeliveryDisposition.DeadLetter:
                    await ProduceAsync(TopicOf(topic) + _messaging.DeadLetterSuffix, ToMessage(envelope, consumed.Message.Value, attempt), cancellationToken).ConfigureAwait(false);
                    return;
                default:
                    // 处理成功，或广播投递到上限已丢弃（没有死信）：投递完成
                    return;
            }
        }
    }

    /// <summary>
    /// 发布一条并等待投递报告
    /// </summary>
    /// <param name="kafkaTopic">带前缀的 Kafka 主题名</param>
    /// <param name="message">要发布的消息</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task ProduceAsync(string kafkaTopic, Message<string?, byte[]> message, CancellationToken cancellationToken)
    {
        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var report = await _producer!.ProduceAsync(kafkaTopic, message, cancellationToken).ConfigureAwait(false);
            // 没有落盘或说不准：按发布失败处理，由调用方重来
            if (report.Status != PersistenceStatus.Persisted)
            {
                throw new FrameworkException(MessagingErrors.BrokerUnavailable, $"Failed to publish to topic '{kafkaTopic}': the message was not persisted ({report.Status}).");
            }
        }
        catch (KafkaException exception)
        {
            // 投递出错：转成代理不可用的框架异常
            throw Unavailable($"Failed to publish to topic '{kafkaTopic}'", exception);
        }
    }

    /// <summary>
    /// 信封到消息
    /// </summary>
    /// <remarks>
    /// 值是编码后的信封，键是分区键扩展属性（没有则为空，由 Kafka 分配分区），头带内容类型与尝试次数
    /// </remarks>
    /// <param name="envelope">消息信封</param>
    /// <param name="body">编码后的信封</param>
    /// <param name="attempt">尝试次数，写进消息头</param>
    /// <returns>可以直接发布的消息</returns>
    private static Message<string?, byte[]> ToMessage(MessageEnvelope envelope, byte[] body, int attempt) => new()
    {
        Key = envelope.Extension(EnvelopeExtensions.PartitionKey).TryGetValue(out var key) ? key : null,
        Value = body,
        Headers = new Headers
        {
            { ContentTypeHeader, Encoding.UTF8.GetBytes(CloudEventsFormat.ContentType) },
            { AttemptHeader, Encoding.UTF8.GetBytes(attempt.ToString(CultureInfo.InvariantCulture)) },
        },
    };

    /// <summary>
    /// 共用的客户端配置：引导地址加透传属性
    /// </summary>
    /// <returns>一份新的客户端配置</returns>
    private ClientConfig ClientConfig()
    {
        // 拷贝透传属性再写引导地址：不改动选项里的字典，引导地址以选项为准
        var config = new ClientConfig(new Dictionary<string, string>(_options.Properties, StringComparer.Ordinal)) { BootstrapServers = _options.BootstrapServers };
        return config;
    }

    /// <summary>
    /// 取一次元数据确认集群可达，再创建生产者
    /// </summary>
    /// <returns>新建的生产者，由代理释放</returns>
    private IProducer<string?, byte[]> ConnectProducer()
    {
        using (var admin = new AdminClientBuilder(ClientConfig()).Build())
        {
            _ = admin.GetMetadata(_operationTimeout);
        }

        return new ProducerBuilder<string?, byte[]>(ProducerConfig()).Build();
    }

    /// <summary>
    /// 生产者配置：幂等、全副本确认
    /// </summary>
    /// <returns>生产者配置</returns>
    private ProducerConfig ProducerConfig() => new(ClientConfig()) { EnableIdempotence = true, Acks = Acks.All };

    /// <summary>
    /// 消费者配置
    /// </summary>
    /// <remarks>
    /// 手动提交、允许自动建主题；没有已提交位点时从 <paramref name="reset"/> 开始：竞争订阅与重放从最早位点（订阅前发布的消息也要收到），广播订阅从最新位点（不回放历史）
    /// </remarks>
    /// <param name="groupId">消费组</param>
    /// <param name="reset">没有已提交位点时从哪里开始</param>
    /// <returns>消费者配置</returns>
    private ConsumerConfig ConsumerConfig(string groupId, AutoOffsetReset reset) => new(ClientConfig())
    {
        GroupId = groupId,
        EnableAutoCommit = false,
        AutoOffsetReset = reset,
        AllowAutoCreateTopics = true,
        EnablePartitionEof = false,
    };

    /// <summary>
    /// 主题名：前缀加主题
    /// </summary>
    /// <param name="topic">主题（不带前缀）</param>
    /// <returns>带前缀的 Kafka 主题名</returns>
    private string TopicOf(string topic) => _options.TopicPrefix + topic;

    /// <summary>
    /// 代理不可达
    /// </summary>
    /// <remarks>
    /// 框架异常的消息会进发件箱行与错误（ADR-0108）：只写框架自己的文字，代理的异常放在 <see cref="Exception.InnerException"/>
    /// </remarks>
    /// <param name="what">英文说明：什么操作失败，不带句号</param>
    /// <param name="exception">异常</param>
    /// <returns>携带代理不可用错误码的框架异常</returns>
    private static FrameworkException Unavailable(string what, Exception exception)
        => new(MessagingErrors.BrokerUnavailable, $"{what}.", exception);

    /// <summary>
    /// 记录延迟主题上一条缺少主题或最早投递时刻的消息被丢弃
    /// </summary>
    /// <remarks>
    /// 不是本框架排期写进档位的消息（被外部写进了延迟主题），无从转发；位点照常提交
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="position">消息所在的主题、分区与位点</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The message at {Position} on a delay topic has no valid topic or not-before header and was discarded.")]
    private static partial void LogUnroutable(ILogger logger, string position);

    /// <summary>
    /// 记录取消息、定位或提交位点时的一次客户端错误
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="topic">出错时在处理的主题；转发循环里是延迟主题名或订阅延迟主题的正则</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Consuming topic {Topic} failed; the consumer keeps running.")]
    private static partial void LogConsumeFailed(ILogger logger, string topic, Exception exception);

    /// <summary>
    /// 记录一条消息没有投递或转发完成，稍后重新处理
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="position">消息所在的主题、分区与位点</param>
    /// <param name="topic">主题；转发循环里是延迟主题名</param>
    /// <param name="delay">多久之后重新处理</param>
    /// <param name="exception">让投递没有完成的异常</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Delivering message at {Position} on topic {Topic} did not complete; it was not committed and is redelivered after {Delay}.")]
    private static partial void LogRedelivering(ILogger logger, string position, string topic, TimeSpan delay, Exception exception);

    /// <summary>
    /// 记录停止消费者或释放生产者时的错误
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "An error occurred while stopping the Kafka consumer.")]
    private static partial void LogStopFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 投递报告失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="topic">带前缀的 Kafka 主题名</param>
    /// <param name="code">客户端的错误码</param>
    /// <param name="reason">代理给出的原文</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivering to Kafka topic '{Topic}' failed with {Code}: {Reason}")]
    private static partial void LogDeliveryFailed(ILogger logger, string topic, string code, string reason);

    /// <summary>
    /// 重放失败
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="topic">主题</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Replaying Kafka topic '{Topic}' failed.")]
    private static partial void LogReplayFailed(ILogger logger, string topic, Exception exception);
}
