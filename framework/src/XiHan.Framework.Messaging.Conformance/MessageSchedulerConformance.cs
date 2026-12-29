// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace XiHan.Framework.Messaging.Conformance;

/// <summary>
/// <c>messaging.delayed@1</c> Provider 的一致性套件
/// </summary>
/// <remarks>
/// 出处：RFC-0009「延迟投递」与「一致性」，ADR-0366。继承并实现 <see cref="CreateFeature"/>，按 Provider 的性质覆写 <see cref="UsesHostClock"/>、<see cref="IsDurable"/> 与 <see cref="Capacity"/>，全部用例随之执行。
/// 实时的用例按系统时钟排期，以处理器收到的时刻核对不早投；判定到期只看宿主时钟的实现另跑推进与回拨宿主时钟的用例，不等真实时间
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class MessageSchedulerConformance
{
    /// <summary>
    /// 套件使用的主题
    /// </summary>
    public const string OrdersTopic = "conformance.delayed.orders";

    /// <summary>
    /// 套件里没人订阅的主题
    /// </summary>
    public const string UnsubscribedTopic = "conformance.delayed.unsubscribed";

    /// <summary>
    /// 宿主时钟用例的起点
    /// </summary>
    private static readonly DateTimeOffset _clockStart = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 等待投递的超时（不含排期的延迟）
    /// </summary>
    protected virtual TimeSpan DeliveryTimeout => TimeSpan.FromSeconds(10);

    /// <summary>
    /// 实时用例排到多久以后
    /// </summary>
    /// <remarks>
    /// 默认 2 秒：比各实现的最小档位与搬运周期都长，又不让用例太慢
    /// </remarks>
    protected virtual TimeSpan Delay => TimeSpan.FromSeconds(2);

    /// <summary>
    /// 远在用例之后的延迟
    /// </summary>
    /// <remarks>
    /// 只占排期、用例结束前不会到期
    /// </remarks>
    protected virtual TimeSpan FarDelay => TimeSpan.FromHours(1);

    /// <summary>
    /// 同一时刻到期的条数
    /// </summary>
    /// <remarks>
    /// 默认 250：多于 Redis 一次搬运的 100 条；内存实现覆写成多于它一次交给代理的 1000 条
    /// </remarks>
    protected virtual int BurstSize => 250;

    /// <summary>
    /// 判定到期是否只看宿主的时钟
    /// </summary>
    /// <remarks>
    /// 是（内存实现）时另跑推进与回拨宿主时钟的用例；Redis 用服务端时间、RabbitMQ 与 Kafka 的停留由代理计时，不跑
    /// </remarks>
    protected virtual bool UsesHostClock => false;

    /// <summary>
    /// 排期是否持久
    /// </summary>
    /// <remarks>
    /// 是时跑「停掉宿主、以同样的配置起新宿主之后照样投递」的用例
    /// </remarks>
    protected virtual bool IsDurable => false;

    /// <summary>
    /// 有容量上限的实现在 <see cref="CapacityConfiguration"/> 里配置的上限
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/>（默认）时不跑容量用例；上限要不小于 2
    /// </remarks>
    protected virtual int? Capacity => null;

    /// <summary>
    /// 容量用例另加的宿主配置
    /// </summary>
    /// <remarks>
    /// 把上限配成 <see cref="Capacity"/>；只用在容量用例上，别的用例照缺省的上限
    /// </remarks>
    protected virtual IEnumerable<KeyValuePair<string, string?>> CapacityConfiguration => [];

    /// <summary>
    /// 宿主配置
    /// </summary>
    /// <remarks>
    /// Provider 需要的连接与容量等在此提供；同一个用例里两次启动宿主用同样的配置
    /// </remarks>
    protected virtual IEnumerable<KeyValuePair<string, string?>> Configuration => [];

    /// <summary>
    /// 创建被测 Provider 的特性
    /// </summary>
    /// <remarks>
    /// 每次启动宿主调用一次
    /// </remarks>
    /// <returns>新建的特性实例</returns>
    protected abstract IFeature CreateFeature();

    /// <summary>
    /// 用例 1：批量排期逐项结果同序、等长，空集合与不合法的主题
    /// </summary>
    [Fact]
    public async Task ScheduleMany_ReturnsOneResultPerItemInOrder()
    {
        // 依次核对空集合、不合法的主题与正常批量；到期时刻定得很远，用例期间不会投递
        await using var host = await StartAsync(new DeliveryLog(), null).ConfigureAwait(false);
        var far = TimeProvider.System.GetUtcNow() + FarDelay;

        Assert.Empty(await ScheduleManyAsync(host, OrdersTopic, []).ConfigureAwait(false));

        var invalid = await ScheduleManyAsync(host, "Not A Topic", [Message("bad-1", far), Message("bad-2", far)]).ConfigureAwait(false);
        Assert.Equal(2, invalid.Count);
        Assert.All(invalid, static r => Assert.Equal(MessagingErrors.InvalidTopic, r.Error?.Code));

        var accepted = await ScheduleManyAsync(host, OrdersTopic, [Message("many-1", far), Message("many-2", far), Message("many-1", far)]).ConfigureAwait(false);
        Assert.Equal(3, accepted.Count);
        Assert.All(accepted, static r => Assert.True(r.IsSuccess, r.ToString()));
    }

    /// <summary>
    /// 用例 2：不早于最早投递时刻到达，信封完整
    /// </summary>
    [Fact]
    public async Task ScheduledMessage_ArrivesIntact_NotBeforeItsTime()
    {
        // 排期一条各种属性都带上的信封，核对到达时刻不早于约定、内容完整
        var log = new DeliveryLog();
        await using var host = await StartAsync(log, null).ConfigureAwait(false);
        var notBefore = TimeProvider.System.GetUtcNow() + Delay;
        var envelope = Envelope("late-1") with
        {
            Subject = "order/42",
            DataSchema = "https://example.com/schemas/order.json",
            Data = Encoding.UTF8.GetBytes("{\"orderId\":42}"),
            Extensions = new Dictionary<string, string>(StringComparer.Ordinal) { ["region"] = "cn" },
        };

        (await ScheduleAsync(host, OrdersTopic, new ScheduledMessage(envelope, notBefore)).ConfigureAwait(false)).ThrowIfFailure();

        var received = Assert.Single(await log.WaitAsync(static r => r.Delivery.Envelope.Id == "late-1", 1, Delay + DeliveryTimeout).ConfigureAwait(false));
        Assert.True(received.ReceivedAt >= notBefore, $"Delivered at {received.ReceivedAt:O}, before its time {notBefore:O}.");
        Assert.Equal(OrdersTopic, received.Delivery.Topic);
        Assert.Equal(1, received.Delivery.Attempt);
        Assert.Equal("order/42", received.Delivery.Envelope.Subject);
        Assert.Equal("https://example.com/schemas/order.json", received.Delivery.Envelope.DataSchema);
        Assert.Equal("{\"orderId\":42}", Encoding.UTF8.GetString(received.Delivery.Envelope.Data.Span));
        Assert.Equal("cn", received.Delivery.Envelope.Extensions["region"]);
    }

    /// <summary>
    /// 用例 3：最早投递时刻已经过去的尽快投递
    /// </summary>
    [Fact]
    public async Task NotBeforeInThePast_IsDeliveredPromptly()
    {
        var log = new DeliveryLog();
        await using var host = await StartAsync(log, null).ConfigureAwait(false);

        (await ScheduleAsync(host, OrdersTopic, Message("past-1", TimeProvider.System.GetUtcNow() - TimeSpan.FromMinutes(1))).ConfigureAwait(false)).ThrowIfFailure();

        Assert.NotEmpty(await log.WaitAsync(static r => r.Delivery.Envelope.Id == "past-1", 1, DeliveryTimeout).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 4：同一时刻大量到期的全部投递
    /// </summary>
    /// <remarks>
    /// 条数多于实现一次搬运或交给代理的条数，要分几批才发得完
    /// </remarks>
    [Fact]
    public async Task ManyMessagesDueTogether_AreAllDelivered()
    {
        var log = new DeliveryLog();
        await using var host = await StartAsync(log, null).ConfigureAwait(false);
        var notBefore = TimeProvider.System.GetUtcNow() + TimeSpan.FromSeconds(1);
        var ids = Enumerable.Range(0, BurstSize).Select(static i => $"burst-{i:D4}").ToList();

        var results = await ScheduleManyAsync(host, OrdersTopic, [.. ids.Select(id => Message(id, notBefore))]).ConfigureAwait(false);
        Assert.All(results, static r => Assert.True(r.IsSuccess, r.ToString()));

        await WaitForIdsAsync(log, ids, Delay + DeliveryTimeout + DeliveryTimeout).ConfigureAwait(false);
    }

    /// <summary>
    /// 用例 5：排到没人订阅的主题照常成功
    /// </summary>
    /// <remarks>
    /// 到期时与发布一样：没有订阅者的主题丢弃（Kafka 照常写进主题）
    /// </remarks>
    [Fact]
    public async Task UnsubscribedTopic_IsAccepted()
    {
        await using var host = await StartAsync(new DeliveryLog(), null).ConfigureAwait(false);
        var now = TimeProvider.System.GetUtcNow();

        var results = await ScheduleManyAsync(host, UnsubscribedTopic, [Message("nobody-1", now), Message("nobody-2", now + Delay)]).ConfigureAwait(false);

        Assert.All(results, static r => Assert.True(r.IsSuccess, r.ToString()));
    }

    /// <summary>
    /// 用例 6：持久的排期在宿主重启之后照样投递
    /// </summary>
    /// <remarks>
    /// 排期之后、到期之前停掉宿主，以同样的配置起新宿主；停掉之前就已经到了的也算没丢
    /// </remarks>
    [Fact]
    public async Task ScheduledMessages_SurviveARestart()
    {
        Assert.SkipUnless(IsDurable, "The provider under test keeps its schedules in memory.");
        var first = new DeliveryLog();
        await using (var host = await StartAsync(first, null).ConfigureAwait(false))
        {
            (await ScheduleAsync(host, OrdersTopic, Message("durable-1", TimeProvider.System.GetUtcNow() + Delay + Delay)).ConfigureAwait(false)).ThrowIfFailure();
        }

        var second = new DeliveryLog();
        await using var again = await StartAsync(second, null).ConfigureAwait(false);
        // 停掉第一个宿主之前已经投递的不算丢；没投递的必须由新宿主投递
        if (!first.All.Any(static r => r.Delivery.Envelope.Id == "durable-1"))
        {
            Assert.NotEmpty(await second.WaitAsync(static r => r.Delivery.Envelope.Id == "durable-1", 1, Delay + Delay + DeliveryTimeout).ConfigureAwait(false));
        }
    }

    /// <summary>
    /// 用例 7：排满时整批失败，已排的照常投递，到了之后又有空位
    /// </summary>
    [Fact]
    public async Task FullSchedule_RejectsTheWholeBatch_AndKeepsWhatIsScheduled()
    {
        Assert.SkipUnless(Capacity is >= 2, "The provider under test has no schedule capacity.");
        var capacity = Capacity!.Value;
        var log = new DeliveryLog();
        await using var host = await StartAsync(log, null, CapacityConfiguration).ConfigureAwait(false);
        var now = TimeProvider.System.GetUtcNow();
        List<ScheduledMessage> fill = [.. Enumerable.Range(0, capacity - 1).Select(i => Message($"fill-{i}", now + FarDelay)), Message("soon-1", now + Delay)];
        Assert.All(await ScheduleManyAsync(host, OrdersTopic, fill).ConfigureAwait(false), static r => Assert.True(r.IsSuccess, r.ToString()));

        // 一批里只要有一条装不下，整批都不放：逐项同一个错误
        var over = await ScheduleManyAsync(host, OrdersTopic, [Message("over-1", now + FarDelay), Message("over-2", now + FarDelay)]).ConfigureAwait(false);
        Assert.Equal(2, over.Count);
        Assert.All(over, static r => Assert.Equal(MessagingErrors.ScheduleFull, r.Error?.Code));
        Assert.Equal(MessagingErrors.ScheduleFull, (await ScheduleAsync(host, OrdersTopic, Message("over-3", now + FarDelay)).ConfigureAwait(false)).Error?.Code);

        // 已排的不受影响：到期照常投递，投递之后空出一个位置
        Assert.NotEmpty(await log.WaitAsync(static r => r.Delivery.Envelope.Id == "soon-1", 1, Delay + DeliveryTimeout).ConfigureAwait(false));
        var stopwatch = Stopwatch.StartNew();
        Result again;
        while (!(again = await ScheduleAsync(host, OrdersTopic, Message("after-1", now + FarDelay)).ConfigureAwait(false)).IsSuccess && stopwatch.Elapsed < DeliveryTimeout)
        {
            await Task.Delay(50).ConfigureAwait(false);
        }

        Assert.True(again.IsSuccess, again.ToString());
        Assert.DoesNotContain(log.All, static r => r.Delivery.Envelope.Id.StartsWith("over-", StringComparison.Ordinal));
    }

    /// <summary>
    /// 用例 8：宿主时钟到了最早投递时刻才投递
    /// </summary>
    [Fact]
    public async Task HostClock_DeliversOnlyOnceItReachesNotBefore()
    {
        Assert.SkipUnless(UsesHostClock, "The provider under test does not decide due times by the host clock.");
        var clock = new RewindableTimeProvider(_clockStart);
        var log = new DeliveryLog();
        await using var host = await StartAsync(log, clock).ConfigureAwait(false);

        (await ScheduleAsync(host, OrdersTopic, Message("clock-1", _clockStart.AddSeconds(10))).ConfigureAwait(false)).ThrowIfFailure();

        // 差一毫秒不到期：计时器到点也不发出
        clock.Advance(TimeSpan.FromSeconds(10) - TimeSpan.FromMilliseconds(1));
        await Task.Delay(200).ConfigureAwait(false);
        Assert.DoesNotContain(log.All, static r => r.Delivery.Envelope.Id == "clock-1");

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Single(await log.WaitAsync(static r => r.Delivery.Envelope.Id == "clock-1", 1, DeliveryTimeout).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 9：宿主时钟回拨之后不提前投递
    /// </summary>
    /// <remarks>
    /// 回拨 1 小时：计时器按原来的间隔到点，此刻的时钟还没到最早投递时刻，不发出；时钟再走过这 1 小时才投递
    /// </remarks>
    [Fact]
    public async Task HostClockTurnedBack_DoesNotDeliverEarly()
    {
        // 由代理自己计时的 Provider 不适用这个用例
        Assert.SkipUnless(UsesHostClock, "The provider under test does not decide due times by the host clock.");
        var clock = new RewindableTimeProvider(_clockStart);
        var log = new DeliveryLog();
        await using var host = await StartAsync(log, clock).ConfigureAwait(false);

        (await ScheduleAsync(host, OrdersTopic, Message("rewound-1", _clockStart.AddSeconds(10))).ConfigureAwait(false)).ThrowIfFailure();
        // 先回拨 1 小时再走 10 秒：计时器到点了，可此刻的时钟离约定还差 1 小时，不能发出
        clock.Rewind(TimeSpan.FromHours(1));
        clock.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(200).ConfigureAwait(false);
        Assert.DoesNotContain(log.All, static r => r.Delivery.Envelope.Id == "rewound-1");

        // 走到只差 1 秒：仍然不能发出
        clock.Advance(TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(59));
        await Task.Delay(200).ConfigureAwait(false);
        Assert.DoesNotContain(log.All, static r => r.Delivery.Envelope.Id == "rewound-1");

        // 走过最后 1 秒：到期，投递且只投递一次
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Single(await log.WaitAsync(static r => r.Delivery.Envelope.Id == "rewound-1", 1, DeliveryTimeout).ConfigureAwait(false));
    }

    /// <summary>
    /// 装配并启动宿主：被测特性、<see cref="OrdersTopic"/> 的竞争订阅与给定的宿主时钟
    /// </summary>
    /// <param name="log">到达日志</param>
    /// <param name="clock">宿主时钟；为 <see langword="null"/> 时用缺省的系统时钟</param>
    /// <returns>已启动的宿主，由调用方释放</returns>
    protected Task<TestHost> StartAsync(DeliveryLog log, TimeProvider? clock) => StartAsync(log, clock, []);

    /// <summary>
    /// 装配并启动宿主，在 <see cref="Configuration"/> 之后另加配置
    /// </summary>
    /// <param name="log">到达日志</param>
    /// <param name="clock">宿主时钟；为 <see langword="null"/> 时用缺省的系统时钟</param>
    /// <param name="extra">另加的配置，同名的键覆盖 <see cref="Configuration"/></param>
    /// <returns>已启动的宿主，由调用方释放</returns>
    protected Task<TestHost> StartAsync(DeliveryLog log, TimeProvider? clock, IEnumerable<KeyValuePair<string, string?>> extra)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(extra);
        return TestHost.StartAsync(
            builder => builder.UseFeature(CreateFeature()),
            [.. Configuration, .. extra],
            services =>
            {
                services.AddSingleton(log);
                services.AddMessageHandler<RecordingHandler>(OrdersTopic, SubscriptionMode.Competing);
                // 给了时钟才替换宿主的时间源
                if (clock is not null)
                {
                    services.AddSingleton(clock);
                }
            });
    }

    /// <summary>
    /// 在新作用域内排期一条
    /// </summary>
    /// <param name="host">已启动的宿主</param>
    /// <param name="topic">主题</param>
    /// <param name="message">要排期的消息</param>
    /// <returns>排期结果</returns>
    protected static async Task<Result> ScheduleAsync(TestHost host, string topic, ScheduledMessage message)
    {
        ArgumentNullException.ThrowIfNull(host);
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageScheduler>().ScheduleAsync(topic, message, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// 在新作用域内批量排期
    /// </summary>
    /// <param name="host">已启动的宿主</param>
    /// <param name="topic">主题</param>
    /// <param name="messages">要排期的消息</param>
    /// <returns>与 <paramref name="messages"/> 同序、等长的逐项结果</returns>
    protected static async Task<IReadOnlyList<Result>> ScheduleManyAsync(TestHost host, string topic, IReadOnlyList<ScheduledMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(host);
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageScheduler>().ScheduleManyAsync(topic, messages, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// 等到每个给定 ID 都至少到达一次
    /// </summary>
    /// <remarks>
    /// 至少一次：同一个 ID 到达多次不算多；每 50 毫秒看一次，超时抛出 <see cref="TimeoutException"/>
    /// </remarks>
    /// <param name="log">到达日志</param>
    /// <param name="ids">要等的事件 ID</param>
    /// <param name="timeout">最长等多久</param>
    protected static async Task WaitForIdsAsync(DeliveryLog log, IReadOnlyCollection<string> ids, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(ids);
        var stopwatch = Stopwatch.StartNew();
        // 反复看已经到达的 ID，直到等齐或超时
        while (true)
        {
            var arrived = log.All.Select(static r => r.Delivery.Envelope.Id).Where(ids.Contains).ToHashSet(StringComparer.Ordinal);
            // 去重后的个数够了即等齐，重复到达不影响
            if (arrived.Count == ids.Count)
            {
                return;
            }

            // 超时：抛出并带上到了几个
            if (stopwatch.Elapsed >= timeout)
            {
                throw new TimeoutException($"Only {arrived.Count} of {ids.Count} scheduled messages arrived within {timeout}.");
            }

            await Task.Delay(50).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 套件信封
    /// </summary>
    /// <param name="id">事件 ID</param>
    /// <returns>只带必填属性的信封</returns>
    protected static MessageEnvelope Envelope(string id) => new() { Id = id, Source = "/conformance", Type = "conformance.delayed" };

    /// <summary>
    /// 套件的排期消息
    /// </summary>
    /// <param name="id">事件 ID</param>
    /// <param name="notBefore">最早投递时刻</param>
    /// <returns>可以直接排期的消息</returns>
    protected static ScheduledMessage Message(string id, DateTimeOffset notBefore) => new(Envelope(id), notBefore);
}
