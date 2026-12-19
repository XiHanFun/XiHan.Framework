// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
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
/// 子流程结束时对父实例的回调：父实例挂起、几个子流程同时结束都不丢
/// </summary>
public sealed class ChildCallbackTests
{
    /// <summary>
    /// 等信号的子流程名
    /// </summary>
    private const string Child = "child";

    /// <summary>
    /// 子流程等的信号名
    /// </summary>
    private const string Signal = "go";

    [Fact]
    public async Task SubWorkflow_EndingWhileTheParentIsSuspended_ContinuesTheParentOnResume()
    {
        await using var host = await StartHostAsync();
        await PublishAsync(host, SubWorkflowParent("single"));
        var parent = await StartAsync(host, "single", []);
        await EngineAsync(host, engine => engine.SuspendAsync(parent.Id, "hold", CancellationToken.None));

        // 挂起期间子流程结束：父实例不推进
        await SignalChildAsync(host, await SingleChildAsync(host, parent.Id), 7);
        Assert.Equal(WorkflowInstanceStatus.Suspended, (await InstanceAsync(host, parent.Id)).Status);

        // 恢复时补上这次回调，子流程的变量照样取回
        var resumed = await EngineAsync(host, engine => engine.ResumeInstanceAsync(parent.Id, CancellationToken.None));
        Assert.Equal(WorkflowInstanceStatus.Completed, resumed.Status);
        Assert.Equal(7, resumed.Variables["result"]!["amount"]!.GetValue<int>());
    }

    [Fact]
    public async Task SubWorkflow_CancelledWhileTheParentIsSuspended_FaultsTheParentOnResume()
    {
        await using var host = await StartHostAsync();
        await PublishAsync(host, SubWorkflowParent("single"));
        var parent = await StartAsync(host, "single", []);
        await EngineAsync(host, engine => engine.SuspendAsync(parent.Id, "hold", CancellationToken.None));
        var child = await SingleChildAsync(host, parent.Id);
        await EngineAsync(host, engine => engine.CancelAsync(child, "stop", CancellationToken.None));

        var resumed = await EngineAsync(host, engine => engine.ResumeInstanceAsync(parent.Id, CancellationToken.None));

        Assert.Equal((WorkflowInstanceStatus.Faulted, "sub"), (resumed.Status, resumed.FaultNodeId));
    }

    [Fact]
    public async Task ForEach_ChildrenEndingWhileTheParentIsSuspended_AreCountedOnceEachOnResume()
    {
        await using var host = await StartHostAsync();
        await PublishAsync(host, ForEachParent("fan-out"));
        var parent = await StartAsync(host, "fan-out", new JsonObject { ["items"] = new JsonArray(0, 1, 2, 3) });
        var children = await ChildrenAsync(host, parent.Id);
        Assert.Equal(4, children.Count);

        // 挂起之前结束一个，挂起期间结束两个，留一个在恢复之后结束
        await SignalChildAsync(host, children[0], 10);
        await EngineAsync(host, engine => engine.SuspendAsync(parent.Id, "hold", CancellationToken.None));
        await SignalChildAsync(host, children[1], 11);
        await SignalChildAsync(host, children[2], 12);

        // 恢复后还差一个：不提前完成，也不重复计数
        var resumed = await EngineAsync(host, engine => engine.ResumeInstanceAsync(parent.Id, CancellationToken.None));
        Assert.Equal(WorkflowInstanceStatus.Running, resumed.Status);
        await SignalChildAsync(host, children[3], 13);

        var done = await InstanceAsync(host, parent.Id);
        Assert.Equal(WorkflowInstanceStatus.Completed, done.Status);
        Assert.Equal([10, 11, 12, 13], ((JsonArray)done.Variables["results"]!).Select(static item => item!["amount"]!.GetValue<int>()));
    }

    [Fact]
    public async Task ForEach_ChildrenEndingAtTheSameTime_AllReachTheParent()
    {
        await using var host = await StartHostAsync();
        await PublishAsync(host, ForEachParent("fan-out"));
        var parent = await StartAsync(host, "fan-out", new JsonObject { ["items"] = new JsonArray([.. Enumerable.Range(0, 16).Select(static i => (JsonNode?)i)]) });
        var children = await ChildrenAsync(host, parent.Id);

        // 各自在自己的调用里同时结束：父节点的书签每收一个回调就换一个，后到的不能因此丢掉
        await Task.WhenAll(children.Select((child, index) => Task.Run(() => SignalChildAsync(host, child, index))));

        var done = await InstanceAsync(host, parent.Id);
        Assert.Equal(WorkflowInstanceStatus.Completed, done.Status);
        Assert.Equal(16, ((JsonArray)done.Variables["results"]!).Count);
    }

    [Fact]
    public async Task ForEach_ChildEndingWhileTheParentSwapsItsBookmark_StillReachesTheParent()
    {
        var swapping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = false;
        await using var host = await StartHostAsync(async bookmarks =>
        {
            // 只停第一次换书签：此时旧的已经删掉，新的还没存
            if (bookmarks.Any(static bookmark => bookmark.Kind == BookmarkKinds.SubWorkflow) && Interlocked.Exchange(ref armed, false))
            {
                swapping.SetResult();
                await release.Task;
            }
        });
        await PublishAsync(host, ForEachParent("fan-out"));
        var parent = await StartAsync(host, "fan-out", new JsonObject { ["items"] = new JsonArray(0, 1) });
        var children = await ChildrenAsync(host, parent.Id);

        Volatile.Write(ref armed, true);
        var first = Task.Run(() => SignalChildAsync(host, children[0], 10));
        await swapping.Task.WaitAsync(TimeSpan.FromSeconds(30));
        // 第二个在空档里结束：它要等父实例的锁，而不是因为看不到书签就当没人等
        var second = Task.Run(() => SignalChildAsync(host, children[1], 11));
        await Task.WhenAny(second, Task.Delay(TimeSpan.FromMilliseconds(300)));
        release.SetResult();
        await Task.WhenAll(first, second);

        var done = await InstanceAsync(host, parent.Id);
        Assert.Equal(WorkflowInstanceStatus.Completed, done.Status);
        Assert.Equal([10, 11], ((JsonArray)done.Variables["results"]!).Select(static item => item!["amount"]!.GetValue<int>()));
    }

    /// <summary>
    /// 起一个内存工作流宿主，并发布等信号的子流程
    /// </summary>
    /// <param name="onBookmarksSaving">存书签前调用；为 <see langword="null"/> 时用原样的存储</param>
    private static async Task<TestHost> StartHostAsync(Func<IReadOnlyList<WorkflowBookmark>, ValueTask>? onBookmarksSaving = null)
    {
        var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryWorkflowFeature>(),
            [new($"{InMemoryWorkflowOptions.ConfigurationSection}:PollIntervalSeconds", "3600")],
            services =>
            {
                // 换上带钩子的书签存储，其余照旧
                if (onBookmarksSaving is not null)
                {
                    services.AddSingleton<IWorkflowBookmarkStore>(sp => new ScanHookBookmarkStore(sp.GetRequiredService<InMemoryWorkflowBookmarkStore>(), null, onBookmarksSaving));
                }
            });
        await PublishAsync(host, WorkflowDefinitionBuilder.Create(new WorkflowName(Child))
            .AddStart()
            .AddNode("wait", new ActivityType(ActivityTypes.WaitSignal), configure: static node => node.WithProperty(WaitSignalActivity.SignalNameProperty, Signal).WithProperty(WaitSignalActivity.AcceptAnyCorrelationProperty, true))
            .AddEnd()
            .AddTransition("start", "wait").AddTransition("wait", "end")
            .Build());
        return host;
    }

    /// <summary>
    /// 等一个子流程的父流程
    /// </summary>
    /// <param name="name">定义名</param>
    private static WorkflowDefinition SubWorkflowParent(string name)
        => WorkflowDefinitionBuilder.Create(new WorkflowName(name))
            .AddStart()
            .AddNode("sub", new ActivityType(ActivityTypes.SubWorkflow), configure: static node => node
                .WithProperty(SubWorkflowActivity.DefinitionNameProperty, Child)
                .WithProperty(SubWorkflowActivity.ResultVariableProperty, "result"))
            .AddEnd()
            .AddTransition("start", "sub").AddTransition("sub", "end")
            .Build();

    /// <summary>
    /// 对 <c>items</c> 并行启动子流程的父流程
    /// </summary>
    /// <param name="name">定义名</param>
    private static WorkflowDefinition ForEachParent(string name)
        => WorkflowDefinitionBuilder.Create(new WorkflowName(name))
            .AddStart()
            .AddNode("each", new ActivityType(ActivityTypes.ForEach), configure: static node => node
                .WithProperty(ForEachActivity.ItemsProperty, "items")
                .WithProperty(ForEachActivity.ParallelProperty, true)
                .WithProperty(SubWorkflowActivity.DefinitionNameProperty, Child)
                .WithProperty(SubWorkflowActivity.ResultVariableProperty, "results"))
            .AddEnd()
            .AddTransition("start", "each").AddTransition("each", "end")
            .Build();

    /// <summary>
    /// 建并发布定义
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="definition">流程定义</param>
    private static async Task PublishAsync(TestHost host, WorkflowDefinition definition)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionCatalog>();
        var created = (await catalog.CreateAsync(definition, CancellationToken.None)).ValueOrThrow();
        (await catalog.PublishAsync(created.Id, CancellationToken.None)).ValueOrThrow();
    }

    /// <summary>
    /// 在新的作用域里对引擎执行一个操作，失败即抛出
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="action">要执行的操作</param>
    private static async Task<WorkflowInstance> EngineAsync(TestHost host, Func<IWorkflowEngine, ValueTask<Result<WorkflowInstance>>> action)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return (await action(scope.ServiceProvider.GetRequiredService<IWorkflowEngine>())).ValueOrThrow();
    }

    /// <summary>
    /// 启动实例
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="name">定义名</param>
    /// <param name="variables">启动变量</param>
    private static Task<WorkflowInstance> StartAsync(TestHost host, string name, JsonObject variables)
        => EngineAsync(host, engine => engine.StartAsync(new WorkflowStartRequest { Name = new WorkflowName(name), Variables = variables }, CancellationToken.None));

    /// <summary>
    /// 读实例的当前状态
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="id">实例 ID</param>
    private static async Task<WorkflowInstance> InstanceAsync(TestHost host, string id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().FindInstanceAsync(id, CancellationToken.None)).ValueOrThrow().ValueOrThrow();
    }

    /// <summary>
    /// 父实例的子实例 ID，按创建次序
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="parentId">父实例 ID</param>
    private static async Task<IReadOnlyList<string>> ChildrenAsync(TestHost host, string parentId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var found = (await scope.ServiceProvider.GetRequiredService<IWorkflowEngine>().ListInstancesAsync(new WorkflowInstanceQuery { ParentInstanceId = parentId }, CancellationToken.None)).ValueOrThrow();
        return found.Select(static child => child.Id).ToList();
    }

    /// <summary>
    /// 父实例唯一的子实例 ID
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="parentId">父实例 ID</param>
    private static async Task<string> SingleChildAsync(TestHost host, string parentId) => Assert.Single(await ChildrenAsync(host, parentId));

    /// <summary>
    /// 让一个子实例收到信号并结束
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="childId">子实例 ID</param>
    /// <param name="amount">写进子实例变量的值</param>
    private static async Task SignalChildAsync(TestHost host, string childId, int amount)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var engine = scope.ServiceProvider.GetRequiredService<IWorkflowEngine>();
        var bookmark = Assert.Single((await engine.BookmarksAsync(childId, CancellationToken.None)).ValueOrThrow());
        var ended = (await engine.ResumeAsync(bookmark.Id, new JsonObject { ["amount"] = amount }, null, CancellationToken.None)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Completed, ended.Status);
    }
}
