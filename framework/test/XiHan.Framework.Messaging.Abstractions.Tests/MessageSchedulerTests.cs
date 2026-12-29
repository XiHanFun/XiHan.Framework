// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.Abstractions.Tests;

/// <summary>
/// 排期入口的契约（RFC-0009「延迟投递」，ADR-0366）
/// </summary>
/// <remarks>
/// 直接排期的主题校验、空集合与转交；排期消息的构造；Provider 不提供延迟投递时没有排期入口，依赖它的特性启动失败，不退化成立即发布
/// </remarks>
public sealed class MessageSchedulerTests
{
    /// <summary>
    /// 远在以后的最早投递时刻
    /// </summary>
    private static readonly DateTimeOffset _later = new(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public async Task DirectScheduler_RejectsAnInvalidTopicPerItem_WithoutTouchingTheBroker()
    {
        var broker = new RecordingDelayedBroker();
        var scheduler = new DirectScheduler(broker);

        var results = await scheduler.ScheduleManyAsync("Not A Topic", [Message("a"), Message("b")], CancellationToken.None);

        Assert.Equal(2, results.Count);
        Assert.All(results, static r => Assert.Equal(MessagingErrors.InvalidTopic, r.Error?.Code));
        Assert.Equal(MessagingErrors.InvalidTopic, (await scheduler.ScheduleAsync("Not A Topic", Message("c"), CancellationToken.None)).Error?.Code);
        Assert.Empty(broker.Calls);
    }

    [Fact]
    public async Task DirectScheduler_ReturnsEmptyForEmpty_AndHandsTheBatchToTheBroker()
    {
        var broker = new RecordingDelayedBroker();
        var scheduler = new DirectScheduler(broker);

        Assert.Empty(await scheduler.ScheduleManyAsync("orders", [], CancellationToken.None));
        Assert.Empty(broker.Calls);

        var results = await scheduler.ScheduleManyAsync("orders", [Message("a"), Message("b")], CancellationToken.None);
        Assert.Equal(2, results.Count);
        var (topic, messages) = Assert.Single(broker.Calls);
        Assert.Equal("orders", topic);
        Assert.Equal(["a", "b"], messages.Select(static m => m.Envelope.Id));
        Assert.All(messages, static m => Assert.Equal(_later, m.NotBefore));
    }

    [Fact]
    public void ScheduledMessage_RequiresAnEnvelope()
    {
        Assert.Throws<ArgumentNullException>(static () => new ScheduledMessage(null!, _later));
        var message = Message("a");
        Assert.Equal("a", message.Envelope.Id);
        Assert.Equal(_later, message.NotBefore);
    }

    [Fact]
    public async Task ProviderWithoutDelayedDelivery_RegistersNoScheduler()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature(new QueueOnlyMessagingFeature()));
        await using var scope = host.Services.CreateAsyncScope();

        Assert.Null(scope.ServiceProvider.GetService<IMessageScheduler>());
        Assert.NotNull(scope.ServiceProvider.GetService<IMessagePublisher>());
    }

    [Fact]
    public async Task FeatureRequiringDelayedDelivery_FailsToStart_WhenTheProviderDoesNotProvideIt()
    {
        var exception = await Assert.ThrowsAsync<FrameworkException>(static async () =>
        {
            await using var host = await TestHost.StartAsync(static b => b.UseFeature(new QueueOnlyMessagingFeature()).UseFeature(new DelayedConsumerFeature()));
        });

        Assert.Equal(KernelErrors.MissingCapability, exception.Code);
        Assert.Contains(MessagingCapabilities.Delayed, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 一条排到以后的消息
    /// </summary>
    private static ScheduledMessage Message(string id) => new(new MessageEnvelope { Id = id, Source = "/tests", Type = "orders.placed" }, _later);

    /// <summary>
    /// 记下每次排期的延迟投递代理
    /// </summary>
    private sealed class RecordingDelayedBroker : IDelayedMessageBroker
    {
        /// <summary>
        /// 每次批量排期的主题与消息
        /// </summary>
        public List<(string Topic, IReadOnlyList<ScheduledMessage> Messages)> Calls { get; } = [];

        /// <inheritdoc />
        public async ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken)
            => (await ScheduleManyAsync(topic, [message], cancellationToken))[0];

        /// <inheritdoc />
        public ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken)
        {
            Calls.Add((topic, messages));
            return ValueTask.FromResult<IReadOnlyList<Result>>([.. messages.Select(static _ => Result.Success())]);
        }
    }
}
