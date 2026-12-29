// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using RabbitMQ.Client;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Messaging.Conformance;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.RabbitMQ.Tests;

/// <summary>
/// 连接还在、只有通道被代理关闭之后的恢复
/// </summary>
/// <remarks>
/// 客户端的自动恢复只管整条连接断开；消息超过大小上限、队列参数不一致、消费确认超时等只关闭一个通道，要由代理自己重建。对打桩的连接与通道验证，不需要真实 RabbitMQ
/// </remarks>
public sealed class RabbitMQChannelRecoveryTests
{
    /// <summary>
    /// 测试主题
    /// </summary>
    private const string Topic = "orders";

    /// <summary>
    /// 时钟起点
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 等待条件成立的上限
    /// </summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishChannelClosedByTheBroker_IsReopenedByTheNextPublish(bool delayed)
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, new RewindableTimeProvider(_start), new LogCapture());
        await broker.ConnectAsync(CancellationToken.None);
        // 例如发了一条超过代理大小上限的消息：代理只关闭这个通道，连接照常
        await fake.Channels[0].CloseByBrokerAsync(406, "PRECONDITION_FAILED - message size is larger than configured max size");
        Assert.True(broker.CheckConnection().IsFailure);

        var result = delayed
            ? Assert.Single(await broker.ScheduleManyAsync(Topic, [new ScheduledMessage(Envelope("1"), _start.AddMinutes(1))], CancellationToken.None))
            : await broker.PublishAsync(Topic, Envelope("1"), CancellationToken.None);

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(2, fake.Channels.Count);
        var reopened = fake.Channels[1];
        Assert.Single(reopened.Published);
        // 新通道照样开着发布确认，旧通道不留给客户端恢复
        Assert.True(reopened.Options is { PublisherConfirmationsEnabled: true, PublisherConfirmationTrackingEnabled: true });
        Assert.True(fake.Channels[0].Disposed);
        Assert.True(broker.CheckConnection().IsSuccess);
    }

    [Fact]
    public async Task ReopenedPublishChannel_DoesNotDeclareTheExchangeAgain()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, new RewindableTimeProvider(_start), new LogCapture());
        await broker.ConnectAsync(CancellationToken.None);
        await fake.Channels[0].CloseByBrokerAsync(404, "NOT_FOUND - no exchange 'xihan' in vhost '/'");

        await broker.PublishAsync(Topic, Envelope("1"), CancellationToken.None);

        // 交换机被删掉时绑定也没了：重新声明会让发布成功而消息无人收到，所以要让发布继续失败
        Assert.Empty(fake.Channels[1].Exchanges);
    }

    [Fact]
    public async Task PublishWhileTheConnectionIsDown_LeavesTheChannelToTheClient()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, new RewindableTimeProvider(_start), new LogCapture());
        await broker.ConnectAsync(CancellationToken.None);
        // 整条连接断开：客户端恢复连接时连同通道一起恢复
        fake.IsOpen = false;
        await fake.Channels[0].CloseByBrokerAsync(320, "CONNECTION_FORCED");

        var failure = await Assert.ThrowsAsync<FrameworkException>(async () => await broker.PublishAsync(Topic, Envelope("1"), CancellationToken.None));

        Assert.Equal(MessagingErrors.BrokerUnavailable, failure.Code);
        Assert.False(Assert.Single(fake.Channels).Disposed);
    }

    [Theory]
    [InlineData(SubscriptionMode.Competing, "xihan.orders")]
    [InlineData(SubscriptionMode.Broadcast, "xihan.orders@node-1")]
    public async Task ConsumerChannelClosedByTheBroker_IsSubscribedAgain(SubscriptionMode mode, string queue)
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new RewindableTimeProvider(_start);
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, clock, new LogCapture());
        var handled = new List<string>();
        await broker.StartAsync(
            [new MessageSubscription(Topic, mode)],
            (delivery, _) =>
            {
                handled.Add(delivery.Envelope.Id);
                return ValueTask.FromResult(Result.Success());
            },
            CancellationToken.None);
        Assert.Equal(3, fake.Channels.Count);

        // 例如处理时间超过代理的确认时限：代理只关闭这个消费通道
        await fake.Channels[1].CloseByBrokerAsync(406, "PRECONDITION_FAILED - delivery acknowledgement on channel 2 timed out");
        Assert.True(broker.CheckConnection().IsFailure);
        await AdvanceUntilAsync(clock, () => broker.CheckConnection().IsSuccess);

        Assert.Equal(4, fake.Channels.Count);
        var resubscribed = fake.Channels[3];
        Assert.Equal(queue, Assert.Single(resubscribed.Declared).Name);
        Assert.Equal((queue, "xihan", "xihan.orders"), Assert.Single(resubscribed.Bindings));
        Assert.True(fake.Channels[1].Disposed);

        // 新通道上的投递照常处理，并在新通道上确认
        await DeliverAsync(resubscribed, deliveryTag: 5, CloudEventsFormat.Encode(Envelope("again")));
        Assert.Equal(["again"], handled);
        Assert.Equal([5UL], resubscribed.Acked);
    }

    [Theory]
    [InlineData(SubscriptionMode.Competing, "xihan.orders")]
    [InlineData(SubscriptionMode.Broadcast, "xihan.orders@node-1")]
    public async Task ConsumerCancelledByTheBroker_IsSubscribedAgain(SubscriptionMode mode, string queue)
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new RewindableTimeProvider(_start);
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, clock, new LogCapture());
        await broker.StartAsync([new MessageSubscription(Topic, mode)], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);

        // 队列被人删掉：代理只取消消费者，通道与连接都还开着；修之前没有人知道，这个订阅再也收不到消息
        await fake.Channels[1].Consumer!.HandleBasicCancelAsync("consumer-1", CancellationToken.None);
        await fake.Channels[2].Consumer!.HandleBasicCancelAsync("consumer-2", CancellationToken.None);
        Assert.True(broker.CheckConnection().IsFailure);
        await AdvanceUntilAsync(clock, () => broker.CheckConnection().IsSuccess);

        // 订阅的队列与延迟投递的路由队列都重新声明并消费，旧通道丢掉
        Assert.Equal(5, fake.Channels.Count);
        Assert.Equal([queue, "xihan.delay:route"], fake.Channels.Skip(3).Select(static channel => Assert.Single(channel.Declared).Name).OrderDescending(StringComparer.Ordinal));
        Assert.All(fake.Channels.Skip(3), static channel => Assert.NotNull(channel.Consumer));
        Assert.True(fake.Channels[1].Disposed);
        Assert.True(fake.Channels[2].Disposed);
    }

    [Fact]
    public async Task DelayRouteChannelClosedByTheBroker_IsConsumedAgain()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new RewindableTimeProvider(_start);
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, clock, new LogCapture());
        await broker.StartAsync([], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);

        await fake.Channels[1].CloseByBrokerAsync();
        await AdvanceUntilAsync(clock, () => broker.CheckConnection().IsSuccess);

        Assert.Equal(3, fake.Channels.Count);
        Assert.Equal("xihan.delay:route", Assert.Single(fake.Channels[2].Declared).Name);
        Assert.NotNull(fake.Channels[2].Consumer);
    }

    [Fact]
    public async Task FailedResubscription_IsTriedAgain_AndItsChannelIsDisposed()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new RewindableTimeProvider(_start);
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, clock, new LogCapture());
        await broker.StartAsync([new MessageSubscription(Topic, SubscriptionMode.Competing)], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);
        var failures = 2;
        // 前两次重新订阅的通道一建好就被代理关掉，声明队列时失败
        fake.OnChannel = channel =>
        {
            if (failures-- > 0)
            {
                _ = channel.CloseByBrokerAsync();
            }
        };

        await fake.Channels[1].CloseByBrokerAsync();
        await AdvanceUntilAsync(clock, () => broker.CheckConnection().IsSuccess);

        Assert.Equal(6, fake.Channels.Count);
        Assert.True(fake.Channels[3].Disposed);
        Assert.True(fake.Channels[4].Disposed);
        Assert.NotNull(fake.Channels[5].Consumer);
    }

    [Fact]
    public async Task ConsumerChannelLostWithTheConnection_IsLeftToTheClient()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new RewindableTimeProvider(_start);
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, clock, new LogCapture());
        await broker.StartAsync([new MessageSubscription(Topic, SubscriptionMode.Competing)], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);

        // 客户端恢复连接时会连同消费者一起恢复，这里再订阅一次就成了两个消费者
        fake.IsOpen = false;
        await fake.Channels[1].CloseByBrokerAsync(320, "CONNECTION_FORCED");
        fake.IsOpen = true;
        clock.Advance(TimeSpan.FromMinutes(10));
        await Task.Delay(100);

        Assert.Equal(3, fake.Channels.Count);
        Assert.False(fake.Channels[1].Disposed);
    }

    [Fact]
    public async Task StopWhileWaitingToSubscribeAgain_EndsTheResubscription()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new RewindableTimeProvider(_start);
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, clock, new LogCapture());
        await broker.StartAsync([new MessageSubscription(Topic, SubscriptionMode.Competing)], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);
        await fake.Channels[1].CloseByBrokerAsync();

        await broker.StopAsync(CancellationToken.None).WaitAsync(_patience);
        clock.Advance(TimeSpan.FromMinutes(10));
        await Task.Delay(100);

        Assert.Equal(3, fake.Channels.Count);
        Assert.True(fake.Channels[1].Disposed);
        Assert.True(fake.Channels[2].Disposed);
    }

    /// <summary>
    /// 来源 <c>/tests</c>、类型 <c>orders.placed</c> 的测试信封
    /// </summary>
    /// <param name="id">消息 ID</param>
    /// <returns>没有数据的信封</returns>
    private static MessageEnvelope Envelope(string id) => new() { Id = id, Source = "/tests", Type = "orders.placed" };

    /// <summary>
    /// 用打桩连接与给定时钟创建实例标识为 <c>node-1</c> 的代理
    /// </summary>
    /// <param name="host">提供应用的测试宿主</param>
    /// <param name="connection">打桩的连接</param>
    /// <param name="clock">时间源，重新订阅的等待也按它走</param>
    /// <param name="logs">日志</param>
    /// <returns>还没有连接的代理，由调用方释放</returns>
    private static RabbitMQMessageBroker Broker(TestHost host, IConnection connection, TimeProvider clock, LogCapture logs)
    {
        var messaging = new MessagingOptions { InstanceId = "node-1" };
        return new RabbitMQMessageBroker(new RabbitMQMessagingOptions { Configuration = "amqp://localhost:5672" }, messaging, new MessagingInstance(messaging), host.App, clock, logs, _ => Task.FromResult(connection));
    }

    /// <summary>
    /// 让通道的消费者收到一条首次投递，等处理完成
    /// </summary>
    /// <param name="channel">有消费者的打桩通道</param>
    /// <param name="deliveryTag">投递标签</param>
    /// <param name="body">编码后的信封</param>
    /// <returns>处理与确认完成后完成</returns>
    private static async Task DeliverAsync(FakeRabbitChannel channel, ulong deliveryTag, byte[] body)
    {
        var consumer = Assert.IsAssignableFrom<IAsyncBasicConsumer>(channel.Consumer);
        await consumer.HandleBasicDeliverAsync("consumer-" + channel.Number, deliveryTag, redelivered: false, "xihan", "xihan.orders", new BasicProperties(), body, CancellationToken.None);
    }

    /// <summary>
    /// 每次把时钟拨前 1 秒，直到条件成立
    /// </summary>
    /// <param name="clock">被测代理用的时钟</param>
    /// <param name="condition">要等到的条件</param>
    /// <returns>条件成立后完成；超过 <see cref="_patience"/> 仍不成立时断言失败</returns>
    private static async Task AdvanceUntilAsync(RewindableTimeProvider clock, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + _patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The broker did not recover in time.");
            clock.Advance(TimeSpan.FromSeconds(1));
            // 让出线程：重新订阅在后台任务里进行
            await Task.Delay(10);
        }
    }
}
