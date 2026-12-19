// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Abstractions.Schedules;
using XiHan.Framework.Scheduling.Abstractions.Storage;
using XiHan.Framework.Scheduling.Conformance;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Scheduling.InMemory.Tests;

/// <summary>
/// 抢占到触发器之后存储短暂故障：触发器不丢，也不停在已抢占
/// </summary>
public sealed class StoreFaultSchedulingTests
{
    /// <summary>
    /// 测试作业名
    /// </summary>
    private static readonly JobName _name = new("fault");

    /// <summary>
    /// 时钟的起点
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 12, 19, 2, 59, 30, TimeSpan.Zero);

    [Theory]
    [InlineData(nameof(IJobStore.FindJobAsync), 1)]
    [InlineData(nameof(IJobStore.ListTriggersAsync), 1)]
    [InlineData(nameof(IJobStore.ListTriggersAsync), 3)]
    [InlineData(nameof(IJobStore.TryBeginRunAsync), 1)]
    public async Task StoreFaultBeforeTheRunBegins_KeepsTheTrigger_AndRunsItLater(string operation, int times)
    {
        await using var node = await NodeAsync(JobSchedule.FromCron("0 3 * * *"));

        // 到期的这个周期抢到了触发器，随后的读写失败：不运行，触发器还在
        node.Store.FailAfterAcquire(operation, times);
        await node.PollAfterAsync(TimeSpan.FromMinutes(1));
        Assert.Empty(node.Log.Runs);
        Assert.Single(await node.TriggersAsync());

        // 存储恢复之后的周期补上这一次，下一次照常推算
        for (var cycle = 0; cycle <= times; cycle++)
        {
            await node.PollAfterAsync(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(new DateTimeOffset(2026, 12, 19, 3, 0, 0, TimeSpan.Zero), Assert.Single(node.Log.Runs).Run.ScheduledAt);
        var trigger = Assert.Single(await node.TriggersAsync());
        Assert.Equal((TriggerState.Waiting, new DateTimeOffset(2026, 12, 20, 3, 0, 0, TimeSpan.Zero), 1L), (trigger.State, trigger.NextFireAt, trigger.FireCount));
    }

    [Fact]
    public async Task StoreFaultWhenReleasingAfterTheRunBegins_DoesNotRunTwice()
    {
        await using var node = await NodeAsync(JobSchedule.FromCron("0 3 * * *"));

        // 运行已经开始，只有推进触发器的写回失败：这次照常运行一次
        node.Store.FailAfterAcquire(nameof(IJobStore.SaveTriggersAsync));
        await node.PollAfterAsync(TimeSpan.FromMinutes(1));
        Assert.Single(node.Log.Runs);

        // 下个周期把进度补写回去，不再运行同一个计划时刻
        await node.PollAfterAsync(TimeSpan.FromSeconds(1));
        Assert.Single(node.Log.Runs);
        var trigger = Assert.Single(await node.TriggersAsync());
        Assert.Equal((TriggerState.Waiting, new DateTimeOffset(2026, 12, 20, 3, 0, 0, TimeSpan.Zero), 1L), (trigger.State, trigger.NextFireAt, trigger.FireCount));
    }

    [Fact]
    public async Task StoreFaultWhenAnIntervalRunEnds_StillSchedulesTheNextRun()
    {
        await using var node = await NodeAsync(JobSchedule.Every(TimeSpan.FromMinutes(10)));

        // 起运行时的写回与结束时的两次写回都失败：触发器仍由本节点持有
        node.Store.FailAfterAcquire(nameof(IJobStore.SaveTriggersAsync), 3);
        await node.PollAfterAsync(TimeSpan.FromMinutes(11));
        Assert.Single(node.Log.Runs);

        // 下个周期放回等待，按运行结束时刻推算的下一次照常运行
        await node.PollAfterAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(TriggerState.Waiting, Assert.Single(await node.TriggersAsync()).State);
        await node.PollAfterAsync(TimeSpan.FromMinutes(11));
        Assert.Equal(2, node.Log.Runs.Count);
    }

    [Fact]
    public async Task StoreFaultWhenDeletingATransientTrigger_DeletesItLater()
    {
        await using var node = await NodeAsync(JobSchedule.Manual);
        Assert.True((await node.Engine.EnqueueAsync([new JobTriggerRequest(_name)], CancellationToken.None))[0].IsSuccess);

        // 一次性触发器已经运行，删除失败：之后的周期补删，不再运行
        node.Store.FailAfterAcquire(nameof(IJobStore.DeleteTriggersAsync));
        await node.PollAfterAsync(TimeSpan.FromSeconds(1));
        Assert.Single(node.Log.Runs);
        await node.PollAfterAsync(TimeSpan.FromSeconds(1));
        Assert.Single(node.Log.Runs);
        Assert.Empty(await node.TriggersAsync());
    }

    /// <summary>
    /// 起一个存储可以注入故障的节点，作业已经写进存储
    /// </summary>
    /// <param name="schedule">作业的计划</param>
    /// <returns>节点；由调用方释放</returns>
    private static async Task<FaultNode> NodeAsync(JobSchedule schedule)
    {
        var clock = new FakeTimeProvider(_start);
        var log = new RecordingJobLog();
        // 轮询间隔一天：周期只由用例手动推进
        var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemorySchedulingFeature>(),
            [new("XiHan:Scheduling:PollIntervalSeconds", "86400")],
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton(log);
                services.AddSingleton<IJobStore>(static provider => new FaultyJobStore(provider.GetRequiredService<InMemoryJobStore>()));
                services.AddJob<RecordingJob>(_name, schedule);
            });
        var node = new FaultNode(host, clock, log);
        await node.PollAfterAsync(TimeSpan.Zero);
        return node;
    }

    /// <summary>
    /// 一个节点与它的时钟、运行记录
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="clock">时钟</param>
    /// <param name="log">运行记录</param>
    private sealed class FaultNode(TestHost host, FakeTimeProvider clock, RecordingJobLog log) : IAsyncDisposable
    {
        /// <summary>
        /// 调度引擎
        /// </summary>
        public JobSchedulerEngine Engine { get; } = host.Services.GetRequiredService<JobSchedulerEngine>();

        /// <summary>
        /// 可以注入故障的存储
        /// </summary>
        public FaultyJobStore Store { get; } = (FaultyJobStore)host.Services.GetRequiredService<IJobStore>();

        /// <summary>
        /// 运行记录
        /// </summary>
        public RecordingJobLog Log => log;

        /// <summary>
        /// 拨快时钟后执行一个周期，并等本周期起的运行结束
        /// </summary>
        /// <param name="elapsed">拨快多久</param>
        public async Task PollAfterAsync(TimeSpan elapsed)
        {
            clock.Advance(elapsed);
            await Engine.PollOnceAsync(CancellationToken.None);
        }

        /// <summary>
        /// 内存存储里作业的触发器，不受注入的故障影响
        /// </summary>
        public async Task<IReadOnlyList<TriggerRecord>> TriggersAsync()
            => (await host.Services.GetRequiredService<InMemoryJobStore>().ListTriggersAsync(_name, CancellationToken.None)).ValueOrThrow();

        /// <inheritdoc />
        public ValueTask DisposeAsync() => host.DisposeAsync();
    }
}
