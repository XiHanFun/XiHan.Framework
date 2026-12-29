// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.Kafka.Tests;

/// <summary>
/// 按档位的延迟主题（ADR-0366）
/// </summary>
/// <remarks>
/// 对打桩的生产者与消费者验证：已到期的照发布，没到的写进不超过剩余延迟的最大档位的延迟主题，带分区键、主题与最早投递时刻，时间戳是此刻；转发循环按正则订阅延迟主题，档位消息在时间戳加档位之前暂停分区、退回位点，到了按应用的时钟再分档或转发到目标主题，转发之后才提交；缺少消息头的提交过去并记 Error。不需要真实 Kafka
/// </remarks>
public sealed class KafkaDelayedDeliveryTests
{
    /// <summary>
    /// 时钟起点
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 等待条件成立的上限
    /// </summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Schedule_PublishesDueMessages_AndWritesTheRestToTheirDelayTopic()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new FakeTimeProvider(_start);
        var (producer, producerFake) = FakeKafkaProducer.Create();
        var produced = new ConcurrentQueue<(string Topic, Message<string?, byte[]> Message)>();
        producerFake.Respond = (_, topic, message) =>
        {
            produced.Enqueue((topic, message));
            return FakeKafkaProducer.Report(topic, message, PersistenceStatus.Persisted);
        };
        await using var broker = Broker(host, clock, producer, null, NullLoggerFactory.Instance);
        var keyed = new MessageEnvelope { Id = "later", Source = "/tests", Type = "orders.placed" }.WithExtension(EnvelopeExtensions.PartitionKey, "order-42");

        var results = await broker.ScheduleManyAsync("orders", [new ScheduledMessage(keyed, _start.AddSeconds(7)), Message("due", _start.AddSeconds(-1))], CancellationToken.None);

        Assert.All(results, static r => Assert.True(r.IsSuccess, r.ToString()));
        var due = Assert.Single(produced, static p => p.Topic == "xihan.orders");
        Assert.Equal("due", CloudEventsFormat.Decode(due.Message.Value).ValueOrThrow().Id);
        // 剩余 7 秒进 5 秒档：键是分区键，消息头带主题与最早投递时刻，时间戳是此刻
        var delayed = Assert.Single(produced, static p => p.Topic == "xihan._delay.5000");
        Assert.Equal("order-42", delayed.Message.Key);
        Assert.Equal("orders", Header(delayed.Message, "x-xihan-topic"));
        Assert.Equal(_start.AddSeconds(7).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), Header(delayed.Message, "x-xihan-not-before"));
        Assert.Equal(_start.UtcDateTime, delayed.Message.Timestamp.UtcDateTime);
        Assert.Empty(await broker.ScheduleManyAsync("orders", [], CancellationToken.None));
    }

    [Fact]
    public async Task Forwarder_PausesUntilTheTierElapses_ThenRetiersOrForwardsToTheTopic()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var clock = new FakeTimeProvider(_start);
        var (producer, producerFake) = FakeKafkaProducer.Create();
        var produced = new ConcurrentQueue<(string Topic, Message<string?, byte[]> Message)>();
        producerFake.Respond = (_, topic, message) =>
        {
            produced.Enqueue((topic, message));
            return FakeKafkaProducer.Report(topic, message, PersistenceStatus.Persisted);
        };
        // 一条在 5 秒档、7 秒后才到；一条在 1 秒档、已经到了
        var (delayConsumer, delayFake) = FakeDelayConsumer.Create(
            ("xihan._delay.5000", Delayed("later", _start.AddSeconds(7), _start)),
            ("xihan._delay.1000", Delayed("ready", _start.AddSeconds(1), _start)));
        var configs = new ConcurrentQueue<ConsumerConfig>();
        await using var broker = Broker(host, clock, producer, config =>
        {
            configs.Enqueue(config);
            return delayConsumer;
        }, NullLoggerFactory.Instance);

        await broker.StartAsync([], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);

        // 按正则订阅全部延迟主题，消费组 <ConsumerGroup>:delay，从最早位点开始、手动提交
        var config = Assert.Single(configs);
        Assert.Equal(("xihan:delay", AutoOffsetReset.Earliest, false), (config.GroupId, config.AutoOffsetReset ?? AutoOffsetReset.Error, config.EnableAutoCommit ?? true));
        Assert.Equal("^xihan\\._delay\\.[0-9]+$", delayFake.Pattern);

        // 第一条在 5 秒档里还没待满：暂停分区、退回位点，不转发也不提交
        await WaitUntilAsync(() => delayFake.Read(static f => f.Pauses) >= 1);
        Assert.Empty(produced);
        Assert.Empty(delayFake.Read(static f => f.Committed.ToList()));

        // 待满 5 秒：还差 2 秒，进 1 秒档，原样带着消息头；提交之后接着处理第二条，已经到期，转发到目标主题
        clock.Advance(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => delayFake.Read(static f => f.Committed.Count) >= 2);
        Assert.Equal([0L, 1L], delayFake.Read(static f => f.Committed.ToList()));
        var retiered = Assert.Single(produced, static p => p.Topic == "xihan._delay.1000");
        Assert.Equal(_start.AddSeconds(7).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), Header(retiered.Message, "x-xihan-not-before"));
        Assert.Equal(_start.AddSeconds(5).UtcDateTime, retiered.Message.Timestamp.UtcDateTime);
        var forwarded = Assert.Single(produced, static p => p.Topic == "xihan.orders");
        Assert.Equal("ready", CloudEventsFormat.Decode(forwarded.Message.Value).ValueOrThrow().Id);
        Assert.Equal("1", Header(forwarded.Message, "x-xihan-attempt"));
        await broker.StopAsync(CancellationToken.None).WaitAsync(_patience);
    }

    [Fact]
    public async Task Forwarder_CommitsPastMessagesWithoutTheDelayHeaders()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var logs = new LogCapture();
        var (producer, producerFake) = FakeKafkaProducer.Create();
        var (delayConsumer, delayFake) = FakeDelayConsumer.Create(("xihan._delay.1000", new Message<string?, byte[]> { Value = "{}"u8.ToArray(), Timestamp = new Timestamp(_start) }));
        await using var broker = Broker(host, new FakeTimeProvider(_start.AddMinutes(1)), producer, _ => delayConsumer, logs);

        await broker.StartAsync([], static (_, _) => ValueTask.FromResult(Result.Success()), CancellationToken.None);

        await WaitUntilAsync(() => delayFake.Read(static f => f.Committed.Count) >= 1);
        Assert.Empty(producerFake.Topics);
        Assert.Single(logs.Entries, static e => e.Level == LogLevel.Error);
        await broker.StopAsync(CancellationToken.None).WaitAsync(_patience);
    }

    [Fact]
    public void Options_ReadTheDelayTiers_AndRejectInvalidOnes()
    {
        Assert.Equal(MessageDelayTiers.Default, new KafkaMessagingOptions { BootstrapServers = "localhost:9092" }.DelayTiers);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
        [
            new("XiHan:Messaging:Kafka:BootstrapServers", "localhost:9092"),
            new("XiHan:Messaging:Kafka:DelayTiersSeconds:0", "60"),
            new("XiHan:Messaging:Kafka:DelayTiersSeconds:1", "5"),
        ]).Build();
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1)], KafkaMessagingOptions.FromConfiguration(configuration, default).DelayTiers);
        var invalid = new ConfigurationBuilder().AddInMemoryCollection(
        [
            new("XiHan:Messaging:Kafka:BootstrapServers", "localhost:9092"),
            new("XiHan:Messaging:Kafka:DelayTiersSeconds:0", "0"),
        ]).Build();
        Assert.Throws<ArgumentException>(() => KafkaMessagingOptions.FromConfiguration(invalid, default));
    }

    /// <summary>
    /// 一条排期消息
    /// </summary>
    private static ScheduledMessage Message(string id, DateTimeOffset notBefore) => new(new MessageEnvelope { Id = id, Source = "/tests", Type = "orders.placed" }, notBefore);

    /// <summary>
    /// 延迟主题上的一条消息：主题 <c>orders</c>、给定的最早投递时刻与写入时刻
    /// </summary>
    private static Message<string?, byte[]> Delayed(string id, DateTimeOffset notBefore, DateTimeOffset written) => new()
    {
        Value = CloudEventsFormat.Encode(new MessageEnvelope { Id = id, Source = "/tests", Type = "orders.placed" }),
        Timestamp = new Timestamp(written),
        Headers = new Headers
        {
            { "x-xihan-topic", Encoding.UTF8.GetBytes("orders") },
            { "x-xihan-not-before", Encoding.UTF8.GetBytes(notBefore.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)) },
        },
    };

    /// <summary>
    /// 消息头的文本
    /// </summary>
    private static string Header(Message<string?, byte[]> message, string name)
        => message.Headers.TryGetLastBytes(name, out var bytes) ? Encoding.UTF8.GetString(bytes) : throw new InvalidOperationException($"Header '{name}' is missing.");

    /// <summary>
    /// 用打桩的生产者与延迟消费者创建代理
    /// </summary>
    private static KafkaMessageBroker Broker(TestHost host, TimeProvider clock, IProducer<string?, byte[]> producer, Func<ConsumerConfig, IConsumer<string?, byte[]>>? createDelayConsumer, ILoggerFactory logs)
        => new(
            new KafkaMessagingOptions { BootstrapServers = "unused:9092" },
            new MessagingOptions { MaxAttempts = 2 },
            new MessagingInstance(new MessagingOptions()),
            host.App,
            clock,
            logs,
            () => producer,
            static _ => throw new InvalidOperationException("No subscription consumer is expected."),
            createDelayConsumer);

    /// <summary>
    /// 轮询到条件成立，超时失败
    /// </summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(stopwatch.Elapsed < _patience, "The condition was not met in time.");
            await Task.Delay(20);
        }
    }
}
