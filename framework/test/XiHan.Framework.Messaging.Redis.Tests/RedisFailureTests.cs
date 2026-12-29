// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Messaging.Redis.Tests;

/// <summary>
/// 客户端异常的归类：操作失败抛出 <c>MESSAGING_UNAVAILABLE_001</c>
/// </summary>
/// <remarks>
/// <see cref="RedisCommandException"/> 不继承 <see cref="RedisException"/>：主从切换后连着只读副本时客户端抛的就是它。不需要 Redis
/// </remarks>
public sealed class RedisFailureTests
{
    /// <summary>
    /// 测试主题
    /// </summary>
    private const string Topic = "orders";

    /// <summary>
    /// 代理发往 Redis 的调用，按方法名取用
    /// </summary>
    private static readonly Dictionary<string, Func<RedisMessageBroker, Task>> _calls = new(StringComparer.Ordinal)
    {
        [nameof(RedisMessageBroker.PublishAsync)] = static async broker => await broker.PublishAsync(Topic, Envelope(), CancellationToken.None),
        [nameof(RedisMessageBroker.ScheduleAsync)] = static async broker => await broker.ScheduleAsync(Topic, new ScheduledMessage(Envelope(), DateTimeOffset.UnixEpoch), CancellationToken.None),
        [nameof(RedisMessageBroker.StartAsync)] = static async broker => await broker.StartAsync([new MessageSubscription(Topic, SubscriptionMode.Competing)], Succeed, CancellationToken.None),
    };

    /// <summary>
    /// 全部调用的名字
    /// </summary>
    public static TheoryData<string> Calls => [.. _calls.Keys];

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task CommandRefusedByTheClient_ReportsBrokerUnavailable(string call)
    {
        var refused = new RedisCommandException("Command cannot be issued to a replica: XADD");
        await using var host = await TestHost.StartAsync(static _ => { });
        var (database, fake) = FakeRedisDatabase.Create();
        fake.Failure = refused;
        await using var broker = Broker(host, _ => Task.FromResult(FakeRedisConnection.Create(database)));

        var exception = await Assert.ThrowsAsync<FrameworkException>(() => _calls[call](broker));

        Assert.Equal(MessagingErrors.BrokerUnavailable, exception.Code);
        Assert.Same(refused, exception.InnerException);
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task ProgrammingErrors_AreNotDisguisedAsBrokerUnavailable(string call)
    {
        var wrong = new ArgumentException("The argument is wrong.");
        await using var host = await TestHost.StartAsync(static _ => { });
        var (database, fake) = FakeRedisDatabase.Create();
        await using var broker = Broker(host, _ => Task.FromResult(FakeRedisConnection.Create(database)));
        await broker.ConnectAsync(CancellationToken.None);
        fake.Failure = wrong;

        var exception = await Assert.ThrowsAsync<ArgumentException>(() => _calls[call](broker));

        Assert.Same(wrong, exception);
    }

    [Fact]
    public async Task ConnectingRefusedByTheClient_ReportsBrokerUnavailable()
    {
        var refused = new RedisCommandException("This operation has been disabled in the command-map and cannot be used: ECHO");
        await using var host = await TestHost.StartAsync(static _ => { });
        await using var broker = Broker(host, _ => Task.FromException<IConnectionMultiplexer>(refused));

        var exception = await Assert.ThrowsAsync<FrameworkException>(() => broker.ConnectAsync(CancellationToken.None));

        Assert.Equal(MessagingErrors.BrokerUnavailable, exception.Code);
        Assert.Same(refused, exception.InnerException);
    }

    [Fact]
    public async Task CleanupRefusedByTheClient_DoesNotFailTheStop()
    {
        var refused = new RedisCommandException("Command cannot be issued to a replica: XGROUP");
        await using var host = await TestHost.StartAsync(static _ => { });
        using var logs = new LogCapture();
        var (database, fake) = FakeRedisDatabase.Create();
        await using var broker = Broker(host, _ => Task.FromResult(FakeRedisConnection.Create(database)), logs);
        await _calls[nameof(RedisMessageBroker.StartAsync)](broker);

        // 停止期间主从切换：消费循环照常退出，清理组与消费者失败只记日志
        fake.Failure = refused;
        await broker.StopAsync(CancellationToken.None);

        Assert.Contains(logs.Entries, entry => entry.Message.StartsWith("Removing this instance", StringComparison.Ordinal) && ReferenceEquals(entry.Exception, refused));
    }

    /// <summary>
    /// 建一个代理，连接由给定的委托建立
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="connect">建立连接的委托</param>
    /// <param name="logs">收日志的工厂；为 <see langword="null"/> 时不收</param>
    /// <returns>代理</returns>
    private static RedisMessageBroker Broker(TestHost host, Func<CancellationToken, Task<IConnectionMultiplexer>> connect, ILoggerFactory? logs = null)
    {
        var messaging = new MessagingOptions();
        return new RedisMessageBroker(new RedisMessagingOptions { Configuration = "unused:6379" }, messaging, new MessagingInstance(messaging), host.App, TimeProvider.System, logs ?? NullLoggerFactory.Instance, connect);
    }

    /// <summary>
    /// 一个测试信封
    /// </summary>
    /// <returns>信封</returns>
    private static MessageEnvelope Envelope() => new() { Id = "1", Source = "/tests", Type = "orders.placed" };

    /// <summary>
    /// 总是成功的处理
    /// </summary>
    /// <param name="delivery">投递</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功</returns>
    private static ValueTask<Result> Succeed(MessageDelivery delivery, CancellationToken cancellationToken) => ValueTask.FromResult(Result.Success());
}
