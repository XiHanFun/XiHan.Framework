// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.MultiTenancy.Abstractions.Tenants;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Assignees;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Events;
using XiHan.Framework.Workflow.Abstractions.ExternalTasks;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Simulation;
using XiHan.Framework.Workflow.Abstractions.Tasks;
using Xunit;

namespace XiHan.Framework.Workflow.Conformance.Engine;

/// <summary>
/// 用户任务增强与外部任务的一致性套件（RFC-0021）
/// </summary>
/// <remarks>
/// 会签阈值、认领与释放、退回、催办、条件查询、任务元数据与周期提醒、外部任务的领取 / 完成 / 失败 / 锁、两种书签不能绕过服务经引擎消费、减签、撤销、退回发起人与重新提交、推演。Provider 继承并实现 <see cref="StartAsync"/>：装配被测特性，并把套件的记录器、活动与处理器登记进容器
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class WorkflowTaskConformance
{
    /// <summary>
    /// 外部任务用例的主题
    /// </summary>
    private const string PaymentTopic = "conf.pay";

    /// <summary>
    /// 启动装配了被测 Provider 的宿主
    /// </summary>
    /// <remarks>
    /// <paramref name="configure"/> 登记套件的记录器与活动，必须在宿主构建前应用；<paramref name="configuration"/> 是额外配置
    /// </remarks>
    /// <param name="configure">登记套件的记录器、活动与处理器的动作</param>
    /// <param name="configuration">额外的配置项；没有时为 <see langword="null"/></param>
    /// <returns>已启动的宿主，由用例释放</returns>
    protected abstract Task<WorkflowEngineHost> StartAsync(Action<IServiceCollection> configure, IEnumerable<KeyValuePair<string, string?>>? configuration = null);

    /// <summary>
    /// 用例 1：会签阈值
    /// </summary>
    /// <remarks>
    /// 人数阈值达到即通过；百分比按指派人数向上取整；剩余人数到不了阈值即拒绝；缺省阈值为全部，一人拒绝立即拒绝
    /// </remarks>
    [Fact]
    public async Task Threshold_All_CompletesAtCountOrPercent()
    {
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-threshold-count", UserTaskCompletionPolicy.All, ["alice", "bob", "carol"], node => node.WithProperty(UserTaskActivity.ApprovalThresholdProperty, 2))).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-threshold-percent", UserTaskCompletionPolicy.All, ["alice", "bob", "carol"], node => node.WithProperty(UserTaskActivity.ApprovalThresholdProperty, "50%"))).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-threshold-all", UserTaskCompletionPolicy.All, ["alice", "bob", "carol"])).ConfigureAwait(false);

        // 人数阈值 2：两人通过即通过，第三人的书签随节点一起清掉
        var count = (await host.StartAsync(new WorkflowName("conf-threshold-count")).ConfigureAwait(false)).ValueOrThrow();
        var alice = await TaskOfAsync(host, "alice", count.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(alice.Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var bob = await TaskOfAsync(host, "bob", count.Id).ConfigureAwait(false);
        var approved = (await host.CompleteAsync(bob.Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowInstanceStatus.Completed, "approved"), (approved.Status, approved.Outcome));
        Assert.Empty((await host.PendingAsync("carol").ConfigureAwait(false)).Where(task => task.InstanceId == count.Id));
        Assert.Empty(await host.BookmarksAsync(count.Id).ConfigureAwait(false));

        // 百分比 50% 的三人 → 向上取整为 2
        var percent = (await host.StartAsync(new WorkflowName("conf-threshold-percent")).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync((await TaskOfAsync(host, "carol", percent.Id).ConfigureAwait(false)).Id, "carol", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var percentDone = (await host.CompleteAsync((await TaskOfAsync(host, "alice", percent.Id).ConfigureAwait(false)).Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowInstanceStatus.Completed, "approved"), (percentDone.Status, percentDone.Outcome));

        // 人数阈值 2：一人拒绝还有两人能通过，继续等；第二人拒绝后剩一人到不了 2，拒绝
        var mixed = (await host.StartAsync(new WorkflowName("conf-threshold-count")).ConfigureAwait(false)).ValueOrThrow();
        var firstReject = (await host.CompleteAsync((await TaskOfAsync(host, "alice", mixed.Id).ConfigureAwait(false)).Id, "alice", UserTaskOutcomes.Rejected).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, firstReject.Status);
        Assert.Equal(2, (await host.BookmarksAsync(mixed.Id).ConfigureAwait(false)).Count);
        var secondReject = (await host.CompleteAsync((await TaskOfAsync(host, "bob", mixed.Id).ConfigureAwait(false)).Id, "bob", UserTaskOutcomes.Rejected).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowInstanceStatus.Completed, "rejected"), (secondReject.Status, secondReject.Outcome));
        Assert.Empty((await host.PendingAsync("carol").ConfigureAwait(false)).Where(task => task.InstanceId == mixed.Id));

        // 缺省阈值 = 全部：一人拒绝立即拒绝
        var strict = (await host.StartAsync(new WorkflowName("conf-threshold-all")).ConfigureAwait(false)).ValueOrThrow();
        var strictDone = (await host.CompleteAsync((await TaskOfAsync(host, "bob", strict.Id).ConfigureAwait(false)).Id, "bob", UserTaskOutcomes.Rejected).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowInstanceStatus.Completed, "rejected"), (strictDone.Status, strictDone.Outcome));
        Assert.Empty((await host.PendingAsync("alice").ConfigureAwait(false)).Where(task => task.InstanceId == strict.Id));
        Assert.Equal(["approved", "approved", "rejected", "rejected"], log.Outcomes);

        // 阈值取值不合法：发布时被定义校验拒绝
        var invalid = await host.InScopeAsync(async sp =>
        {
            var catalog = sp.GetRequiredService<IWorkflowDefinitionCatalog>();
            var created = (await catalog.CreateAsync(Approval("conf-threshold-invalid", UserTaskCompletionPolicy.All, ["alice"], node => node.WithProperty(UserTaskActivity.ApprovalThresholdProperty, "150%")), CancellationToken.None).ConfigureAwait(false)).ValueOrThrow();
            return await catalog.PublishAsync(created.Id, CancellationToken.None).ConfigureAwait(false);
        }).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.DefinitionInvalid, invalid.Error?.Code);
    }

    /// <summary>
    /// 用例 2：认领（Any）撤下其他指派人的书签，其他人既不能完成也不能认领
    /// </summary>
    /// <remarks>
    /// 认领人加签后新人认领被拒（已被认领）；非认领人释放被拒；释放后其他人重新拿到待办；Sequential 不支持认领；事件记录认领与释放
    /// </remarks>
    [Fact]
    public async Task Claim_Release_AndGuards()
    {
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-claim", UserTaskCompletionPolicy.Any, ["alice", "bob"])).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-claim-seq", UserTaskCompletionPolicy.Sequential, ["alice", "bob"])).ConfigureAwait(false);

        var instance = (await host.StartAsync(new WorkflowName("conf-claim")).ConfigureAwait(false)).ValueOrThrow();
        var alice = await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false);
        var bob = await TaskOfAsync(host, "bob", instance.Id).ConfigureAwait(false);
        Assert.Null(alice.ClaimedBy);

        Assert.Equal(WorkflowErrors.TaskDenied, (await ClaimAsync(host, alice.Id, "carol").ConfigureAwait(false)).Error?.Code);
        Assert.Null((await ClaimAsync(host, alice.Id, "alice").ConfigureAwait(false)).Error);
        Assert.Empty((await host.PendingAsync("bob").ConfigureAwait(false)).Where(task => task.InstanceId == instance.Id));
        var claimed = await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false);
        Assert.Equal((alice.Id, "alice"), (claimed.Id, claimed.ClaimedBy));
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await host.CompleteAsync(bob.Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await ClaimAsync(host, bob.Id, "bob").ConfigureAwait(false)).Error?.Code);

        // 本人重复认领幂等；认领人加签后新人拿到书签但认领被拒；非认领人释放被拒
        Assert.Null((await ClaimAsync(host, alice.Id, "alice").ConfigureAwait(false)).Error);
        Assert.Null((await host.AddAssigneesAsync(alice.Id, "alice", "dave").ConfigureAwait(false)).Error);
        var dave = await TaskOfAsync(host, "dave", instance.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.AssigneeExists, (await ClaimAsync(host, dave.Id, "dave").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.TaskDenied, (await ReleaseAsync(host, dave.Id, "dave").ConfigureAwait(false)).Error?.Code);

        // 释放：bob 重新拿到待办（新书签），dave 的保留，alice 的不再标认领
        Assert.Null((await ReleaseAsync(host, alice.Id, "alice").ConfigureAwait(false)).Error);
        var bobAgain = await TaskOfAsync(host, "bob", instance.Id).ConfigureAwait(false);
        Assert.NotEqual(bob.Id, bobAgain.Id);
        Assert.Null((await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false)).ClaimedBy);
        Assert.Equal(dave.Id, (await TaskOfAsync(host, "dave", instance.Id).ConfigureAwait(false)).Id);
        Assert.Equal(3, (await host.BookmarksAsync(instance.Id).ConfigureAwait(false)).Count);
        Assert.Equal(WorkflowErrors.TaskDenied, (await ReleaseAsync(host, alice.Id, "alice").ConfigureAwait(false)).Error?.Code);

        // 再认领后由认领人完成：Any 首个通过即完成
        Assert.Null((await ClaimAsync(host, bobAgain.Id, "bob").ConfigureAwait(false)).Error);
        var completed = (await host.CompleteAsync(bobAgain.Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowInstanceStatus.Completed, "approved"), (completed.Status, completed.Outcome));
        Assert.Empty(await host.BookmarksAsync(instance.Id).ConfigureAwait(false));

        var claimedEvents = log.EventsOf(WorkflowTopics.TaskClaimed).Where(data => data.InstanceId == instance.Id).ToList();
        Assert.Equal(["alice", "alice", "bob"], claimedEvents.Select(static data => data.ActorId));
        Assert.Equal(alice.Id, claimedEvents[0].TaskId);
        var released = Assert.Single(log.EventsOf(WorkflowTopics.TaskReleased));
        Assert.Equal(("alice", alice.Id), (released.ActorId, released.TaskId));

        // Sequential 不支持认领
        var sequential = (await host.StartAsync(new WorkflowName("conf-claim-seq")).ConfigureAwait(false)).ValueOrThrow();
        var first = await TaskOfAsync(host, "alice", sequential.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.InputInvalid, (await ClaimAsync(host, first.Id, "alice").ConfigureAwait(false)).Error?.Code);
    }

    /// <summary>
    /// 用例 3：退回
    /// </summary>
    /// <remarks>
    /// 缺省目标是本节点之前最近完成的用户任务，以跳转实现（本节点实例取消、目标节点新建实例、上游指派人重新拿到待办），节点历史记 <c>returned</c>；指定的目标不存在被拒；没有上游用户任务时退回 <c>Start</c> 之后的首个节点
    /// </remarks>
    [Fact]
    public async Task Return_JumpsBack_AndRecordsHistory()
    {
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        await host.PublishAsync(WorkflowDefinitionBuilder.Create(new WorkflowName("conf-return"))
            .AddStart()
            .AddUserTask("first", "First", node => node.WithAssigneeRule(AssigneeRuleTypes.User, "alice"))
            .AddUserTask("second", "Second", node => node.WithAssigneeRule(AssigneeRuleTypes.User, "bob"))
            .AddEnd()
            .AddTransition("start", "first").AddTransition("first", "second").AddTransition("second", "end")
            .Build()).ConfigureAwait(false);
        await host.PublishAsync(WorkflowDefinitionBuilder.Create(new WorkflowName("conf-return-first"))
            .AddStart()
            .AddNode("a", new ActivityType(RecordActivity.TypeName))
            .AddUserTask("task", "Task", node => node.WithAssigneeRule(AssigneeRuleTypes.User, "alice"))
            .AddEnd()
            .AddTransition("start", "a").AddTransition("a", "task").AddTransition("task", "end")
            .Build()).ConfigureAwait(false);

        var instance = (await host.StartAsync(new WorkflowName("conf-return")).ConfigureAwait(false)).ValueOrThrow();
        var first = await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(first.Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var second = await TaskOfAsync(host, "bob", instance.Id).ConfigureAwait(false);
        Assert.Empty((await host.PendingAsync("alice").ConfigureAwait(false)).Where(task => task.InstanceId == instance.Id));

        Assert.Equal(WorkflowErrors.TaskDenied, (await ReturnAsync(host, second.Id, "carol").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.InputInvalid, (await ReturnAsync(host, second.Id, "bob", "nope").ConfigureAwait(false)).Error?.Code);
        Assert.Single(await host.BookmarksAsync(instance.Id).ConfigureAwait(false));

        var returned = (await ReturnAsync(host, second.Id, "bob", comment: "fix the amount").ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, returned.Status);
        var firstAgain = await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false);
        Assert.Equal("first", firstAgain.NodeId);
        Assert.NotEqual(first.Id, firstAgain.Id);
        Assert.Empty((await host.PendingAsync("bob").ConfigureAwait(false)).Where(task => task.InstanceId == instance.Id));
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await host.CompleteAsync(second.Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).Error?.Code);

        var nodes = await host.NodeInstancesAsync(instance.Id).ConfigureAwait(false);
        var canceled = Assert.Single(nodes, node => node.NodeId == "second");
        Assert.Equal(WorkflowNodeInstanceStatus.Canceled, canceled.Status);
        var history = Assert.IsType<JsonArray>(canceled.State[UserTaskPayloadKeys.History]);
        var entry = Assert.IsType<JsonObject>(Assert.Single(history));
        Assert.Equal(("bob", "returned", "fix the amount"), (entry[UserTaskPayloadKeys.ActorId]?.GetValue<string>(), entry[UserTaskPayloadKeys.Outcome]?.GetValue<string>(), entry[UserTaskPayloadKeys.Comment]?.GetValue<string>()));
        Assert.Equal([WorkflowNodeInstanceStatus.Completed, WorkflowNodeInstanceStatus.Suspended], nodes.Where(node => node.NodeId == "first").Select(static node => node.Status));

        var returnedEvent = Assert.Single(log.EventsOf(WorkflowTopics.TaskReturned));
        Assert.Equal(("bob", "first", "fix the amount", second.Id), (returnedEvent.ActorId, returnedEvent.NodeId, returnedEvent.Reason, returnedEvent.TaskId));
        Assert.Single(log.EventsOf(WorkflowTopics.InstanceJumped));

        // 退回后重新走完
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(firstAgain.Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var secondAgain = await TaskOfAsync(host, "bob", instance.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowInstanceStatus.Completed, (await host.CompleteAsync(secondAgain.Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);

        // 没有上游用户任务：退回 Start 之后的首个节点，它再执行一次
        var fromStart = (await host.StartAsync(new WorkflowName("conf-return-first")).ConfigureAwait(false)).ValueOrThrow();
        var task = await TaskOfAsync(host, "alice", fromStart.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowInstanceStatus.Running, (await ReturnAsync(host, task.Id, "alice").ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal(2, log.Executed.Count(executed => executed.InstanceId == fromStart.Id && executed.NodeId == "a"));
        Assert.NotEqual(task.Id, (await TaskOfAsync(host, "alice", fromStart.Id).ConfigureAwait(false)).Id);
        Assert.Equal("a", log.EventsOf(WorkflowTopics.TaskReturned).Single(data => data.InstanceId == fromStart.Id).NodeId);
    }

    /// <summary>
    /// 用例 4：催办只发事件、不改状态
    /// </summary>
    /// <remarks>
    /// 催办人不必是指派人；任务不存在被拒
    /// </remarks>
    [Fact]
    public async Task Urge_PublishesEvent()
    {
        // 准备：alice 有一个待办，发起人是 starter
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-urge", UserTaskCompletionPolicy.Any, ["alice"])).ConfigureAwait(false);
        var instance = (await host.StartAsync(new WorkflowName("conf-urge"), starterId: "starter").ConfigureAwait(false)).ValueOrThrow();
        var task = await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false);

        // 催办人不是指派人也可以；任务不存在则报书签不存在
        Assert.Null((await UrgeAsync(host, task.Id, "starter", "please hurry").ConfigureAwait(false)).Error);
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await UrgeAsync(host, "missing", "starter").ConfigureAwait(false)).Error?.Code);
        // 事件带着催办人、意见、被催的指派人与任务
        var urged = Assert.Single(log.EventsOf(WorkflowTopics.TaskUrged));
        Assert.Equal(("starter", "please hurry", "alice", task.Id, instance.Id), (urged.ActorId, urged.Reason, urged.AssigneeId, urged.TaskId, urged.InstanceId));

        // 任务与实例的状态都没有变，指派人照常办理
        Assert.Equal(task.Id, (await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false)).Id);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.InstanceAsync(instance.Id).ConfigureAwait(false)).Status);
        Assert.Equal(WorkflowInstanceStatus.Completed, (await host.CompleteAsync(task.Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        // 办理之后任务已经消费，再催办报书签不存在
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await UrgeAsync(host, task.Id, "starter").ConfigureAwait(false)).Error?.Code);
    }

    /// <summary>
    /// 用例 5：条件查询
    /// </summary>
    /// <remarks>
    /// 指派人与实例必填其一，分页越界是校验错误；按实例、节点、定义名、创建时间与关键字（任务标题、实例标题、定义名或关联 ID）过滤；按创建时间升序或降序分页，带同条件的总数；只含实例运行中的任务（挂起退出、恢复回来）
    /// </remarks>
    [Fact]
    public async Task Query_FiltersAndPages()
    {
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-query", UserTaskCompletionPolicy.All, ["alice", "bob"])).ConfigureAwait(false);
        var first = (await host.StartAsync(new WorkflowName("conf-query")).ConfigureAwait(false)).ValueOrThrow();
        var second = (await host.StartAsync(new WorkflowName("conf-query")).ConfigureAwait(false)).ValueOrThrow();
        var third = (await host.StartAsync(new WorkflowName("conf-query")).ConfigureAwait(false)).ValueOrThrow();

        Assert.Equal(WorkflowErrors.InputInvalid, (await QueryAsync(host, new UserTaskQuery()).ConfigureAwait(false)).Error?.Code);
        // 分页越界不在构造时抛出，查询返回校验错误（HTTP 400）；上限与持久化的查询条数上限一致
        foreach (var invalid in new[] { new UserTaskQuery { AssigneeId = "alice", Take = 0 }, new UserTaskQuery { AssigneeId = "alice", Take = UserTaskQuery.MaxTake + 1 }, new UserTaskQuery { AssigneeId = "alice", Skip = -1 } })
        {
            var rejected = await QueryAsync(host, invalid).ConfigureAwait(false);
            Assert.Equal(WorkflowErrors.InputInvalid, rejected.Error?.Code);
            Assert.Equal(WorkflowMessages.TaskQueryPageInvalid, rejected.Error?.MessageKey);
        }

        Assert.Equal(3, (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Take = UserTaskQuery.MaxTake }).ConfigureAwait(false)).ValueOrThrow().Total);

        var allPage = (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice" }).ConfigureAwait(false)).ValueOrThrow();
        var all = allPage.Items;
        Assert.Equal(3, allPage.Total);
        Assert.Equal([first.Id, second.Id, third.Id], all.Select(static task => task.InstanceId));
        Assert.True(all.Zip(all.Skip(1)).All(static pair => pair.First.CreatedAt <= pair.Second.CreatedAt));
        Assert.Equal([third.Id, second.Id, first.Id], (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Sorts = [new(UserTaskSortField.CreatedAt, Descending: true)] }).ConfigureAwait(false)).ValueOrThrow().Items.Select(static task => task.InstanceId));
        var page = (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Skip = 1, Take = 1 }).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(second.Id, Assert.Single(page.Items).InstanceId);
        Assert.Equal(3, page.Total);

        // 挂起的实例的任务退出结果，恢复后回来
        Assert.Equal(WorkflowInstanceStatus.Suspended, (await host.EngineAsync(engine => engine.SuspendAsync(second.Id, "hold", CancellationToken.None)).ConfigureAwait(false)).ValueOrThrow().Status);
        var held = (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice" }).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal([first.Id, third.Id], held.Items.Select(static task => task.InstanceId));
        Assert.Equal(2, held.Total);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.EngineAsync(engine => engine.ResumeInstanceAsync(second.Id, CancellationToken.None)).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal(3, (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice" }).ConfigureAwait(false)).ValueOrThrow().Total);

        var byInstance = (await QueryAsync(host, new UserTaskQuery { InstanceId = second.Id }).ConfigureAwait(false)).ValueOrThrow().Items;
        Assert.Equal(["alice", "bob"], byInstance.Select(static task => task.AssigneeId).Order());
        Assert.Equal(2, (await QueryAsync(host, new UserTaskQuery { InstanceId = second.Id, NodeId = "approve" }).ConfigureAwait(false)).ValueOrThrow().Total);
        Assert.Empty((await QueryAsync(host, new UserTaskQuery { InstanceId = second.Id, NodeId = "other" }).ConfigureAwait(false)).ValueOrThrow().Items);
        Assert.Equal("alice", Assert.Single((await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", InstanceId = third.Id }).ConfigureAwait(false)).ValueOrThrow().Items).AssigneeId);
        Assert.Equal(3, (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", DefinitionName = new WorkflowName("conf-query") }).ConfigureAwait(false)).ValueOrThrow().Total);
        Assert.Empty((await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", DefinitionName = new WorkflowName("conf-other") }).ConfigureAwait(false)).ValueOrThrow().Items);
        Assert.Empty((await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", CreatedFrom = DateTimeOffset.UtcNow.AddHours(1) }).ConfigureAwait(false)).ValueOrThrow().Items);
        Assert.Empty((await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", CreatedTo = DateTimeOffset.UtcNow.AddHours(-1) }).ConfigureAwait(false)).ValueOrThrow().Items);
        Assert.Equal(3, (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", CreatedFrom = DateTimeOffset.UtcNow.AddHours(-1), CreatedTo = DateTimeOffset.UtcNow.AddHours(1) }).ConfigureAwait(false)).ValueOrThrow().Items.Count);

        // 实例结束后它的任务不再出现
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(all[0].Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var bob = await TaskOfAsync(host, "bob", first.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowInstanceStatus.Completed, (await host.CompleteAsync(bob.Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal([second.Id, third.Id], (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice" }).ConfigureAwait(false)).ValueOrThrow().Items.Select(static task => task.InstanceId));
        Assert.Equal(0, (await QueryAsync(host, new UserTaskQuery { InstanceId = first.Id }).ConfigureAwait(false)).ValueOrThrow().Total);

        // 关键字（ADR-0096、ADR-0099）：任务标题来自节点的 Title 模板，实例标题是启动时给的显示名、没给取定义名；定义名与关联 ID 也匹配；不区分大小写，% 与 _ 按字面
        var titled = (await host.EngineAsync(engine => engine.StartAsync(new WorkflowStartRequest { Name = new WorkflowName("conf-query"), DisplayName = "Budget_2026", CorrelationId = "PO-2026/0042", Variables = new JsonObject { ["amount"] = 42 } }, CancellationToken.None)).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal([titled.Id], (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Keyword = "APPROVE 42" }).ConfigureAwait(false)).ValueOrThrow().Items.Select(static task => task.InstanceId));
        Assert.Equal([titled.Id], (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Keyword = "t_2" }).ConfigureAwait(false)).ValueOrThrow().Items.Select(static task => task.InstanceId));
        Assert.Empty((await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Keyword = "t%2" }).ConfigureAwait(false)).ValueOrThrow().Items);
        Assert.Empty((await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Keyword = "t＿2" }).ConfigureAwait(false)).ValueOrThrow().Items);
        Assert.Equal(2, (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Keyword = "approve 7" }).ConfigureAwait(false)).ValueOrThrow().Total);
        // 定义名：没给显示名的 second、third 的标题就是它，titled 的标题不是、照样按定义名匹配
        Assert.Equal([second.Id, third.Id, titled.Id], (await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Keyword = " CONF-QUERY " }).ConfigureAwait(false)).ValueOrThrow().Items.Select(static task => task.InstanceId));
        // 关联 ID：任务视图带着所属实例的关联 ID，两个指派人的任务都匹配；不跨字段
        var byCorrelation = (await QueryAsync(host, new UserTaskQuery { InstanceId = titled.Id, Keyword = "po-2026/" }).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(2, byCorrelation.Total);
        Assert.All(byCorrelation.Items, static task => Assert.Equal("PO-2026/0042", task.CorrelationId));
        Assert.Empty((await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Keyword = "2026po" }).ConfigureAwait(false)).ValueOrThrow().Items);
        Assert.Empty((await QueryAsync(host, new UserTaskQuery { AssigneeId = "alice", Keyword = "0042conf" }).ConfigureAwait(false)).ValueOrThrow().Items);
        Assert.Equal(1, (await QueryAsync(host, new UserTaskQuery { InstanceId = titled.Id, Keyword = "budget" }).ConfigureAwait(false)).ValueOrThrow().Items.Count(static task => task.AssigneeId == "bob"));
    }

    /// <summary>
    /// 用例 6：任务视图带优先级、截止时刻（相对秒数或固定时刻）与渲染后的表单键
    /// </summary>
    /// <remarks>
    /// <c>ReminderAfterSeconds</c> 周期发布提醒事件，任务完成后不再提醒
    /// </remarks>
    [Fact]
    public async Task TaskMetadata_PriorityDueFormKey_AndReminder()
    {
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-meta", UserTaskCompletionPolicy.Any, ["alice"], node => node
            .WithProperty(UserTaskActivity.PriorityProperty, 5)
            .WithProperty(UserTaskActivity.DueAfterSecondsProperty, 3600)
            .WithProperty(UserTaskActivity.FormKeyProperty, "form-{{ amount }}")
            .WithProperty(UserTaskActivity.ReminderAfterSecondsProperty, JsonValue.Create(0.05)))).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-meta-due", UserTaskCompletionPolicy.Any, ["alice"], node => node
            .WithProperty(UserTaskActivity.DueAtProperty, "2030-01-02T03:04:05Z"))).ConfigureAwait(false);

        var before = DateTimeOffset.UtcNow;
        var instance = (await host.StartAsync(new WorkflowName("conf-meta")).ConfigureAwait(false)).ValueOrThrow();
        var task = await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false);
        Assert.Equal((5, "form-7"), (task.Priority, task.FormKey));
        Assert.NotNull(task.DueAt);
        Assert.InRange(task.DueAt.Value, before.AddMinutes(59), DateTimeOffset.UtcNow.AddMinutes(61));
        var bookmarks = await host.BookmarksAsync(instance.Id).ConfigureAwait(false);
        Assert.Contains(bookmarks, bookmark => bookmark.Kind == BookmarkKinds.Reminder);
        var created = Assert.Single(log.EventsOf(WorkflowTopics.TaskCreated).Where(data => data.InstanceId == instance.Id));
        Assert.Equal(5, created.Payload?[UserTaskPayloadKeys.Priority]?.GetValue<int>());

        var fixedDue = (await host.StartAsync(new WorkflowName("conf-meta-due")).ConfigureAwait(false)).ValueOrThrow();
        var fixedTask = await TaskOfAsync(host, "alice", fixedDue.Id).ConfigureAwait(false);
        Assert.Equal(new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero), fixedTask.DueAt);
        Assert.Null(fixedTask.Priority);

        // 提醒：到期轮询各发一次，直到任务完成
        for (var round = 0; round < 2; round++)
        {
            await Task.Delay(80).ConfigureAwait(false);
            await host.PollAsync().ConfigureAwait(false);
        }

        var reminders = log.EventsOf(WorkflowTopics.TaskReminder).Where(data => data.InstanceId == instance.Id).ToList();
        Assert.True(reminders.Count >= 2, $"Expected at least two reminders but got {reminders.Count}.");
        Assert.All(reminders, reminder => Assert.Equal((task.Id, "alice"), (reminder.TaskId, reminder.AssigneeId)));

        Assert.Equal(WorkflowInstanceStatus.Completed, (await host.CompleteAsync(task.Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Empty(await host.BookmarksAsync(instance.Id).ConfigureAwait(false));
        var settled = log.EventsOf(WorkflowTopics.TaskReminder).Count(data => data.InstanceId == instance.Id);
        await Task.Delay(80).ConfigureAwait(false);
        await host.PollAsync().ConfigureAwait(false);
        Assert.Equal(settled, log.EventsOf(WorkflowTopics.TaskReminder).Count(data => data.InstanceId == instance.Id));
    }

    /// <summary>
    /// 用例 7：外部任务
    /// </summary>
    /// <remarks>
    /// 领取上锁（锁未过期时别人领不到、完成与延长锁要求持锁）；完成合并输出；带 <c>RetryAfter</c> 的失败解锁后推、尝试次数加一；不带的失败使节点故障；锁过期由轮询解锁后别人可领；事件记录创建、完成与失败
    /// </remarks>
    [Fact]
    public async Task ExternalTask_FetchCompleteFailAndLock()
    {
        var log = new ConformanceLog();
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var host = await StartAsync(services =>
        {
            Register(services, log);
            services.AddSingleton<TimeProvider>(clock);
        }).ConfigureAwait(false);
        await host.PublishAsync(WorkflowDefinitionBuilder.Create(new WorkflowName("conf-external"))
            .AddStart()
            .AddExternalTask("pay", PaymentTopic, new JsonObject { ["order"] = "{{ orderId }}", ["retries"] = 3 })
            .AddEnd()
            .AddTransition("start", "pay").AddTransition("pay", "end")
            .Build()).ConfigureAwait(false);

        // 领取与锁
        var instance = (await host.StartAsync(new WorkflowName("conf-external"), new JsonObject { ["orderId"] = "o-1" }).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, instance.Status);
        Assert.Single(log.EventsOf(WorkflowTopics.ExternalCreated).Where(data => data.InstanceId == instance.Id));
        Assert.Equal(WorkflowErrors.InputInvalid, (await FetchAsync(host, "w1", TimeSpan.Zero).ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.InputInvalid, (await FetchAsync(host, "w1", TimeSpan.FromMinutes(1), 0).ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.InputInvalid, (await FetchAsync(host, "w1", TimeSpan.FromMinutes(1), IWorkflowExternalTaskService.MaxTasksPerFetch + 1).ConfigureAwait(false)).Error?.Code);
        var task = Assert.Single((await FetchAsync(host, "w1", TimeSpan.FromMinutes(1)).ConfigureAwait(false)).ValueOrThrow());
        Assert.Equal((instance.Id, "pay", PaymentTopic, 1), (task.InstanceId, task.NodeId, task.Topic, task.Attempt));
        Assert.Equal(("o-1", 3, "o-1"), (task.Payload?["order"]?.GetValue<string>(), task.Payload?["retries"]?.GetValue<int>(), task.Variables?["orderId"]?.GetValue<string>()));
        Assert.True(task.LockedUntil > clock.GetUtcNow().AddSeconds(30));
        Assert.Empty((await FetchAsync(host, "w2", TimeSpan.FromMinutes(1)).ConfigureAwait(false)).ValueOrThrow());

        Assert.Equal(WorkflowErrors.ExternalTaskDenied, (await CompleteExternalAsync(host, task.Id, "w2").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.ExternalTaskDenied, (await ExtendLockAsync(host, task.Id, "w2").ConfigureAwait(false)).Error?.Code);
        Assert.Null((await ExtendLockAsync(host, task.Id, "w1").ConfigureAwait(false)).Error);
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await CompleteExternalAsync(host, "missing", "w1").ConfigureAwait(false)).Error?.Code);

        var completed = (await CompleteExternalAsync(host, task.Id, "w1", new JsonObject { ["paid"] = true }).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Completed, completed.Status);
        Assert.True(completed.Variables["paid"]!.GetValue<bool>());
        Assert.Empty(await host.BookmarksAsync(instance.Id).ConfigureAwait(false));
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await CompleteExternalAsync(host, task.Id, "w1").ConfigureAwait(false)).Error?.Code);
        var completedEvent = Assert.Single(log.EventsOf(WorkflowTopics.ExternalCompleted));
        Assert.Equal((instance.Id, task.Id, "w1"), (completedEvent.InstanceId, completedEvent.TaskId, completedEvent.ActorId));

        // 失败：带 RetryAfter 解锁后推并加一次尝试，轮询后可再领；不带的使节点故障
        var retried = (await host.StartAsync(new WorkflowName("conf-external"), new JsonObject { ["orderId"] = "o-2" }).ConfigureAwait(false)).ValueOrThrow();
        var attempt = Assert.Single((await FetchAsync(host, "w1", TimeSpan.FromMinutes(1)).ConfigureAwait(false)).ValueOrThrow());
        Assert.Equal(WorkflowErrors.ExternalTaskDenied, (await FailAsync(host, attempt.Id, "w2", "boom", TimeSpan.FromMilliseconds(10)).ConfigureAwait(false)).Error?.Code);
        Assert.Null((await FailAsync(host, attempt.Id, "w1", "boom", TimeSpan.FromMilliseconds(10)).ConfigureAwait(false)).Error);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.InstanceAsync(retried.Id).ConfigureAwait(false)).Status);
        clock.Advance(TimeSpan.FromMilliseconds(40));
        await host.PollAsync().ConfigureAwait(false);
        var again = Assert.Single((await FetchAsync(host, "w2", TimeSpan.FromMinutes(1)).ConfigureAwait(false)).ValueOrThrow());
        Assert.Equal((retried.Id, 2, "o-2"), (again.InstanceId, again.Attempt, again.Payload?["order"]?.GetValue<string>()));
        Assert.Null((await FailAsync(host, again.Id, "w2", "fatal").ConfigureAwait(false)).Error);
        var faulted = await host.InstanceAsync(retried.Id).ConfigureAwait(false);
        Assert.Equal((WorkflowInstanceStatus.Faulted, WorkflowErrors.ActivityFailed), (faulted.Status, faulted.Fault?.Code));
        Assert.Empty((await FetchAsync(host, "w1", TimeSpan.FromMinutes(1)).ConfigureAwait(false)).ValueOrThrow());
        var failures = log.EventsOf(WorkflowTopics.ExternalFailed).Where(data => data.InstanceId == retried.Id).ToList();
        Assert.Equal([("w1", "boom", true), ("w2", "fatal", false)], failures.Select(static data => (data.ActorId, data.Reason, data.WillRetry)));

        // 锁过期：轮询把任务重新挂起（解锁），别的工作者可领，原持有者不能再完成
        var expiring = (await host.StartAsync(new WorkflowName("conf-external"), new JsonObject { ["orderId"] = "o-3" }).ConfigureAwait(false)).ValueOrThrow();
        var shortLock = Assert.Single((await FetchAsync(host, "w1", TimeSpan.FromMilliseconds(50)).ConfigureAwait(false)).ValueOrThrow());
        Assert.Equal(expiring.Id, shortLock.InstanceId);
        Assert.Empty((await FetchAsync(host, "w2", TimeSpan.FromMinutes(1)).ConfigureAwait(false)).ValueOrThrow());
        clock.Advance(TimeSpan.FromMilliseconds(80));
        Assert.True(await host.PollAsync().ConfigureAwait(false) >= 1);
        var taken = Assert.Single((await FetchAsync(host, "w2", TimeSpan.FromMinutes(1)).ConfigureAwait(false)).ValueOrThrow());
        Assert.Equal((expiring.Id, 1), (taken.InstanceId, taken.Attempt));
        Assert.Equal(WorkflowErrors.ExternalTaskDenied, (await CompleteExternalAsync(host, taken.Id, "w1").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowInstanceStatus.Completed, (await CompleteExternalAsync(host, taken.Id, "w2").ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal(3, log.EventsOf(WorkflowTopics.ExternalCreated).Count);
    }

    /// <summary>
    /// 用例 8：外部任务按创建先后领取，每次至多 <c>maxTasks</c> 条
    /// </summary>
    /// <remarks>
    /// 锁住的不再出现在下一次领取里；别的租户的任务领不到；上限内的 <c>maxTasks</c> 都受理
    /// </remarks>
    [Fact]
    public async Task ExternalTask_FetchTakesTheOldestFirst_UpToMaxTasks()
    {
        // 准备：用例自己推进时钟，同一份定义在平台与另一个租户各发布一份
        var log = new ConformanceLog();
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var host = await StartAsync(services =>
        {
            Register(services, log);
            services.AddSingleton<TimeProvider>(clock);
        }).ConfigureAwait(false);
        var batch = WorkflowDefinitionBuilder.Create(new WorkflowName("conf-external-batch"))
            .AddStart()
            .AddExternalTask("pay", PaymentTopic)
            .AddEnd()
            .AddTransition("start", "pay").AddTransition("pay", "end")
            .Build();
        await host.PublishAsync(batch).ConfigureAwait(false);
        await host.PublishAsync(batch, "t-other").ConfigureAwait(false);
        var started = new List<string>();
        // 每启动一个就推进一秒，让三个任务的创建时刻各不相同
        for (var index = 0; index < 3; index++)
        {
            started.Add((await host.StartAsync(new WorkflowName("conf-external-batch")).ConfigureAwait(false)).ValueOrThrow().Id);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        // 另一个租户也启动一个，它的任务不应被平台领到
        _ = (await host.StartAsync(new WorkflowName("conf-external-batch"), tenantId: "t-other").ConfigureAwait(false)).ValueOrThrow();

        // w1 领走最早的两个，w2 只领到剩下的一个，w3 没有可领的
        var first = (await FetchAsync(host, "w1", TimeSpan.FromMinutes(1), 2).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(started.Take(2), first.Select(static task => task.InstanceId));
        var second = (await FetchAsync(host, "w2", TimeSpan.FromMinutes(1), IWorkflowExternalTaskService.MaxTasksPerFetch).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal([started[2]], second.Select(static task => task.InstanceId));
        Assert.Empty((await FetchAsync(host, "w3", TimeSpan.FromMinutes(1)).ConfigureAwait(false)).ValueOrThrow());
    }

    /// <summary>
    /// 用例 9：用户任务与外部任务的书签只能经各自的服务消费
    /// </summary>
    /// <remarks>
    /// 引擎的 <see cref="IWorkflowEngine.ResumeAsync"/> 直接恢复这两种书签返回 <c>WORKFLOW_CONFLICT_003</c>：冒用指派人、传对期望的键、持有外部任务的锁都不行，书签与实例不变、不发完成事件（ADR-0171）；服务照常完成；外部任务锁到期仍由轮询解锁
    /// </remarks>
    [Fact]
    public async Task ServiceOwnedBookmarks_AreNotResumableThroughTheEngine()
    {
        var log = new ConformanceLog();
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var host = await StartAsync(services =>
        {
            Register(services, log);
            services.AddSingleton<TimeProvider>(clock);
        }).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-owned-task", UserTaskCompletionPolicy.Any, ["alice"])).ConfigureAwait(false);
        await host.PublishAsync(WorkflowDefinitionBuilder.Create(new WorkflowName("conf-owned-external"))
            .AddStart()
            .AddExternalTask("pay", PaymentTopic)
            .AddEnd()
            .AddTransition("start", "pay").AddTransition("pay", "end")
            .Build()).ConfigureAwait(false);

        // 用户任务：载荷里写成指派人、不传与传对期望的键，都不能绕过任务服务
        var approval = (await host.StartAsync(new WorkflowName("conf-owned-task")).ConfigureAwait(false)).ValueOrThrow();
        var task = await TaskOfAsync(host, "alice", approval.Id).ConfigureAwait(false);
        var forged = new JsonObject { [UserTaskPayloadKeys.ActorId] = "alice", [UserTaskPayloadKeys.Outcome] = UserTaskOutcomes.Approved };
        foreach (var expectedKey in new string?[] { null, "alice" })
        {
            var refused = await host.EngineAsync(engine => engine.ResumeAsync(task.Id, forged, expectedKey, CancellationToken.None)).ConfigureAwait(false);
            Assert.Equal((WorkflowErrors.BookmarkNotResumable, WorkflowMessages.BookmarkServiceOwned), (refused.Error?.Code, refused.Error?.MessageKey));
        }

        Assert.Equal(WorkflowInstanceStatus.Running, (await host.InstanceAsync(approval.Id).ConfigureAwait(false)).Status);
        Assert.Equal(task.Id, (await TaskOfAsync(host, "alice", approval.Id).ConfigureAwait(false)).Id);
        Assert.Empty(log.EventsOf(WorkflowTopics.TaskCompleted));
        Assert.Equal(WorkflowInstanceStatus.Completed, (await host.CompleteAsync(task.Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Single(log.EventsOf(WorkflowTopics.TaskCompleted));

        // 外部任务：未领取与持锁时都不能经引擎完成
        var payment = (await host.StartAsync(new WorkflowName("conf-owned-external")).ConfigureAwait(false)).ValueOrThrow();
        var pending = Assert.Single(await host.BookmarksAsync(payment.Id).ConfigureAwait(false), static bookmark => bookmark.Kind == BookmarkKinds.External);
        var outputs = new JsonObject { [ExternalTaskPayloadKeys.Outputs] = new JsonObject { ["paid"] = true } };
        Assert.Equal(WorkflowErrors.BookmarkNotResumable, (await host.EngineAsync(engine => engine.ResumeAsync(pending.Id, outputs, null, CancellationToken.None)).ConfigureAwait(false)).Error?.Code);
        var locked = Assert.Single((await FetchAsync(host, "w1", TimeSpan.FromMilliseconds(50)).ConfigureAwait(false)).ValueOrThrow());
        Assert.Equal(WorkflowErrors.BookmarkNotResumable, (await host.EngineAsync(engine => engine.ResumeAsync(locked.Id, outputs, PaymentTopic, CancellationToken.None)).ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.InstanceAsync(payment.Id).ConfigureAwait(false)).Status);
        Assert.Empty(log.EventsOf(WorkflowTopics.ExternalCompleted));

        // 锁到期的解锁是轮询的内部消费，不受这条限制
        clock.Advance(TimeSpan.FromMilliseconds(80));
        Assert.True(await host.PollAsync().ConfigureAwait(false) >= 1);
        var taken = Assert.Single((await FetchAsync(host, "w2", TimeSpan.FromMinutes(1)).ConfigureAwait(false)).ValueOrThrow());
        Assert.NotEqual(locked.Id, taken.Id);
        Assert.Equal(WorkflowInstanceStatus.Completed, (await CompleteExternalAsync(host, taken.Id, "w2").ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Single(log.EventsOf(WorkflowTopics.ExternalCompleted));
    }

    /// <summary>
    /// 用例 10：减签
    /// </summary>
    /// <remarks>
    /// <c>All</c> 删掉被减的人的任务、发 <c>workflow.task.removed</c>，阈值按剩下的人数重算、会立即得出结论的拒绝；已办理的、自己、不是指派人的不能减；<c>Sequential</c> 只能减还没轮到的（事件不带任务 ID）
    /// </remarks>
    [Fact]
    public async Task RemoveAssignees_DropsPendingAssignees_AndGuards()
    {
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-remove-all", UserTaskCompletionPolicy.All, ["alice", "bob", "carol", "dave"])).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-remove-half", UserTaskCompletionPolicy.All, ["alice", "bob", "carol", "dave"], node => node.WithProperty(UserTaskActivity.ApprovalThresholdProperty, "50%"))).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-remove-seq", UserTaskCompletionPolicy.Sequential, ["alice", "bob", "carol"])).ConfigureAwait(false);

        var all = (await host.StartAsync(new WorkflowName("conf-remove-all")).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync((await TaskOfAsync(host, "alice", all.Id).ConfigureAwait(false)).Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var bob = await TaskOfAsync(host, "bob", all.Id).ConfigureAwait(false);
        var carol = await TaskOfAsync(host, "carol", all.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.TaskDenied, (await RemoveAsync(host, bob.Id, "carol", "dave").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.InputInvalid, (await RemoveAsync(host, bob.Id, "bob", "alice").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.InputInvalid, (await RemoveAsync(host, bob.Id, "bob", "bob").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.InputInvalid, (await RemoveAsync(host, bob.Id, "bob", "erin").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(3, (await host.BookmarksAsync(all.Id).ConfigureAwait(false)).Count);

        Assert.Null((await RemoveAsync(host, bob.Id, "bob", "carol").ConfigureAwait(false)).Error);
        Assert.Empty((await host.PendingAsync("carol").ConfigureAwait(false)).Where(task => task.InstanceId == all.Id));
        var removed = Assert.Single(log.EventsOf(WorkflowTopics.TaskRemoved));
        Assert.Equal(("carol", carol.Id, "bob", "approve"), (removed.AssigneeId, removed.TaskId, removed.ActorId, removed.NodeId));

        // 剩 alice、bob、dave，阈值全部：bob 与 dave 都通过才完成
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(bob.Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var done = (await host.CompleteAsync((await TaskOfAsync(host, "dave", all.Id).ConfigureAwait(false)).Id, "dave", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowInstanceStatus.Completed, "approved"), (done.Status, done.Outcome));

        // 50% 的四人要 2 票：alice 通过后减到两人只要 1 票，会立即得出结论；减到三人仍要 2 票
        var half = (await host.StartAsync(new WorkflowName("conf-remove-half")).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync((await TaskOfAsync(host, "alice", half.Id).ConfigureAwait(false)).Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var bobHalf = await TaskOfAsync(host, "bob", half.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.InputInvalid, (await RemoveAsync(host, bobHalf.Id, "bob", "carol", "dave").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(3, (await host.BookmarksAsync(half.Id).ConfigureAwait(false)).Count);
        Assert.Null((await RemoveAsync(host, bobHalf.Id, "bob", "carol").ConfigureAwait(false)).Error);
        Assert.Equal(2, (await host.BookmarksAsync(half.Id).ConfigureAwait(false)).Count);

        // Sequential：只能减还没轮到的，减掉的人没有任务
        var sequential = (await host.StartAsync(new WorkflowName("conf-remove-seq")).ConfigureAwait(false)).ValueOrThrow();
        var first = await TaskOfAsync(host, "alice", sequential.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.InputInvalid, (await RemoveAsync(host, first.Id, "alice", "alice").ConfigureAwait(false)).Error?.Code);
        Assert.Null((await RemoveAsync(host, first.Id, "alice", "bob").ConfigureAwait(false)).Error);
        var queued = Assert.Single(log.EventsOf(WorkflowTopics.TaskRemoved), data => data.InstanceId == sequential.Id);
        Assert.Equal(("bob", (string?)null), (queued.AssigneeId, queued.TaskId));
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(first.Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Empty((await host.PendingAsync("bob").ConfigureAwait(false)).Where(task => task.InstanceId == sequential.Id));
        var last = (await host.CompleteAsync((await TaskOfAsync(host, "carol", sequential.Id).ConfigureAwait(false)).Id, "carol", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowInstanceStatus.Completed, "approved"), (last.Status, last.Outcome));
    }

    /// <summary>
    /// 用例 11：撤销本人的一票
    /// </summary>
    /// <remarks>
    /// 节点还在等待时收回这一票、本人重新拿到任务，别人的任务不动；节点已完成时只有最后一票的人能撤销，节点重新打开（同一个节点实例）、下一步的任务作废并发 <c>workflow.task.removed</c>，别人的票保留；下一步已办理即 <see cref="WorkflowErrors.RevokeBlocked"/>；没投过票的按不存在；<c>Sequential</c> 收回最后一个通过的人，正轮到的人的任务作废
    /// </remarks>
    [Fact]
    public async Task Revoke_TakesBackOwnVote_AndReopensUntouchedNode()
    {
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        await host.PublishAsync(WorkflowDefinitionBuilder.Create(new WorkflowName("conf-revoke"))
            .AddStart()
            .AddUserTask("first", "First", node => node.WithAssigneeRule(AssigneeRuleTypes.User, ["alice", "bob"]).WithProperty(UserTaskActivity.CompletionPolicyProperty, nameof(UserTaskCompletionPolicy.All)))
            .AddDecision("check")
            .AddUserTask("second", "Second", node => node.WithAssigneeRule(AssigneeRuleTypes.User, "carol"))
            .AddUserTask("third", "Third", node => node.WithAssigneeRule(AssigneeRuleTypes.User, "dave"))
            .AddEnd()
            .AddTransition("start", "first").AddTransition("first", "check").AddDefaultTransition("check", "second").AddTransition("second", "third").AddTransition("third", "end")
            .Build()).ConfigureAwait(false);
        await host.PublishAsync(Approval("conf-revoke-seq", UserTaskCompletionPolicy.Sequential, ["alice", "bob"])).ConfigureAwait(false);

        var instance = (await host.StartAsync(new WorkflowName("conf-revoke")).ConfigureAwait(false)).ValueOrThrow();
        var alice = await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(alice.Id, "alice", UserTaskOutcomes.Approved, comment: "ok").ConfigureAwait(false)).ValueOrThrow().Status);
        var bob = await TaskOfAsync(host, "bob", instance.Id).ConfigureAwait(false);
        var first = Assert.Single(await host.NodeInstancesAsync(instance.Id).ConfigureAwait(false), node => node.NodeId == "first");

        // 节点还在等待：没投过票的按不存在；alice 收回，重新拿到任务，bob 的任务不动
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await RevokeAsync(host, first.Id, "bob").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await RevokeAsync(host, "missing", "alice").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowInstanceStatus.Running, (await RevokeAsync(host, first.Id, "alice", "wrong one").ConfigureAwait(false)).ValueOrThrow().Status);
        var aliceAgain = await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false);
        Assert.NotEqual(alice.Id, aliceAgain.Id);
        Assert.Equal(bob.Id, (await TaskOfAsync(host, "bob", instance.Id).ConfigureAwait(false)).Id);
        var revoked = Assert.Single(log.EventsOf(WorkflowTopics.TaskRevoked));
        Assert.Equal(("alice", aliceAgain.Id, "wrong one", first.Id), (revoked.ActorId, revoked.TaskId, revoked.Reason, revoked.NodeInstanceId));
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await RevokeAsync(host, first.Id, "alice").ConfigureAwait(false)).Error?.Code);

        // 节点完成、下一步没人办理：只有最后一票的 bob 能撤销，节点重新打开，carol 的任务作废，alice 的票保留
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(aliceAgain.Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(bob.Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var carol = await TaskOfAsync(host, "carol", instance.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.RevokeBlocked, (await RevokeAsync(host, first.Id, "alice").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowInstanceStatus.Running, (await RevokeAsync(host, first.Id, "bob").ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Empty((await host.PendingAsync("carol").ConfigureAwait(false)).Where(task => task.InstanceId == instance.Id));
        Assert.Empty((await host.PendingAsync("alice").ConfigureAwait(false)).Where(task => task.InstanceId == instance.Id));
        var bobAgain = await TaskOfAsync(host, "bob", instance.Id).ConfigureAwait(false);
        var withdrawn = Assert.Single(log.EventsOf(WorkflowTopics.TaskRemoved));
        Assert.Equal(("carol", carol.Id, "bob", "second"), (withdrawn.AssigneeId, withdrawn.TaskId, withdrawn.ActorId, withdrawn.NodeId));
        var nodes = await host.NodeInstancesAsync(instance.Id).ConfigureAwait(false);
        var reopened = Assert.Single(nodes, node => node.NodeId == "first");
        Assert.Equal((first.Id, WorkflowNodeInstanceStatus.Suspended), (reopened.Id, reopened.Status));
        var history = Assert.IsType<JsonArray>(reopened.State[UserTaskPayloadKeys.History]);
        Assert.Equal(("bob", UserTaskOutcomes.Revoked), (history[^1]?[UserTaskPayloadKeys.ActorId]?.GetValue<string>(), history[^1]?[UserTaskPayloadKeys.Outcome]?.GetValue<string>()));
        Assert.Equal(WorkflowNodeInstanceStatus.Canceled, Assert.Single(nodes, node => node.NodeId == "second").Status);

        // 再走下去，下一步办理之后不能撤销
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(bobAgain.Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync((await TaskOfAsync(host, "carol", instance.Id).ConfigureAwait(false)).Id, "carol", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal(WorkflowErrors.RevokeBlocked, (await RevokeAsync(host, first.Id, "bob").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowInstanceStatus.Completed, (await host.CompleteAsync((await TaskOfAsync(host, "dave", instance.Id).ConfigureAwait(false)).Id, "dave", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal(WorkflowErrors.InstanceStatus, (await RevokeAsync(host, first.Id, "bob").ConfigureAwait(false)).Error?.Code);

        // Sequential：alice 通过后轮到 bob；alice 撤销，bob 的任务作废、轮回到 alice
        var sequential = (await host.StartAsync(new WorkflowName("conf-revoke-seq")).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync((await TaskOfAsync(host, "alice", sequential.Id).ConfigureAwait(false)).Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var next = await TaskOfAsync(host, "bob", sequential.Id).ConfigureAwait(false);
        var approve = Assert.Single(await host.NodeInstancesAsync(sequential.Id).ConfigureAwait(false), node => node.NodeId == "approve");
        Assert.Equal(WorkflowErrors.BookmarkNotFound, (await RevokeAsync(host, approve.Id, "bob").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowInstanceStatus.Running, (await RevokeAsync(host, approve.Id, "alice").ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Empty((await host.PendingAsync("bob").ConfigureAwait(false)).Where(task => task.InstanceId == sequential.Id));
        Assert.Equal(next.Id, Assert.Single(log.EventsOf(WorkflowTopics.TaskRemoved), data => data.InstanceId == sequential.Id).TaskId);
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync((await TaskOfAsync(host, "alice", sequential.Id).ConfigureAwait(false)).Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal(WorkflowInstanceStatus.Completed, (await host.CompleteAsync((await TaskOfAsync(host, "bob", sequential.Id).ConfigureAwait(false)).Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
    }

    /// <summary>
    /// 用例 12：退回发起人与重新提交
    /// </summary>
    /// <remarks>
    /// 退回发起人：未结束的节点作废，开始节点上给发起人一个重新提交的任务，实例仍在运行；这个任务只能重新提交，别的操作被拒；重新提交合并变量、从开始节点再走，发任务完成事件（结果 <c>resubmitted</c>）；与目标节点同时给、实例没有发起人都是校验错误
    /// </remarks>
    [Fact]
    public async Task ReturnToStarter_WaitsForResubmission()
    {
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        await host.PublishAsync(WorkflowDefinitionBuilder.Create(new WorkflowName("conf-resubmit"))
            .AddVariable("amount", defaultValue: 7)
            .AddStart()
            .AddUserTask("first", "First", node => node.WithAssigneeRule(AssigneeRuleTypes.User, "alice"))
            .AddUserTask("second", "Second", node => node.WithAssigneeRule(AssigneeRuleTypes.User, "bob"))
            .AddEnd()
            .AddTransition("start", "first").AddTransition("first", "second").AddTransition("second", "end")
            .Build()).ConfigureAwait(false);

        var instance = (await host.StartAsync(new WorkflowName("conf-resubmit"), starterId: "starter").ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync((await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false)).Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        var second = await TaskOfAsync(host, "bob", instance.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.InputInvalid, (await ReturnAsync(host, second.Id, "bob", "first", toStarter: true).ConfigureAwait(false)).Error?.Code);

        var returned = (await ReturnAsync(host, second.Id, "bob", comment: "missing invoice", toStarter: true).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, returned.Status);
        Assert.Empty((await host.PendingAsync("bob").ConfigureAwait(false)).Where(task => task.InstanceId == instance.Id));
        var resubmit = await TaskOfAsync(host, "starter", instance.Id).ConfigureAwait(false);
        Assert.True(resubmit.Resubmit);
        Assert.Equal("start", resubmit.NodeId);
        var returnedEvent = Assert.Single(log.EventsOf(WorkflowTopics.TaskReturned));
        Assert.Equal(("bob", "start", "missing invoice"), (returnedEvent.ActorId, returnedEvent.NodeId, returnedEvent.Reason));
        Assert.Contains(log.EventsOf(WorkflowTopics.TaskCreated), data => data.TaskId == resubmit.Id && data.AssigneeId == "starter");

        // 重新提交任务只能重新提交；只有发起人能重新提交
        Assert.Equal(WorkflowErrors.InputInvalid, (await host.CompleteAsync(resubmit.Id, "starter", UserTaskOutcomes.Approved).ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.InputInvalid, (await host.TransferAsync(resubmit.Id, "starter", "erin").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.InputInvalid, (await ReturnAsync(host, resubmit.Id, "starter").ConfigureAwait(false)).Error?.Code);
        Assert.Equal(WorkflowErrors.TaskDenied, (await ResubmitAsync(host, resubmit.Id, "alice").ConfigureAwait(false)).Error?.Code);

        var resubmitted = (await ResubmitAsync(host, resubmit.Id, "starter", new JsonObject { ["amount"] = 9 }, "invoice attached").ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(WorkflowInstanceStatus.Running, resubmitted.Status);
        Assert.Equal(9, resubmitted.Variables["amount"]?.GetValue<int>());
        Assert.Empty((await host.PendingAsync("starter").ConfigureAwait(false)).Where(task => task.InstanceId == instance.Id));
        var firstAgain = await TaskOfAsync(host, "alice", instance.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.InputInvalid, (await ResubmitAsync(host, firstAgain.Id, "alice").ConfigureAwait(false)).Error?.Code);
        var completed = Assert.Single(log.EventsOf(WorkflowTopics.TaskCompleted), data => data.TaskId == resubmit.Id);
        Assert.Equal(("starter", UserTaskOutcomes.Resubmitted, "invoice attached"), (completed.ActorId, completed.Outcome, completed.Reason));
        var starts = (await host.NodeInstancesAsync(instance.Id).ConfigureAwait(false)).Where(node => node.NodeId == "start").ToList();
        Assert.Equal([WorkflowNodeInstanceStatus.Completed, WorkflowNodeInstanceStatus.Completed], starts.Select(static node => node.Status));

        // 再走完
        Assert.Equal(WorkflowInstanceStatus.Running, (await host.CompleteAsync(firstAgain.Id, "alice", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);
        Assert.Equal(WorkflowInstanceStatus.Completed, (await host.CompleteAsync((await TaskOfAsync(host, "bob", instance.Id).ConfigureAwait(false)).Id, "bob", UserTaskOutcomes.Approved).ConfigureAwait(false)).ValueOrThrow().Status);

        // 没有发起人的实例不能退回发起人
        var anonymous = (await host.StartAsync(new WorkflowName("conf-resubmit")).ConfigureAwait(false)).ValueOrThrow();
        var task = await TaskOfAsync(host, "alice", anonymous.Id).ConfigureAwait(false);
        Assert.Equal(WorkflowErrors.InputInvalid, (await ReturnAsync(host, task.Id, "alice", toStarter: true).ConfigureAwait(false)).Error?.Code);
        Assert.Equal(task.Id, (await TaskOfAsync(host, "alice", anonymous.Id).ConfigureAwait(false)).Id);
    }

    /// <summary>
    /// 用例 13：推演
    /// </summary>
    /// <remarks>
    /// 按变量与假定的结果走出路径、解析每个用户任务的指派人，不建实例；假定的结果不在允许范围是校验错误；解析不出指派人记在那一步上并以故障结束；按假定的结果会循环时停在再次到达的节点
    /// </remarks>
    [Fact]
    public async Task Simulate_WalksThePath_WithoutStartingAnInstance()
    {
        var log = new ConformanceLog();
        await using var host = await StartAsync(services => Register(services, log)).ConfigureAwait(false);
        var definition = WorkflowDefinitionBuilder.Create(new WorkflowName("conf-simulate"))
            .AddVariable("amount", defaultValue: 7)
            .AddStart()
            .AddUserTask("manager", "Manager", node => node.WithAssigneeRule(AssigneeRuleTypes.User, ["alice", "bob"]))
            .AddDecision("check")
            .AddUserTask("director", "Director", node => node.WithAssigneeRule(AssigneeRuleTypes.User, "carol"))
            .AddEnd("approved", outcome: UserTaskOutcomes.Approved).AddEnd("rejected", outcome: UserTaskOutcomes.Rejected)
            .AddTransition("start", "manager").AddTransition("manager", "check")
            .AddTransition("check", "rejected", "outcome == 'rejected'").AddTransition("check", "director", "amount > 100").AddDefaultTransition("check", "approved")
            .AddTransition("director", "approved")
            .Build();

        var small = (await SimulateAsync(host, new WorkflowSimulationRequest(definition)).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowSimulationEnd.Completed, "approved"), (small.End, small.Outcome));
        Assert.Equal(["start", "manager", "check", "approved"], small.Steps.Select(static step => step.NodeId));
        var manager = small.Steps[1];
        Assert.Equal(["alice", "bob"], manager.Assignees);
        Assert.Equal(("approved", true), (manager.Outcome, manager.Simulated));

        var large = (await SimulateAsync(host, new WorkflowSimulationRequest(definition) { Variables = new JsonObject { ["amount"] = 500 } }).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal(["start", "manager", "check", "director", "approved"], large.Steps.Select(static step => step.NodeId));
        Assert.Equal(["carol"], large.Steps[3].Assignees);

        var rejected = (await SimulateAsync(host, new WorkflowSimulationRequest(definition) { Outcomes = new Dictionary<string, string> { ["manager"] = "Rejected" } }).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowSimulationEnd.Completed, "rejected"), (rejected.End, rejected.Outcome));
        Assert.Equal("rejected", rejected.Steps[1].Outcome);
        Assert.Equal(WorkflowErrors.InputInvalid, (await SimulateAsync(host, new WorkflowSimulationRequest(definition) { Outcomes = new Dictionary<string, string> { ["manager"] = "maybe" } }).ConfigureAwait(false)).Error?.Code);
        Assert.Empty(await host.PendingAsync("alice").ConfigureAwait(false));
        Assert.Empty(log.EventsOf(WorkflowTopics.TaskCreated));

        // 解析不出指派人：记在那一步上，以故障结束
        var empty = WorkflowDefinitionBuilder.Create(new WorkflowName("conf-simulate-empty"))
            .AddStart()
            .AddUserTask("nobody", "Nobody", node => node.WithProperty(UserTaskActivity.AssigneesExpressionProperty, "approvers"))
            .AddEnd()
            .AddTransition("start", "nobody").AddTransition("nobody", "end")
            .Build();
        var faulted = (await SimulateAsync(host, new WorkflowSimulationRequest(empty) { Variables = new JsonObject { ["approvers"] = new JsonArray() } }).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowSimulationEnd.Faulted, "nobody"), (faulted.End, faulted.StoppedAtNodeId));
        Assert.Equal(WorkflowErrors.InputInvalid, faulted.Steps[^1].Fault?.Code);

        // 驳回回到经理：按假定的结果会循环，停在再次到达的节点
        var loop = WorkflowDefinitionBuilder.Create(new WorkflowName("conf-simulate-loop"))
            .AddStart()
            .AddUserTask("manager", "Manager", node => node.WithAssigneeRule(AssigneeRuleTypes.User, "alice"))
            .AddDecision("check")
            .AddEnd()
            .AddTransition("start", "manager").AddTransition("manager", "check")
            .AddTransition("check", "manager", "outcome == 'rejected'").AddDefaultTransition("check", "end")
            .Build();
        var looped = (await SimulateAsync(host, new WorkflowSimulationRequest(loop) { Outcomes = new Dictionary<string, string> { ["manager"] = UserTaskOutcomes.Rejected } }).ConfigureAwait(false)).ValueOrThrow();
        Assert.Equal((WorkflowSimulationEnd.Looped, "manager"), (looped.End, looped.StoppedAtNodeId));
    }

    /// <summary>
    /// 登记套件的记录器、活动与处理器
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="log">套件的记录器，同时充当消息代理</param>
    protected static void Register(IServiceCollection services, ConformanceLog log)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(log);
        services.AddSingleton(log);
        // 记录器登记成代理而不是发布者（ADR-0096 第六节）：Provider 以 TryAdd 登记代理与直接发布者，先登记的记录器不被顶替；
        // 发件箱以 Replace 换掉发布者也不影响——事件随事务写进发件箱，提交后由投递器送到这里。没装消息 Provider 的宿主由这里补上直接发布者
        services.AddSingleton<IMessageBroker>(log);
        services.TryAddScoped<IMessagePublisher, DirectPublisher>();
        // 轮询器从租户目录取租户分区：宿主没有装配多租户时用套件的目录
        services.TryAddSingleton<ITenantStore, ConformanceTenants>();
        services.AddActivity<RecordActivity>(new ActivityType(RecordActivity.TypeName));
        services.AddWorkflowOutcomeHandler<RecordingOutcomeHandler>();
    }

    /// <summary>
    /// 一个"开始 → 用户任务 → 决策 → 结束（approved / rejected）"的定义
    /// </summary>
    /// <remarks>
    /// <paramref name="configure"/> 给用户任务节点加属性
    /// </remarks>
    /// <param name="name">流程定义的名字</param>
    /// <param name="policy">用户任务的完成策略</param>
    /// <param name="assignees">指派人 ID</param>
    /// <param name="configure">给用户任务节点追加属性的动作；不需要时为 <see langword="null"/></param>
    /// <returns>还没有发布的定义</returns>
    protected static WorkflowDefinition Approval(string name, UserTaskCompletionPolicy policy, IReadOnlyList<string> assignees, Action<WorkflowNodeBuilder>? configure = null)
        => WorkflowDefinitionBuilder.Create(new WorkflowName(name))
            .AddVariable("amount", defaultValue: 7)
            .AddStart()
            .AddUserTask("approve", "Approve", node =>
            {
                node.WithAssigneeRule(AssigneeRuleTypes.User, assignees)
                    .WithProperty(UserTaskActivity.CompletionPolicyProperty, policy.ToString())
                    .WithProperty(UserTaskActivity.TitleProperty, "Approve {{ amount }}");
                configure?.Invoke(node);
            })
            .AddDecision("check")
            .AddEnd("approved", outcome: UserTaskOutcomes.Approved).AddEnd("rejected", outcome: UserTaskOutcomes.Rejected)
            .AddTransition("start", "approve").AddTransition("approve", "check")
            .AddTransition("check", "approved", "outcome == 'approved'").AddDefaultTransition("check", "rejected")
            .Build();

    /// <summary>
    /// 某人在某实例上的唯一待办
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="assigneeId">指派人 ID</param>
    /// <param name="instanceId">实例 ID</param>
    /// <returns>该实例上的待办；不是恰好一个时断言失败</returns>
    private static async ValueTask<UserTask> TaskOfAsync(WorkflowEngineHost host, string assigneeId, string instanceId)
        => Assert.Single((await host.PendingAsync(assigneeId).ConfigureAwait(false)).Where(task => task.InstanceId == instanceId));

    /// <summary>
    /// 对任务服务执行一个操作
    /// </summary>
    /// <typeparam name="T">操作返回值的类型</typeparam>
    /// <param name="host">套件的宿主</param>
    /// <param name="action">对任务服务执行的操作</param>
    /// <returns>操作的返回值</returns>
    private static ValueTask<T> TasksAsync<T>(WorkflowEngineHost host, Func<IWorkflowTaskService, ValueTask<T>> action)
        => host.InScopeAsync(sp => action(sp.GetRequiredService<IWorkflowTaskService>()));

    /// <summary>
    /// 对外部任务服务执行一个操作
    /// </summary>
    /// <typeparam name="T">操作返回值的类型</typeparam>
    /// <param name="host">套件的宿主</param>
    /// <param name="action">对外部任务服务执行的操作</param>
    /// <returns>操作的返回值</returns>
    private static ValueTask<T> ExternalAsync<T>(WorkflowEngineHost host, Func<IWorkflowExternalTaskService, ValueTask<T>> action)
        => host.InScopeAsync(sp => action(sp.GetRequiredService<IWorkflowExternalTaskService>()));

    /// <summary>
    /// 认领
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">认领人 ID</param>
    /// <returns>成功，或被拒绝的错误</returns>
    private static ValueTask<Result> ClaimAsync(WorkflowEngineHost host, string taskId, string actorId)
        => TasksAsync(host, service => service.ClaimAsync(new UserTaskClaim(taskId, actorId), CancellationToken.None));

    /// <summary>
    /// 释放认领
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者 ID</param>
    /// <returns>成功，或被拒绝的错误</returns>
    private static ValueTask<Result> ReleaseAsync(WorkflowEngineHost host, string taskId, string actorId)
        => TasksAsync(host, service => service.ReleaseAsync(new UserTaskRelease(taskId, actorId), CancellationToken.None));

    /// <summary>
    /// 退回
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者 ID，必须是任务的指派人</param>
    /// <param name="targetNodeId">退回到的节点；为 <see langword="null"/> 时取之前最近完成的用户任务节点，没有则取开始后的首个节点</param>
    /// <param name="comment">退回意见；为 <see langword="null"/> 时没有</param>
    /// <param name="toStarter">为真时退回发起人重新提交，与 <paramref name="targetNodeId"/> 只能给一个</param>
    /// <returns>退回之后的实例；被拒绝时为错误</returns>
    private static ValueTask<Result<WorkflowInstance>> ReturnAsync(WorkflowEngineHost host, string taskId, string actorId, string? targetNodeId = null, string? comment = null, bool toStarter = false)
        => TasksAsync(host, service => service.ReturnAsync(new UserTaskReturn(taskId, actorId)
        {
            TargetNodeId = targetNodeId,
            Comment = comment,
            ToStarter = toStarter,
        }, CancellationToken.None));

    /// <summary>
    /// 减签
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者 ID</param>
    /// <param name="assigneeIds">要移除的指派人 ID</param>
    /// <returns>成功，或被拒绝的错误</returns>
    private static ValueTask<Result> RemoveAsync(WorkflowEngineHost host, string taskId, string actorId, params IReadOnlyList<string> assigneeIds)
        => TasksAsync(host, service => service.RemoveAssigneesAsync(new UserTaskRemoval(taskId, actorId) { AssigneeIds = assigneeIds }, CancellationToken.None));

    /// <summary>
    /// 撤销
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="nodeInstanceId">办理过的节点实例 ID</param>
    /// <param name="actorId">操作者 ID，即当初办理的人</param>
    /// <param name="comment">撤销意见；为 <see langword="null"/> 时没有</param>
    /// <returns>撤销之后的实例；被拒绝时为错误</returns>
    private static ValueTask<Result<WorkflowInstance>> RevokeAsync(WorkflowEngineHost host, string nodeInstanceId, string actorId, string? comment = null)
        => TasksAsync(host, service => service.RevokeAsync(new UserTaskRevocation(nodeInstanceId, actorId) { Comment = comment }, CancellationToken.None));

    /// <summary>
    /// 重新提交
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">操作者 ID</param>
    /// <param name="variables">重新提交时写入的变量；为 <see langword="null"/> 时不写</param>
    /// <param name="comment">提交意见；为 <see langword="null"/> 时没有</param>
    /// <returns>重新提交之后的实例；被拒绝时为错误</returns>
    private static ValueTask<Result<WorkflowInstance>> ResubmitAsync(WorkflowEngineHost host, string taskId, string actorId, JsonObject? variables = null, string? comment = null)
        => TasksAsync(host, service => service.ResubmitAsync(new UserTaskResubmission(taskId, actorId) { Variables = variables, Comment = comment }, CancellationToken.None));

    /// <summary>
    /// 推演
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="request">推演请求</param>
    /// <returns>推演的结果；被拒绝时为错误</returns>
    private static ValueTask<Result<WorkflowSimulation>> SimulateAsync(WorkflowEngineHost host, WorkflowSimulationRequest request)
        => host.InScopeAsync(sp => sp.GetRequiredService<IWorkflowSimulator>().SimulateAsync(request, CancellationToken.None));

    /// <summary>
    /// 催办
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="taskId">任务 ID</param>
    /// <param name="actorId">催办人 ID，不必是指派人</param>
    /// <param name="comment">催办意见；为 <see langword="null"/> 时没有</param>
    /// <returns>成功，或被拒绝的错误</returns>
    private static ValueTask<Result> UrgeAsync(WorkflowEngineHost host, string taskId, string actorId, string? comment = null)
        => TasksAsync(host, service => service.UrgeAsync(new UserTaskUrge(taskId, actorId) { Comment = comment }, CancellationToken.None));

    /// <summary>
    /// 条件查询
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="query">过滤与分页条件</param>
    /// <returns>一页待办与总数；条件不合法时为错误</returns>
    private static ValueTask<Result<UserTaskPage>> QueryAsync(WorkflowEngineHost host, UserTaskQuery query)
        => TasksAsync(host, service => service.QueryAsync(query, CancellationToken.None));

    /// <summary>
    /// 领取外部任务
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="workerId">工作者 ID</param>
    /// <param name="lockDuration">领取后锁定的时长</param>
    /// <param name="maxTasks">最多领取的条数</param>
    /// <returns>领到并锁住的任务；参数不合法时为错误</returns>
    private static ValueTask<Result<IReadOnlyList<ExternalTask>>> FetchAsync(WorkflowEngineHost host, string workerId, TimeSpan lockDuration, int maxTasks = 10)
        => ExternalAsync(host, service => service.FetchAsync(PaymentTopic, workerId, lockDuration, maxTasks, CancellationToken.None));

    /// <summary>
    /// 完成外部任务
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="taskId">任务 ID</param>
    /// <param name="workerId">工作者 ID，必须持有锁</param>
    /// <param name="outputs">任务的输出；为 <see langword="null"/> 时没有</param>
    /// <returns>完成之后的实例；被拒绝时为错误</returns>
    private static ValueTask<Result<WorkflowInstance>> CompleteExternalAsync(WorkflowEngineHost host, string taskId, string workerId, JsonObject? outputs = null)
        => ExternalAsync(host, service => service.CompleteAsync(new ExternalTaskCompletion(taskId, workerId)
        {
            Outputs = outputs,
        }, CancellationToken.None));

    /// <summary>
    /// 报告外部任务失败
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="taskId">任务 ID</param>
    /// <param name="workerId">工作者 ID，必须持有锁</param>
    /// <param name="error">错误说明</param>
    /// <param name="retryAfter">解锁后隔多久可重新领取；为 <see langword="null"/> 时节点故障</param>
    /// <returns>成功，或被拒绝的错误</returns>
    private static ValueTask<Result> FailAsync(WorkflowEngineHost host, string taskId, string workerId, string error, TimeSpan? retryAfter = null)
        => ExternalAsync(host, service => service.FailAsync(new ExternalTaskFailure(taskId, workerId)
        {
            Error = error,
            RetryAfter = retryAfter,
        }, CancellationToken.None));

    /// <summary>
    /// 延长外部任务的锁
    /// </summary>
    /// <param name="host">套件的宿主</param>
    /// <param name="taskId">任务 ID</param>
    /// <param name="workerId">工作者 ID，必须持有锁</param>
    /// <returns>成功，或被拒绝的错误</returns>
    private static ValueTask<Result> ExtendLockAsync(WorkflowEngineHost host, string taskId, string workerId)
        => ExternalAsync(host, service => service.ExtendLockAsync(new ExternalTaskLockExtension(taskId, workerId)
        {
            LockDuration = TimeSpan.FromMinutes(1),
        }, CancellationToken.None));
}
