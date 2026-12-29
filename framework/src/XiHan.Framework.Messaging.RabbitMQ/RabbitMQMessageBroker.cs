// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.RabbitMQ;

/// <summary>
/// 基于 RabbitMQ.Client 的代理
/// </summary>
/// <remarks>
/// 发布方只声明交换机：消息发到持久的 direct 交换机 <see cref="RabbitMQMessagingOptions.Exchange"/>，路由键是前缀加主题；队列只由订阅方声明并绑定（ADR-0079）。发布到没有队列绑定的路由（mandatory 退回，即没有订阅者）丢弃并记 Debug 日志，发布照常成功。竞争订阅每主题一个持久队列，广播订阅每个实例一个独占、随连接删除的队列（<c>&lt;QueuePrefix&gt;&lt;topic&gt;@&lt;InstanceId&gt;</c>），都以主题的路由键绑定；手动确认，失败经默认交换机重新发布到所消费队列的队尾，竞争订阅到上限进死信队列，广播订阅到上限丢弃。发布通道开启发布确认，每次发布（含重试与死信的重新发布）都等代理确认，代理拒绝（nack）按失败处理。批量发布在同一通道上连续发布、一次持锁，再一次等待全部确认。
/// 延迟投递（ADR-0366）：按档位的 TTL 队列 <c>&lt;QueuePrefix&gt;delay:&lt;毫秒数&gt;</c> 加死信交换机，档位到期回到路由队列 <c>&lt;QueuePrefix&gt;delay:route</c>，由各实例按剩余延迟发到主题或下一个档位；剩余延迟按应用的时钟算。排期的入口是 <see cref="RabbitMQMessageScheduler"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial class RabbitMQMessageBroker : IMessageBroker, IAsyncDisposable
{
    /// <summary>
    /// 延迟消息携带主题的消息头
    /// </summary>
    private const string TopicHeader = "x-xihan-topic";

    /// <summary>
    /// 延迟消息携带最早投递时刻（Unix 毫秒数）的消息头
    /// </summary>
    private const string NotBeforeHeader = "x-xihan-not-before";

    /// <summary>
    /// 携带尝试次数的消息头
    /// </summary>
    /// <remarks>
    /// 重新发布时加一
    /// </remarks>
    private const string AttemptHeader = "x-xihan-attempt";

    /// <summary>
    /// RabbitMQ 选项：连接、队列前缀与预取数
    /// </summary>
    private readonly RabbitMQMessagingOptions _options;

    /// <summary>
    /// 消息选项：最多投递次数与死信后缀
    /// </summary>
    private readonly MessagingOptions _messaging;

    /// <summary>
    /// 本实例的标识
    /// </summary>
    /// <remarks>
    /// 广播订阅的队列名里带它
    /// </remarks>
    private readonly MessagingInstance _instance;

    /// <summary>
    /// 应用
    /// </summary>
    /// <remarks>
    /// 只在其进入服务状态后才投递
    /// </remarks>
    private readonly App _app;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 时间源
    /// </summary>
    /// <remarks>
    /// 算延迟消息的剩余延迟（ADR-0366），重新订阅之前的等待也按它走
    /// </remarks>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 建立连接
    /// </summary>
    /// <remarks>
    /// 缺省按 <see cref="CreateFactory"/> 建的 <see cref="ConnectionFactory"/> 连接；测试换成打桩的连接
    /// </remarks>
    private readonly Func<CancellationToken, Task<IConnection>> _connect;

    /// <summary>
    /// 串行化发布通道访问的信号量
    /// </summary>
    /// <remarks>
    /// 通道不是线程安全的
    /// </remarks>
    private readonly SemaphoreSlim _publishGate = new(1, 1);

    /// <summary>
    /// 串行化建立连接的信号量
    /// </summary>
    /// <remarks>
    /// 并发的首次发布共用一条连接
    /// </remarks>
    private readonly SemaphoreSlim _connectGate = new(1, 1);

    /// <summary>
    /// 已声明并绑定过的死信队列名
    /// </summary>
    /// <remarks>
    /// 避免每次死信都声明；死信发布被退回（队列被外部删除）时移除，下一次重新声明
    /// </remarks>
    private readonly HashSet<string> _declared = new(StringComparer.Ordinal);

    /// <summary>
    /// 消费通道被代理关闭后，到每一次重新订阅之前的等待
    /// </summary>
    /// <remarks>
    /// 与客户端恢复连接的缺省间隔相同；先等再试，代理反复关闭同一个通道时不会空转
    /// </remarks>
    private static readonly TimeSpan _resubscribeDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 正在消费的队列，每个订阅一个，另有一个消费延迟投递的路由队列
    /// </summary>
    /// <remarks>
    /// 增加时整体换成新数组，健康项在别的线程上读到的总是完整的一份；停止时逐个取消并关闭
    /// </remarks>
    private volatile QueueConsumer[] _consumers = [];

    /// <summary>
    /// 连接
    /// </summary>
    /// <remarks>
    /// <see cref="ConnectAsync"/> 建立，释放时关闭
    /// </remarks>
    private IConnection? _connection;

    /// <summary>
    /// 发布专用通道
    /// </summary>
    /// <remarks>
    /// 开启发布确认并由客户端跟踪；使用时持有 <see cref="_publishGate"/> 并经 <see cref="PublishChannelAsync"/> 取，被代理单独关闭时在那里重建
    /// </remarks>
    private IChannel? _publishChannel;

    /// <summary>
    /// 停止信号
    /// </summary>
    /// <remarks>
    /// 取消后进行中的投递不再确认
    /// </remarks>
    private CancellationTokenSource? _stopping;

    /// <summary>
    /// 创建代理
    /// </summary>
    /// <remarks>
    /// 连接在 <see cref="ConnectAsync"/> 时建立
    /// </remarks>
    /// <param name="options">RabbitMQ 选项：连接、交换机、队列前缀、预取数与延迟档位</param>
    /// <param name="messaging">消息选项：最多投递次数与死信后缀</param>
    /// <param name="instance">本实例的标识，用在广播订阅的队列名里</param>
    /// <param name="app">应用，进入服务状态之前不派发</param>
    /// <param name="loggerFactory">日志工厂</param>
    public RabbitMQMessageBroker(RabbitMQMessagingOptions options, MessagingOptions messaging, MessagingInstance instance, App app, ILoggerFactory loggerFactory)
        : this(options, messaging, instance, app, TimeProvider.System, loggerFactory, null)
    {
    }

    /// <summary>
    /// 创建代理，延迟投递按给定的时钟算剩余延迟
    /// </summary>
    /// <remarks>
    /// 连接在 <see cref="ConnectAsync"/> 时建立
    /// </remarks>
    /// <param name="options">RabbitMQ 选项：连接、交换机、队列前缀、预取数与延迟档位</param>
    /// <param name="messaging">消息选项：最多投递次数与死信后缀</param>
    /// <param name="instance">本实例的标识，用在广播订阅的队列名里</param>
    /// <param name="app">应用，进入服务状态之前不派发</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    [ApiLevel(Stability.Preview, "5.0")]
    public RabbitMQMessageBroker(RabbitMQMessagingOptions options, MessagingOptions messaging, MessagingInstance instance, App app, TimeProvider timeProvider, ILoggerFactory loggerFactory)
        : this(options, messaging, instance, app, timeProvider, loggerFactory, null)
    {
    }

    /// <summary>
    /// 创建代理，连接由给定的委托建立
    /// </summary>
    /// <remarks>
    /// 委托为 <see langword="null"/> 时按选项连接
    /// </remarks>
    /// <param name="options">RabbitMQ 选项：连接、交换机、队列前缀、预取数与延迟档位</param>
    /// <param name="messaging">消息选项：最多投递次数与死信后缀</param>
    /// <param name="instance">本实例的标识，用在广播订阅的队列名里</param>
    /// <param name="app">应用，进入服务状态之前不派发</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="connect">建立连接的委托；为 <see langword="null"/> 时按选项连接</param>
    internal RabbitMQMessageBroker(RabbitMQMessagingOptions options, MessagingOptions messaging, MessagingInstance instance, App app, ILoggerFactory loggerFactory, Func<CancellationToken, Task<IConnection>>? connect)
        : this(options, messaging, instance, app, TimeProvider.System, loggerFactory, connect)
    {
    }

    /// <summary>
    /// 创建代理，时钟与连接都由调用方给出
    /// </summary>
    /// <remarks>
    /// 委托为 <see langword="null"/> 时按选项连接
    /// </remarks>
    /// <param name="options">RabbitMQ 选项：连接、交换机、队列前缀、预取数与延迟档位</param>
    /// <param name="messaging">消息选项：最多投递次数与死信后缀</param>
    /// <param name="instance">本实例的标识，用在广播订阅的队列名里</param>
    /// <param name="app">应用，进入服务状态之前不派发</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="connect">建立连接的委托；为 <see langword="null"/> 时按选项连接</param>
    internal RabbitMQMessageBroker(RabbitMQMessagingOptions options, MessagingOptions messaging, MessagingInstance instance, App app, TimeProvider timeProvider, ILoggerFactory loggerFactory, Func<CancellationToken, Task<IConnection>>? connect)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _messaging = messaging ?? throw new ArgumentNullException(nameof(messaging));
        _instance = instance ?? throw new ArgumentNullException(nameof(instance));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _logger = loggerFactory.CreateLogger<RabbitMQMessageBroker>();
        _connect = connect ?? (cancellationToken => CreateFactory(_options).CreateConnectionAsync(cancellationToken));
    }

    /// <summary>
    /// 按选项建连接工厂
    /// </summary>
    /// <remarks>
    /// AMQP URI 给出地址、虚拟主机与缺省凭据；选项里的用户名与密码（来自绑定的属性，RFC-0016）覆盖 URI 里的
    /// </remarks>
    /// <param name="options">RabbitMQ 选项，取连接串与凭据</param>
    /// <returns>配好地址与凭据的连接工厂，还没有建立连接</returns>
    internal static ConnectionFactory CreateFactory(RabbitMQMessagingOptions options)
    {
        // 先设 Uri（它按用户信息设用户名与密码），再以绑定给出的凭据覆盖：不改写 URI，密码里的特殊字符不必转义
        var factory = new ConnectionFactory { Uri = new Uri(options.Configuration), ConsumerDispatchConcurrency = 1 };
        if (options.UserName is { } userName)
        {
            factory.UserName = userName;
        }

        // 绑定单独给了口令才覆盖；没给时用 URI 里的
        if (options.Password is { } password)
        {
            factory.Password = password;
        }

        return factory;
    }

    /// <summary>
    /// 是否已连接
    /// </summary>
    internal bool IsConnected => _connection?.IsOpen == true;

    /// <summary>
    /// 连通性检查（健康项）
    /// </summary>
    /// <remarks>
    /// 连接、发布通道与各消费通道都打开为成功；否则以代理给出的关闭原因（还没建立连接时说明如此，消费通道关闭时说明是哪个队列）构造 <see cref="MessagingErrors.BrokerUnavailable"/>
    /// </remarks>
    /// <returns>连接、发布通道与各消费通道都打开为成功；否则为带原因的不可用错误</returns>
    internal Result CheckConnection()
    {
        string reason;
        // 发得出消息要连接与发布通道都打开，缺一个就算不可用
        if (_connection is not { IsOpen: true } || _publishChannel is not { IsOpen: true })
        {
            reason = _connection?.CloseReason?.ReplyText ?? _publishChannel?.CloseReason?.ReplyText ?? "The connection has not been established.";
        }
        else if (_consumers.FirstOrDefault(static consumer => consumer.Current is not { Channel.IsOpen: true, Lost.IsCompleted: false }) is { } idle)
        {
            // 连接还在，但有队列此刻没人消费：等后台重新订阅
            reason = $"Nothing consumes queue '{idle.Queue}' at the moment; it is being subscribed again.";
        }
        else
        {
            return Result.Success();
        }

        return Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", reason)));
    }

    /// <summary>
    /// 建立连接与发布通道
    /// </summary>
    /// <remarks>
    /// 发布通道开启发布确认并由客户端跟踪：每次发布在代理确认后才完成，拒绝或退回以 <see cref="PublishException"/> 抛出。随后声明交换机。任何一步失败都关掉这条连接，下一次调用从头再建
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    internal async Task ConnectAsync(CancellationToken cancellationToken)
    {
        // 发布通道已经建好：不重复建立
        if (_publishChannel is not null)
        {
            return;
        }

        // 同一时刻只让一个调用去连接，其余的等它
        await _connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        IConnection? connection = null;
        try
        {
            // 双检：等锁期间别的调用可能已经连好了
            if (_publishChannel is not null)
            {
                return;
            }

            connection = await _connect(cancellationToken).ConfigureAwait(false);
            var channel = await OpenPublishChannelAsync(connection, cancellationToken).ConfigureAwait(false);
            // 发布方只声明交换机、不声明队列：没有订阅者的主题不会因为发布而多出一个没人消费、越堆越多的持久队列（ADR-0079）
            await channel.ExchangeDeclareAsync(_options.Exchange, ExchangeType.Direct, durable: true, autoDelete: false, arguments: null, cancellationToken: cancellationToken).ConfigureAwait(false);
            // 三步都成了才记下：半途失败时字段仍为空，下一次调用会重新连接
            _connection = connection;
            _publishChannel = channel;
            connection = null;
        }
        catch (Exception exception) when (exception is RabbitMQClientException or IOException)
        {
            // 连不上、建不了通道或声明不了交换机，都转成代理不可用抛出
            throw Unavailable("Failed to connect to RabbitMQ", exception);
        }
        finally
        {
            // 还留在局部变量里的是半途失败的连接：关掉它，通道随连接关闭
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            _connectGate.Release();
        }
    }

    /// <summary>
    /// 在连接上开一个带发布确认的通道
    /// </summary>
    /// <param name="connection">已经建立的连接</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>新开的通道，由调用方释放</returns>
    private static Task<IChannel> OpenPublishChannelAsync(IConnection connection, CancellationToken cancellationToken)
    {
        // 不开确认时 BasicPublishAsync 写出即返回，代理没收下（磁盘告警、内部错误）或无法路由的消息也被当作已发布；
        // 开启并跟踪确认后，每条发布等到 basic.ack 才完成，basic.nack 与 mandatory 的 basic.return 都抛 PublishException
        return connection.CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), cancellationToken);
    }

    /// <summary>
    /// 取可以使用的发布通道
    /// </summary>
    /// <remarks>
    /// 调用方持有 <see cref="_publishGate"/>。还没有连接时先连接；连接还在而通道被代理单独关闭时（消息超过代理的大小上限、声明的队列与已有的参数不一致等）换一个新的——客户端的自动恢复只管整条连接断开。重建时不重新声明交换机：交换机被外部删除时各队列的绑定也没了，重新声明会让发布成功而没有人收到，这里让发布继续失败（ADR-0079）
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>发布通道；整条连接断开时是等客户端恢复的那一个，在它上面的操作会失败</returns>
    private async Task<IChannel> PublishChannelAsync(CancellationToken cancellationToken)
    {
        // 还没有连接：先连上
        if (_publishChannel is null)
        {
            await ConnectAsync(cancellationToken).ConfigureAwait(false);
        }

        var connection = _connection!;
        var current = _publishChannel!;
        // 通道开着就用它；整条连接断开时也不动它，客户端恢复连接时会连同它一起恢复
        if (current.IsOpen || !connection.IsOpen)
        {
            return current;
        }

        IChannel reopened;
        try
        {
            reopened = await OpenPublishChannelAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RabbitMQClientException or IOException)
        {
            // 重建失败：字段还是旧通道，下一次使用时再试
            throw Unavailable("Failed to reopen the publish channel", exception);
        }

        LogPublishChannelReopened(_logger, current.CloseReason?.ReplyCode ?? 0, current.CloseReason?.ReplyText ?? "?");
        // 先换上新的再丢旧的：健康项不会读到已经释放的通道
        _publishChannel = reopened;
        await DiscardAsync(current, cancellationToken).ConfigureAwait(false);
        return reopened;
    }

    /// <summary>
    /// 丢弃一个不再使用的通道
    /// </summary>
    /// <remarks>
    /// 先中止再释放：中止才会从客户端的恢复名单里去掉这个通道与它的消费者，否则连接之后断开再恢复时它们会被一起带回来
    /// </remarks>
    /// <param name="channel">要丢弃的通道，通常已经被代理关闭</param>
    /// <param name="cancellationToken">取消令牌；取消时不再等代理回应，通道照样释放</param>
    private async Task DiscardAsync(IChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            await channel.AbortAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RabbitMQClientException or IOException or OperationCanceledException)
        {
            // 中止出错只记日志，通道仍要释放
            LogStopFailed(_logger, exception);
        }

        await channel.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// 等到代理确认才返回成功；没有订阅者（退回）时丢弃并成功；代理拒绝返回 <see cref="MessagingErrors.BrokerUnavailable"/>，连接或通道异常抛出携带它的 <see cref="FrameworkException"/>
    /// </remarks>
    public async ValueTask<Result> PublishAsync(string topic, MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        TopicName.Validate(topic);
        return (await PublishManyAsync(topic, [envelope], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    /// <remarks>
    /// 连续发布到交换机后一次等待全部确认，逐项结果：确认为成功，没有订阅者（退回）丢弃并成功，代理拒绝为 <see cref="MessagingErrors.BrokerUnavailable"/>；连接或通道异常让整批抛出
    /// </remarks>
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
        var bodies = new (byte[] Body, string Id)[envelopes.Count];
        for (var index = 0; index < envelopes.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(envelopes[index]);
            bodies[index] = (CloudEventsFormat.Encode(envelopes[index]), envelopes[index].Id);
        }

        var routingKey = QueueOf(topic);
        var results = new Result[bodies.Length];
        var dropped = 0;
        await _publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var channel = await PublishChannelAsync(cancellationToken).ConfigureAwait(false);
            // 同一通道上连续发布：一次持锁，每条写出后立即写下一条，代理按到达顺序路由；
            // 全部写出后再逐条等确认（一次等待），每条的确认各自成为该项的结果
            var pending = new Task[bodies.Length];
            var started = 0;
            Exception? failure = null;
            try
            {
                for (; started < bodies.Length; started++)
                {
                    pending[started] = channel.BasicPublishAsync(_options.Exchange, routingKey, mandatory: true, Properties(attempt: 1, bodies[started].Id), bodies[started].Body, cancellationToken).AsTask();
                }
            }
            catch (Exception exception) when (exception is RabbitMQClientException or IOException or OperationCanceledException)
            {
                // 中途写不出去：停止继续写，已经写出的仍要等结果
                failure = exception;
            }

            // 已发出的每一项都要等到；连接、通道异常或取消记下第一个，等完已发出的再让整批抛出，不伪装成部分成功
            for (var index = 0; index < started; index++)
            {
                try
                {
                    await pending[index].ConfigureAwait(false);
                    results[index] = Result.Success();
                }
                catch (PublishException exception) when (exception.IsReturn)
                {
                    // 退回：路由键上没有任何队列绑定，即没有订阅者。与内存代理一致丢弃、照常成功，
                    // 不当发布失败——否则发件箱会为没人订阅的框架事件反复重试，最后记进死信
                    results[index] = Result.Success();
                    dropped++;
                }
                catch (PublishException exception)
                {
                    // 代理拒绝了这一条：只有这一项是失败，其余各看各的结果
                    results[index] = NotConfirmed(routingKey, bodies[index].Id, exception);
                }
                catch (Exception exception) when (exception is RabbitMQClientException or IOException or OperationCanceledException)
                {
                    // 连接或通道断了、或被取消：说不清这一条的结果，留到最后整批抛出
                    failure ??= exception;
                }
            }

            // 取消原样抛出，不包装成代理不可用
            if (failure is OperationCanceledException)
            {
                ExceptionDispatchInfo.Throw(failure);
            }

            // 连接或通道异常：整批抛出，由调用方决定是否重发
            if (failure is not null)
            {
                throw Unavailable($"Failed to publish to exchange '{_options.Exchange}' with routing key '{routingKey}'", failure);
            }
        }
        finally
        {
            // 不论成败都放开发布通道，后面的发布才能继续
            _publishGate.Release();
        }

        // 有消息因为没有订阅者被丢弃：合起来记一条日志
        if (dropped > 0)
        {
            LogDropped(_logger, dropped, topic);
        }

        return results;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 竞争订阅声明持久队列 <c>&lt;QueuePrefix&gt;&lt;topic&gt;</c>，广播订阅声明本实例独占、非持久、随连接删除的队列 <c>&lt;QueuePrefix&gt;&lt;topic&gt;@&lt;InstanceId&gt;</c>，都以主题的路由键绑定到交换机；每个订阅一个通道与一个消费者。连接还在而消费通道被代理单独关闭（如处理时间超过代理的确认时限）或消费者被取消（如队列被删掉）时在后台重新订阅
    /// </remarks>
    public async Task StartAsync(IReadOnlyCollection<MessageSubscription> subscriptions, MessageDispatch dispatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(dispatch);
        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        _stopping = new CancellationTokenSource();
        var stopping = _stopping.Token;

        // 每个订阅一个通道与一个消费者
        foreach (var subscription in subscriptions)
        {
            var queue = QueueOf(subscription);
            try
            {
                await AddConsumerAsync(queue, (channel, lost, token) => SubscribeAsync(channel, lost, subscription, queue, dispatch, stopping, token), stopping, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is RabbitMQClientException or IOException)
            {
                // 有一个订阅失败即启动失败，不带着缺失的订阅运行
                throw Unavailable($"Failed to subscribe to topic '{subscription.Topic}' ({subscription.Mode})", exception);
            }
        }

        // 每个实例都消费延迟投递的路由队列：档位到期回来的消息不论排期的是哪个实例，都有人接着路由
        await StartRoutingAsync(stopping, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在一个新通道上备好订阅的队列并开始消费
    /// </summary>
    /// <remarks>
    /// 启动时与通道被关闭、消费者被取消后重新订阅时都经它：声明与绑定是幂等的，重新订阅时把可能已经随通道删除的广播队列补回来
    /// </remarks>
    /// <param name="channel">这个订阅专用的新通道</param>
    /// <param name="lost">代理取消这个消费者时完成它</param>
    /// <param name="subscription">主题与订阅方式</param>
    /// <param name="queue">要消费的队列名</param>
    /// <param name="dispatch">把一次投递交给处理器的委托</param>
    /// <param name="stopping">停止令牌，交给每一次投递</param>
    /// <param name="cancellationToken">取消令牌，只管这一次订阅</param>
    /// <returns>代理给出的消费者标签</returns>
    private async Task<string> SubscribeAsync(IChannel channel, TaskCompletionSource<string> lost, MessageSubscription subscription, string queue, MessageDispatch dispatch, CancellationToken stopping, CancellationToken cancellationToken)
    {
        // 先备好队列，再设预取数，最后开始消费
        if (subscription.Mode == SubscriptionMode.Broadcast)
        {
            // 广播：每个实例一个自己的队列，交换机按路由键给每个绑定的队列各一份。独占且非持久：
            // 随本连接删除（自动恢复连接时客户端重新声明），实例下线后不留下没人消费的队列；断开期间的消息不进它，尽力而为
            await channel.QueueDeclareAsync(queue, durable: false, exclusive: true, autoDelete: true, arguments: null, cancellationToken: cancellationToken).ConfigureAwait(false);
            await channel.QueueBindAsync(queue, _options.Exchange, QueueOf(subscription.Topic), arguments: null, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // 队列只由订阅方声明并绑定：持久、非独占，订阅方离线期间的消息留在队列里
            await DeclareDurableAsync(channel, queue, cancellationToken).ConfigureAwait(false);
        }

        // 未确认的消息到了预取数就不再推送，积压不会一次全压给本实例
        await channel.BasicQosAsync(0, _options.PrefetchCount, global: false, cancellationToken).ConfigureAwait(false);

        var consumer = new WatchedConsumer(channel, lost);
        consumer.ReceivedAsync += (_, received) => OnReceivedAsync(channel, subscription, queue, received, dispatch, stopping);
        return await channel.BasicConsumeAsync(queue, autoAck: false, consumer, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 开始消费一个队列，并在后台看着它的通道
    /// </summary>
    /// <param name="queue">要消费的队列名，日志与健康项用</param>
    /// <param name="subscribe">在给定的新通道上备好队列并开始消费，返回消费者标签；重新订阅时再调用</param>
    /// <param name="stopping">停止令牌，结束后台的看守</param>
    /// <param name="cancellationToken">取消令牌，只管第一次订阅</param>
    private async Task AddConsumerAsync(string queue, Func<IChannel, TaskCompletionSource<string>, CancellationToken, Task<string>> subscribe, CancellationToken stopping, CancellationToken cancellationToken)
    {
        var consumer = new QueueConsumer(queue, subscribe);
        // 第一次订阅失败直接抛出：启动失败，不留给后台重试
        consumer.Current = await OpenConsumerAsync(consumer, cancellationToken).ConfigureAwait(false);
        _consumers = [.. _consumers, consumer];
        consumer.Keeping = KeepConsumingAsync(consumer, stopping);
    }

    /// <summary>
    /// 开一个通道并在它上面开始消费
    /// </summary>
    /// <param name="consumer">要消费的队列与订阅的做法</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>打开的通道、消费者标签与没人消费了的信号</returns>
    private async Task<OpenConsumer> OpenConsumerAsync(QueueConsumer consumer, CancellationToken cancellationToken)
    {
        var connection = _connection!;
        var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            var lost = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            // 事件在客户端的读循环上触发，只发信号，不在这里等代理
            channel.ChannelShutdownAsync += (_, reason) =>
            {
                // 连接还开着：代理只关了这个通道，客户端不会恢复它；连接断开时客户端连同消费者一起恢复，这里不插手
                if (connection.IsOpen && reason.Initiator != ShutdownInitiator.Application)
                {
                    lost.TrySetResult($"the channel was closed: {reason.ReplyCode} {reason.ReplyText}");
                }

                return Task.CompletedTask;
            };
            var tag = await consumer.Subscribe(channel, lost, cancellationToken).ConfigureAwait(false);
            return new OpenConsumer(channel, tag, lost.Task);
        }
        catch
        {
            // 没订阅成的通道不留着：连接恢复时客户端会把它也带回来
            await DiscardAsync(channel, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// 看着一个队列的消费者，通道被代理单独关闭或消费者被取消时重新订阅，直到停止
    /// </summary>
    /// <param name="consumer">已经开始消费的队列</param>
    /// <param name="stopping">停止令牌</param>
    /// <returns>停止之后完成，不抛异常</returns>
    private async Task KeepConsumingAsync(QueueConsumer consumer, CancellationToken stopping)
    {
        try
        {
            while (true)
            {
                // 平时停在这里，通道被代理单独关闭或消费者被取消才往下走
                var lost = consumer.Current!;
                var reason = await lost.Lost.WaitAsync(stopping).ConfigureAwait(false);
                LogConsumerLost(_logger, consumer.Queue, reason);
                // 没确认的消息已由代理放回队列；先丢掉旧通道再等，等待期间连接断开再恢复也不会多出一个消费者
                consumer.Current = null;
                await DiscardAsync(lost.Channel, stopping).ConfigureAwait(false);
                consumer.Current = await ResubscribeAsync(consumer, stopping).ConfigureAwait(false);
                LogConsumerReopened(_logger, consumer.Queue);
            }
        }
        catch (Exception) when (stopping.IsCancellationRequested)
        {
            // 停止：不再重新订阅，还开着的通道由 StopAsync 关闭
        }
    }

    /// <summary>
    /// 隔一段时间试一次，直到重新订阅成功
    /// </summary>
    /// <param name="consumer">通道已经丢弃的队列</param>
    /// <param name="stopping">停止令牌；停止时抛出取消</param>
    /// <returns>新打开的通道与消费者</returns>
    private async Task<OpenConsumer> ResubscribeAsync(QueueConsumer consumer, CancellationToken stopping)
    {
        while (true)
        {
            // 先等再试：处理总是超时这类原因会让新通道也被关闭，不等就会连着重建
            await Task.Delay(_resubscribeDelay, _timeProvider, stopping).ConfigureAwait(false);
            try
            {
                return await OpenConsumerAsync(consumer, stopping).ConfigureAwait(false);
            }
            catch (Exception exception) when (!stopping.IsCancellationRequested)
            {
                // 接住一切失败（含连接此刻正断着）再试：漏出去这个队列就再也没人消费
                LogResubscribeFailed(_logger, consumer.Queue, exception);
            }
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 先发停止信号：正在处理的投递被打断，既不确认也不重新发布
        if (_stopping is not null)
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
        }

        var consumers = _consumers;
        // 等各队列的看守收到信号退出：之后不会再有新打开的通道
        await Task.WhenAll(consumers.Select(static consumer => consumer.Keeping)).ConfigureAwait(false);

        // 逐个停止消费并关闭通道，没有确认的消息由 RabbitMQ 重新投递
        foreach (var consumer in consumers)
        {
            // 正等着重新订阅：旧通道已经丢弃，没有要关的
            if (consumer.Current is not { } current)
            {
                continue;
            }

            var channel = current.Channel;
            try
            {
                await channel.BasicCancelAsync(current.Tag, noWait: false, cancellationToken).ConfigureAwait(false);
                await channel.CloseAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is RabbitMQClientException or IOException)
            {
                // 关闭出错只记日志，接着停其余的
                LogStopFailed(_logger, exception);
            }

            await channel.DisposeAsync().ConfigureAwait(false);
        }

        _consumers = [];
        _stopping?.Dispose();
        _stopping = null;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        // 通道先于连接释放
        if (_publishChannel is not null)
        {
            await _publishChannel.DisposeAsync().ConfigureAwait(false);
            _publishChannel = null;
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
            _connection = null;
        }

        _publishGate.Dispose();
        _connectGate.Dispose();
    }

    /// <summary>
    /// 处理一条到达的消息
    /// </summary>
    /// <remarks>
    /// 解码、等待宿主就绪、派发，失败重新发布到所消费队列的队尾，到了上限竞争订阅进死信队列、广播订阅丢弃；无法解码的消息不派发，竞争订阅原样进死信队列、广播订阅丢弃；重新发布得到确认后才确认原消息。被停止打断的投递不确认、不重新发布，连接关闭后由 RabbitMQ 重新投递
    /// </remarks>
    /// <param name="channel">投递来自的通道，确认与退回都在它上面</param>
    /// <param name="subscription">消息来自的订阅：主题与订阅方式</param>
    /// <param name="queue">消费的队列名，重试发回这个队列</param>
    /// <param name="received">收到的投递</param>
    /// <param name="dispatch">把一次投递交给处理器的委托</param>
    /// <param name="stopping">停止令牌</param>
    private async Task OnReceivedAsync(IChannel channel, MessageSubscription subscription, string queue, BasicDeliverEventArgs received, MessageDispatch dispatch, CancellationToken stopping)
    {
        var topic = subscription.Topic;
        // 尝试次数随消息头携带，重新发布时加一；缺失或非法按首次处理
        var attempt = received.BasicProperties.Headers?.TryGetValue(AttemptHeader, out var raw) == true && raw is int parsed && parsed >= 1 ? parsed : 1;
        var decoded = CloudEventsFormat.Decode(received.Body);
        // 无法解码的消息不派发、不重试，不让坏消息阻塞队列；怎么了结由 MessageDeliveryAttempt 判定，这里只翻译成通道上的动作（ADR-0275）
        if (!decoded.TryGetValue(out var envelope))
        {
            var undecodable = MessageDeliveryAttempt.Undecodable(subscription, decoded.Error, _logger);
            if (undecodable.Disposition != DeliveryDisposition.DeadLetter)
            {
                // 广播订阅没有死信：确认掉
                await SettleAsync(channel, received.DeliveryTag, topic, "?", republish: null, stopping).ConfigureAwait(false);
                return;
            }

            // 竞争订阅：收到的字节原样转入死信队列，确认后再确认原消息
            var body = received.Body.ToArray();
            await SettleAsync(channel, received.DeliveryTag, topic, "?", () => DeadLetterAsync(queue, body, attempt, null, stopping), stopping).ConfigureAwait(false);
            return;
        }

        // 等服务状态、派发与归类在 MessageDeliveryAttempt，这里只把结论翻译成通道上的动作（ADR-0261）
        var delivery = new MessageDelivery { Topic = topic, Envelope = envelope, Attempt = attempt, Mode = subscription.Mode };
        var outcome = await MessageDeliveryAttempt.RunAsync(dispatch, delivery, _messaging, _app, _logger, stopping).ConfigureAwait(false);
        switch (outcome.Disposition)
        {
            case DeliveryDisposition.Abandon:
                // 停止打断了这次投递：不确认，连接关闭后由 RabbitMQ 重新投递
                return;
            case DeliveryDisposition.Retry:
                // 失败时先重新发布（所消费队列的队尾或死信）并等确认，再确认原消息：顺序保证不丢消息，代价是极端情况下可能重复投递；
                // 重试只回到所消费的队列，同一路由键上的其他订阅（别的实例的广播队列）不再收一遍
                await SettleAsync(channel, received.DeliveryTag, topic, envelope.Id, () => PublishToQueueAsync(queue, CloudEventsFormat.Encode(envelope), attempt + 1, envelope.Id, stopping), stopping).ConfigureAwait(false);
                return;
            case DeliveryDisposition.DeadLetter:
                await SettleAsync(channel, received.DeliveryTag, topic, envelope.Id, () => DeadLetterAsync(queue, CloudEventsFormat.Encode(envelope), attempt, envelope.Id, stopping), stopping).ConfigureAwait(false);
                return;
            default:
                // 处理成功，或广播投递到上限已丢弃（没有死信）：确认掉
                await SettleAsync(channel, received.DeliveryTag, topic, envelope.Id, republish: null, stopping).ConfigureAwait(false);
                return;
        }
    }

    /// <summary>
    /// 批量排期到同一主题
    /// </summary>
    /// <remarks>
    /// 由 <see cref="RabbitMQMessageScheduler"/> 调用。按应用的时钟算剩余延迟：已到期的照发布、一次批量发到交换机；其余经默认交换机定向发布到所选档位的 TTL 队列（消息头带主题与最早投递时刻），在发布通道上一次等待全部确认。逐项结果与发布相同：确认为成功，代理拒绝或档位队列被删除（退回）为 <see cref="MessagingErrors.BrokerUnavailable"/>；连接或通道异常让整批抛出（ADR-0366）
    /// </remarks>
    /// <param name="topic">主题，须合主题文法</param>
    /// <param name="messages">要排期的消息，每条各带最早投递时刻</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="messages"/> 同序、等长的逐项结果</returns>
    internal async ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken)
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
        var delayed = new List<(int Index, string Queue, long NotBefore, byte[] Body, string Id)>();
        // 分成两拨：已经到期的走普通发布，没到期的进档位队列；都记下在入参里的位置
        for (var index = 0; index < messages.Count; index++)
        {
            // 选得出档位即还没到期
            if (MessageDelayTiers.Select(_options.DelayTiers, messages[index].NotBefore - now) is { } tier)
            {
                delayed.Add((index, TierQueueOf(tier), UnixMillisecondsCeiling(messages[index].NotBefore), CloudEventsFormat.Encode(messages[index].Envelope), messages[index].Envelope.Id));
            }
            else
            {
                due.Add(index);
            }
        }

        // 到期的一次批量发布，结果放回各自的位置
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
            // 档位队列与路由队列由排期的一方声明：档位到期的消息要经死信交换机回到路由队列，路由队列不在时会被丢掉
            await EnsureDelayQueuesAsync(cancellationToken).ConfigureAwait(false);
            await _publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var channel = await PublishChannelAsync(cancellationToken).ConfigureAwait(false);
                var pending = new Task[delayed.Count];
                var started = 0;
                Exception? failure = null;
                try
                {
                    // 同一通道上连续写出，先不等确认
                    for (; started < delayed.Count; started++)
                    {
                        var item = delayed[started];
                        pending[started] = channel.BasicPublishAsync(string.Empty, item.Queue, mandatory: true, DelayedProperties(topic, item.NotBefore, item.Id), item.Body, cancellationToken).AsTask();
                    }
                }
                catch (Exception exception) when (exception is RabbitMQClientException or IOException or OperationCanceledException)
                {
                    // 中途写不出去：停止继续写，已经写出的仍要等结果
                    failure = exception;
                }

                // 已发出的每一项都要等到；连接、通道异常或取消等完已发出的再让整批抛出，不伪装成部分成功
                for (var position = 0; position < started; position++)
                {
                    try
                    {
                        await pending[position].ConfigureAwait(false);
                        results[delayed[position].Index] = Result.Success();
                    }
                    catch (PublishException exception)
                    {
                        // 被拒绝，或档位队列已经不在：只有这一项是失败
                        results[delayed[position].Index] = NotConfirmed(delayed[position].Queue, delayed[position].Id, exception);
                    }
                    catch (Exception exception) when (exception is RabbitMQClientException or IOException or OperationCanceledException)
                    {
                        // 连接或通道断了、或被取消：留到最后整批抛出
                        failure ??= exception;
                    }
                }

                // 取消原样抛出，不包装成代理不可用
                if (failure is OperationCanceledException)
                {
                    ExceptionDispatchInfo.Throw(failure);
                }

                // 连接或通道异常：整批抛出，由调用方决定是否重排
                if (failure is not null)
                {
                    throw Unavailable($"Failed to schedule messages for topic '{topic}'", failure);
                }
            }
            finally
            {
                // 不论成败都放开发布通道
                _publishGate.Release();
            }
        }

        return results;
    }

    /// <summary>
    /// 声明延迟投递的路由队列与各档位的 TTL 队列
    /// </summary>
    /// <remarks>
    /// 在发布通道上声明，按名缓存；档位队列持久，<c>x-message-ttl</c> 是档位，到期经默认交换机回到路由队列。队列名带档位的毫秒数，同名的队列参数总是相同，重复声明不会冲突。档位队列被外部删除时发布被退回，<see cref="NotConfirmed"/> 清掉缓存，下一次重新声明
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task EnsureDelayQueuesAsync(CancellationToken cancellationToken)
    {
        var missing = new List<(string Queue, TimeSpan? Tier)> { (RouteQueue, null) };
        missing.AddRange(_options.DelayTiers.Select(tier => (TierQueueOf(tier), (TimeSpan?)tier)));
        lock (_declared)
        {
            missing.RemoveAll(queue => _declared.Contains(queue.Queue));
        }

        // 需要的队列都声明过了：省去一次往返
        if (missing.Count == 0)
        {
            return;
        }

        await _publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var channel = await PublishChannelAsync(cancellationToken).ConfigureAwait(false);
            // 路由队列排在前面：档位队列的死信要有地方去
            foreach (var (queue, tier) in missing)
            {
                await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: tier is { } ttl ? TierArguments(ttl) : null, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is RabbitMQClientException or IOException)
        {
            // 声明失败转成代理不可用抛出；没有记进缓存，下一次会重新声明
            throw Unavailable("Failed to declare the delay queues", exception);
        }
        finally
        {
            // 不论成败都放开发布通道
            _publishGate.Release();
        }

        // 全部声明成功才记进缓存
        lock (_declared)
        {
            foreach (var (queue, _) in missing)
            {
                _declared.Add(queue);
            }
        }
    }

    /// <summary>
    /// 档位队列的参数：TTL 与死信到路由队列
    /// </summary>
    /// <param name="tier">档位，也是消息在队列里的存活时间</param>
    /// <returns>声明档位队列用的参数</returns>
    private Dictionary<string, object?> TierArguments(TimeSpan tier) => new(StringComparer.Ordinal)
    {
        ["x-message-ttl"] = (int)tier.TotalMilliseconds,
        ["x-dead-letter-exchange"] = string.Empty,
        ["x-dead-letter-routing-key"] = RouteQueue,
    };

    /// <summary>
    /// 开始消费延迟投递的路由队列
    /// </summary>
    /// <remarks>
    /// 每个实例一个消费者（竞争）：档位到期回来的消息按剩余延迟发到主题或下一个档位
    /// </remarks>
    /// <param name="stopping">停止令牌</param>
    /// <param name="cancellationToken">取消令牌，只管这一次启动</param>
    private async Task StartRoutingAsync(CancellationToken stopping, CancellationToken cancellationToken)
    {
        try
        {
            await AddConsumerAsync(RouteQueue, (channel, lost, token) => SubscribeRouteAsync(channel, lost, stopping, token), stopping, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RabbitMQClientException or IOException)
        {
            // 消费不了路由队列即启动失败，不带着没人路由的排期运行
            throw Unavailable($"Failed to consume the delay route queue '{RouteQueue}'", exception);
        }
    }

    /// <summary>
    /// 在一个新通道上备好延迟投递的路由队列并开始消费
    /// </summary>
    /// <param name="channel">路由队列专用的新通道</param>
    /// <param name="lost">代理取消这个消费者时完成它</param>
    /// <param name="stopping">停止令牌，交给每一次投递</param>
    /// <param name="cancellationToken">取消令牌，只管这一次订阅</param>
    /// <returns>代理给出的消费者标签</returns>
    private async Task<string> SubscribeRouteAsync(IChannel channel, TaskCompletionSource<string> lost, CancellationToken stopping, CancellationToken cancellationToken)
    {
        await channel.QueueDeclareAsync(RouteQueue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: cancellationToken).ConfigureAwait(false);
        await channel.BasicQosAsync(0, _options.PrefetchCount, global: false, cancellationToken).ConfigureAwait(false);
        var consumer = new WatchedConsumer(channel, lost);
        consumer.ReceivedAsync += (_, received) => OnDelayedAsync(channel, received, stopping);
        return await channel.BasicConsumeAsync(RouteQueue, autoAck: false, consumer, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 路由一条档位到期回来的消息
    /// </summary>
    /// <remarks>
    /// 按应用的时钟算剩余延迟：到了即发到主题的交换机（尝试号 1；没有订阅者退回即丢弃），没到即定向发到下一个档位；发布得到确认之后才确认它，否则退回路由队列。缺少主题或最早投递时刻的消息记 Error 后确认掉
    /// </remarks>
    /// <param name="channel">投递来自的通道，确认与退回都在它上面</param>
    /// <param name="received">从路由队列收到的投递</param>
    /// <param name="stopping">停止令牌</param>
    private async Task OnDelayedAsync(IChannel channel, BasicDeliverEventArgs received, CancellationToken stopping)
    {
        var headers = received.BasicProperties.Headers;
        // 线上的字符串头读回来是字节；经别的客户端或打桩写进来的也可能还是字符串
        var topic = headers?.TryGetValue(TopicHeader, out var rawTopic) == true ? rawTopic switch { byte[] bytes => Encoding.UTF8.GetString(bytes), string text => text, _ => null } : null;
        long? notBefore = headers?.TryGetValue(NotBeforeHeader, out var rawNotBefore) == true ? rawNotBefore switch { long value => value, int value => value, _ => null } : null;
        var messageId = received.BasicProperties.MessageId ?? "?";
        // 缺少主题或时刻、或时刻超出可表示的范围：不知道该发到哪里，确认掉不再投递
        if (topic is null || !TopicName.IsValid(topic) || notBefore is not { } due || due < DateTimeOffset.MinValue.ToUnixTimeMilliseconds() || due > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            LogUnroutable(_logger, messageId, RouteQueue);
            await channel.BasicAckAsync(received.DeliveryTag, multiple: false, stopping).ConfigureAwait(false);
            return;
        }

        var body = received.Body.ToArray();
        await SettleAsync(channel, received.DeliveryTag, topic, messageId, () => RouteAsync(topic, due, body, messageId, stopping), stopping).ConfigureAwait(false);
    }

    /// <summary>
    /// 把一条延迟消息发到主题或下一个档位
    /// </summary>
    /// <param name="topic">到期之后要进的主题</param>
    /// <param name="notBefore">最早投递时刻的 Unix 毫秒数</param>
    /// <param name="body">编码后的信封，原样转发</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>代理确认为成功；被拒绝或退回为失败</returns>
    private async ValueTask<Result> RouteAsync(string topic, long notBefore, byte[] body, string messageId, CancellationToken cancellationToken)
    {
        // 还没到最早投递时刻：发到下一个档位接着等
        if (MessageDelayTiers.Select(_options.DelayTiers, DateTimeOffset.FromUnixTimeMilliseconds(notBefore) - _timeProvider.GetUtcNow()) is { } tier)
        {
            await EnsureDelayQueuesAsync(cancellationToken).ConfigureAwait(false);
            return await PublishDirectAsync(string.Empty, TierQueueOf(tier), DelayedProperties(topic, notBefore, messageId), body, messageId, droppedTopic: null, cancellationToken).ConfigureAwait(false);
        }

        // 到期：与发布一样发到主题的交换机，没有订阅者（退回）丢弃
        return await PublishDirectAsync(_options.Exchange, QueueOf(topic), Properties(attempt: 1, messageId), body, messageId, droppedTopic: topic, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在发布通道上发出一条并等代理确认
    /// </summary>
    /// <remarks>
    /// <paramref name="droppedTopic"/> 不为空时退回（路由键上没有队列，即这个主题没有订阅者）按丢弃成功处理，否则与拒绝一样是失败；连接或通道异常抛出
    /// </remarks>
    /// <param name="exchange">交换机名；空串是默认交换机，按队列名定向发布</param>
    /// <param name="routingKey">路由键；用默认交换机时就是队列名</param>
    /// <param name="properties">消息属性</param>
    /// <param name="body">编码后的信封</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="droppedTopic">没有订阅者可以丢弃时给出主题，日志用；为 <see langword="null"/> 时退回算失败</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>代理确认（或按丢弃处理）为成功；被拒绝或退回为失败</returns>
    private async ValueTask<Result> PublishDirectAsync(string exchange, string routingKey, BasicProperties properties, byte[] body, string messageId, string? droppedTopic, CancellationToken cancellationToken)
    {
        await _publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var channel = await PublishChannelAsync(cancellationToken).ConfigureAwait(false);
            await channel.BasicPublishAsync(exchange, routingKey, mandatory: true, properties, body, cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (PublishException exception) when (exception.IsReturn && droppedTopic is not null)
        {
            // 被退回且允许丢弃：主题没有订阅者，记日志后按成功返回
            LogDropped(_logger, 1, droppedTopic);
            return Result.Success();
        }
        catch (PublishException exception)
        {
            // 被拒绝，或目标队列已经不在：返回失败，由调用方退回原消息
            return NotConfirmed(routingKey, messageId, exception);
        }
        catch (Exception exception) when (exception is RabbitMQClientException or IOException)
        {
            // 连接或通道异常：转成代理不可用抛出
            throw Unavailable($"Failed to publish to '{routingKey}'", exception);
        }
        finally
        {
            // 不论成败都放开发布通道
            _publishGate.Release();
        }
    }

    /// <summary>
    /// 延迟消息的属性：持久化投递、CloudEvents 内容类型、消息 ID、主题与最早投递时刻头
    /// </summary>
    /// <param name="topic">到期之后要进的主题</param>
    /// <param name="notBefore">最早投递时刻的 Unix 毫秒数</param>
    /// <param name="messageId">消息 ID</param>
    /// <returns>延迟消息的属性</returns>
    private static BasicProperties DelayedProperties(string topic, long notBefore, string? messageId) => new()
    {
        ContentType = CloudEventsFormat.ContentType,
        DeliveryMode = DeliveryModes.Persistent,
        MessageId = messageId,
        Headers = new Dictionary<string, object?>(StringComparer.Ordinal) { [TopicHeader] = topic, [NotBeforeHeader] = notBefore },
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
    /// 延迟投递的路由队列
    /// </summary>
    /// <remarks>
    /// <c>:</c> 不在主题文法与实例标识文法里，不会与主题、死信与广播的队列重名
    /// </remarks>
    internal string RouteQueue => _options.QueuePrefix + "delay:route";

    /// <summary>
    /// 一个档位的 TTL 队列
    /// </summary>
    /// <param name="tier">档位</param>
    /// <returns>带前缀的队列名，含档位的毫秒数</returns>
    internal string TierQueueOf(TimeSpan tier) => _options.QueuePrefix + "delay:" + ((long)tier.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// 了结一条投递：需要重新发布时先发布并等确认，确认了才确认原消息
    /// </summary>
    /// <remarks>
    /// 重新发布未被确认或失败时把原消息退回队列（nack 并重新入队），由 RabbitMQ 再投递，不丢消息；停止时既不确认也不退回，连接关闭后由 RabbitMQ 重新投递
    /// </remarks>
    /// <param name="channel">投递来自的通道，确认与退回都在它上面</param>
    /// <param name="deliveryTag">原消息的投递标签</param>
    /// <param name="topic">主题，只用于日志</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="republish">重新发布的动作；为 <see langword="null"/> 时直接确认原消息</param>
    /// <param name="stopping">停止令牌</param>
    private async Task SettleAsync(IChannel channel, ulong deliveryTag, string topic, string messageId, Func<ValueTask<Result>>? republish, CancellationToken stopping)
    {
        // 要重新发布（重试、死信或转到下一站）：得到代理确认之前不动原消息
        if (republish is not null)
        {
            Result republished;
            try
            {
                republished = await republish().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // 停止打断了重新发布：原消息既不确认也不退回，留给 RabbitMQ 重新投递
                return;
            }
            catch (FrameworkException exception) when (exception.Code == MessagingErrors.BrokerUnavailable)
            {
                // 连接或通道异常：与代理没有确认一样处理
                republished = Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", exception.Message)));
            }

            // 新的一份没有落定：退回原消息再投递一次，可能重复但不丢
            if (republished.IsFailure)
            {
                LogRepublishFailed(_logger, messageId, topic, republished.Error?.Code ?? "?");
                try
                {
                    await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true, stopping).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is RabbitMQClientException or IOException or OperationCanceledException or ObjectDisposedException)
                {
                    // 通道已断、已换成新的或正在停止：未确认的消息在通道关闭后由 RabbitMQ 重新投递
                    LogNackFailed(_logger, messageId, topic, exception);
                }

                return;
            }
        }

        // 不需要重新发布，或新的一份已经落定：确认掉原消息
        await channel.BasicAckAsync(deliveryTag, multiple: false, stopping).ConfigureAwait(false);
    }

    /// <summary>
    /// 把一条投递转入死信队列
    /// </summary>
    /// <remarks>
    /// 死信队列由死信的一方（订阅方）声明为持久队列并绑定到交换机，再经默认交换机定向发布
    /// </remarks>
    /// <param name="queue">消费的队列名，加上后缀就是死信队列名</param>
    /// <param name="body">消息体，原样转入</param>
    /// <param name="attempt">进死信时的尝试次数，写进消息头</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>代理确认为成功；被拒绝或退回为失败</returns>
    private async ValueTask<Result> DeadLetterAsync(string queue, byte[] body, int attempt, string? messageId, CancellationToken cancellationToken)
    {
        var deadLetter = queue + _messaging.DeadLetterSuffix;
        await EnsureDeadLetterQueueAsync(deadLetter, cancellationToken).ConfigureAwait(false);
        return await PublishToQueueAsync(deadLetter, body, attempt, messageId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 经默认交换机把原始字节定向发布到一个队列并等代理确认
    /// </summary>
    /// <remarks>
    /// 用于重试与死信：目标是已知存在的队列，不经主题的交换机——经交换机会把重试也送给同一路由键上的其他队列。持久化投递、CloudEvents 内容类型、尝试次数写入消息头、mandatory；代理拒绝或退回（队列已不存在）返回失败，连接或通道异常抛出
    /// </remarks>
    /// <param name="queue">目标队列</param>
    /// <param name="body">消息体，原样发布</param>
    /// <param name="attempt">写进消息头的尝试次数</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>代理确认为成功；被拒绝或退回为失败</returns>
    private async ValueTask<Result> PublishToQueueAsync(string queue, byte[] body, int attempt, string? messageId, CancellationToken cancellationToken)
    {
        // 发布通道不是线程安全的，用信号量串行化；消费者的重新发布与应用发布共用这条通道
        await _publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var channel = await PublishChannelAsync(cancellationToken).ConfigureAwait(false);
            await channel.BasicPublishAsync(string.Empty, queue, mandatory: true, Properties(attempt, messageId), body, cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (PublishException exception)
        {
            // 被拒绝，或目标队列已经不在：返回失败
            return NotConfirmed(queue, messageId ?? "?", exception);
        }
        catch (Exception exception) when (exception is RabbitMQClientException or IOException)
        {
            // 连接或通道异常：转成代理不可用抛出
            throw Unavailable($"Failed to publish to queue '{queue}'", exception);
        }
        finally
        {
            // 不论成败都放开发布通道
            _publishGate.Release();
        }
    }

    /// <summary>
    /// 代理没有确认一条发布：拒绝（nack），或定向发布被退回
    /// </summary>
    /// <remarks>
    /// 定向发布（重试、死信）被退回说明目标队列已不存在（被外部删除），清掉死信队列的声明缓存让下一次重新声明。发到交换机的退回不经这里，见 <see cref="PublishManyAsync"/>
    /// </remarks>
    /// <param name="queue">目标队列；经交换机发布时是路由键</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="exception">客户端给出的异常，区分拒绝与退回</param>
    /// <returns>不可用错误，原因区分拒绝与退回</returns>
    private Error NotConfirmed(string queue, string messageId, PublishException exception)
    {
        // 队列不在了：从声明缓存里去掉，下一次重新声明
        if (exception.IsReturn)
        {
            lock (_declared)
            {
                _declared.Remove(queue);
            }
        }

        var reason = exception.IsReturn
            ? $"message '{messageId}' could not be routed to queue '{queue}'"
            : $"the broker did not confirm message '{messageId}' routed to '{queue}'";
        LogNotConfirmed(_logger, messageId, queue, exception.IsReturn);
        return Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", reason)));
    }

    /// <summary>
    /// 消息属性：持久化投递、CloudEvents 内容类型、消息 ID 与尝试次数头
    /// </summary>
    /// <param name="attempt">写进消息头的尝试次数</param>
    /// <param name="messageId">消息 ID</param>
    /// <returns>消息属性</returns>
    private static BasicProperties Properties(int attempt, string? messageId) => new()
    {
        ContentType = CloudEventsFormat.ContentType,
        DeliveryMode = DeliveryModes.Persistent,
        MessageId = messageId,
        Headers = new Dictionary<string, object?>(StringComparer.Ordinal) { [AttemptHeader] = attempt },
    };

    /// <summary>
    /// 声明死信队列并绑定到交换机
    /// </summary>
    /// <remarks>
    /// 在发布通道上声明，同一队列只声明一次。调用方不持有发布锁
    /// </remarks>
    /// <param name="queue">死信队列名</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task EnsureDeadLetterQueueAsync(string queue, CancellationToken cancellationToken)
    {
        // 队列声明是幂等的，但每次死信都声明会多两次往返；按名缓存已声明的死信队列
        lock (_declared)
        {
            if (_declared.Contains(queue))
            {
                return;
            }
        }

        // 声明与绑定同样走发布通道，与发布共用一把锁
        await _publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var channel = await PublishChannelAsync(cancellationToken).ConfigureAwait(false);
            await DeclareDurableAsync(channel, queue, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RabbitMQClientException or IOException)
        {
            // 声明失败转成代理不可用抛出；没有记进缓存，下一次会重新声明
            throw Unavailable($"Failed to declare dead-letter queue '{queue}'", exception);
        }
        finally
        {
            // 不论成败都放开发布通道
            _publishGate.Release();
        }

        // 声明成功才记进缓存
        lock (_declared)
        {
            _declared.Add(queue);
        }
    }

    /// <summary>
    /// 声明持久、非独占、不自动删除的队列，并以同名路由键绑定到交换机
    /// </summary>
    /// <remarks>
    /// 声明与绑定都是幂等的：订阅方每次启动都执行，已有的同名队列照常可用
    /// </remarks>
    /// <param name="channel">用来声明的通道</param>
    /// <param name="queue">队列名，同时是绑定的路由键</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task DeclareDurableAsync(IChannel channel, string queue, CancellationToken cancellationToken)
    {
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: cancellationToken).ConfigureAwait(false);
        await channel.QueueBindAsync(queue, _options.Exchange, queue, arguments: null, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 主题对应的队列名与路由键：前缀加主题
    /// </summary>
    /// <remarks>
    /// 也是主题的竞争订阅的队列名
    /// </remarks>
    /// <param name="topic">主题</param>
    /// <returns>带前缀的队列名</returns>
    private string QueueOf(string topic) => _options.QueuePrefix + topic;

    /// <summary>
    /// 订阅消费的队列名
    /// </summary>
    /// <remarks>
    /// 竞争订阅是前缀加主题；广播订阅再加 <c>@</c> 与实例标识，<c>@</c> 不在主题文法里，不会与竞争队列或死信队列重名
    /// </remarks>
    /// <param name="subscription">主题与订阅方式</param>
    /// <returns>带前缀的队列名</returns>
    private string QueueOf(MessageSubscription subscription)
        => subscription.Mode == SubscriptionMode.Broadcast ? QueueOf(subscription.Topic) + "@" + _instance.Id : QueueOf(subscription.Topic);

    /// <summary>
    /// 把客户端或网络异常包装成携带 <see cref="MessagingErrors.BrokerUnavailable"/> 的框架异常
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
    /// 记录发布到没有订阅者的主题的消息被丢弃
    /// </summary>
    /// <remarks>
    /// Debug 级别：调度、工作流等框架事件照常发布到应用不一定订阅的主题，这是常态；主题名写错或订阅方还没启动过时打开本类别的 Debug 日志排查
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="count">丢弃的条数</param>
    /// <param name="topic">主题</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Dropped {Count} message(s) published to topic '{Topic}' because no queue is bound to its routing key (nothing subscribes to it).")]
    private static partial void LogDropped(ILogger logger, int count, string topic);

    /// <summary>
    /// 记录代理没有确认一条发布
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="queue">目标队列；经交换机发布时是路由键</param>
    /// <param name="returned">因无法路由被退回为真，被拒绝为假</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ did not confirm message {MessageId} routed to {Queue} (returned as unroutable: {Returned})")]
    private static partial void LogNotConfirmed(ILogger logger, string messageId, string queue, bool returned);

    /// <summary>
    /// 记录重试或死信的重新发布失败，原消息退回队列
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="topic">主题</param>
    /// <param name="errorCode">错误码</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Republishing message {MessageId} on topic {Topic} failed ({ErrorCode}); the original delivery was returned to the queue")]
    private static partial void LogRepublishFailed(ILogger logger, string messageId, string topic, string errorCode);

    /// <summary>
    /// 记录退回原消息失败
    /// </summary>
    /// <remarks>
    /// 通道关闭后 RabbitMQ 会重新投递
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="topic">主题</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Returning message {MessageId} on topic {Topic} to the queue failed; RabbitMQ redelivers it once the channel closes")]
    private static partial void LogNackFailed(ILogger logger, string messageId, string topic, Exception exception);

    /// <summary>
    /// 记录发布通道被代理单独关闭之后重建
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="replyCode">代理关闭旧通道时给出的状态码</param>
    /// <param name="replyText">代理关闭旧通道时给出的原因</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ closed the publish channel ({ReplyCode} {ReplyText}) while the connection stayed open; it was opened again.")]
    private static partial void LogPublishChannelReopened(ILogger logger, ushort replyCode, string replyText);

    /// <summary>
    /// 记录一个队列没人消费了，稍后重新订阅
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="queue">它消费的队列</param>
    /// <param name="reason">通道被关闭的原因，或消费者被取消</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ stopped the consumer of queue '{Queue}' while the connection stayed open ({Reason}); subscribing again shortly.")]
    private static partial void LogConsumerLost(ILogger logger, string queue, string reason);

    /// <summary>
    /// 记录一个队列重新有人消费
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="queue">队列名</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Subscribed to queue '{Queue}' again.")]
    private static partial void LogConsumerReopened(ILogger logger, string queue);

    /// <summary>
    /// 记录一次重新订阅失败，稍后再试
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="queue">队列名</param>
    /// <param name="exception">失败原因</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Subscribing to queue '{Queue}' again failed; it is retried shortly.")]
    private static partial void LogResubscribeFailed(ILogger logger, string queue, Exception exception);

    /// <summary>
    /// 记录停止消费者或丢弃通道时的异常
    /// </summary>
    /// <remarks>
    /// 流程继续
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "An error occurred while closing a RabbitMQ channel.")]
    private static partial void LogStopFailed(ILogger logger, Exception exception);

    /// <summary>
    /// 记录路由队列上一条缺少主题或最早投递时刻的消息被确认掉
    /// </summary>
    /// <remarks>
    /// 不是本框架排期写进档位的消息（被外部发到了路由队列），无从路由
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="messageId">消息 ID</param>
    /// <param name="queue">路由队列名</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Message {MessageId} on the delay route queue {Queue} has no valid topic or not-before header and was discarded.")]
    private static partial void LogUnroutable(ILogger logger, string messageId, string queue);

    /// <summary>
    /// 一个打开的消费通道
    /// </summary>
    /// <param name="Channel">通道</param>
    /// <param name="Tag">代理给出的消费者标签，停止消费时用</param>
    /// <param name="Lost">连接还在而通道被代理单独关闭或消费者被取消时完成，结果是原因；其余情况一直不完成</param>
    private sealed record OpenConsumer(IChannel Channel, string Tag, Task<string> Lost);

    /// <summary>
    /// 被代理取消时发出信号的消费者
    /// </summary>
    /// <remarks>
    /// 队列被删掉或所在节点下线时代理只取消消费者，通道与连接都还开着。客户端只有这个回调能把它与自己发起的取消分开
    /// </remarks>
    /// <param name="channel">消费用的通道</param>
    /// <param name="lost">被取消时完成它</param>
    private sealed class WatchedConsumer(IChannel channel, TaskCompletionSource<string> lost) : AsyncEventingBasicConsumer(channel)
    {
        /// <inheritdoc />
        public override async Task HandleBasicCancelAsync(string consumerTag, CancellationToken cancellationToken = default)
        {
            await base.HandleBasicCancelAsync(consumerTag, cancellationToken).ConfigureAwait(false);
            lost.TrySetResult("the broker cancelled the consumer, the queue was deleted or is unavailable");
        }
    }

    /// <summary>
    /// 一个正在消费的队列
    /// </summary>
    /// <param name="queue">队列名</param>
    /// <param name="subscribe">在给定的新通道上备好队列并开始消费，返回消费者标签</param>
    private sealed class QueueConsumer(string queue, Func<IChannel, TaskCompletionSource<string>, CancellationToken, Task<string>> subscribe)
    {
        /// <summary>
        /// <see cref="Current"/> 的存储
        /// </summary>
        /// <remarks>
        /// 看守任务写，健康项在别的线程上读
        /// </remarks>
        private volatile OpenConsumer? _current;

        /// <summary>
        /// 队列名
        /// </summary>
        public string Queue { get; } = queue;

        /// <summary>
        /// 在给定的新通道上备好队列并开始消费
        /// </summary>
        /// <remarks>
        /// 返回消费者标签；代理取消消费者时完成给的信号
        /// </remarks>
        public Func<IChannel, TaskCompletionSource<string>, CancellationToken, Task<string>> Subscribe { get; } = subscribe;

        /// <summary>
        /// 当前的消费通道
        /// </summary>
        /// <remarks>
        /// 通道被代理关闭或消费者被取消、还没重新订阅上时为 <see langword="null"/>
        /// </remarks>
        public OpenConsumer? Current
        {
            get => _current;
            set => _current = value;
        }

        /// <summary>
        /// 看着通道并在被关闭时重新订阅的后台任务，停止之后完成
        /// </summary>
        public Task Keeping { get; set; } = Task.CompletedTask;
    }
}
