// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Abstractions.Schedules;
using XiHan.Framework.Scheduling.Conformance;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Scheduling.InMemory.Tests;

/// <summary>
/// 按节点角色运行调度引擎
/// </summary>
/// <remarks>
/// 没有 worker 角色的节点不轮询、不参与选主（RFC-0013「引擎」第 6 步，ADR-0370）
/// </remarks>
public sealed class NodeRoleSchedulingTests
{
    /// <summary>
    /// 测试作业名
    /// </summary>
    private static readonly JobName _name = new("node.roles");

    [Fact]
    public async Task HttpOnlyNode_NeitherPollsNorLeads_ButStillWritesTheStore()
    {
        await using var host = await StartAsync(NodeRoles.Http, static services => services.AddJob<RecordingJob>(new JobDefinition(_name, typeof(RecordingJob))));
        var engine = host.Services.GetRequiredService<JobSchedulerEngine>();
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        // 手动推进的周期同样什么也不做：拿不到领导租约
        await engine.PollOnceAsync(CancellationToken.None);
        Assert.False(engine.IsRunning);
        Assert.False(engine.IsLeader);

        // 不在本节点起运行，与调度器没有启动时一样；写存储的方法照常
        var triggered = Assert.Single(await scheduler.TriggerAsync([new JobTriggerRequest(_name)], CancellationToken.None));
        Assert.Equal(SchedulingErrors.SchedulerUnavailable, triggered.Error?.Code);
        var scheduled = Assert.Single(await scheduler.ScheduleAsync([new JobDefinition(new JobName("node.roles.runtime"), JobSchedule.Every(TimeSpan.FromHours(1)), typeof(RecordingJob))], CancellationToken.None));
        Assert.Null(scheduled.Error);
        Assert.Empty(host.Services.GetRequiredService<RecordingJobLog>().Runs);
    }

    [Fact]
    public async Task HttpOnlyNode_StillRejectsAnInvalidCodeJobAtStart()
    {
        // 定义的核对在每个节点上做：写错的作业在哪个节点都启动失败
        var failure = await Assert.ThrowsAsync<FrameworkException>(() => StartAsync(NodeRoles.Http, static services => services.AddJob<RecordingJob>(_name, JobSchedule.Every(TimeSpan.FromMinutes(1)) with { Calendar = "missing" })));

        Assert.Equal(KernelErrors.FeatureStartFailed, failure.Code);
        Assert.Equal(SchedulingErrors.DefinitionInvalid, Assert.IsType<FrameworkException>(failure.InnerException).Code);
    }

    [Fact]
    public async Task WorkerNode_PollsAndLeadsAsBefore()
    {
        await using var host = await StartAsync(NodeRoles.Worker, static _ => { });
        var engine = host.Services.GetRequiredService<JobSchedulerEngine>();

        await engine.PollOnceAsync(CancellationToken.None);

        Assert.True(engine.IsRunning);
        Assert.True(engine.IsLeader);
    }

    /// <summary>
    /// 启动只承担给定角色的内存调度宿主
    /// </summary>
    /// <remarks>
    /// 轮询间隔一小时：周期只由用例手动推进
    /// </remarks>
    /// <param name="role">本节点唯一的角色</param>
    /// <param name="register">登记作业</param>
    private static Task<TestHost> StartAsync(string role, Action<IServiceCollection> register)
        => TestHost.StartAsync(
            static b => b.UseFeature<InMemorySchedulingFeature>(),
            [new("XiHan:Scheduling:PollIntervalSeconds", "3600"), new("XiHan:Hosting:Roles:0", role)],
            services =>
            {
                services.AddSingleton(new RecordingJobLog());
                register(services);
            });
}
