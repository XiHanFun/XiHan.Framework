// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Workflow.Abstractions.Activities;

namespace XiHan.Framework.Workflow.Abstractions.Definitions;

/// <summary>
/// 定义的图索引：按 ID 找节点、每个节点按优先级排好的出边、入边计数、开始节点
/// </summary>
internal sealed class WorkflowDefinitionGraph
{
    /// <summary>
    /// 节点 ID → 节点
    /// </summary>
    private readonly Dictionary<string, WorkflowNode> _nodes = new(StringComparer.Ordinal);

    /// <summary>
    /// 节点 ID → 出边（优先级升序，同级按定义顺序）
    /// </summary>
    private readonly Dictionary<string, List<WorkflowTransition>> _outgoing = new(StringComparer.Ordinal);

    /// <summary>
    /// 节点 ID → 入边数
    /// </summary>
    private readonly Dictionary<string, int> _incoming = new(StringComparer.Ordinal);

    /// <summary>
    /// 建索引
    /// </summary>
    /// <param name="definition">流程定义</param>
    public WorkflowDefinitionGraph(WorkflowDefinition definition)
    {
        Definition = definition;
        // 第一步：按 ID 索引节点；ID 重复时保留先出现的（这样的定义过不了发布校验）
        foreach (var node in definition.Nodes)
        {
            _nodes.TryAdd(node.Id, node);
            // 第一个 Start 类型的节点就是开始节点
            if (StartNode is null && string.Equals(node.ActivityType.Value, ActivityTypes.Start, StringComparison.Ordinal))
            {
                StartNode = node;
            }
        }

        // 第二步：按源节点归集出边，按目标节点计入边数
        foreach (var transition in definition.Transitions)
        {
            // 这个源节点的第一条出边：先建列表
            if (!_outgoing.TryGetValue(transition.SourceNodeId, out var list))
            {
                list = [];
                _outgoing[transition.SourceNodeId] = list;
            }

            list.Add(transition);
            _incoming[transition.TargetNodeId] = _incoming.GetValueOrDefault(transition.TargetNodeId) + 1;
        }

        // 第三步：每个节点的出边按优先级升序排好，选边时依次评估
        foreach (var list in _outgoing.Values)
        {
            // 稳定排序：优先级相同的保持定义顺序
            var ordered = list.Select(static (transition, index) => (transition, index)).OrderBy(static pair => pair.transition.Priority).ThenBy(static pair => pair.index).Select(static pair => pair.transition).ToList();
            list.Clear();
            list.AddRange(ordered);
        }
    }

    /// <summary>
    /// 定义
    /// </summary>
    public WorkflowDefinition Definition { get; }

    /// <summary>
    /// 开始节点
    /// </summary>
    /// <remarks>
    /// 定义不合法时为 <see langword="null"/>
    /// </remarks>
    public WorkflowNode? StartNode { get; }

    /// <summary>
    /// 按 ID 找节点
    /// </summary>
    /// <param name="nodeId">节点 ID</param>
    /// <returns>节点；没有为 <see langword="null"/></returns>
    public WorkflowNode? Node(string nodeId) => _nodes.GetValueOrDefault(nodeId);

    /// <summary>
    /// 出边
    /// </summary>
    /// <param name="nodeId">源节点 ID</param>
    /// <returns>按优先级升序的出边；没有为空列表</returns>
    public IReadOnlyList<WorkflowTransition> Outgoing(string nodeId) => _outgoing.TryGetValue(nodeId, out var list) ? list : [];

    /// <summary>
    /// 入边数
    /// </summary>
    /// <param name="nodeId">目标节点 ID</param>
    /// <returns>指向该节点的转移条数；没有为 0</returns>
    public int IncomingCount(string nodeId) => _incoming.GetValueOrDefault(nodeId);
}
