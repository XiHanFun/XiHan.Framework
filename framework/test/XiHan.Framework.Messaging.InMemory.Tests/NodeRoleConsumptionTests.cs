// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Outbox;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Messaging.Conformance;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.InMemory;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.InMemory.Tests;

/// <summary>
/// 按节点角色消费消息
/// </summary>
/// <remarks>
/// 没有 worker 角色的节点不消费消息、发布照常，发件箱的投递循环属于发布、照常运行（RFC-0009「投递」第 8 条，ADR-0370）
/// </remarks>
public sealed class NodeRoleConsumptionTests
{
    /// <summary>
    /// 测试订阅的主题
    /// </summary>
    private const string Topic = "orders";

    /// <summary>
    /// 来源 <c>/tests</c>、类型 <c>orders.placed</c> 的测试信封
    /// </summary>
    private static MessageEnvelope Envelope(string id) => new() { Id = id, Source = "/tests", Type = "orders.placed" };

    [Fact]
    public async Task HttpOnlyNode_PublishesButConsumesNothing()
    {
        var log = new DeliveryLog();
        await using var host = await StartAsync(log, NodeRoles.Http);
        var broker = host.Services.GetRequiredService<InMemoryMessageBroker>();

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var publisher = scope.ServiceProvider.GetRequiredService<IMessagePublisher>();
            Assert.True((await publisher.PublishAsync(Topic, Envelope("1"), CancellationToken.None)).IsSuccess);
        }

        // 给消费循环足够的时间：真有消费的话早就投递了。竞争与广播各一份留在队列里，一份也没有投递
        await Task.Delay(300);
        Assert.Empty(log.All);
        Assert.Equal(0, broker.DeliveredCount(Topic));
        Assert.Equal(2, broker.QueuedCount(Topic));
        Assert.True(host.Services.GetRequiredService<MessagingRuntime>().IsRunning);
    }

    [Fact]
    public async Task HttpOnlyNode_StillDeliversItsOutbox_ButConsumesNothing()
    {
        var log = new DeliveryLog();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryPersistenceFeature>().UseFeature<InMemoryMessagingFeature>().UseFeature<OutboxFeature>(),
            [new("XiHan:Hosting:Roles:0", NodeRoles.Http), new("XiHan:Messaging:Outbox:PollIntervalSeconds", "0.05")],
            services =>
            {
                services.AddSingleton(log);
                services.AddMessageHandler<RecordingHandler>(Topic);
                services.AddMessageHandler<RecordingHandler>(Topic, SubscriptionMode.Broadcast);
            });
        var broker = host.Services.GetRequiredService<InMemoryMessageBroker>();

        // 在工作单元里发布：消息先进发件箱表，由投递循环发给代理
        (await host.InvokeAsync(async ctx =>
        {
            Assert.IsType<OutboxPublisher>(ctx.Services.GetRequiredService<IMessagePublisher>());
            (await ctx.Services.GetRequiredService<IMessagePublisher>().PublishAsync(Topic, Envelope("outboxed"), ctx.CancellationToken)).ThrowIfFailure();
        })).ThrowIfFailure();

        // 投递循环把它发给了代理：竞争与广播各一份排在队列里，本节点不消费
        Assert.True(SpinWait.SpinUntil(() => broker.QueuedCount(Topic) == 2, TimeSpan.FromSeconds(10)), "The outbox loop must publish on a node without the worker role.");
        var row = await WaitDispatchedAsync(host);
        Assert.Equal(1, row.Attempts);
        Assert.Null(row.LastError);
        await Task.Delay(300);
        Assert.Empty(log.All);
        Assert.Equal(0, broker.DeliveredCount(Topic));
    }

    [Fact]
    public async Task WorkerNode_ConsumesAsBefore()
    {
        var log = new DeliveryLog();
        await using var host = await StartAsync(log, NodeRoles.Worker);
        var broker = host.Services.GetRequiredService<InMemoryMessageBroker>();

        Assert.True((await broker.PublishAsync(Topic, Envelope("1"), CancellationToken.None)).IsSuccess);

        await log.WaitAsync(static r => r.Delivery.Envelope.Id == "1", 2, TimeSpan.FromSeconds(10));
        // 处理器先记下投递，代理要等派发返回才计数：等计数到位，不能紧接着断言
        Assert.True(SpinWait.SpinUntil(() => broker.DeliveredCount(Topic) == 2, TimeSpan.FromSeconds(10)), "Both subscription modes must be delivered on a worker node.");
    }

    /// <summary>
    /// 等发件箱里唯一的一行记下投递时间
    /// </summary>
    /// <remarks>
    /// 投递循环先发布、再在同一轮的工作单元里写回投递时间；10 秒真实时间只是防止用例挂死的上限
    /// </remarks>
    private static async Task<OutboxMessage> WaitDispatchedAsync(TestHost host)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            OutboxMessage? row = null;
            (await host.InvokeAsync(async ctx =>
            {
                var rows = await ctx.Services.GetRequiredService<IRepository<OutboxMessage, Guid>>().ListAsync(EntityQuery.All<OutboxMessage>(), ctx.CancellationToken);
                row = Assert.Single(rows);
            })).ThrowIfFailure();
            if (row?.DispatchedAt is not null)
            {
                return row;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, "The outbox row was not marked as dispatched.");
            await Task.Delay(50);
        }
    }

    /// <summary>
    /// 启动只承担给定角色、竞争与广播各订阅一次测试主题的宿主
    /// </summary>
    /// <param name="log">处理器记下投递的日志</param>
    /// <param name="role">本节点唯一的角色</param>
    private static Task<TestHost> StartAsync(DeliveryLog log, string role)
        => TestHost.StartAsync(
            static b => b.UseFeature<InMemoryMessagingFeature>(),
            [new("XiHan:Hosting:Roles:0", role)],
            services =>
            {
                services.AddSingleton(log);
                services.AddMessageHandler<RecordingHandler>(Topic);
                services.AddMessageHandler<RecordingHandler>(Topic, SubscriptionMode.Broadcast);
            });
}
