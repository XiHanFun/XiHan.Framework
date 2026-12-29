// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
/// 抢占到触发器之后存储短暂故障：触发器与运行都不停在半途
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
    public async Task StoreFaultWhenCompletingARun_CompletesItLater_AndTheNextRunStarts()
    {
        await using var node = await NodeAsync(JobSchedule.FromCron("0 3 * * *"));

        // 运行结束了，结果连着两次没写回去：记录还在运行中，独占的作业一直被它占着
        node.Store.FailAfterAcquire(nameof(IJobStore.CompleteRunAsync), 2);
        await node.PollAfterAsync(TimeSpan.FromMinutes(1));
        await node.PollAfterAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(JobRunState.Running, Assert.Single(await node.RunsAsync()).State);

        // 存储恢复之后的周期补写：结束时刻是当时的，不是补写的时刻
        await node.PollAfterAsync(TimeSpan.FromSeconds(1));
        var completed = Assert.Single(await node.RunsAsync());
        Assert.Equal((JobRunState.Succeeded, _start + TimeSpan.FromMinutes(1)), (completed.State, completed.CompletedAt));

        // 第二天的计划时刻照常运行：时钟拨过了轮询间隔，后台循环也会走一个周期，由哪边运行都算
        await node.PollAfterAsync(TimeSpan.FromDays(1));
        await node.Log.WaitAsync(_name, 2, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task StoreFaultWhenCompletingARun_IsRetriedOnceMoreWhenTheEngineStops()
    {
        await using var node = await NodeAsync(JobSchedule.FromCron("0 3 * * *"));
        node.Store.FailAfterAcquire(nameof(IJobStore.CompleteRunAsync));
        await node.PollAfterAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(JobRunState.Running, Assert.Single(await node.RunsAsync()).State);

        // 不再有下一个周期：停止时补写，否则记录停在运行中
        await node.Engine.StopAsync(CancellationToken.None);
        Assert.Equal(JobRunState.Succeeded, Assert.Single(await node.RunsAsync()).State);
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

    [Fact]
    public async Task CancellingOrStopping_WhileAFinishedRunIsBeingWrittenBack_DoesNotThrow()
    {
        await using var node = await NodeAsync(JobSchedule.FromCron("0 3 * * *"));
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        node.Store.OnCompleting = () =>
        {
            writing.TrySetResult();
            return release.Task;
        };
        var polling = node.PollAfterAsync(TimeSpan.FromMinutes(1));
        await writing.Task;

        // 作业已经退出、结果正在写回：这时取消只是来晚了，不是错误
        var runId = Assert.Single(await node.RunsAsync()).Id;
        Assert.True(Assert.Single(await node.Engine.CancelRunsAsync([runId], CancellationToken.None)).IsSuccess);

        // 宿主不再等待时的停止同样要等写回做完，而不是半路抛出
        var stopping = node.Engine.StopAsync(new CancellationToken(canceled: true));
        release.SetResult();
        await stopping;
        await polling;
        Assert.Equal(JobRunState.Succeeded, Assert.Single(await node.RunsAsync()).State);
    }

    [Theory]
    [InlineData(nameof(IJobStore.FindJobAsync))]
    [InlineData(nameof(IJobStore.SaveTriggersAsync))]
    public async Task StoreFaultWhenRecoveringALostRun_IsRetriedByALaterCycle(string operation)
    {
        await using var node = await NodeAsync(JobSchedule.Manual, recovery: true);
        await node.LoseRunAsync("dead");

        // 失联节点的运行已标为丢失，补跑却没排进去
        node.Store.Shared = true;
        node.Store.FailNow(operation);
        await node.PollAfterAsync(TimeSpan.FromHours(1));
        Assert.Equal(JobRunState.Lost, Assert.Single(await node.RunsAsync()).State);

        // 丢失的运行不会再被认出来一次：由之后的周期补排
        await node.PollAfterAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(JobTrigger.Recovery, Assert.Single(node.Log.Runs).Run.Trigger);
        await node.PollAfterAsync(TimeSpan.FromSeconds(1));
        Assert.Single(node.Log.Runs);
    }

    /// <summary>
    /// 起一个存储可以注入故障的节点，作业已经写进存储
    /// </summary>
    /// <param name="schedule">作业的计划</param>
    /// <param name="recovery">作业是否要求恢复丢失的运行</param>
    /// <returns>节点；由调用方释放</returns>
    private static async Task<FaultNode> NodeAsync(JobSchedule schedule, bool recovery = false)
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
                services.AddJob<RecordingJob>(new JobDefinition(_name, schedule, typeof(RecordingJob)) { RequestsRecovery = recovery });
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

        /// <summary>
        /// 内存存储里作业的运行记录，不受注入的故障影响
        /// </summary>
        public async Task<IReadOnlyList<JobRunRecord>> RunsAsync()
            => (await host.Services.GetRequiredService<InMemoryJobStore>().ListRunsAsync(new JobRunQuery { Job = _name }, CancellationToken.None)).ValueOrThrow();

        /// <summary>
        /// 在存储里留下另一个早已没有心跳的节点，以及它还在运行中的一次运行
        /// </summary>
        /// <param name="nodeId">那个节点的 ID</param>
        public async Task LoseRunAsync(string nodeId)
        {
            var store = host.Services.GetRequiredService<InMemoryJobStore>();
            Assert.True((await store.HeartbeatAsync(new SchedulerNodeRecord { Id = nodeId, StartedAt = _start, LastHeartbeatAt = _start }, CancellationToken.None)).IsSuccess);
            Assert.True((await store.TryBeginRunAsync(new JobRunRecord { Id = "0123456789abcdef0123456789abcdef", Job = _name, NodeId = nodeId, StartedAt = _start, ScheduledAt = _start, Attempt = 1 }, true, CancellationToken.None)).ValueOrThrow());
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync() => host.DisposeAsync();
    }
}
