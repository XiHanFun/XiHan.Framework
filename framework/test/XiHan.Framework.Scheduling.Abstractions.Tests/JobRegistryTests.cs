// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Abstractions.Schedules;

namespace XiHan.Framework.Scheduling.Abstractions.Tests;

/// <summary>
/// 作业名、定义与登记表
/// </summary>
public sealed class JobRegistryTests
{
    /// <summary>
    /// 什么都不做的作业
    /// </summary>
    private sealed class NoopJob : IJob
    {
        /// <inheritdoc />
        public ValueTask<Result> RunAsync(JobRun run, InvocationContext context) => ValueTask.FromResult(Result.Success());
    }

    /// <summary>
    /// 另一个什么都不做的作业
    /// </summary>
    private sealed class OtherJob : IJob
    {
        /// <inheritdoc />
        public ValueTask<Result> RunAsync(JobRun run, InvocationContext context) => ValueTask.FromResult(Result.Success());
    }

    [Fact]
    public void Names_AndDefinitions_Validate()
    {
        Assert.True(JobName.IsValid("cleanup.nightly-1_a"));
        Assert.Throws<ArgumentException>(static () => new JobName("Upper"));
        Assert.Throws<ArgumentException>(static () => new JobName(".dot"));
        Assert.Throws<ArgumentException>(static () => new JobName(string.Empty));
        Assert.Throws<ArgumentException>(static () => new JobDefinition(new JobName("x"), JobSchedule.Manual, typeof(string)));

        var definition = new JobDefinition(new JobName("x"), JobSchedule.Manual, typeof(NoopJob));
        Assert.False(definition.RunOnEveryInstance);
        Assert.Empty(definition.Triggers);
        Assert.Equal(JobTriggerDefinition.DefaultName, Assert.Single(new JobDefinition(new JobName("x"), JobSchedule.Every(TimeSpan.FromMinutes(1)), typeof(NoopJob)).Triggers).Name);
        Assert.False(definition.AllowConcurrent);
        Assert.Equal(JobTrigger.Manual, JobRun.Create(new JobName("x"), DateTimeOffset.UnixEpoch, JobTrigger.Manual).Trigger);
    }

    [Fact]
    public void Schedule_FieldsThatDoNotApply_AreNull()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), JobSchedule.Every(TimeSpan.FromMinutes(1)).Interval);
        Assert.Null(JobSchedule.Every(TimeSpan.FromMinutes(1)).At);
        Assert.Null(JobSchedule.FromCron("0 3 * * *").Interval);
        Assert.Null(JobSchedule.Manual.Interval);
        Assert.Null(JobSchedule.Manual.At);
        var at = DateTimeOffset.UnixEpoch.AddDays(1);
        Assert.Equal(at, JobSchedule.Once(at).At);
        Assert.Null(JobSchedule.Once(at).Interval);
        Assert.Equal(at, JobSchedule.Once(at).NextRun(DateTimeOffset.UnixEpoch).ValueOrThrow());
        Assert.Equal(JobSchedule.Once(at), JobSchedule.Parse(JobSchedule.Once(at).ToString()));
    }

    [Fact]
    public void TriggerKey_RejectsADefaultJobName_AndItsOwnDefaultHasNoMembers()
    {
        Assert.Equal("x/nightly", new TriggerKey(new JobName("x"), "nightly").ToString());
        Assert.Throws<ArgumentException>(static () => new TriggerKey(default, "nightly"));

        var empty = default(TriggerKey);
        Assert.Throws<InvalidOperationException>(() => empty.Trigger);
        Assert.Throws<InvalidOperationException>(() => empty.Job.Value);
        Assert.Equal(string.Empty, empty.ToString());
    }

    [Fact]
    public void AddJob_RegistersScopedJobsInASharedRegistry_AndRejectsDuplicates()
    {
        var services = new ServiceCollection();
        services.AddJob<NoopJob>(new JobName("a"), JobSchedule.Manual);
        services.AddJob<OtherJob>(new JobDefinition(new JobName("b"), JobSchedule.Every(TimeSpan.FromSeconds(1)), typeof(OtherJob)) { AllowConcurrent = true });

        var registry = services.GetJobRegistry();
        Assert.Same(registry, services.GetJobRegistry());
        Assert.Equal(["a", "b"], registry.Jobs.Select(static j => j.Name.Value));
        Assert.True(registry.Find(new JobName("b")).ValueOrThrow().AllowConcurrent);
        Assert.False(registry.Find(new JobName("c")).HasValue);
        Assert.Contains(services, static d => d.ServiceType == typeof(NoopJob) && d.Lifetime == ServiceLifetime.Scoped);

        Assert.Throws<ArgumentException>(() => services.AddJob<NoopJob>(new JobName("a"), JobSchedule.Manual));
        Assert.Throws<ArgumentException>(() => services.AddJob<NoopJob>(new JobDefinition(new JobName("d"), JobSchedule.Manual, typeof(OtherJob))));
    }
}
