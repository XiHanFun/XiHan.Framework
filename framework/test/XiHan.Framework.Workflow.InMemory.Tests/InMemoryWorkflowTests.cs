// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Storage;
using XiHan.Framework.Workflow.Abstractions.Tasks;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 内存实现自己的行为：容量、选项、特性清单、轮询器与目录取的锁
/// </summary>
public sealed class InMemoryWorkflowTests
{
    [Fact]
    public async Task Stores_RejectWritesBeyondCapacity_AsAWhole()
    {
        var options = new InMemoryWorkflowOptions { MaxDefinitions = 2, MaxInstances = 1, MaxBookmarks = 1 };
        var definitions = new InMemoryWorkflowDefinitionStore(options);
        var d1 = Definition("cap-a");
        var d2 = Definition("cap-b");
        var d3 = Definition("cap-c");

        // 整批超限一条不写；替换已有的不占新容量
        var rejected = await definitions.SaveAsync(null, [d1, d2, d3], CancellationToken.None);
        Assert.Equal(WorkflowErrors.StoreCapacity, rejected.Error?.Code);
        Assert.Equal(0, definitions.Count);
        Assert.True((await definitions.SaveAsync(null, [d1, d2], CancellationToken.None)).IsSuccess);
        Assert.True((await definitions.SaveAsync(null, [d1 with { DisplayName = "again" }], CancellationToken.None)).IsSuccess);
        Assert.Equal(WorkflowErrors.StoreCapacity, (await definitions.SaveAsync(null, [d3], CancellationToken.None)).Error?.Code);

        var instances = new InMemoryWorkflowInstanceStore(options);
        Assert.True((await instances.SaveAsync(null, [Instance("i1")], CancellationToken.None)).IsSuccess);
        Assert.Equal(WorkflowErrors.StoreCapacity, (await instances.SaveAsync(null, [Instance("i2")], CancellationToken.None)).Error?.Code);

        var bookmarks = new InMemoryWorkflowBookmarkStore(options, instances);
        Assert.True((await bookmarks.SaveAsync(null, [Bookmark("i1")], CancellationToken.None)).IsSuccess);
        Assert.Equal(WorkflowErrors.StoreCapacity, (await bookmarks.SaveAsync(null, [Bookmark("i1")], CancellationToken.None)).Error?.Code);
    }

    [Fact]
    public void Options_ReadFromConfiguration_AndValidate()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{InMemoryWorkflowOptions.ConfigurationSection}:MaxDefinitions"] = "5",
            [$"{InMemoryWorkflowOptions.ConfigurationSection}:MaxInstances"] = "6",
            [$"{InMemoryWorkflowOptions.ConfigurationSection}:MaxNodeInstances"] = "7",
            [$"{InMemoryWorkflowOptions.ConfigurationSection}:MaxBookmarks"] = "8",
            [$"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds"] = "0.5",
            [$"{InMemoryWorkflowOptions.ConfigurationSection}:BatchSize"] = "9",
            [$"{WorkflowOptions.ConfigurationSection}:MaxNodeExecutionsPerBurst"] = "10",
            [$"{WorkflowOptions.ConfigurationSection}:MaxSubWorkflowDepth"] = "3",
            [$"{WorkflowOptions.ConfigurationSection}:LockTimeoutSeconds"] = "1.5",
            [$"{WorkflowOptions.ConfigurationSection}:NotResumableBackoffSeconds"] = "60",
            [$"{WorkflowOptions.ConfigurationSection}:ExpressionCacheSize"] = "11",
            [$"{WorkflowOptions.ConfigurationSection}:RetentionDays"] = "7.5",
            [$"{WorkflowOptions.ConfigurationSection}:HousekeepingIntervalSeconds"] = "120",
            [$"{WorkflowOptions.ConfigurationSection}:HttpTimeoutSeconds"] = "45",
            [$"{WorkflowOptions.ConfigurationSection}:MaxHttpTimeoutSeconds"] = "90",
            [$"{WorkflowOptions.ConfigurationSection}:MaxForEachItems"] = "12",
            [$"{WorkflowOptions.ConfigurationSection}:MaxVariablesBytes"] = "4096",
        }).Build();

        var options = InMemoryWorkflowOptions.FromConfiguration(configuration);
        Assert.Equal((5, 6, 7, 8, TimeSpan.FromMilliseconds(500), 9), (options.MaxDefinitions, options.MaxInstances, options.MaxNodeInstances, options.MaxBookmarks, options.PollInterval, options.BatchSize));
        var engine = WorkflowOptions.FromConfiguration(configuration);
        Assert.Equal((10, 3, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(60), 11), (engine.MaxNodeExecutionsPerBurst, engine.MaxSubWorkflowDepth, engine.LockTimeout, engine.NotResumableBackoff, engine.ExpressionCacheSize));
        Assert.Equal((TimeSpan.FromDays(7.5), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(90)), (engine.Retention, engine.HousekeepingInterval, engine.HttpTimeout, engine.MaxHttpTimeout));
        Assert.Equal((12, 4096), (engine.MaxForEachItems, engine.MaxVariablesBytes));
        Assert.Equal(TimeSpan.Zero, WorkflowOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [$"{WorkflowOptions.ConfigurationSection}:RetentionDays"] = "0" }).Build()).Retention);
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryWorkflowOptions { MaxInstances = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkflowOptions { LockTimeout = TimeSpan.Zero });
    }

    [Theory]
    [InlineData("XiHan:Workflow:MaxNodeExecutionsPerBurst", "many")]
    [InlineData("XiHan:Workflow:MaxNodeExecutionsPerBurst", "0")]
    [InlineData("XiHan:Workflow:MaxSubWorkflowDepth", "-1")]
    [InlineData("XiHan:Workflow:LockTimeoutSeconds", "10s")]
    [InlineData("XiHan:Workflow:LockTimeoutSeconds", "0")]
    [InlineData("XiHan:Workflow:NotResumableBackoffSeconds", "-5")]
    [InlineData("XiHan:Workflow:ExpressionCacheSize", "1e4")]
    [InlineData("XiHan:Workflow:RetentionDays", "a week")]
    [InlineData("XiHan:Workflow:RetentionDays", "-1")]
    [InlineData("XiHan:Workflow:HousekeepingIntervalSeconds", "NaN")]
    [InlineData("XiHan:Workflow:HttpTimeoutSeconds", "")]
    [InlineData("XiHan:Workflow:MaxHttpTimeoutSeconds", "0")]
    [InlineData("XiHan:Workflow:MaxForEachItems", "0")]
    [InlineData("XiHan:Workflow:MaxVariablesBytes", "8 MiB")]
    [InlineData("XiHan:Workflow:InMemory:MaxDefinitions", "lots")]
    [InlineData("XiHan:Workflow:InMemory:MaxInstances", "0")]
    [InlineData("XiHan:Workflow:InMemory:MaxNodeInstances", "1.5")]
    [InlineData("XiHan:Workflow:InMemory:MaxBookmarks", "-1")]
    [InlineData("XiHan:Workflow:InMemory:PollIntervalSeconds", "fast")]
    [InlineData("XiHan:Workflow:InMemory:PollIntervalSeconds", "Infinity")]
    [InlineData("XiHan:Workflow:InMemory:BatchSize", "0")]
    public void Options_InvalidValues_Throw_InsteadOfFallingBackToDefaults(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();

        var thrown = Assert.ThrowsAny<ArgumentException>(() =>
        {
            _ = WorkflowOptions.FromConfiguration(configuration);
            _ = InMemoryWorkflowOptions.FromConfiguration(configuration);
        });
        Assert.Contains(key, thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Feature_IsDefaultProvider_AndRunsThePoller()
    {
        var feature = new InMemoryWorkflowFeature();
        Assert.Equal((ManifestRole.Default, ManifestKind.Provider), (feature.Manifest.Role, feature.Manifest.Kind));
        Assert.Equal([WorkflowCapabilities.Execution], feature.Manifest.Provides.Select(static capability => capability.Id));

        await using var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryWorkflowFeature>(), [new($"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds", "0.05")]);
        var poller = host.Services.GetRequiredService<DueBookmarkPoller>();
        Assert.True(poller.IsRunning);
        Assert.Same(host.Services.GetRequiredService<InMemoryWorkflowDefinitionStore>(), host.Services.GetRequiredService<IWorkflowDefinitionStore>());
        Assert.Same(host.Services.GetRequiredService<InMemoryWorkflowInstanceLock>(), host.Services.GetRequiredService<IWorkflowInstanceLock>());
        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IWorkflowEngine>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionCatalog>());
            Assert.NotNull(scope.ServiceProvider.GetRequiredService<IWorkflowTaskService>());
        }

        // 到期的延时经后台轮询恢复，不用手工 Poll
        var definition = WorkflowDefinitionBuilder.Create(new WorkflowName("poll-delay"))
            .AddStart().AddDelay("wait", TimeSpan.FromMilliseconds(20)).AddEnd()
            .AddTransition("start", "wait").AddTransition("wait", "end")
            .Build();
        string instanceId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionCatalog>();
            var created = (await catalog.CreateAsync(definition, CancellationToken.None)).ValueOrThrow();
            (await catalog.PublishAsync(created.Id, CancellationToken.None)).ValueOrThrow();
            instanceId = (await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().StartAsync(new WorkflowStartRequest { Name = new WorkflowName("poll-delay") }, CancellationToken.None)).ValueOrThrow().Id;
        }

        var store = host.Services.GetRequiredService<IWorkflowInstanceStore>();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while ((await store.FindAsync(null, instanceId, CancellationToken.None)).ValueOrThrow().ValueOrThrow().Status != WorkflowInstanceStatus.Completed)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The poller did not resume the timer bookmark.");
            await Task.Delay(25);
        }

        await host.App.StopAsync(CancellationToken.None);
        Assert.False(poller.IsRunning);
    }

    [Fact]
    public async Task Catalog_EditingADefinitionWhoseLockIsHeld_FailsOnlyThatItem()
    {
        // 目录改写已有的定义之前取定义 ID 的锁（ADR-0326）：别人持有时这一项以等锁超时失败，同一批里别的项照常；看不到的 ID 不取锁，照旧是不存在
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryWorkflowFeature>(), [new($"{WorkflowOptions.ConfigurationSection}:LockTimeoutSeconds", "0.2"), new($"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds", "3600")]);
        await using var scope = host.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionCatalog>();
        var held = (await catalog.CreateAsync(Runnable("lock-held"), CancellationToken.None)).ValueOrThrow();
        var free = (await catalog.CreateAsync(Runnable("lock-free"), CancellationToken.None)).ValueOrThrow();

        var handle = (await host.Services.GetRequiredService<IWorkflowInstanceLock>().AcquireAsync(held.Id, CancellationToken.None)).ValueOrThrow();
        await using (handle)
        {
            Assert.Equal(WorkflowErrors.LockTimeout, (await catalog.UpdateAsync(held with { DisplayName = "edited" }, CancellationToken.None)).Error?.Code);
            var published = await catalog.PublishAsync([held.Id, free.Id, held.Id, "missing", " "], CancellationToken.None);
            Assert.Equal([WorkflowErrors.LockTimeout, null, WorkflowErrors.LockTimeout, WorkflowErrors.DefinitionNotFound, WorkflowErrors.DefinitionNotFound], published.Select(static result => result.Error?.Code));
            Assert.Equal(WorkflowErrors.LockTimeout, Assert.Single(await catalog.DeleteAsync([held.Id], CancellationToken.None)).Error?.Code);
            Assert.Equal(WorkflowErrors.LockTimeout, Assert.Single(await catalog.ArchiveAsync([held.Id], CancellationToken.None)).Error?.Code);
        }

        // 锁释放之后照常改写；建新草稿写的是新 ID，不取锁
        Assert.Equal(WorkflowDefinitionStatus.Published, (await catalog.PublishAsync(held.Id, CancellationToken.None)).ValueOrThrow().Status);
        Assert.Equal(WorkflowDefinitionStatus.Disabled, Assert.Single(await catalog.DisableAsync([held.Id], CancellationToken.None)).ValueOrThrow().Status);
        Assert.Equal(2, (await catalog.NewVersionAsync(new WorkflowName("lock-held"), CancellationToken.None)).ValueOrThrow().Version);
    }

    [Fact]
    public async Task Catalog_RepeatedIdsInABatch_ApplyInOrder_SoACronDefinitionGetsOneTimer()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryWorkflowFeature>(), [new($"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds", "3600")]);
        await using var scope = host.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionCatalog>();
        var draft = (await catalog.CreateAsync(
            WorkflowDefinitionBuilder.Create(new WorkflowName("cron-twice"))
                .AddNode("start", new ActivityType(ActivityTypes.Start), configure: static node => node.WithProperty(StartActivity.CronProperty, "0 3 * * *")).AddEnd()
                .AddTransition("start", "end")
                .Build(),
            CancellationToken.None)).ValueOrThrow();

        // 第二次看到的是第一次发布之后的状态：不是草稿，不再排一个定时启动
        var published = await catalog.PublishAsync([draft.Id, draft.Id], CancellationToken.None);
        Assert.Equal([null, WorkflowErrors.DefinitionStatus], published.Select(static result => result.Error?.Code));
        var bookmarks = scope.ServiceProvider.GetRequiredService<IWorkflowBookmarkStore>();
        Assert.Single((await bookmarks.ByInstanceAsync(null, draft.Id, CancellationToken.None)).ValueOrThrow());

        // 停用同样只有第一次的状态允许；归档任何状态都允许
        Assert.Equal([null, WorkflowErrors.DefinitionStatus], (await catalog.DisableAsync([draft.Id, draft.Id], CancellationToken.None)).Select(static result => result.Error?.Code));
        Assert.All(await catalog.ArchiveAsync([draft.Id, draft.Id], CancellationToken.None), static result => Assert.Null(result.Error));
        Assert.Equal(WorkflowDefinitionStatus.Archived, (await catalog.FindAsync(draft.Id, CancellationToken.None)).ValueOrThrow().ValueOrThrow().Status);
    }

    /// <summary>
    /// 能发布的定义：开始 → 结束
    /// </summary>
    private static WorkflowDefinition Runnable(string name) => WorkflowDefinitionBuilder.Create(new WorkflowName(name))
        .AddStart().AddEnd()
        .AddTransition("start", "end")
        .Build();

    /// <summary>
    /// 一个定义
    /// </summary>
    private static WorkflowDefinition Definition(string name) => new()
    {
        Id = WorkflowIdentifiers.NewId(),
        Name = new WorkflowName(name),
        Nodes = [new WorkflowNode { Id = "start", ActivityType = new ActivityType(ActivityTypes.Start) }],
    };

    /// <summary>
    /// 一个实例
    /// </summary>
    private static WorkflowInstance Instance(string id) => new() { Id = id, DefinitionId = "d", DefinitionName = new WorkflowName("cap") };

    /// <summary>
    /// 一个书签
    /// </summary>
    private static WorkflowBookmark Bookmark(string instanceId) => new() { Id = WorkflowIdentifiers.NewId(), InstanceId = instanceId, NodeId = "n", NodeInstanceId = "ni", Kind = BookmarkKinds.Timer };
}
