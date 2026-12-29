// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Outbox;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Messaging.Conformance;
using XiHan.Framework.Persistence.InMemory;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.InMemory.Tests;

/// <summary>
/// 内存实现的延迟投递在一致性套件之外的行为（ADR-0366）
/// </summary>
/// <remarks>
/// 能力与排期入口的装配、发件箱替换排期入口、选项的读取、到期交给代理失败时留在排期里再试、正在交给代理的仍占容量、释放可以重复
/// </remarks>
public sealed class InMemoryMessageSchedulerTests
{
    /// <summary>
    /// 时钟起点
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Feature_ProvidesDelayedDelivery_AndTheDirectScheduler()
    {
        var feature = new InMemoryMessagingFeature();
        Assert.Contains(feature.Manifest.Provides, static p => p.Id == MessagingCapabilities.Delayed && p.Version == MessagingCapabilities.Version);

        await using var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryMessagingFeature>());
        await using var scope = host.Services.CreateAsyncScope();
        Assert.IsType<DirectScheduler>(scope.ServiceProvider.GetRequiredService<IMessageScheduler>());
        Assert.IsType<InMemoryMessageScheduler>(host.Services.GetRequiredService<IDelayedMessageBroker>());
    }

    [Fact]
    public async Task Outbox_ReplacesTheScheduler()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryPersistenceFeature>().UseFeature<InMemoryMessagingFeature>().UseFeature<OutboxFeature>());
        await using var scope = host.Services.CreateAsyncScope();

        Assert.IsType<OutboxScheduler>(scope.ServiceProvider.GetRequiredService<IMessageScheduler>());
    }

    [Fact]
    public void Options_ReadTheScheduleCapacity_AndRejectNonPositiveValues()
    {
        Assert.Equal(10_000, new InMemoryMessagingOptions().MaxScheduledMessages);
        var configured = InMemoryMessagingOptions.FromConfiguration(Configuration(("MaxScheduledMessages", "25")));
        Assert.Equal(25, configured.MaxScheduledMessages);
        Assert.ThrowsAny<ArgumentException>(static () => InMemoryMessagingOptions.FromConfiguration(Configuration(("MaxScheduledMessages", "0"))));
        Assert.ThrowsAny<ArgumentException>(static () => new InMemoryMessagingOptions { MaxScheduledMessages = 0 });
    }

    [Fact]
    public async Task RejectedPublish_StaysScheduled_AndIsRetriedAfterTheRetryDelay()
    {
        var clock = new RewindableTimeProvider(_start);
        var broker = new ScriptedBroker { Outcome = static _ => Error.Unavailable(MessagingErrors.QueueFull, MessagingMessages.QueueFull, MessageArguments.Of(("topic", "orders"), ("capacity", 1))) };
        using var scheduler = new InMemoryMessageScheduler(new InMemoryMessagingOptions { MaxScheduledMessages = 2 }, broker, clock, NullLoggerFactory.Instance);

        Assert.True((await scheduler.ScheduleAsync("orders", Message("a", _start.AddSeconds(5)), CancellationToken.None)).IsSuccess);
        clock.Advance(TimeSpan.FromSeconds(5));

        // 代理拒收：留在排期里、仍占容量，不丢；到了再试的时间之前不再发
        Assert.Equal(["a"], broker.Published);
        Assert.Equal(1, scheduler.ScheduledCount);
        clock.Advance(InMemoryMessageScheduler.RetryDelay - TimeSpan.FromMilliseconds(1));
        Assert.Equal(["a"], broker.Published);

        broker.Outcome = static _ => Result.Success();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(["a", "a"], broker.Published);
        Assert.Equal(0, scheduler.ScheduledCount);
    }

    [Fact]
    public async Task ScheduleMany_GroupsDueMessagesByTopic_AndKeepsTheirOrder()
    {
        var clock = new RewindableTimeProvider(_start);
        var broker = new ScriptedBroker();
        using var scheduler = new InMemoryMessageScheduler(new InMemoryMessagingOptions(), broker, clock, NullLoggerFactory.Instance);

        Assert.All(await scheduler.ScheduleManyAsync("orders", [Message("o-2", _start.AddSeconds(2)), Message("o-1", _start.AddSeconds(1))], CancellationToken.None), static r => Assert.True(r.IsSuccess));
        Assert.All(await scheduler.ScheduleManyAsync("shipments", [Message("s-1", _start.AddSeconds(1))], CancellationToken.None), static r => Assert.True(r.IsSuccess));
        clock.Advance(TimeSpan.FromSeconds(3));

        // 按最早投递时刻取出：orders 的两条一批、先到期的在前，shipments 另一批
        Assert.Equal(["o-1,o-2", "s-1"], broker.Calls);
    }

    [Fact]
    public async Task Dispose_CanBeRepeated_AndStopsAcceptingSchedules()
    {
        var scheduler = new InMemoryMessageScheduler(new InMemoryMessagingOptions(), new ScriptedBroker(), new RewindableTimeProvider(_start), NullLoggerFactory.Instance);
        Assert.True((await scheduler.ScheduleAsync("orders", Message("a", _start.AddMinutes(1)), CancellationToken.None)).IsSuccess);

        scheduler.Dispose();
        scheduler.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await scheduler.ScheduleAsync("orders", Message("b", _start), CancellationToken.None));
    }

    /// <summary>
    /// 一条排期消息
    /// </summary>
    private static ScheduledMessage Message(string id, DateTimeOffset notBefore) => new(new MessageEnvelope { Id = id, Source = "/tests", Type = "orders.placed" }, notBefore);

    /// <summary>
    /// <c>XiHan:Messaging:InMemory</c> 下的配置
    /// </summary>
    private static IConfiguration Configuration(params (string Key, string Value)[] values)
        => new ConfigurationBuilder().AddInMemoryCollection(values.Select(static v => new KeyValuePair<string, string?>($"{InMemoryMessagingOptions.ConfigurationSection}:{v.Key}", v.Value))).Build();
}
