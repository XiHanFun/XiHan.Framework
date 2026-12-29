// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Outbox;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Persistence.Abstractions.Identifiers;
using XiHan.Framework.Persistence.Abstractions.Queries;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using Xunit;

namespace XiHan.Framework.Messaging.Conformance;

/// <summary>
/// 发件箱投递循环在持久化 Provider 上的一致性套件
/// </summary>
/// <remarks>
/// 出处：RFC-0009「发件箱」与「延迟投递」，ADR-0064、ADR-0108、ADR-0272、ADR-0366。继承并实现 <see cref="CreateFeature"/>（提供 <c>persistence.relational@1</c> 的持久化特性），全部用例随之执行；内存持久化与数据库 Provider 跑同一套用例，行为一致。套件登记 <see cref="OutboxMessage"/> 的仓储与可推进的时钟，用脚本代理逐轮调用 <see cref="OutboxDispatcher.RunOnceAsync"/>：不装配发件箱特性、不起后台循环、不等真实时间。行按载荷里的事件 ID 区分；每条行单独写入、写入之间推进时钟，创建时间各不相同，投递顺序在任何数据库上都确定
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class OutboxConformance
{
    /// <summary>
    /// 套件使用的主题
    /// </summary>
    public const string OrdersTopic = "conformance.outbox.orders";

    /// <summary>
    /// 套件使用的第二个主题
    /// </summary>
    public const string ShipmentsTopic = "conformance.outbox.shipments";

    /// <summary>
    /// 时钟起点
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 11, 3, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 宿主配置
    /// </summary>
    /// <remarks>
    /// Provider 需要的连接与建表开关在此提供
    /// </remarks>
    protected virtual IEnumerable<KeyValuePair<string, string?>> Configuration => [];

    /// <summary>
    /// 创建被测持久化 Provider 的特性
    /// </summary>
    /// <remarks>
    /// 每个用例调用一次
    /// </remarks>
    /// <returns>新建的特性实例</returns>
    protected abstract IFeature CreateFeature();

    /// <summary>
    /// 用例 1：一直抛出的消息按退避进死信，同批的其他消息照常发出
    /// </summary>
    /// <remarks>
    /// 代理对某条消息一直抛出：每次计一次尝试、按退避推后、到上限进死信。毒消息与两条好消息同一主题、同一批：首次按主题整批发布，整批抛出时这一批每条各计一次尝试，本轮余下的（另一个主题）留到下一轮；重试逐条单独发布，毒消息之外的随即发出
    /// </remarks>
    [Fact]
    public async Task ThrowingMessage_IsRetriedWithBackoff_AndDeadLettered_WithoutHoldingBackOthers()
    {
        var clock = new FakeTimeProvider(_start);
        await using var host = await StartAsync(clock).ConfigureAwait(false);
        await SeedAsync(host, clock, OrdersTopic, "ok-1").ConfigureAwait(false);
        await SeedAsync(host, clock, OrdersTopic, "poison").ConfigureAwait(false);
        await SeedAsync(host, clock, OrdersTopic, "ok-2").ConfigureAwait(false);
        await SeedAsync(host, clock, ShipmentsTopic, "shipped").ConfigureAwait(false);
        var broker = new ScriptedOutboxBroker(static (_, envelopes) => envelopes.Any(static e => e.Id == "poison")
            ? throw new FrameworkException(MessagingErrors.BrokerUnavailable, "The scripted broker cannot publish 'poison'.")
            : ScriptedOutboxBroker.Succeeded(envelopes));
        var dispatcher = Dispatcher(host, broker, clock, new OutboxOptions { BatchSize = 10, MaxAttempts = 3, RetryDelay = TimeSpan.FromSeconds(10), MaxRetryDelay = TimeSpan.FromSeconds(15), DispatchedRetention = TimeSpan.FromHours(1) });
        var t0 = clock.GetUtcNow();

        // 第 1 轮：订单主题整批抛出，三条各计一次尝试并退避 10 秒；本轮不再发布，发货主题留到下一轮、不计尝试
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        var rows = await RowsAsync(host).ConfigureAwait(false);
        foreach (var id in (string[])["ok-1", "poison", "ok-2"])
        {
            Assert.Equal(1, rows[id].Attempts);
            Assert.Equal(t0.AddSeconds(10), rows[id].NextAttemptAt);
            Assert.Null(rows[id].DispatchedAt);
            Assert.Null(rows[id].DeadLetteredAt);
            Assert.Equal(MessagingErrors.BrokerUnavailable, ErrorCodeOf(rows[id]));
        }

        Assert.Equal(0, rows["shipped"].Attempts);
        Assert.Null(rows["shipped"].DispatchedAt);

        // 第 2 轮（时钟未动）：退避中的不占批次，发货主题照常发出
        Assert.Equal(1, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.Equal(t0, rows["shipped"].DispatchedAt);

        // 退避到期：重试逐条发布，排在毒消息前面的发出，毒消息再次抛出（第 2 次，退避翻倍后受上限 15 秒约束），本轮余下的留到下一轮
        clock.Advance(TimeSpan.FromSeconds(10));
        var t1 = clock.GetUtcNow();
        Assert.Equal(1, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.Equal(t1, rows["ok-1"].DispatchedAt);
        Assert.Null(rows["ok-1"].LastError);
        Assert.Equal(2, rows["poison"].Attempts);
        Assert.Equal(t1.AddSeconds(15), rows["poison"].NextAttemptAt);
        Assert.Null(rows["ok-2"].DispatchedAt);
        Assert.Equal(1, rows["ok-2"].Attempts);

        // 同一时刻的下一轮：毒消息在退避中，同批剩下的那条照常发出；再下一轮没有可投递的
        Assert.Equal(1, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.Equal(t1, rows["ok-2"].DispatchedAt);
        Assert.Equal(2, rows["ok-2"].Attempts);

        // 第 3 次仍抛出即用尽：进死信，此后不再发布
        clock.Advance(TimeSpan.FromSeconds(15));
        var t2 = clock.GetUtcNow();
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.Equal(3, rows["poison"].Attempts);
        Assert.Equal(t2, rows["poison"].DeadLetteredAt);
        Assert.Null(rows["poison"].DispatchedAt);
        Assert.Equal(MessagingErrors.BrokerUnavailable, ErrorCodeOf(rows["poison"]));
        Assert.Contains("cannot publish 'poison'", rows["poison"].LastError, StringComparison.Ordinal);
        Assert.Equal(["ok-1,poison,ok-2", "shipped", "ok-1", "poison", "ok-2", "poison"], broker.Calls);
    }

    /// <summary>
    /// 用例 2：代理返回失败与代理抛出遵循同一套尝试上限、退避与死信规则
    /// </summary>
    /// <remarks>
    /// 一条一直被拒（失败结果），一条一直抛出，两条的尝试次数、下一次投递时间与进死信的时间逐轮相同，失败原因都带错误码
    /// </remarks>
    [Fact]
    public async Task FailedAndThrownPublishes_FollowTheSameRetryRules()
    {
        // 两条消息走两条失败的路：一条由代理返回失败，一条由代理抛出
        var clock = new FakeTimeProvider(_start);
        await using var host = await StartAsync(clock).ConfigureAwait(false);
        await SeedAsync(host, clock, OrdersTopic, "nacked").ConfigureAwait(false);
        await SeedAsync(host, clock, ShipmentsTopic, "thrown").ConfigureAwait(false);
        var broker = new ScriptedOutboxBroker(static (topic, envelopes) => topic == OrdersTopic
            ? [.. envelopes.Select(static _ => Result.Failure(Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", "nacked")))))]
            : throw new FrameworkException(MessagingErrors.BrokerUnavailable, "The scripted broker threw."));
        var dispatcher = Dispatcher(host, broker, clock, new OutboxOptions { MaxAttempts = 3, RetryDelay = TimeSpan.FromSeconds(10), MaxRetryDelay = TimeSpan.FromSeconds(15) });
        var t0 = clock.GetUtcNow();

        // 第 1 次失败：退避 10 秒
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        await AssertSameStateAsync(host, attempts: 1, nextAttemptAt: t0.AddSeconds(10), deadLetteredAt: null).ConfigureAwait(false);

        // 第 2 次失败：退避翻倍成 20 秒，被上限压到 15 秒
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        await AssertSameStateAsync(host, attempts: 2, nextAttemptAt: t0.AddSeconds(25), deadLetteredAt: null).ConfigureAwait(false);

        // 第 3 次用尽次数：进死信，再过多久都不再尝试
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        await AssertSameStateAsync(host, attempts: 3, nextAttemptAt: t0.AddSeconds(25), deadLetteredAt: t0.AddSeconds(25)).ConfigureAwait(false);
        Assert.Equal(["nacked", "thrown", "nacked", "thrown", "nacked", "thrown"], broker.Calls);
    }

    /// <summary>
    /// 用例 3：调用方取消让本轮回滚，不计尝试、不进死信
    /// </summary>
    /// <remarks>
    /// 取消即宿主停止。之后照常投递，本轮已发出的再发一次（至少一次）
    /// </remarks>
    [Fact]
    public async Task Cancellation_RollsTheRoundBack_WithoutCountingAttempts()
    {
        var clock = new FakeTimeProvider(_start);
        await using var host = await StartAsync(clock).ConfigureAwait(false);
        await SeedAsync(host, clock, OrdersTopic, "first").ConfigureAwait(false);
        await SeedAsync(host, clock, ShipmentsTopic, "second").ConfigureAwait(false);
        using var stopping = new CancellationTokenSource();
        var broker = new ScriptedOutboxBroker((topic, envelopes) =>
        {
            // 第一个主题发布成功，第二个主题触发取消
            if (topic == OrdersTopic)
            {
                return ScriptedOutboxBroker.Succeeded(envelopes);
            }

            // 发到第二个主题时宿主开始停止
            stopping.Cancel();
            throw new OperationCanceledException(stopping.Token);
        });
        var dispatcher = Dispatcher(host, broker, clock, new OutboxOptions { MaxAttempts = 1 });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.RunOnceAsync(stopping.Token)).ConfigureAwait(false);
        var rows = await RowsAsync(host).ConfigureAwait(false);
        // 整轮已经回滚：两条都没有计尝试、没有投递时间，也没有进死信
        foreach (var row in rows.Values)
        {
            Assert.Equal(0, row.Attempts);
            Assert.Null(row.DispatchedAt);
            Assert.Null(row.DeadLetteredAt);
            Assert.Null(row.LastError);
        }

        // MaxAttempts = 1 也没有被取消用掉：恢复后两条都发出，第一条是第二次发出
        broker.Respond = static (_, envelopes) => ScriptedOutboxBroker.Succeeded(envelopes);
        Assert.Equal(2, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.All(rows.Values, static row => Assert.Equal(1, row.Attempts));
        Assert.All(rows.Values, row => Assert.Equal(clock.GetUtcNow(), row.DispatchedAt));
        Assert.Equal(["first", "second", "first", "second"], broker.Calls);
    }

    /// <summary>
    /// 用例 4：不是调用方取消引起的取消异常是一次失败的尝试
    /// </summary>
    /// <remarks>
    /// 代理客户端自己的超时也以 <see cref="OperationCanceledException"/> 抛出，令牌没有取消，按失败计入、退避、到上限进死信
    /// </remarks>
    [Fact]
    public async Task OperationCanceled_NotRequestedByTheCaller_CountsAsAFailedAttempt()
    {
        // 令牌没有取消，取消异常是代理自己抛出的：应当按普通失败计入
        var clock = new FakeTimeProvider(_start);
        await using var host = await StartAsync(clock).ConfigureAwait(false);
        await SeedAsync(host, clock, OrdersTopic, "timed-out").ConfigureAwait(false);
        var broker = new ScriptedOutboxBroker(static (_, _) => throw new OperationCanceledException("The scripted broker timed out."));
        var dispatcher = Dispatcher(host, broker, clock, new OutboxOptions { MaxAttempts = 2, RetryDelay = TimeSpan.FromSeconds(5) });
        var t0 = clock.GetUtcNow();

        // 第 1 次失败：退避 5 秒，失败原因带代理不可用的错误码
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        var row = (await RowsAsync(host).ConfigureAwait(false))["timed-out"];
        Assert.Equal(1, row.Attempts);
        Assert.Equal(t0.AddSeconds(5), row.NextAttemptAt);
        Assert.Equal(MessagingErrors.BrokerUnavailable, ErrorCodeOf(row));

        // 第 2 次失败：到了上限，进死信
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        row = (await RowsAsync(host).ConfigureAwait(false))["timed-out"];
        Assert.Equal(2, row.Attempts);
        Assert.Equal(clock.GetUtcNow(), row.DeadLetteredAt);
    }

    /// <summary>
    /// 用例 5：死信行重投后回到待投递并照常发出，逐项结果与入参同序
    /// </summary>
    /// <remarks>
    /// <see cref="OutboxDeadLetters.RedriveManyAsync"/> 在被测 Provider 上：死信行的进死信时间写回空值、下一次投递时间设为现在、尝试次数归零，失败原因留着；不存在的行、不在死信里的行与重复的标识各有各的结果；空集合返回空列表（RFC-0009「发件箱」，ADR-0272）
    /// </remarks>
    [Fact]
    public async Task DeadLetteredRows_AreRedriven_PerItemInOrder_AndDispatchedOnTheNextRound()
    {
        var clock = new FakeTimeProvider(_start);
        await using var host = await StartAsync(clock).ConfigureAwait(false);
        await SeedAsync(host, clock, OrdersTopic, "dead").ConfigureAwait(false);
        await SeedAsync(host, clock, ShipmentsTopic, "alive").ConfigureAwait(false);
        var broker = new ScriptedOutboxBroker(static (topic, envelopes) => topic == OrdersTopic
            ? [.. envelopes.Select(static _ => Result.Failure(Error.Unavailable(MessagingErrors.BrokerUnavailable, MessagingMessages.BrokerUnavailable, MessageArguments.Of(("reason", "nacked")))))]
            : ScriptedOutboxBroker.Succeeded(envelopes));
        var options = new OutboxOptions { MaxAttempts = 1 };
        var dispatcher = Dispatcher(host, broker, clock, options);
        var t0 = clock.GetUtcNow();

        // 上限为 1：订单主题那条首次失败就进死信，发货主题那条照常发出
        Assert.Equal(1, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        var rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.Equal(t0, rows["dead"].DeadLetteredAt);
        Assert.Equal(t0, rows["alive"].DispatchedAt);

        // 代理恢复后重投：死信行成功；不存在的行、已经投递的行与重复的标识各有各的错误码，顺序与入参相同
        broker.Respond = static (_, envelopes) => ScriptedOutboxBroker.Succeeded(envelopes);
        clock.Advance(TimeSpan.FromMinutes(1));
        var t1 = clock.GetUtcNow();
        var deadLetters = new OutboxDeadLetters(host.Services, options, clock, NullLoggerFactory.Instance);
        var missing = Guid.CreateVersion7();
        var results = await deadLetters.RedriveManyAsync([rows["dead"].Id, missing, rows["alive"].Id, rows["dead"].Id], CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(
            [null, MessagingErrors.OutboxMessageNotFound, MessagingErrors.OutboxNotDeadLettered, MessagingErrors.OutboxNotDeadLettered],
            results.Select(static r => r.Error?.Code));

        rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.Null(rows["dead"].DeadLetteredAt);
        Assert.Null(rows["dead"].DispatchedAt);
        Assert.Equal(t1, rows["dead"].NextAttemptAt);
        Assert.Equal(0, rows["dead"].Attempts);
        Assert.Equal(MessagingErrors.BrokerUnavailable, ErrorCodeOf(rows["dead"]));
        Assert.Equal(t0, rows["alive"].DispatchedAt);
        Assert.Equal(1, rows["alive"].Attempts);

        // 下一轮照常发出：尝试次数从头算，成功后失败原因清空
        Assert.Equal(1, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.Equal(t1, rows["dead"].DispatchedAt);
        Assert.Equal(1, rows["dead"].Attempts);
        Assert.Null(rows["dead"].LastError);
        Assert.Equal(["dead", "alive", "dead"], broker.Calls);

        Assert.Empty(await deadLetters.RedriveManyAsync([], CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 6：工作单元内排期写进发件箱，到期之前不发布，到期之后按主题成批发布
    /// </summary>
    /// <remarks>
    /// 行的 <see cref="OutboxMessage.NotBefore"/> 与 <see cref="OutboxMessage.NextAttemptAt"/> 是给定的最早投递时刻，已经过去的按写入时刻记；排期不交给 Provider（ADR-0366）
    /// </remarks>
    [Fact]
    public async Task ScheduledInAUnitOfWork_IsWrittenToTheOutbox_AndDispatchedOnlyWhenDue()
    {
        var clock = new FakeTimeProvider(_start);
        await using var host = await StartAsync(clock).ConfigureAwait(false);
        var delayed = new RecordingDelayedBroker();
        var t0 = clock.GetUtcNow();
        IReadOnlyList<Result> results = [];

        (await host.InvokeAsync(async ctx => results = await Scheduler(ctx.Services, delayed, clock).ScheduleManyAsync(OrdersTopic, [Scheduled("later-1", t0.AddSeconds(60)), Scheduled("later-2", t0.AddSeconds(60)), Scheduled("overdue", t0.AddSeconds(-10))], ctx.CancellationToken).ConfigureAwait(false)).ConfigureAwait(false)).ThrowIfFailure();

        Assert.Equal(3, results.Count);
        Assert.All(results, static r => Assert.True(r.IsSuccess, r.ToString()));
        Assert.Empty(delayed.Calls);
        var rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.Equal(t0.AddSeconds(60), rows["later-1"].NotBefore);
        Assert.Equal(t0.AddSeconds(60), rows["later-1"].NextAttemptAt);
        Assert.Equal(t0, rows["overdue"].NotBefore);
        Assert.Equal(t0, rows["overdue"].NextAttemptAt);

        // 到期之前只发出已经过去的那条；差一秒仍不发；到了一起按主题成批发出
        var broker = new ScriptedOutboxBroker(static (_, envelopes) => ScriptedOutboxBroker.Succeeded(envelopes));
        var dispatcher = Dispatcher(host, broker, clock, new OutboxOptions { DispatchedRetention = TimeSpan.FromHours(1) });
        Assert.Equal(1, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));

        Assert.Equal(2, broker.Calls.Count);
        Assert.Equal("overdue", broker.Calls[0]);
        Assert.Equal(["later-1", "later-2"], broker.Calls[1].Split(',').Order(StringComparer.Ordinal));
        rows = await RowsAsync(host).ConfigureAwait(false);
        Assert.Equal(t0.AddSeconds(60), rows["later-1"].DispatchedAt);
        Assert.Equal(t0.AddSeconds(60), rows["later-1"].NotBefore);
    }

    /// <summary>
    /// 用例 7：没有活动工作单元时排期直接交给 Provider，不写行
    /// </summary>
    [Fact]
    public async Task ScheduledOutsideAUnitOfWork_GoesToTheProvider_WithoutARow()
    {
        // 不在工作单元里排期，核对代理直接收到了它、表里没有行
        var clock = new FakeTimeProvider(_start);
        await using var host = await StartAsync(clock).ConfigureAwait(false);
        var delayed = new RecordingDelayedBroker();
        var notBefore = clock.GetUtcNow().AddMinutes(5);

        IReadOnlyList<Result> results;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            results = await Scheduler(scope.ServiceProvider, delayed, clock).ScheduleManyAsync(OrdersTopic, [Scheduled("direct-1", notBefore)], CancellationToken.None).ConfigureAwait(false);
        }

        Assert.True(Assert.Single(results).IsSuccess);
        var (topic, messages) = Assert.Single(delayed.Calls);
        Assert.Equal(OrdersTopic, topic);
        var message = Assert.Single(messages);
        Assert.Equal("direct-1", message.Envelope.Id);
        Assert.Equal(notBefore, message.NotBefore);
        Assert.Empty(await RowsAsync(host).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 8：时钟回拨之后排期的行不提前发出
    /// </summary>
    /// <remarks>
    /// 投递循环以此刻的时钟判定到期：回拨 1 小时之后要再走过这 1 小时才取到它
    /// </remarks>
    [Fact]
    public async Task ClockTurnedBack_DoesNotDispatchScheduledRowsEarly()
    {
        // 先排期到 60 秒之后，再把时钟回拨 1 小时
        var clock = new RewindableTimeProvider(_start);
        await using var host = await StartAsync(clock).ConfigureAwait(false);
        var t0 = clock.GetUtcNow();
        (await host.InvokeAsync(async ctx => (await Scheduler(ctx.Services, new RecordingDelayedBroker(), clock).ScheduleManyAsync(OrdersTopic, [Scheduled("rewound", t0.AddSeconds(60))], ctx.CancellationToken).ConfigureAwait(false))[0].ThrowIfFailure()).ConfigureAwait(false)).ThrowIfFailure();
        var broker = new ScriptedOutboxBroker(static (_, envelopes) => ScriptedOutboxBroker.Succeeded(envelopes));
        var dispatcher = Dispatcher(host, broker, clock, new OutboxOptions { DispatchedRetention = TimeSpan.FromHours(1) });

        // 回拨之后走 60 秒、再走 59 分钟都还没到期；再走 1 分钟才取到并发出
        clock.Rewind(TimeSpan.FromHours(1));
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await dispatcher.RunOnceAsync(CancellationToken.None).ConfigureAwait(false));
        Assert.Equal(["rewound"], broker.Calls);
    }

    /// <summary>
    /// 用例 9：还没到期的排期行不算积压，到了之后从最早投递时刻起算等待时间
    /// </summary>
    /// <remarks>
    /// 装配发件箱特性，经健康项 <c>messaging.outbox.backlog</c> 的数据核对；投递循环配成一天一次、周期探测两天一次，用例里只显式探测（ADR-0366）。
    /// 投递循环的第一轮在宿主启动后另起任务执行，用例先等它跑完、开始等下一轮，再写入与推进时钟：晚到的第一轮会把推进之后到期的行发出去
    /// </remarks>
    [Fact]
    public async Task RowsNotYetDue_AreNotBacklog_AndWaitFromNotBefore()
    {
        var pollInterval = TimeSpan.FromDays(1);
        var clock = new DelayWatchingTimeProvider(_start, pollInterval);
        var configuration = new List<KeyValuePair<string, string?>>(Configuration)
        {
            new($"{OutboxOptions.ConfigurationSection}:PollIntervalSeconds", pollInterval.TotalSeconds.ToString(CultureInfo.InvariantCulture)),
            // 周期探测以重探间隔作单次探测的超时，也在时钟上建一次性计时器：间隔与投递循环错开，等待只认投递循环
            new($"{OutboxOptions.ConfigurationSection}:HealthProbeIntervalSeconds", (2 * pollInterval).TotalSeconds.ToString(CultureInfo.InvariantCulture)),
        };
        await using var host = await TestHost.StartAsync(
            builder => builder.UseFeature(CreateFeature()).UseFeature(new ScriptedMessagingFeature()).UseFeature<OutboxFeature>(),
            configuration,
            services => services.AddSingleton<TimeProvider>(clock)).ConfigureAwait(false);
        // 等投递循环跑完启动时的第一轮：之后它在假时钟上等一天，推进 90 秒不会叫醒它
        await clock.Waiting.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        var t0 = clock.GetUtcNow();
        (await host.InvokeAsync(async ctx =>
        {
            foreach (var result in await Scheduler(ctx.Services, new RecordingDelayedBroker(), clock).ScheduleManyAsync(OrdersTopic, [Scheduled("tomorrow", t0.AddDays(1)), Scheduled("in-a-minute", t0.AddSeconds(60))], ctx.CancellationToken).ConfigureAwait(false))
            {
                result.ThrowIfFailure();
            }
        }).ConfigureAwait(false)).ThrowIfFailure();

        var before = await ProbeAsync(host).ConfigureAwait(false);
        Assert.Equal(LifecycleState.Ready, before.State);
        Assert.Equal(0L, before.Data["pending"]);
        Assert.Null(before.Data["oldestPendingSeconds"]);

        clock.Advance(TimeSpan.FromSeconds(90));
        var after = await ProbeAsync(host).ConfigureAwait(false);
        Assert.Equal(1L, after.Data["pending"]);
        Assert.Equal(30L, after.Data["oldestPendingSeconds"]);
    }

    /// <summary>
    /// 启动装配了被测 Provider、发件箱仓储与给定时钟的宿主
    /// </summary>
    /// <remarks>
    /// 时钟也是仓储记创建时间用的时间源
    /// </remarks>
    /// <param name="clock">时钟</param>
    /// <returns>已启动的宿主，由调用方释放</returns>
    private async Task<TestHost> StartAsync(TimeProvider clock)
        => await TestHost.StartAsync(
            builder => builder.UseFeature(CreateFeature()),
            Configuration,
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddRepository<OutboxMessage, Guid>();
            }).ConfigureAwait(false);

    /// <summary>
    /// 以给定代理、时钟与选项创建投递循环
    /// </summary>
    /// <param name="host">已启动的宿主，提供仓储与工作单元</param>
    /// <param name="broker">按脚本应答的代理</param>
    /// <param name="clock">时钟</param>
    /// <param name="options">发件箱选项：尝试上限、退避与保留期</param>
    /// <returns>没有启动循环的投递器，由用例逐轮调用</returns>
    private static OutboxDispatcher Dispatcher(TestHost host, ScriptedOutboxBroker broker, TimeProvider clock, OutboxOptions options)
        => new(host.Services, broker, options, clock, NullLoggerFactory.Instance);

    /// <summary>
    /// 以当前作用域的工作单元、发件箱仓储与 ID 生成器创建事务性排期
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="delayed">没有活动工作单元时直接排期的代理</param>
    /// <param name="clock">时钟</param>
    /// <returns>事务性排期</returns>
    private static OutboxScheduler Scheduler(IServiceProvider services, IDelayedMessageBroker delayed, TimeProvider clock)
        => new(services.GetRequiredService<IUnitOfWork>(), services.GetRequiredService<IRepository<OutboxMessage, Guid>>(), services.GetRequiredService<IIdGenerator<Guid>>(), delayed, clock);

    /// <summary>
    /// 套件的排期消息
    /// </summary>
    /// <param name="id">事件 ID</param>
    /// <param name="notBefore">最早投递时刻</param>
    /// <returns>可以直接排期的消息</returns>
    private static ScheduledMessage Scheduled(string id, DateTimeOffset notBefore) => new(new MessageEnvelope { Id = id, Source = "/conformance", Type = "conformance.outbox" }, notBefore);

    /// <summary>
    /// 立即探一次发件箱的健康项，返回探测之后的状态
    /// </summary>
    /// <param name="host">已启动的宿主</param>
    /// <returns>发件箱健康项的状态</returns>
    private static async Task<ContributorStatus> ProbeAsync(TestHost host)
    {
        await host.Services.GetRequiredKeyedService<PeriodicHealthContributor>(OutboxFeature.HealthName).ProbeAsync(CancellationToken.None).ConfigureAwait(false);
        return Assert.Single(host.App.Health().Contributions, static c => c.Name == OutboxFeature.HealthName);
    }

    /// <summary>
    /// 在一次调用里写入一条可解码的发件箱行
    /// </summary>
    /// <remarks>
    /// 写入前推进时钟 1 毫秒：创建时间（仓储按时钟写入）各不相同，投递顺序确定；下一次投递时间等于创建时间，与发件箱发布者写入的一致
    /// </remarks>
    /// <param name="host">已启动的宿主</param>
    /// <param name="clock">宿主用的假时钟</param>
    /// <param name="topic">主题</param>
    /// <param name="id">载荷里的事件 ID</param>
    private static async Task SeedAsync(TestHost host, FakeTimeProvider clock, string topic, string id)
    {
        clock.Advance(TimeSpan.FromMilliseconds(1));
        var now = clock.GetUtcNow();
        var message = new OutboxMessage
        {
            Id = Guid.CreateVersion7(),
            Topic = topic,
            Payload = CloudEventsFormat.Encode(new MessageEnvelope { Id = id, Source = "/conformance", Type = "conformance.outbox" }),
            CreatedAt = now,
            NextAttemptAt = now,
        };
        (await host.InvokeAsync(async ctx =>
        {
            foreach (var added in await ctx.Services.GetRequiredService<IRepository<OutboxMessage, Guid>>().AddRangeAsync([message], ctx.CancellationToken).ConfigureAwait(false))
            {
                added.ThrowIfFailure();
            }
        }).ConfigureAwait(false)).ThrowIfFailure();
    }

    /// <summary>
    /// 读出全部行，按载荷里的事件 ID 索引
    /// </summary>
    /// <param name="host">已启动的宿主</param>
    /// <returns>事件 ID 到发件箱行</returns>
    private static async Task<Dictionary<string, OutboxMessage>> RowsAsync(TestHost host)
    {
        IReadOnlyList<OutboxMessage> rows = [];
        (await host.InvokeAsync(async ctx => rows = await ctx.Services.GetRequiredService<IRepository<OutboxMessage, Guid>>().ListAsync(EntityQuery.All<OutboxMessage>(), ctx.CancellationToken).ConfigureAwait(false)).ConfigureAwait(false)).ThrowIfFailure();
        return rows.ToDictionary(static r => CloudEventsFormat.Decode(r.Payload).ValueOrThrow().Id, StringComparer.Ordinal);
    }

    /// <summary>
    /// 断言失败结果的那条与抛出的那条处在同一状态
    /// </summary>
    /// <param name="host">已启动的宿主</param>
    /// <param name="attempts">期望的尝试次数</param>
    /// <param name="nextAttemptAt">期望的下一次投递时刻</param>
    /// <param name="deadLetteredAt">期望的进死信时刻；还没进死信为 <see langword="null"/></param>
    private static async Task AssertSameStateAsync(TestHost host, int attempts, DateTimeOffset nextAttemptAt, DateTimeOffset? deadLetteredAt)
    {
        var rows = await RowsAsync(host).ConfigureAwait(false);
        // 两行逐项比对同一组期望值
        foreach (var row in (OutboxMessage[])[rows["nacked"], rows["thrown"]])
        {
            Assert.Equal(attempts, row.Attempts);
            Assert.Equal(nextAttemptAt, row.NextAttemptAt);
            Assert.Equal(deadLetteredAt, row.DeadLetteredAt);
            Assert.Null(row.DispatchedAt);
            Assert.Equal(MessagingErrors.BrokerUnavailable, ErrorCodeOf(row));
        }
    }

    /// <summary>
    /// 行里记下的失败原因（<c>[错误码] 文案</c>）的错误码
    /// </summary>
    /// <param name="row">发件箱行</param>
    /// <returns>错误码；没有失败原因或不是这个格式时为 <see langword="null"/></returns>
    private static string? ErrorCodeOf(OutboxMessage row)
        => row.LastError is { } error && error.StartsWith('[') ? error[1..error.IndexOf(']', StringComparison.Ordinal)] : null;
}
