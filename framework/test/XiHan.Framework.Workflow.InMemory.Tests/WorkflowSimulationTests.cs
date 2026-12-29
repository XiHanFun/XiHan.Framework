// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Testing;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Assignees;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Simulation;
using XiHan.Framework.Workflow.Abstractions.Tasks;

namespace XiHan.Framework.Workflow.InMemory.Tests;

/// <summary>
/// 推演怎样区分并行路径的汇合与真正的循环
/// </summary>
public sealed class WorkflowSimulationTests
{
    [Fact]
    public async Task ParallelPathsMeetingWithoutAJoin_AreNotALoop()
    {
        // 两条并行路径直接汇到 review，中间没有汇合节点；review 之后还有一步
        var definition = Fork("meet")
            .AddUserTask("review", "Review", static node => node.WithAssigneeRule(AssigneeRuleTypes.User, "carol"))
            .AddUserTask("archive", "Archive", static node => node.WithAssigneeRule(AssigneeRuleTypes.User, "dave"))
            .AddTransition("left", "review").AddTransition("right", "review")
            .AddTransition("review", "archive")
            .Build();
        await using var host = await StartHostAsync();

        var simulated = await SimulateAsync(host, definition);

        Assert.Equal((WorkflowSimulationEnd.Completed, null), (simulated.End, simulated.StoppedAtNodeId));
        // 汇到的节点只走一次，它之后的也照常走到
        Assert.Equal(["start", "fork", "left", "right", "review", "archive"], simulated.Steps.Select(static step => step.NodeId));
    }

    [Fact]
    public async Task ParallelPathsMeetingWithoutAJoin_RunToTheEndInTheEngine()
    {
        // 推演要与引擎一致：同样形状的流程能发布，执行起来也走得完
        var definition = WorkflowDefinitionBuilder.Create(new WorkflowName("meet-run"))
            .AddStart()
            .AddParallel("fork")
            .AddNode("left", new ActivityType(ActivityTypes.Log)).AddNode("right", new ActivityType(ActivityTypes.Log)).AddNode("review", new ActivityType(ActivityTypes.Log))
            .AddTransition("start", "fork").AddTransition("fork", "left").AddTransition("fork", "right")
            .AddTransition("left", "review").AddTransition("right", "review")
            .Build();
        await using var host = await StartHostAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionCatalog>();
        var created = (await catalog.CreateAsync(definition, CancellationToken.None)).ValueOrThrow();
        (await catalog.PublishAsync(created.Id, CancellationToken.None)).ValueOrThrow();

        var engine = scope.ServiceProvider.GetRequiredService<IWorkflowEngine>();
        var ran = (await engine.StartAsync(new WorkflowStartRequest { Name = definition.Name }, CancellationToken.None)).ValueOrThrow();
        var simulated = await SimulateAsync(host, definition);

        Assert.Equal((WorkflowInstanceStatus.Completed, WorkflowSimulationEnd.Completed), (ran.Status, simulated.End));
    }

    [Fact]
    public async Task PathsOfDifferentLengthMeeting_AreNotALoop()
    {
        // 短的一条先到 review 并走了下去，长的一条后到
        var definition = Fork("uneven")
            .AddUserTask("extra", "Extra", static node => node.WithAssigneeRule(AssigneeRuleTypes.User, "erin"))
            .AddUserTask("review", "Review", static node => node.WithAssigneeRule(AssigneeRuleTypes.User, "carol"))
            .AddTransition("left", "review").AddTransition("right", "extra").AddTransition("extra", "review")
            .Build();
        await using var host = await StartHostAsync();

        var simulated = await SimulateAsync(host, definition);

        Assert.Equal(WorkflowSimulationEnd.Completed, simulated.End);
        Assert.Single(simulated.Steps, static step => step.NodeId == "review");
    }

    [Fact]
    public async Task APathReturningToItsOwnAncestor_IsStillALoop_EvenWithParallelPaths()
    {
        // 右边一条驳回回到分叉之前：两条路径又汇到同一处也不能盖掉这个循环
        var definition = Fork("back")
            .AddDecision("check")
            .AddUserTask("review", "Review", static node => node.WithAssigneeRule(AssigneeRuleTypes.User, "carol"))
            .AddTransition("left", "review").AddTransition("right", "check")
            .AddTransition("check", "fork", "outcome == 'rejected'").AddDefaultTransition("check", "review")
            .Build();
        await using var host = await StartHostAsync();

        var simulated = await SimulateAsync(host, definition, new Dictionary<string, string> { ["left"] = UserTaskOutcomes.Rejected, ["right"] = UserTaskOutcomes.Rejected, ["review"] = UserTaskOutcomes.Rejected });

        Assert.Equal((WorkflowSimulationEnd.Looped, "fork"), (simulated.End, simulated.StoppedAtNodeId));
    }

    [Fact]
    public async Task TwoPathsFeedingEachOther_AreALoop()
    {
        // 左右互相指向对方：谁都不是对方第一次到达的来源，照样会一直循环
        var definition = Fork("cross").AddTransition("left", "right").AddTransition("right", "left").Build();
        await using var host = await StartHostAsync();

        Assert.Equal(WorkflowSimulationEnd.Looped, (await SimulateAsync(host, definition)).End);
    }

    [Fact]
    public async Task ALoopBesideAPathReachingTheEnd_EndsWhereTheEngineWould()
    {
        // 左边驳回后绕回自己，右边多走一步到结束节点：结束节点结束整个流程，不管谁先走到
        var definition = Fork("beside")
            .AddUserTask("extra", "Extra", static node => node.WithAssigneeRule(AssigneeRuleTypes.User, "erin"))
            .AddEnd("end", outcome: "done")
            .AddTransition("left", "left").AddTransition("right", "extra").AddTransition("extra", "end")
            .Build();
        await using var host = await StartHostAsync();

        var simulated = await SimulateAsync(host, definition);

        Assert.Equal((WorkflowSimulationEnd.Completed, "done"), (simulated.End, simulated.Outcome));
    }

    /// <summary>
    /// 「开始 → 并行 → 左右两个用户任务」的定义开头
    /// </summary>
    /// <param name="name">定义名</param>
    private static WorkflowDefinitionBuilder Fork(string name)
        => WorkflowDefinitionBuilder.Create(new WorkflowName(name))
            .AddStart()
            .AddParallel("fork")
            .AddUserTask("left", "Left", static node => node.WithAssigneeRule(AssigneeRuleTypes.User, "alice"))
            .AddUserTask("right", "Right", static node => node.WithAssigneeRule(AssigneeRuleTypes.User, "bob"))
            .AddTransition("start", "fork").AddTransition("fork", "left").AddTransition("fork", "right");

    /// <summary>
    /// 起一个内存工作流宿主
    /// </summary>
    private static Task<TestHost> StartHostAsync() => TestHost.StartAsync(static b => b.UseFeature<InMemoryWorkflowFeature>());

    /// <summary>
    /// 推演一个定义，被拒绝即抛出
    /// </summary>
    /// <param name="host">测试宿主</param>
    /// <param name="definition">流程定义</param>
    /// <param name="outcomes">节点 ID → 假定的结果；为 <see langword="null"/> 时都取缺省</param>
    private static async Task<WorkflowSimulation> SimulateAsync(TestHost host, WorkflowDefinition definition, IReadOnlyDictionary<string, string>? outcomes = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var request = outcomes is null ? new WorkflowSimulationRequest(definition) : new WorkflowSimulationRequest(definition) { Outcomes = outcomes };
        return (await scope.ServiceProvider.GetRequiredService<IWorkflowSimulator>().SimulateAsync(request, CancellationToken.None)).ValueOrThrow();
    }
}
