// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Abstractions.Schedules;
using XiHan.Framework.Scheduling.Conformance;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Scheduling.InMemory.Tests;

/// <summary>
/// 每个实例各自运行的作业：不允许并发时，本实例上同一作业同一时刻最多一次运行
/// </summary>
/// <remarks>
/// 作业停留的时长按注入的时钟计，时钟不推进就一直在运行中
/// </remarks>
public sealed class LocalJobConcurrencyTests
{
    /// <summary>
    /// 测试作业名
    /// </summary>
    private static readonly JobName _name = new("local");

    /// <summary>
    /// 时钟的起点
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 12, 19, 2, 59, 30, TimeSpan.Zero);

    /// <summary>
    /// 作业每次运行停留的时长
    /// </summary>
    private static readonly TimeSpan _stay = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task TwoTriggersDueTogether_RunOneAfterTheOther()
    {
        var clock = new FakeTimeProvider(_start);
        var log = new RecordingJobLog { Delay = _stay };
        await using var host = await StartAsync(clock, log, JobSchedule.FromCron("0 3 * * *"), JobSchedule.Once(_start + TimeSpan.FromSeconds(30)));
        var engine = host.Services.GetRequiredService<JobSchedulerEngine>();
        await engine.PollOnceAsync(CancellationToken.None);

        // 两个触发器同时到期：先起一个，另一个等它
        clock.Advance(TimeSpan.FromSeconds(30));
        var first = engine.PollOnceAsync(CancellationToken.None).AsTask();
        await log.WaitAsync(_name, 1, TimeSpan.FromSeconds(10));
        // 再走一个周期：周期之间互斥，走完时前一个周期已经看过两个触发器
        var second = engine.PollOnceAsync(CancellationToken.None).AsTask();
        await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, engine.RunningCount);

        // 前一个结束后轮到另一个，只运行一次的计划也不会就此错过
        clock.Advance(_stay);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        var third = engine.PollOnceAsync(CancellationToken.None).AsTask();
        await log.WaitAsync(_name, 2, TimeSpan.FromSeconds(10));
        clock.Advance(_stay);
        await third.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, log.Runs.Select(static run => run.Run.TriggerName).Distinct().Count());
        Assert.All(log.Runs, static run => Assert.Equal(_start + TimeSpan.FromSeconds(30), run.Run.ScheduledAt));
    }

    [Fact]
    public async Task PausedAndResumedWhileRunning_DoesNotStartASecondRun()
    {
        var clock = new FakeTimeProvider(_start);
        var log = new RecordingJobLog { Delay = TimeSpan.FromHours(1) };
        await using var host = await StartAsync(clock, log, JobSchedule.FromCron("* * * * *"));
        var engine = host.Services.GetRequiredService<JobSchedulerEngine>();
        await engine.PollOnceAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(30));
        var first = engine.PollOnceAsync(CancellationToken.None).AsTask();
        await log.WaitAsync(_name, 1, TimeSpan.FromSeconds(10));

        // 暂停再恢复，本地触发器的状态重建，运行还没结束
        Assert.All(await engine.PauseAsync([_name], CancellationToken.None), static result => Assert.True(result.IsSuccess));
        await engine.PollOnceAsync(CancellationToken.None);
        Assert.All(await engine.ResumeAsync([_name], CancellationToken.None), static result => Assert.True(result.IsSuccess));
        await engine.PollOnceAsync(CancellationToken.None);

        // 恢复后的下一个计划时刻：上一次还在运行，不再起一个
        clock.Advance(TimeSpan.FromMinutes(1));
        var due = engine.PollOnceAsync(CancellationToken.None).AsTask();
        await Task.WhenAny(due, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, engine.RunningCount);

        clock.Advance(TimeSpan.FromHours(1));
        await Task.WhenAll(first, due).WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// 启动登记了本地作业的宿主
    /// </summary>
    /// <param name="clock">时钟</param>
    /// <param name="log">运行记录与停留时长</param>
    /// <param name="schedules">作业的计划，每个一个触发器</param>
    /// <returns>测试宿主，由用例释放</returns>
    private static Task<TestHost> StartAsync(FakeTimeProvider clock, RecordingJobLog log, params JobSchedule[] schedules)
        // 轮询间隔一天：周期只由用例手动推进
        => TestHost.StartAsync(
            static b => b.UseFeature<InMemorySchedulingFeature>(),
            [new("XiHan:Scheduling:PollIntervalSeconds", "86400")],
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton(log);
                services.AddJob<RecordingJob>(new JobDefinition(_name, typeof(RecordingJob))
                {
                    RunOnEveryInstance = true,
                    Triggers = [.. schedules.Select(static (schedule, index) => new JobTriggerDefinition($"t{index}", schedule))],
                });
            });
}
