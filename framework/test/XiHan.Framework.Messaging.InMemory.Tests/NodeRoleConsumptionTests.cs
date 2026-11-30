// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Messaging.Conformance;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.InMemory.Tests;

/// <summary>
/// 按节点角色消费消息
/// </summary>
/// <remarks>
/// 没有 worker 角色的节点不消费消息、发布照常（RFC-0009「投递」第 8 条，ADR-0370）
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
    public async Task WorkerNode_ConsumesAsBefore()
    {
        var log = new DeliveryLog();
        await using var host = await StartAsync(log, NodeRoles.Worker);
        var broker = host.Services.GetRequiredService<InMemoryMessageBroker>();

        Assert.True((await broker.PublishAsync(Topic, Envelope("1"), CancellationToken.None)).IsSuccess);

        await log.WaitAsync(static r => r.Delivery.Envelope.Id == "1", 2, TimeSpan.FromSeconds(10));
        Assert.Equal(2, broker.DeliveredCount(Topic));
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
