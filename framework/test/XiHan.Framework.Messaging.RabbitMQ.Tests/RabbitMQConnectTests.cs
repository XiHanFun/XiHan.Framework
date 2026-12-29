// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.RabbitMQ.Tests;

/// <summary>
/// 建立连接与发布通道：半途失败之后能重来，并发的首次发布只建一条连接
/// </summary>
/// <remarks>
/// 对打桩的连接与通道验证，不需要真实 RabbitMQ
/// </remarks>
public sealed class RabbitMQConnectTests
{
    /// <summary>
    /// 测试主题
    /// </summary>
    private const string Topic = "orders";

    [Fact]
    public async Task PublishAfterAFailedChannel_ConnectsAgain_AndClosesTheFirstConnection()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var (first, firstFake) = FakeRabbitConnection.Create();
        var (second, secondFake) = FakeRabbitConnection.Create();
        // 连接建好了，建发布通道时断开
        firstFake.OnChannel = static _ => throw new IOException("The connection was reset.");
        var connections = new Queue<IConnection>([first, second]);
        await using var broker = Broker(host, _ => Task.FromResult(connections.Dequeue()));

        var failure = await Assert.ThrowsAsync<FrameworkException>(() => broker.ConnectAsync(CancellationToken.None));
        Assert.Equal(MessagingErrors.BrokerUnavailable, failure.Code);
        Assert.False(broker.IsConnected);
        Assert.True(firstFake.Disposed);

        // 修复前连接字段已有值，不再重建，这里解引用空的发布通道
        var published = await broker.PublishAsync(Topic, Envelope("1"), CancellationToken.None);
        Assert.True(published.IsSuccess, published.ToString());
        Assert.Single(Assert.Single(secondFake.Channels).Published);
        Assert.False(secondFake.Disposed);
    }

    [Fact]
    public async Task ConcurrentFirstPublishes_ShareOneConnection()
    {
        await using var host = await TestHost.StartAsync(static _ => { });
        var (connection, fake) = FakeRabbitConnection.Create();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connects = 0;
        await using var broker = Broker(host, async _ =>
        {
            Interlocked.Increment(ref connects);
            await release.Task;
            return connection;
        });

        // 第一个发布正在连接时第二个发布到来：等同一条连接，不另建
        var first = broker.PublishAsync(Topic, Envelope("1"), CancellationToken.None).AsTask();
        var second = broker.PublishAsync(Topic, Envelope("2"), CancellationToken.None).AsTask();
        release.SetResult();

        Assert.All(await Task.WhenAll(first, second), static result => Assert.True(result.IsSuccess, result.ToString()));
        Assert.Equal(1, connects);
        Assert.Equal(2, Assert.Single(fake.Channels).Published.Count);
    }

    /// <summary>
    /// 来源 <c>/tests</c>、类型 <c>orders.placed</c> 的测试信封
    /// </summary>
    /// <param name="id">消息 ID</param>
    /// <returns>没有数据的信封</returns>
    private static MessageEnvelope Envelope(string id) => new() { Id = id, Source = "/tests", Type = "orders.placed" };

    /// <summary>
    /// 用给定的建连委托创建代理
    /// </summary>
    /// <param name="host">提供应用的测试宿主</param>
    /// <param name="connect">建立连接的委托</param>
    /// <returns>还没有连接的代理，由调用方释放</returns>
    private static RabbitMQMessageBroker Broker(TestHost host, Func<CancellationToken, Task<IConnection>> connect)
        => new(new RabbitMQMessagingOptions { Configuration = "amqp://localhost:5672" }, new MessagingOptions(), new MessagingInstance(new MessagingOptions()), host.App, NullLoggerFactory.Instance, connect);
}
