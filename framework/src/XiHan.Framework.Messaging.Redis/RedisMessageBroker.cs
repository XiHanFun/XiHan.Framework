// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Redis;

/// <summary>
/// 基于 Redis Streams 的消息代理
/// </summary>
/// <remarks>
/// 每个主题一条流 <c>&lt;KeyPrefix&gt;&lt;topic&gt;</c>，条目字段 <c>envelope</c> 是 CloudEvents 结构化 JSON（ADR-0130）。流只由订阅方建立：发布以 <c>NOMKSTREAM</c> 与 <c>MAXLEN ~</c> 写入，流不存在（没有订阅者）时丢弃并记 Debug 日志，发布照常成功；批量发布在一个 <c>MULTI</c> / <c>EXEC</c> 事务里，整批写入或整批不写入。每个订阅一个消费循环，竞争订阅在消费组 <see cref="RedisMessagingOptions.ConsumerGroup"/> 里，广播订阅在本实例独占的组 <c>&lt;ConsumerGroup&gt;@&lt;InstanceId&gt;</c> 里；失败原位重试，到上限竞争订阅进死信流，广播订阅丢弃；超时未确认的条目由 <c>XAUTOCLAIM</c> 回收。
/// 延迟投递（ADR-0366）：每个主题一个与流同槽的有序集合，分数是最早投递时刻的 Unix 毫秒数；各订阅的消费循环每次读取之前以服务端时间把到期的搬进流
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class RedisMessageBroker : IMessageBroker, IDelayedMessageBroker, IAsyncDisposable
{
    /// <summary>
    /// 一次搬进流的延迟消息条数上限
    /// </summary>
    /// <remarks>
    /// 一段脚本里逐条 <c>XADD</c>，搬满就接着搬：大量同时到期时按批处理，单段脚本不会长时间占住 Redis
    /// </remarks>
    internal const int MoveBatchSize = 100;

    /// <summary>
    /// 延迟集合成员里随机前缀的长度
    /// </summary>
    /// <remarks>
    /// 有序集合的成员不能重复：同一个信封排两次靠前缀区分；搬进流时去掉
    /// </remarks>
    internal const int MemberPrefixLength = 32;

    /// <summary>
    /// 条目里信封的字段名
    /// </summary>
    internal const string EnvelopeField = "envelope";

    /// <summary>
    /// 死信条目里最后一次尝试号的字段名
    /// </summary>
    internal const string AttemptField = "attempt";

    /// <summary>
    /// 死信条目里最后一次失败的错误码的字段名
    /// </summary>
    internal const string ErrorField = "error";

    /// <summary>
    /// Provider 选项
    /// </summary>
    private readonly RedisMessagingOptions _options;

    /// <summary>
    /// 消息选项：最多投递次数与死信后缀
    /// </summary>
    private readonly MessagingOptions _messaging;

    /// <summary>
    /// 本实例的标识
    /// </summary>
    /// <remarks>
    /// 消费者名与广播组名里带它
    /// </remarks>
    private readonly MessagingInstance _instance;

    /// <summary>
    /// 应用：进入服务状态前不派发
    /// </summary>
    private readonly App _app;

    /// <summary>
    /// 时间源
    /// </summary>
    /// <remarks>
    /// 驱动消费循环的轮询与维护周期
    /// </remarks>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 日志
    /// </summary>
    /// <remarks>
    /// 消费循环共用这个类别
    /// </remarks>
    private readonly ILogger _logger;

    /// <summary>
    /// 建立连接
    /// </summary>
    /// <remarks>
    /// 缺省按选项连接；测试换成别的连接方式
    /// </remarks>
    private readonly Func<CancellationToken, Task<IConnectionMultiplexer>> _connect;

    /// <summary>
    /// 串行化建立连接的信号量
    /// </summary>
    /// <remarks>
    /// 发布与启动可能同时触发连接，只建一个
    /// </remarks>
    private readonly SemaphoreSlim _connectGate = new(1, 1);

    /// <summary>
    /// 每个订阅的消费与它的消费循环
    /// </summary>
    /// <remarks>
    /// 停止时等循环结束后逐个清理
    /// </remarks>
    private readonly List<(RedisStreamConsumer Consumer, Task Loop)> _consumers = [];

    /// <summary>
    /// 连接
    /// </summary>
    /// <remarks>
    /// <see cref="ConnectAsync"/> 建立，释放时关闭
    /// </remarks>
    private IConnectionMultiplexer? _connection;

    /// <summary>
    /// 停止信号
    /// </summary>
    /// <remarks>
    /// 取消后消费循环不再取新条目，进行中的投递不再确认
    /// </remarks>
    private CancellationTokenSource? _stopping;

    /// <summary>
    /// 创建代理
    /// </summary>
    /// <remarks>
    /// 连接在 <see cref="ConnectAsync"/> 时建立
    /// </remarks>
    /// <param name="options">Redis 选项：连接、键前缀、消费组、批量与回收阈值</param>
    /// <param name="messaging">消息选项：最多投递次数与死信后缀</param>
    /// <param name="instance">本实例的标识，用作消费者名，也用在广播订阅的消费组名里</param>
    /// <param name="app">应用，进入服务状态之前不派发</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    public RedisMessageBroker(RedisMessagingOptions options, MessagingOptions messaging, MessagingInstance instance, App app, TimeProvider timeProvider, ILoggerFactory loggerFactory)
        : this(options, messaging, instance, app, timeProvider, loggerFactory, null)
    {
    }

    /// <summary>
    /// 创建代理，连接由给定的委托建立
    /// </summary>
    /// <remarks>
    /// 委托为 <see langword="null"/> 时按选项连接
    /// </remarks>
    /// <param name="options">Redis 选项：连接、键前缀、消费组、批量与回收阈值</param>
    /// <param name="messaging">消息选项：最多投递次数与死信后缀</param>
    /// <param name="instance">本实例的标识，用作消费者名，也用在广播订阅的消费组名里</param>
    /// <param name="app">应用，进入服务状态之前不派发</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="connect">建立连接的委托；为 <see langword="null"/> 时按选项连接</param>
    internal RedisMessageBroker(RedisMessagingOptions options, MessagingOptions messaging, MessagingInstance instance, App app, TimeProvider timeProvider, ILoggerFactory loggerFactory, Func<CancellationToken, Task<IConnectionMultiplexer>>? connect)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _messaging = messaging ?? throw new ArgumentNullException(nameof(messaging));
        _instance = instance ?? throw new ArgumentNullException(nameof(instance));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = loggerFactory.CreateLogger<RedisMessageBroker>();
        _connect = connect ?? (async _ => await ConnectionMultiplexer.ConnectAsync(ConnectionOptions(_options)).ConfigureAwait(false));
    }

    /// <summary>
    /// 是否已连接
    /// </summary>
    internal bool IsConnected => _connection?.IsConnected == true;

    /// <summary>
    /// 主题对应的流键
    /// </summary>
    /// <param name="options">Redis 选项，取键前缀</param>
    /// <param name="topic">主题（不带前缀）</param>
    /// <returns>带前缀的流键</returns>
    internal static RedisKey KeyOf(RedisMessagingOptions options, string topic) => options.KeyPrefix + topic;

    /// <summary>
    /// 主题对应的延迟集合键
    /// </summary>
    /// <remarks>
    /// 与流落在同一个集群槽，搬运的脚本才能同时操作两个键：流键不带花括号时整个流键写成延迟集合键的哈希标签；带花括号时由前缀的哈希标签决定槽，延迟集合键是流键加后缀（前缀要自带合法的哈希标签）。<c>:</c> 不在主题文法里，不会与别的主题的流重名
    /// </remarks>
    /// <param name="options">Redis 选项，取键前缀</param>
    /// <param name="topic">主题（不带前缀）</param>
    /// <returns>与流键落在同一个槽的延迟集合键</returns>
    internal static RedisKey DelayedKeyOf(RedisMessagingOptions options, string topic)
    {
        var stream = options.KeyPrefix + topic;
        return stream.Contains('{', StringComparison.Ordinal) || stream.Contains('}', StringComparison.Ordinal) ? stream + ":delayed" : "{" + stream + "}:delayed";
    }

    /// <summary>
    /// 把选项换成客户端的连接选项
    /// </summary>
    /// <remarks>
    /// 连接字符串给出地址与缺省凭据；选项里的用户名与密码（来自绑定的属性，RFC-0016）以属性设置覆盖，不改写字符串
    /// </remarks>
    /// <param name="options">Redis 选项，取连接字符串与凭据</param>
    /// <returns>解析好的连接选项，绑定给出的凭据已经覆盖上去</returns>
    internal static ConfigurationOptions ConnectionOptions(RedisMessagingOptions options)
    {
        // 直接往字符串里拼 password= 遇到含逗号的密码会把字符串拆错，所以解析后按属性覆盖
        var parsed = ConfigurationOptions.Parse(options.Configuration);
        if (options.UserName is { } user)
        {
            parsed.User = user;
        }

        // 绑定单独给了口令才覆盖；没给时用连接字符串里的
        if (options.Password is { } password)
        {
            parsed.Password = password;
        }

        return parsed;
    }

    /// <summary>
    /// 连通性探针（健康项）
    /// </summary>
    /// <remarks>
    /// 对连接发一次 <c>PING</c>。还没建立连接时返回 <see cref="MessagingErrors.BrokerUnavailable"/>；连接断开时 <c>PING</c> 抛出连接或超时异常，由探针宿主记成 Degraded
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>应答了为成功；还没有建立连接时为不可用错误</returns>
    internal async ValueTask<Result> ProbeAsync(CancellationToken cancellationToken)
    {
        // 还没有建立连接：没有可探的，直接报不可用
        if (_connection is not { } connection)
        {
            return Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", "The connection has not been established.")));
        }

        await connection.GetDatabase().PingAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    /// 建立连接
    /// </summary>
    /// <remarks>
    /// 连不上视为失败，不降级运行；连接字符串里写了 <c>abortConnect=false</c> 也一样，连接没有建立就抛出。可重复调用。连上后读一次 <c>INFO memory</c>，<c>maxmemory-policy</c> 会淘汰流的键（<c>allkeys-*</c>）时记 Warning
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    internal async Task ConnectAsync(CancellationToken cancellationToken)
    {
        // 已经连上：不必排队，直接返回
        if (_connection is not null)
        {
            return;
        }

        await _connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 排队期间别的调用方已经连上
            if (_connection is not null)
            {
                return;
            }

            IConnectionMultiplexer connection;
            try
            {
                connection = await _connect(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is RedisException or TimeoutException)
            {
                // 连不上：转成代理不可用的框架异常抛出
                throw Unavailable("Failed to connect to Redis", exception);
            }

            // 连接字符串写了 abortConnect=false 时，连不上也会拿到一个没有连通的连接：同样算失败，先释放它
            if (!connection.IsConnected)
            {
                await connection.CloseAsync().ConfigureAwait(false);
                connection.Dispose();
                throw new FrameworkException(MessagingErrors.BrokerUnavailable, "Failed to connect to Redis: no server is reachable.");
            }

            await WarnIfEvictingAsync(connection).ConfigureAwait(false);
            _connection = connection;
        }
        finally
        {
            // 不论成败都放行排队的调用方，失败后可以再试
            _connectGate.Release();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// 等到 Redis 应答才返回成功；没有订阅者（流不存在）时丢弃并成功；连接或超时异常抛出携带 <see cref="MessagingErrors.BrokerUnavailable"/> 的 <see cref="FrameworkException"/>
    /// </remarks>
    public async ValueTask<Result> PublishAsync(string topic, MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        TopicName.Validate(topic);
        return (await PublishManyAsync(topic, [envelope], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    /// <remarks>
    /// 多条时在一个 <c>MULTI</c> / <c>EXEC</c> 事务里连续 <c>XADD</c>：一次往返，主题内保持入参顺序，整批写入或整批不写入。逐项结果都是成功（写入，或没有订阅者而丢弃）；连接或超时异常让整批抛出
    /// </remarks>
    public async ValueTask<IReadOnlyList<Result>> PublishManyAsync(string topic, IReadOnlyList<MessageEnvelope> envelopes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelopes);
        TopicName.Validate(topic);
        // 空集合：不触 Redis
        if (envelopes.Count == 0)
        {
            return [];
        }

        // 先把全部信封编码好：任一信封为空在触及 Redis 前就失败
        var entries = new NameValueEntry[envelopes.Count][];
        for (var index = 0; index < envelopes.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(envelopes[index]);
            entries[index] = [new(EnvelopeField, CloudEventsFormat.Encode(envelopes[index]))];
        }

        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        var key = KeyOf(_options, topic);
        // NOMKSTREAM：流只由订阅方建组时建出，键不存在就是没有订阅者，XADD 返回空、什么也不写
        var add = new StreamAddOptions { MaxLength = _options.MaxLength, Approximate = true, CreateStream = false };
        var database = _connection!.GetDatabase();
        RedisValue[] ids;
        try
        {
            // 只有一条：直接写入，不必为它开事务
            if (entries.Length == 1)
            {
                ids = [await database.StreamAddAsync(key, entries[0], add).WaitAsync(cancellationToken).ConfigureAwait(false)];
            }
            else
            {
                // 事务里的命令一起执行、不与别的客户端交错：整批的条目在流里连续、按入参顺序，要么都写入要么都没写入
                var transaction = database.CreateTransaction();
                var pending = entries.Select(fields => transaction.StreamAddAsync(key, fields, add)).ToArray();
                await transaction.ExecuteAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                ids = await Task.WhenAll(pending).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 连接断开或超时：说不清写没写进去，整批抛出由调用方重发
            throw Unavailable($"Failed to publish to stream '{key}'", exception);
        }

        // ID 为空的没有写入：流不存在，即没有订阅者
        var dropped = ids.Count(static id => id.IsNull);
        if (dropped > 0)
        {
            LogDropped(_logger, dropped, topic);
        }

        var results = new Result[ids.Length];
        Array.Fill(results, Result.Success());
        return results;
    }

    /// <inheritdoc />
    public async ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return (await ScheduleManyAsync(topic, [message], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    /// <remarks>
    /// 一段脚本放进主题的延迟集合，Redis 应答了才是成功：流不存在（没有订阅者）时与发布一样丢弃并成功；集合的条数加上这一批超过 <see cref="RedisMessagingOptions.MaxScheduledMessages"/> 时整批返回 <see cref="MessagingErrors.ScheduleFull"/>。连接或超时异常整批抛出携带 <see cref="MessagingErrors.BrokerUnavailable"/> 的 <see cref="FrameworkException"/>
    /// </remarks>
    public async ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        TopicName.Validate(topic);
        // 空集合：不触 Redis
        if (messages.Count == 0)
        {
            return [];
        }

        // 先把全部消息编码好：任一消息为空在触及 Redis 前就失败
        var arguments = new RedisValue[1 + (messages.Count * 2)];
        arguments[0] = _options.MaxScheduledMessages;
        for (var index = 0; index < messages.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(messages[index]);
            var body = CloudEventsFormat.Encode(messages[index].Envelope);
            // 信封前面接一段随机前缀：有序集合的成员不能重复，同一个信封排两次也要各算一条
            var member = new byte[MemberPrefixLength + body.Length];
            System.Text.Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N"), member);
            body.CopyTo(member, MemberPrefixLength);
            arguments[1 + (index * 2)] = DueMilliseconds(messages[index].NotBefore);
            arguments[2 + (index * 2)] = member;
        }

        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        long scheduled;
        try
        {
            scheduled = (long)await _connection!.GetDatabase().ScriptEvaluateAsync(RedisStreamScripts.Schedule, [KeyOf(_options, topic), DelayedKeyOf(_options, topic)], arguments).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 连接断开或超时：整批抛出，由调用方重试
            throw Unavailable($"Failed to schedule messages for topic '{topic}'", exception);
        }

        var results = new Result[messages.Count];
        // -2：装不下，脚本一条都没有放，整批返回排期已满
        if (scheduled == -2)
        {
            Array.Fill(results, Error.Unavailable(MessagingErrors.ScheduleFull, MessagingMessages.ScheduleFull, MessageArguments.Of(("topic", topic), ("capacity", _options.MaxScheduledMessages))));
            return results;
        }

        // -1：流不存在即没有订阅者，与发布一样丢弃并算成功
        if (scheduled == -1)
        {
            LogDropped(_logger, messages.Count, topic);
        }

        Array.Fill(results, Result.Success());
        return results;
    }

    /// <summary>
    /// 最早投递时刻的 Unix 毫秒数
    /// </summary>
    /// <remarks>
    /// 不足一毫秒的部分向上取整：服务端按毫秒判定到期，取整之后只会晚到、不会早到
    /// </remarks>
    /// <param name="notBefore">最早投递时刻</param>
    /// <returns>从 Unix 纪元起的毫秒数</returns>
    internal static long DueMilliseconds(DateTimeOffset notBefore)
    {
        var ticks = notBefore.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        var milliseconds = ticks / TimeSpan.TicksPerMillisecond;
        return ticks % TimeSpan.TicksPerMillisecond > 0 ? milliseconds + 1 : milliseconds;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 先为每个订阅建好消费组与本实例的消费者（竞争订阅的组 <see cref="RedisMessagingOptions.ConsumerGroup"/>，广播订阅的组 <c>&lt;ConsumerGroup&gt;@&lt;InstanceId&gt;</c>，都从 <c>$</c> 开始），再起消费循环：返回之后发布的消息不会漏
    /// </remarks>
    public async Task StartAsync(IReadOnlyCollection<MessageSubscription> subscriptions, MessageDispatch dispatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(dispatch);
        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        var database = _connection!.GetDatabase();
        var consumers = subscriptions.Select(subscription => new RedisStreamConsumer(database, _options, _messaging, _instance, _app, _timeProvider, _logger, subscription)).ToList();
        try
        {
            // 各订阅的建组相互独立，并发发出，一次往返
            await Task.WhenAll(consumers.Select(static consumer => consumer.EnsureGroupAsync())).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 有一个组建不成即启动失败，不带着缺失的订阅运行
            throw Unavailable("Failed to create the consumer groups for the subscriptions", exception);
        }

        _stopping = new CancellationTokenSource();
        var stopping = _stopping.Token;
        // 每个订阅一个循环，在线程池上运行；循环只有停止信号能让它退出
        _consumers.AddRange(consumers.Select(consumer => (consumer, Task.Run(() => consumer.RunAsync(dispatch, stopping), CancellationToken.None))));
    }

    /// <inheritdoc />
    /// <remarks>
    /// 发停止信号并等全部消费循环结束，再清理本实例在流上的痕迹：广播订阅删除自己的组，竞争订阅在没有待确认条目时删除自己的消费者。清理失败只记日志，遗留的组与消费者由别的实例维护时删除
    /// </remarks>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 先发停止信号：各循环不再读取与认领，被打断的投递退回尝试次数
        if (_stopping is not null)
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
        }

        // 等全部循环退出之后，再清理本实例的组与消费者
        if (_consumers.Count > 0)
        {
            await Task.WhenAll(_consumers.Select(static c => c.Loop)).WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await Task.WhenAll(_consumers.Select(static c => c.Consumer.ReleaseAsync())).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is RedisException or TimeoutException)
            {
                // 清理失败只记日志：遗留的由别的实例维护时删除
                LogReleaseFailed(_logger, exception);
            }
        }

        _consumers.Clear();
        _stopping?.Dispose();
        _stopping = null;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        // 消费停完才关闭连接
        if (_connection is not null)
        {
            await _connection.CloseAsync().ConfigureAwait(false);
            _connection.Dispose();
            _connection = null;
        }

        _connectGate.Dispose();
    }

    /// <summary>
    /// 淘汰策略会删掉流的键时记 Warning
    /// </summary>
    /// <remarks>
    /// 读 <c>INFO memory</c> 的 <c>maxmemory_policy</c>。<c>allkeys-*</c> 在内存满时可以淘汰任何键，流连同未投递的消息一起消失；<c>noeviction</c> 与 <c>volatile-*</c> 不会（流的键没有过期时间）。StackExchange.Redis 只在管理模式下放行 <c>INFO</c> 命令，所以经脚本读；集群里只读到脚本落到的那个节点。读不到时只记 Debug
    /// </remarks>
    /// <param name="connection">刚建立的连接</param>
    private async Task WarnIfEvictingAsync(IConnectionMultiplexer connection)
    {
        string? info;
        try
        {
            info = (string?)await connection.GetDatabase().ScriptEvaluateAsync(RedisStreamScripts.MemoryInfo).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // 读不到淘汰策略不影响使用：只记 Debug
            LogPolicyUnknown(_logger, exception);
            return;
        }

        // 从 INFO 的文本里取出淘汰策略那一行的值
        const string Field = "maxmemory_policy:";
        var policy = info?.Split('\n').Select(static line => line.Trim()).FirstOrDefault(static line => line.StartsWith(Field, StringComparison.Ordinal))?[Field.Length..];
        // allkeys-* 会淘汰没有过期时间的键：流可能连同未投递的消息一起消失，提醒换策略
        if (policy is not null && policy.StartsWith("allkeys-", StringComparison.Ordinal))
        {
            LogEvictingPolicy(_logger, policy);
        }
    }

    /// <summary>
    /// 把客户端异常包装成携带 <see cref="MessagingErrors.BrokerUnavailable"/> 的框架异常
    /// </summary>
    /// <remarks>
    /// 框架异常的消息会进发件箱行与错误（ADR-0108、ADR-0115）：只写框架自己的文字，客户端的异常（可能带主机与端口）放在 <see cref="Exception.InnerException"/>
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
    [LoggerMessage(Level = LogLevel.Debug, Message = "Dropped {Count} message(s) published to topic '{Topic}' because its stream does not exist (nothing subscribes to it).")]
    private static partial void LogDropped(ILogger logger, int count, string topic);

    /// <summary>
    /// 记录淘汰策略会删掉流的键
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="policy">读到的淘汰策略</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Redis uses maxmemory-policy '{Policy}', which can evict message streams together with undelivered messages; use 'noeviction' or a 'volatile-*' policy for messaging.")]
    private static partial void LogEvictingPolicy(ILogger logger, string policy);

    /// <summary>
    /// 记录读不到淘汰策略
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not read the maxmemory-policy of Redis.")]
    private static partial void LogPolicyUnknown(ILogger logger, Exception exception);

    /// <summary>
    /// 记录停止时清理组或消费者失败
    /// </summary>
    /// <remarks>
    /// 停止流程继续，遗留的组与消费者由别的实例维护时删除
    /// </remarks>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing this instance's consumers or broadcast groups from Redis failed while stopping; other instances remove them during maintenance.")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception);
}
