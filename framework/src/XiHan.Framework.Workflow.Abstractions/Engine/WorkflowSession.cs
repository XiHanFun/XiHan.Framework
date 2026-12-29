// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Events;
using XiHan.Framework.Workflow.Abstractions.Instances;
using XiHan.Framework.Workflow.Abstractions.Serialization;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Engine;

/// <summary>
/// 一次锁内操作的会话
/// </summary>
/// <remarks>
/// 实例、定义图、节点实例与书签的内存副本，记录脏项与删除项供波次结束一次写回；事件与锁外动作也先攒在这里
/// </remarks>
internal sealed class WorkflowSession
{
    /// <summary>
    /// 节点实例，按 ID
    /// </summary>
    private readonly Dictionary<string, WorkflowNodeInstance> _nodeInstances = new(StringComparer.Ordinal);

    /// <summary>
    /// 节点实例的加载 / 创建顺序
    /// </summary>
    private readonly List<WorkflowNodeInstance> _nodeInstanceOrder = [];

    /// <summary>
    /// 书签，按 ID
    /// </summary>
    private readonly Dictionary<string, WorkflowBookmark> _bookmarks = new(StringComparer.Ordinal);

    /// <summary>
    /// 改过的节点实例 ID
    /// </summary>
    private readonly HashSet<string> _dirtyNodeInstances = new(StringComparer.Ordinal);

    /// <summary>
    /// 改过或新建的书签 ID
    /// </summary>
    private readonly HashSet<string> _dirtyBookmarks = new(StringComparer.Ordinal);

    /// <summary>
    /// 删除的书签 ID
    /// </summary>
    private readonly HashSet<string> _deletedBookmarks = new(StringComparer.Ordinal);

    /// <summary>
    /// 节点实例状态里记录子实例 ID 的键
    /// </summary>
    public const string ChildInstanceIdsKey = "childInstanceIds";

    /// <summary>
    /// 节点实例状态里记录父实例挂起期间收到的子流程回调的键
    /// </summary>
    /// <remarks>
    /// 值是回调输入的数组，按到达次序；子实例只通知一次，恢复实例时从这里补送
    /// </remarks>
    public const string DeferredChildCallbacksKey = "deferredChildCallbacks";

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="definition">流程定义</param>
    /// <param name="instance">流程实例</param>
    /// <param name="nodeInstances">已加载的节点实例，按存储给出的顺序</param>
    /// <param name="bookmarks">实例已加载的书签</param>
    /// <param name="now">当前时刻</param>
    public WorkflowSession(WorkflowDefinition definition, WorkflowInstance instance, IReadOnlyList<WorkflowNodeInstance> nodeInstances, IReadOnlyList<WorkflowBookmark> bookmarks, DateTimeOffset now)
    {
        Definition = definition;
        Graph = new WorkflowDefinitionGraph(definition);
        Instance = instance;
        Variables = new WorkflowVariables(instance.Variables);
        Now = now;
        // 节点实例既按 ID 建索引，又留下先后顺序：补偿要按顺序逆着走
        foreach (var nodeInstance in nodeInstances)
        {
            _nodeInstances[nodeInstance.Id] = nodeInstance;
            _nodeInstanceOrder.Add(nodeInstance);
        }

        foreach (var bookmark in bookmarks)
        {
            _bookmarks[bookmark.Id] = bookmark;
        }
    }

    /// <summary>
    /// 定义
    /// </summary>
    public WorkflowDefinition Definition { get; }

    /// <summary>
    /// 定义图
    /// </summary>
    public WorkflowDefinitionGraph Graph { get; }

    /// <summary>
    /// 实例
    /// </summary>
    public WorkflowInstance Instance { get; }

    /// <summary>
    /// 变量视图
    /// </summary>
    public WorkflowVariables Variables { get; }

    /// <summary>
    /// 本次操作的时刻
    /// </summary>
    public DateTimeOffset Now { get; }

    /// <summary>
    /// 待执行的工作项
    /// </summary>
    public Queue<WorkItem> Queue { get; } = new();

    /// <summary>
    /// 是否有节点请求结束实例
    /// </summary>
    public bool EndRequested { get; set; }

    /// <summary>
    /// 本波次已执行的节点数
    /// </summary>
    public int Executed { get; set; }

    /// <summary>
    /// 攒下的事件
    /// </summary>
    public List<PendingEvent> Events { get; } = [];

    /// <summary>
    /// 锁外要启动的子流程
    /// </summary>
    public List<WorkflowStartRequest> ChildStarts { get; } = [];

    /// <summary>
    /// 锁外是否通知父实例
    /// </summary>
    public bool NotifyParent { get; set; }

    /// <summary>
    /// 锁外级联到子实例的状态
    /// </summary>
    public WorkflowInstanceStatus? CascadeToChildren { get; set; }

    /// <summary>
    /// 故障时请求了补偿（<see cref="WorkflowDefinition.CompensateOnFault"/>），波次结束后执行
    /// </summary>
    public bool CompensationRequested { get; set; }

    /// <summary>
    /// 节点实例（加载 / 创建顺序）
    /// </summary>
    public IReadOnlyList<WorkflowNodeInstance> NodeInstances => _nodeInstanceOrder;

    /// <summary>
    /// 书签
    /// </summary>
    public IEnumerable<WorkflowBookmark> Bookmarks => _bookmarks.Values;

    /// <summary>
    /// 是否还有任何书签
    /// </summary>
    public bool HasBookmarks => _bookmarks.Count > 0;

    /// <summary>
    /// 是否还有节点在等待的书签
    /// </summary>
    /// <remarks>
    /// 实例级超时与等补送的子流程回调不算：它们不代表有节点在等
    /// </remarks>
    public bool HasActivityBookmarks => _bookmarks.Values.Any(static bookmark =>
        !string.Equals(bookmark.Kind, BookmarkKinds.InstanceTimeout, StringComparison.Ordinal)
        && !string.Equals(bookmark.Kind, BookmarkKinds.ChildCallback, StringComparison.Ordinal));

    /// <summary>
    /// 按 ID 取节点实例
    /// </summary>
    /// <param name="id">节点实例 ID</param>
    /// <returns>节点实例；没有为 <see langword="null"/></returns>
    public WorkflowNodeInstance? NodeInstance(string id) => _nodeInstances.GetValueOrDefault(id);

    /// <summary>
    /// 按 ID 取书签
    /// </summary>
    /// <param name="id">书签 ID</param>
    /// <returns>书签；没有（含已删除）为 <see langword="null"/></returns>
    public WorkflowBookmark? Bookmark(string id) => _bookmarks.GetValueOrDefault(id);

    /// <summary>
    /// 某节点实例的书签
    /// </summary>
    /// <param name="nodeInstanceId">节点实例 ID</param>
    /// <returns>书签的快照，遍历时可以删除</returns>
    public IReadOnlyList<WorkflowBookmark> BookmarksOf(string nodeInstanceId) => _bookmarks.Values.Where(bookmark => string.Equals(bookmark.NodeInstanceId, nodeInstanceId, StringComparison.Ordinal)).ToList();

    /// <summary>
    /// 新建节点实例（运行中）
    /// </summary>
    /// <param name="node">流程节点</param>
    /// <returns>状态为运行中、第 1 次尝试的节点实例</returns>
    public WorkflowNodeInstance AddNodeInstance(WorkflowNode node)
    {
        var nodeInstance = new WorkflowNodeInstance
        {
            Id = WorkflowIdentifiers.NewId(),
            InstanceId = Instance.Id,
            NodeId = node.Id,
            ActivityType = node.ActivityType,
            Status = WorkflowNodeInstanceStatus.Running,
            Attempt = 1,
            StartedAt = Now,
        };
        // 同时进索引、顺序表与脏集合：波次结束随实例一起写回
        _nodeInstances[nodeInstance.Id] = nodeInstance;
        _nodeInstanceOrder.Add(nodeInstance);
        _dirtyNodeInstances.Add(nodeInstance.Id);
        return nodeInstance;
    }

    /// <summary>
    /// 标记节点实例已改
    /// </summary>
    /// <param name="nodeInstance">节点实例</param>
    public void Touch(WorkflowNodeInstance nodeInstance) => _dirtyNodeInstances.Add(nodeInstance.Id);

    /// <summary>
    /// 为节点实例新建书签
    /// </summary>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="request">活动要求的书签内容</param>
    /// <returns>新建的书签</returns>
    public WorkflowBookmark AddBookmark(WorkflowNodeInstance nodeInstance, BookmarkRequest request) => AddBookmark(nodeInstance.NodeId, nodeInstance.Id, request);

    /// <summary>
    /// 新建书签
    /// </summary>
    /// <remarks>
    /// 节点 ID 与节点实例 ID 由调用方给出：实例级超时书签的节点实例 ID 是实例 ID
    /// </remarks>
    /// <param name="nodeId">节点 ID</param>
    /// <param name="nodeInstanceId">节点实例 ID；实例级超时书签给实例 ID</param>
    /// <param name="request">活动要求的书签内容</param>
    /// <returns>新建的书签</returns>
    public WorkflowBookmark AddBookmark(string nodeId, string nodeInstanceId, BookmarkRequest request)
    {
        var bookmark = new WorkflowBookmark
        {
            Id = WorkflowIdentifiers.NewId(),
            InstanceId = Instance.Id,
            NodeId = nodeId,
            NodeInstanceId = nodeInstanceId,
            Kind = request.Kind,
            Key = request.Key,
            Payload = WorkflowJson.CloneObject(request.Payload),
            DueAt = request.DueAt,
            CorrelationId = request.CorrelationId,
            CreatedAt = Now,
            TenantId = Instance.TenantId,
        };
        // 记为脏项，波次结束时写入存储
        _bookmarks[bookmark.Id] = bookmark;
        _dirtyBookmarks.Add(bookmark.Id);
        return bookmark;
    }

    /// <summary>
    /// 标记书签已改
    /// </summary>
    /// <param name="bookmark">书签</param>
    public void Touch(WorkflowBookmark bookmark) => _dirtyBookmarks.Add(bookmark.Id);

    /// <summary>
    /// 删除书签
    /// </summary>
    /// <param name="id">书签 ID；不存在时什么也不做</param>
    public void RemoveBookmark(string id)
    {
        if (_bookmarks.Remove(id))
        {
            // 本次新建又删掉的也记进删除列表：存储对不存在的 ID 忽略，比区分"新建"与"加载"便宜
            _dirtyBookmarks.Remove(id);
            _deletedBookmarks.Add(id);
        }
    }

    /// <summary>
    /// 删除某节点实例的全部书签
    /// </summary>
    /// <param name="nodeInstanceId">节点实例 ID</param>
    public void RemoveBookmarksOf(string nodeInstanceId)
    {
        foreach (var bookmark in BookmarksOf(nodeInstanceId))
        {
            RemoveBookmark(bookmark.Id);
        }
    }

    /// <summary>
    /// 删除全部书签
    /// </summary>
    /// <remarks>
    /// <paramref name="keepInstanceTimeout"/> 时保留实例级超时书签（跳转后实例仍在运行，超时仍然有效）
    /// </remarks>
    /// <param name="keepInstanceTimeout">为真时留下实例级超时书签</param>
    public void RemoveAllBookmarks(bool keepInstanceTimeout = false)
    {
        // 先取快照再删，避免边遍历边改
        foreach (var bookmark in _bookmarks.Values.ToList())
        {
            // 实例级超时不属于任何节点：要求保留时跳过它
            if (keepInstanceTimeout && string.Equals(bookmark.Kind, BookmarkKinds.InstanceTimeout, StringComparison.Ordinal))
            {
                continue;
            }

            RemoveBookmark(bookmark.Id);
        }
    }

    /// <summary>
    /// 取消全部未结束的节点实例
    /// </summary>
    public void CancelOpenNodeInstances()
    {
        // 已完成、故障等有结局的保持原状，只收掉还在运行或等待的
        foreach (var nodeInstance in _nodeInstanceOrder)
        {
            // 运行中 / 已挂起 → 已取消，记下结束时刻
            if (nodeInstance.Status is WorkflowNodeInstanceStatus.Running or WorkflowNodeInstanceStatus.Suspended)
            {
                nodeInstance.Status = WorkflowNodeInstanceStatus.Canceled;
                nodeInstance.EndedAt = Now;
                Touch(nodeInstance);
            }
        }
    }

    /// <summary>
    /// 攒一个事件
    /// </summary>
    /// <param name="topic">主题</param>
    /// <param name="data">事件数据</param>
    /// <param name="subject">信封主题；<see langword="null"/> 时发布用实例 ID</param>
    public void Publish(string topic, WorkflowEventData data, string? subject = null) => Events.Add(new PendingEvent(topic, data, subject));

    /// <summary>
    /// 事件数据
    /// </summary>
    /// <param name="nodeInstance">节点实例</param>
    /// <returns>取自实例当前状态的事件数据；给了节点实例时带上节点与它的故障</returns>
    public WorkflowEventData EventData(WorkflowNodeInstance? nodeInstance = null) => new()
    {
        InstanceId = Instance.Id,
        DefinitionId = Instance.DefinitionId,
        DefinitionName = Instance.DefinitionName.Value,
        DefinitionVersion = Instance.DefinitionVersion,
        Status = Instance.Status,
        Title = Instance.Title,
        NodeId = nodeInstance?.NodeId,
        NodeInstanceId = nodeInstance?.Id,
        Outcome = Instance.Outcome,
        Reason = Instance.CancellationReason,
        Fault = nodeInstance?.Fault ?? Instance.Fault,
        CorrelationId = Instance.CorrelationId,
        StarterId = Instance.StarterId,
        ParentInstanceId = Instance.ParentInstanceId,
        TenantId = Instance.TenantId,
        At = Now,
    };

    /// <summary>
    /// 改过的节点实例
    /// </summary>
    /// <returns>改过或新建的节点实例</returns>
    public IReadOnlyList<WorkflowNodeInstance> DirtyNodeInstances() => _dirtyNodeInstances.Select(id => _nodeInstances[id]).ToList();

    /// <summary>
    /// 改过或新建的书签
    /// </summary>
    /// <returns>会话里仍然存在的脏书签</returns>
    public IReadOnlyList<WorkflowBookmark> DirtyBookmarks() => _dirtyBookmarks.Where(_bookmarks.ContainsKey).Select(id => _bookmarks[id]).ToList();

    /// <summary>
    /// 删除的书签 ID
    /// </summary>
    /// <returns>要从存储删除的书签 ID</returns>
    public IReadOnlyList<string> DeletedBookmarkIds() => _deletedBookmarks.ToList();

    /// <summary>
    /// 节点实例状态里记录的子实例 ID
    /// </summary>
    /// <param name="nodeInstance">节点实例</param>
    /// <returns>子实例 ID；没有启动过子流程时为空列表</returns>
    public static IReadOnlyList<string> ChildInstanceIds(WorkflowNodeInstance nodeInstance)
        => WorkflowValues.ToStringList(nodeInstance.State.TryGetPropertyValue(ChildInstanceIdsKey, out var ids) ? ids : null);

    /// <summary>
    /// 节点实例正在等的子流程书签
    /// </summary>
    /// <param name="nodeInstanceId">节点实例 ID</param>
    /// <returns>子流程书签；这个节点没有在等子流程为 <see langword="null"/></returns>
    public WorkflowBookmark? ChildCallbackBookmark(string nodeInstanceId)
        => BookmarksOf(nodeInstanceId).FirstOrDefault(static bookmark => string.Equals(bookmark.Kind, BookmarkKinds.SubWorkflow, StringComparison.Ordinal));

    /// <summary>
    /// 实例挂起期间收到子流程回调：记进节点实例状态，等恢复时补送
    /// </summary>
    /// <param name="nodeInstance">启动子流程的节点实例</param>
    /// <param name="inputs">回调输入，会拷贝一份</param>
    public void DeferChildCallback(WorkflowNodeInstance nodeInstance, JsonObject inputs)
    {
        // 第一个回调时建数组，之后的接在后面
        if (nodeInstance.State[DeferredChildCallbacksKey] is not JsonArray deferred)
        {
            deferred = [];
            nodeInstance.State[DeferredChildCallbacksKey] = deferred;
        }

        deferred.Add((JsonNode)inputs.DeepClone());
        Touch(nodeInstance);
    }

    /// <summary>
    /// 取走一个挂起期间记下的子流程回调
    /// </summary>
    /// <returns>回调所属的节点实例、它当前的书签与回调输入；没有要补送的为 <see langword="null"/></returns>
    public (WorkflowNodeInstance NodeInstance, WorkflowBookmark Bookmark, JsonObject Inputs)? TakeDeferredChildCallback()
    {
        foreach (var nodeInstance in _nodeInstanceOrder)
        {
            // 没有记下回调，或节点已不再等子流程（补送前一个时已故障、已完成）：没有可补送的
            if (nodeInstance.State[DeferredChildCallbacksKey] is not JsonArray { Count: > 0 } deferred || ChildCallbackBookmark(nodeInstance.Id) is not { } bookmark)
            {
                continue;
            }

            // 取最先到的一个；取空了就连键一起删，状态里不留空数组
            var inputs = (JsonObject)deferred[0]!;
            deferred.RemoveAt(0);
            if (deferred.Count == 0)
            {
                nodeInstance.State.Remove(DeferredChildCallbacksKey);
            }

            Touch(nodeInstance);
            return (nodeInstance, bookmark, inputs);
        }

        return null;
    }

    /// <summary>
    /// 登记要在锁外启动的子流程，并把子实例 ID 记进节点实例状态
    /// </summary>
    /// <param name="nodeInstance">节点实例</param>
    /// <param name="children">活动要求启动的子流程；为空时什么也不做</param>
    public void ScheduleChildren(WorkflowNodeInstance nodeInstance, IReadOnlyList<WorkflowStartRequest> children)
    {
        // 活动没有要求启动子流程：状态里的子实例 ID 保持原样
        if (children.Count == 0)
        {
            return;
        }

        // 先抄下已记录的子实例 ID，这一批追加在后面
        var ids = new JsonArray();
        foreach (var existing in ChildInstanceIds(nodeInstance))
        {
            ids.Add((JsonNode?)JsonValue.Create(existing));
        }

        // 补齐父子关系：深度加一，关联 ID 与发起人没给时沿用父实例的
        foreach (var child in children)
        {
            var request = child with
            {
                InstanceId = child.InstanceId ?? WorkflowIdentifiers.NewId(),
                ParentInstanceId = Instance.Id,
                ParentNodeInstanceId = nodeInstance.Id,
                Depth = Instance.Depth + 1,
                CorrelationId = child.CorrelationId ?? Instance.CorrelationId,
                StarterId = child.StarterId ?? Instance.StarterId,
            };
            // 子实例 ID 在启动之前就定好并记进状态：回调时凭它核对是不是本轮启动的子实例
            ids.Add((JsonNode?)JsonValue.Create(request.InstanceId));
            ChildStarts.Add(request);
        }

        // 整个数组换新并标记节点实例已改，子流程本身等锁外再启动
        nodeInstance.State[ChildInstanceIdsKey] = ids;
        Touch(nodeInstance);
    }
}
