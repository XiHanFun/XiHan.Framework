// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Messaging.Abstractions.Outbox;
using XiHan.Framework.Messaging.InMemory;
using XiHan.Framework.Scheduling.Abstractions;
using XiHan.Framework.Scheduling.Abstractions.Events;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Abstractions.Schedules;
using XiHan.Framework.Scheduling.InMemory;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Events;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Conformance.Engine;

namespace XiHan.Framework.Workflow.Database.Tests;

/// <summary>
/// 同时装了发件箱与内存调度的宿主上，数据库工作流特性对 SQLite 照样通过引擎套件
/// </summary>
/// <remarks>
/// 在 <see cref="SqliteDatabase"/> 的装配上再装内存消息、<see cref="OutboxFeature"/> 与内存调度，与应用的完整宿主同形。调度经同一个消息发布者发布作业事件（来源 <see cref="SchedulingTopics.Source"/>），套件顶替的代理照常确认、不当工作流事件解析（ADR-0096 修订）。宿主启动时登记一个代码作业，启动后再登记一个运行时作业，用例开始前已发出两条 <see cref="SchedulingTopics.JobScheduled"/>；触发器一年到期一次、调度轮询周期设得很长，用例期间作业不运行。每个用例经 <see cref="SchedulingWarningGuard"/> 释放宿主：调度记了告警就失败
/// </remarks>
public sealed class DatabaseWorkflowEngineConformanceWithSchedulingTests : WorkflowEngineConformance
{
    /// <summary>
    /// 代码登记的作业
    /// </summary>
    private static readonly JobName _codeJob = new("conformance.code");

    /// <summary>
    /// 启动后运行时登记的作业
    /// </summary>
    private static readonly JobName _runtimeJob = new("conformance.runtime");

    /// <summary>
    /// 一年到期一次的触发器
    /// </summary>
    private static readonly JobSchedule _yearly = JobSchedule.FromCron("0 0 1 1 *");

    /// <summary>
    /// 调度的作业事件照常确认，调度不记告警，工作流事件照旧记录
    /// </summary>
    /// <remarks>
    /// 修正前套件的代理把作业事件当工作流事件解析而抛异常，调度的发布端每条记一次告警
    /// </remarks>
    [Fact]
    public async Task SchedulingEvents_AreAcknowledged_WithoutPublisherWarnings()
    {
        var log = new ConformanceLog();
        var logs = new LogCapture();
        await using var host = await StartAsync(logs, services => Register(services, log), configuration: null);

        await host.PublishAsync(WorkflowDefinitionBuilder.Create(new WorkflowName("conf-with-scheduling"))
            .AddStart().AddNode("a", new ActivityType(RecordActivity.TypeName), configure: static node => node.WithProperty(RecordActivity.LabelProperty, "a")).AddEnd()
            .AddTransition("start", "a").AddTransition("a", "end")
            .Build());
        var instance = (await host.StartAsync(new WorkflowName("conf-with-scheduling"))).ValueOrThrow();

        Assert.Equal(WorkflowInstanceStatus.Completed, instance.Status);
        Assert.Contains(log.EventsOf(WorkflowTopics.InstanceCompleted), data => data.InstanceId == instance.Id);
        Assert.DoesNotContain(logs.Entries, SchedulingWarningGuard.IsSchedulingWarning);
        Assert.Equal([SchedulingTopics.JobScheduled, SchedulingTopics.JobScheduled], log.OtherTopics);
    }

    /// <inheritdoc />
    protected override Task<WorkflowEngineHost> StartAsync(Action<IServiceCollection> configure, IEnumerable<KeyValuePair<string, string?>>? configuration = null)
        => StartAsync(new LogCapture(), configure, configuration);

    /// <summary>
    /// 启动装了发件箱与内存调度的宿主，日志写进 <paramref name="logs"/>
    /// </summary>
    private static async Task<WorkflowEngineHost> StartAsync(LogCapture logs, Action<IServiceCollection> configure, IEnumerable<KeyValuePair<string, string?>>? configuration)
    {
        var settings = new List<KeyValuePair<string, string?>>
        {
            new($"{WorkflowOptions.ConfigurationSection}:LockTimeoutSeconds", "2"),
            new($"{SchedulerOptions.ConfigurationSection}:PollIntervalSeconds", "3600"),
        };
        if (configuration is not null)
        {
            settings.AddRange(configuration);
        }

        var database = new SqliteDatabase();
        var host = await database.StartHostAsync(settings, services =>
        {
            services.AddSingleton<ILoggerFactory>(logs);
            services.AddJob<NoopJob>(_codeJob, _yearly);
            configure(services);
        }, static b => b.UseFeature<InMemoryMessagingFeature>().UseFeature<OutboxFeature>().UseFeature<InMemorySchedulingFeature>());
        var guard = new SchedulingWarningGuard(database, logs);
        // 登记运行时作业前调度先把代码作业写进存储：两条作业事件都在这一步发出
        var scheduled = await host.Services.GetRequiredService<IJobScheduler>().ScheduleAsync(new JobDefinition(_runtimeJob, _yearly, typeof(NoopJob)), CancellationToken.None);
        if (scheduled.IsFailure)
        {
            await guard.DisposeAsync();
            Assert.Fail($"Scheduling the runtime job failed with '{scheduled.Error!.Code}'.");
        }

        var poller = host.Services.GetRequiredService<DueBookmarkPoller>();
        return new WorkflowEngineHost(host.Services, ct => poller.PollOnceAsync(100, ct), guard);
    }
}
