// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Storage;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 引擎遇到输出映射失败、读不出子实例与对不上的书签时的行为
/// </summary>
public sealed class WorkflowEngineFailureTests
{
    /// <summary>
    /// 用例里定义的名字
    /// </summary>
    private const string Name = "edge";

    [Fact]
    public async Task OutputMappingThatFails_LeavesNoVariablesFromTheMappingsBeforeIt()
    {
        await using var host = await StartHostAsync();
        await PublishAsync(host, WorkflowDefinitionBuilder.Create(new WorkflowName(Name))
            .AddStart()
            .AddNode("set", new ActivityType(ActivityTypes.SetVariable), configure: static node => node
                .WithProperty(SetVariableActivity.ValuesProperty, new JsonObject { ["written"] = 1 })
                .WithOutputMapping("first", "1")
                .WithOutputMapping("second", "missing")
                .WithContinueOnError())
            .AddEnd()
            .AddTransition("start", "set").AddTransition("set", "end")
            .Build());

        var instance = await StartAsync(host, new JsonObject { ["first"] = "before" });

        Assert.Equal(WorkflowInstanceStatus.Completed, instance.Status);
        Assert.Equal("before", instance.Variables["first"]!.GetValue<string>());
        Assert.False(instance.Variables.ContainsKey("written"));
    }

    [Fact]
    public async Task CancellingAParent_WhoseChildrenCannotBeRead_IsLogged()
    {
        var logs = new LogCapture();
        var failing = false;
        await using var host = await StartHostAsync(services =>
        {
            services.AddSingleton<ILoggerFactory>(logs);
            services.AddSingleton<IWorkflowInstanceStore>(sp => new FailingListInstanceStore(sp.GetRequiredService<InMemoryWorkflowInstanceStore>(), () => failing));
        });
        await PublishAsync(host, Waiting());
        var instance = await StartAsync(host, []);

        failing = true;
        await using var scope = host.Services.CreateAsyncScope();
        var canceled = Assert.Single(await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().CancelAsync([instance.Id], "stop", CancellationToken.None));

        Assert.Equal(WorkflowInstanceStatus.Canceled, canceled.ValueOrThrow().Status);
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(instance.Id, StringComparison.Ordinal) && entry.Message.Contains(WorkflowErrors.StoreUnavailable, StringComparison.Ordinal));
    }

    [Fact]
    public async Task BookmarkOfAnUnknownNodeInstance_IsLeftInPlaceAndPostponed()
    {
        var logs = new LogCapture();
        await using var host = await StartHostAsync(services => services.AddSingleton<ILoggerFactory>(logs));
        await PublishAsync(host, Waiting());
        var instance = await StartAsync(host, []);
        var store = host.Services.GetRequiredService<IWorkflowBookmarkStore>();
        var orphan = new WorkflowBookmark { Id = WorkflowIdentifiers.NewId(), InstanceId = instance.Id, NodeId = "wait", NodeInstanceId = "gone", Kind = "FutureKind", DueAt = DateTimeOffset.UtcNow.AddMinutes(-1) };
        Assert.True((await store.SaveAsync(null, [orphan], CancellationToken.None)).IsSuccess);

        Assert.Equal(0, await host.Services.GetRequiredService<DueBookmarkPoller>().PollOnceAsync(10, CancellationToken.None));

        var kept = (await store.FindAsync(null, orphan.Id, CancellationToken.None)).ValueOrThrow().ValueOrThrow();
        Assert.True(kept.DueAt > DateTimeOffset.UtcNow);
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(orphan.Id, StringComparison.Ordinal));
    }

    /// <summary>
    /// 启动装配了内存工作流的宿主，不自动轮询
    /// </summary>
    /// <param name="configure">追加的服务登记；为 <see langword="null"/> 时没有</param>
    private static Task<TestHost> StartHostAsync(Action<IServiceCollection>? configure = null)
        => TestHost.StartAsync(
            static b => b.UseFeature<InMemoryWorkflowFeature>(),
            [new($"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds", "3600")],
            configure);

    /// <summary>
    /// 一个停在等信号的定义
    /// </summary>
    private static WorkflowDefinition Waiting() => WorkflowDefinitionBuilder.Create(new WorkflowName(Name))
        .AddStart()
        .AddNode("wait", new ActivityType(ActivityTypes.WaitSignal), configure: static node => node.WithProperty(WaitSignalActivity.SignalNameProperty, "go").WithProperty(WaitSignalActivity.AcceptAnyCorrelationProperty, true))
        .AddEnd()
        .AddTransition("start", "wait").AddTransition("wait", "end")
        .Build();

    /// <summary>
    /// 建好并发布定义
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="definition">定义</param>
    private static async Task PublishAsync(TestHost host, WorkflowDefinition definition)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionCatalog>();
        var created = (await catalog.CreateAsync(definition, CancellationToken.None)).ValueOrThrow();
        (await catalog.PublishAsync(created.Id, CancellationToken.None)).ValueOrThrow();
    }

    /// <summary>
    /// 启动一个实例
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="variables">启动变量</param>
    private static async Task<WorkflowInstance> StartAsync(TestHost host, JsonObject variables)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().StartAsync(new WorkflowStartRequest { Name = new WorkflowName(Name), Variables = variables }, CancellationToken.None)).ValueOrThrow();
    }

    /// <summary>
    /// 可以让按父实例列出子实例失败的实例存储
    /// </summary>
    /// <param name="inner">被装饰的存储</param>
    /// <param name="failing">现在是否失败</param>
    private sealed class FailingListInstanceStore(IWorkflowInstanceStore inner, Func<bool> failing) : IWorkflowInstanceStore
    {
        /// <inheritdoc />
        public ValueTask<Result<IReadOnlyList<WorkflowInstance>>> ListAsync(string? tenantId, WorkflowInstanceQuery query, CancellationToken cancellationToken)
            => failing() && query.ParentInstanceId is not null
                ? ValueTask.FromResult(Result.Failure<IReadOnlyList<WorkflowInstance>>(Error.Unavailable(WorkflowErrors.StoreUnavailable, WorkflowMessages.StoreUnavailable)))
                : inner.ListAsync(tenantId, query, cancellationToken);

        /// <inheritdoc />
        public ValueTask<Result<Maybe<WorkflowInstance>>> FindAsync(string? tenantId, string id, CancellationToken cancellationToken) => inner.FindAsync(tenantId, id, cancellationToken);

        /// <inheritdoc />
        public ValueTask<Result<IReadOnlyList<WorkflowInstance>>> FindManyAsync(string? tenantId, IReadOnlyList<string> ids, CancellationToken cancellationToken) => inner.FindManyAsync(tenantId, ids, cancellationToken);

        /// <inheritdoc />
        public ValueTask<Result> SaveAsync(string? tenantId, IReadOnlyList<WorkflowInstance> instances, CancellationToken cancellationToken) => inner.SaveAsync(tenantId, instances, cancellationToken);

        /// <inheritdoc />
        public ValueTask<Result> DeleteAsync(string? tenantId, IReadOnlyList<string> ids, CancellationToken cancellationToken) => inner.DeleteAsync(tenantId, ids, cancellationToken);

        /// <inheritdoc />
        public ValueTask<Result<Maybe<WorkflowNodeInstance>>> FindNodeInstanceAsync(string? tenantId, string id, CancellationToken cancellationToken) => inner.FindNodeInstanceAsync(tenantId, id, cancellationToken);

        /// <inheritdoc />
        public ValueTask<Result<long>> CountAsync(string? tenantId, WorkflowInstanceQuery query, CancellationToken cancellationToken) => inner.CountAsync(tenantId, query, cancellationToken);

        /// <inheritdoc />
        public ValueTask<Result<IReadOnlyList<WorkflowNodeInstance>>> NodeInstancesAsync(string? tenantId, string instanceId, CancellationToken cancellationToken) => inner.NodeInstancesAsync(tenantId, instanceId, cancellationToken);

        /// <inheritdoc />
        public ValueTask<Result> SaveNodeInstancesAsync(string? tenantId, IReadOnlyList<WorkflowNodeInstance> nodeInstances, CancellationToken cancellationToken) => inner.SaveNodeInstancesAsync(tenantId, nodeInstances, cancellationToken);
    }
}
