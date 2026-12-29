// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Messaging.Conformance;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.RabbitMQ.Tests;

/// <summary>
/// 按档位的 TTL 队列加死信交换机的延迟投递（ADR-0366）
/// </summary>
/// <remarks>
/// 对打桩的连接与通道验证：排期时声明路由队列与各档位的 TTL 队列（死信回到路由队列），已到期的照发布，没到的定向发到不超过剩余延迟的最大档位并带主题与最早投递时刻；路由队列上到期回来的消息按应用的时钟再分档或发到主题，确认之后才确认它，没被确认时退回路由队列；缺少消息头的确认掉并记 Error。不需要真实 RabbitMQ
/// </remarks>
public sealed class RabbitMQDelayedDeliveryTests
{
    /// <summary>
    /// 时钟起点
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Schedule_DeclaresTheTierQueues_PublishesDueMessages_AndSendsTheRestToTheirTier()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new RewindableTimeProvider(_start);
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, clock, new LogCapture());
        var scheduler = new RabbitMQMessageScheduler(broker);

        var results = await scheduler.ScheduleManyAsync("orders", [Message("later", _start.AddSeconds(7)), Message("due", _start.AddSeconds(-1))], CancellationToken.None);

        Assert.All(results, static r => Assert.True(r.IsSuccess, r.ToString()));
        var channel = fake.Channels[0];
        // 路由队列在前：档位队列到期的消息要有地方去；每个档位一个持久的 TTL 队列，死信经默认交换机回到路由队列
        Assert.Equal(["xihan.delay:route", .. MessageDelayTiers.Default.Select(static t => "xihan.delay:" + (long)t.TotalMilliseconds)], channel.Declared.Select(static d => d.Name));
        Assert.All(channel.Declared, static d => Assert.True(d.Durable && !d.Exclusive && !d.AutoDelete));
        Assert.Null(channel.Declared[0].Arguments);
        var tier = Assert.Single(channel.Declared, static d => d.Name == "xihan.delay:5000");
        Assert.Equal(5000, tier.Arguments!["x-message-ttl"]);
        Assert.Equal(string.Empty, tier.Arguments["x-dead-letter-exchange"]);
        Assert.Equal("xihan.delay:route", tier.Arguments["x-dead-letter-routing-key"]);

        // 已到期的照发布；剩余 7 秒的进 5 秒档，消息头带主题与最早投递时刻
        var due = Assert.Single(channel.Published, static p => p.RoutingKey == "xihan.orders");
        Assert.Equal(("xihan", 1), (due.Exchange, due.Attempt));
        var delayed = Assert.Single(channel.Published, static p => p.RoutingKey == "xihan.delay:5000");
        Assert.Equal(string.Empty, delayed.Exchange);
        Assert.True(delayed.Mandatory);
        // 打桩通道不经线上编码，交回的是写入时的字符串；真实的 RabbitMQ 交回字节，路由两种都认
        Assert.Equal("orders", delayed.Properties.Headers!["x-xihan-topic"]);
        Assert.Equal(_start.AddSeconds(7).ToUnixTimeMilliseconds(), delayed.Properties.Headers["x-xihan-not-before"]);
        Assert.Equal("later", CloudEventsFormat.Decode(delayed.Body).ValueOrThrow().Id);

        // 队列只声明一次
        Assert.True((await scheduler.ScheduleAsync("orders", Message("again", _start.AddMinutes(10)), CancellationToken.None)).IsSuccess);
        Assert.Equal(1 + MessageDelayTiers.Default.Count, channel.Declared.Count);
        Assert.Equal("xihan.delay:600000", channel.Published[^1].RoutingKey);
    }

    [Fact]
    public async Task RouteQueue_SendsMessagesToTheNextTierUntilDue_ThenToTheTopic()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new RewindableTimeProvider(_start);
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, clock, new LogCapture());
        await broker.StartAsync([], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);
        var router = fake.Channels[1];
        Assert.Equal([new QueueDeclaration("xihan.delay:route", Durable: true, Exclusive: false, AutoDelete: false)], router.Declared);
        var body = CloudEventsFormat.Encode(new MessageEnvelope { Id = "late", Source = "/tests", Type = "orders.placed" });
        var notBefore = _start.AddSeconds(7).ToUnixTimeMilliseconds();

        // 还差 2 秒：进 1 秒档，消息头原样带着
        clock.Advance(TimeSpan.FromSeconds(5));
        await DeliverRouteAsync(router, deliveryTag: 1, "orders", notBefore, body);
        var retiered = fake.Channels[0].Published[^1];
        Assert.Equal((string.Empty, "xihan.delay:1000"), (retiered.Exchange, retiered.RoutingKey));
        Assert.Equal(notBefore, retiered.Properties.Headers!["x-xihan-not-before"]);
        Assert.Equal([1UL], router.Acked);

        // 到了：发到主题，尝试号 1
        clock.Advance(TimeSpan.FromSeconds(2));
        await DeliverRouteAsync(router, deliveryTag: 2, "orders", notBefore, body);
        var delivered = fake.Channels[0].Published[^1];
        Assert.Equal(("xihan", "xihan.orders", 1), (delivered.Exchange, delivered.RoutingKey, delivered.Attempt));
        Assert.Equal(body, delivered.Body);
        Assert.Equal([1UL, 2UL], router.Acked);
        Assert.Empty(router.Nacked);
    }

    [Fact]
    public async Task RouteQueue_ReturnsTheMessage_WhenThePublishIsNotConfirmed()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new RewindableTimeProvider(_start);
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, clock, new LogCapture());
        await broker.StartAsync([], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);
        fake.Channels[0].Confirm = static (_, _) => new PublishException(1, isReturn: false);

        await DeliverRouteAsync(fake.Channels[1], deliveryTag: 7, "orders", _start.ToUnixTimeMilliseconds(), CloudEventsFormat.Encode(new MessageEnvelope { Id = "nacked", Source = "/tests", Type = "orders.placed" }));

        Assert.Empty(fake.Channels[1].Acked);
        Assert.Equal([(7UL, true)], fake.Channels[1].Nacked);
    }

    [Fact]
    public async Task RouteQueue_DiscardsMessagesWithoutTheDelayHeaders()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var logs = new LogCapture();
        var (connection, fake) = FakeRabbitConnection.Create();
        await using var broker = Broker(host, connection, new RewindableTimeProvider(_start), logs);
        await broker.StartAsync([], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);
        var router = fake.Channels[1];
        var consumer = Assert.IsAssignableFrom<IAsyncBasicConsumer>(router.Consumer);

        await consumer.HandleBasicDeliverAsync("consumer-" + router.Number, 9, redelivered: false, string.Empty, "xihan.delay:route", new BasicProperties { MessageId = "stray" }, Encoding.UTF8.GetBytes("{}"), CancellationToken.None);

        Assert.Equal([9UL], router.Acked);
        Assert.Empty(fake.Channels[0].Published);
        Assert.Single(logs.Entries, static e => e.Level == LogLevel.Error);
    }

    [Fact]
    public void Options_ReadTheDelayTiers_AndRejectInvalidOnes()
    {
        Assert.Equal(MessageDelayTiers.Default, new RabbitMQMessagingOptions { Configuration = "amqp://localhost" }.DelayTiers);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30)], new RabbitMQMessagingOptions { Configuration = "amqp://localhost", DelayTiers = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2)] }.DelayTiers);
        Assert.Throws<ArgumentException>(static () => new RabbitMQMessagingOptions { Configuration = "amqp://localhost", DelayTiers = [TimeSpan.FromMilliseconds(500)] });
        Assert.Contains("DelayTiers = [00:00:01, ", new RabbitMQMessagingOptions { Configuration = "amqp://localhost" }.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// 一条排期消息
    /// </summary>
    private static ScheduledMessage Message(string id, DateTimeOffset notBefore) => new(new MessageEnvelope { Id = id, Source = "/tests", Type = "orders.placed" }, notBefore);

    /// <summary>
    /// 用打桩连接与给定时钟创建代理
    /// </summary>
    private static RabbitMQMessageBroker Broker(TestHost host, IConnection connection, TimeProvider clock, ILoggerFactory logs)
        => new(new RabbitMQMessagingOptions { Configuration = "amqp://localhost:5672" }, new MessagingOptions { MaxAttempts = 2 }, new MessagingInstance(new MessagingOptions()), host.App, clock, logs, _ => Task.FromResult(connection));

    /// <summary>
    /// 让路由队列的消费者收到一条档位到期回来的消息，等处理完成
    /// </summary>
    private static async Task DeliverRouteAsync(FakeRabbitChannel channel, ulong deliveryTag, string topic, long notBefore, byte[] body)
    {
        var consumer = Assert.IsAssignableFrom<IAsyncBasicConsumer>(channel.Consumer);
        var properties = new BasicProperties
        {
            MessageId = "late",
            Headers = new Dictionary<string, object?>(StringComparer.Ordinal) { ["x-xihan-topic"] = Encoding.UTF8.GetBytes(topic), ["x-xihan-not-before"] = notBefore },
        };
        await consumer.HandleBasicDeliverAsync("consumer-" + channel.Number, deliveryTag, redelivered: false, string.Empty, "xihan.delay:route", properties, body, CancellationToken.None);
    }
}
