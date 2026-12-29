// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Activities;

namespace XiHan.Framework.Workflow.Abstractions.Definitions;

/// <summary>
/// 流式构造定义
/// </summary>
/// <remarks>
/// 节点、转移、变量；<see cref="Build"/> 得到草稿（ID 与创建时间由目录在 <c>CreateAsync</c> 时分配）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class WorkflowDefinitionBuilder
{
    /// <summary>
    /// 节点
    /// </summary>
    private readonly List<WorkflowNode> _nodes = [];

    /// <summary>
    /// 转移
    /// </summary>
    private readonly List<WorkflowTransition> _transitions = [];

    /// <summary>
    /// 变量声明
    /// </summary>
    private readonly List<WorkflowVariableDefinition> _variables = [];

    /// <summary>
    /// 名字
    /// </summary>
    private readonly WorkflowName _name;

    /// <summary>
    /// 显示名
    /// </summary>
    private readonly string? _displayName;

    /// <summary>
    /// 说明
    /// </summary>
    private string? _description;

    /// <summary>
    /// 分类
    /// </summary>
    private string? _category;

    /// <summary>
    /// 启用补偿
    /// </summary>
    private bool _compensation;

    /// <summary>
    /// 故障时也补偿
    /// </summary>
    private bool _compensateOnFault;

    /// <summary>
    /// 实例级超时
    /// </summary>
    private TimeSpan? _timeout;

    /// <summary>
    /// 超时动作
    /// </summary>
    private WorkflowTimeoutAction _timeoutAction;

    /// <summary>
    /// 扩展属性
    /// </summary>
    private JsonObject? _properties;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="name">定义名</param>
    /// <param name="displayName">显示名；为 <see langword="null"/> 时展示用定义名</param>
    private WorkflowDefinitionBuilder(WorkflowName name, string? displayName)
    {
        _name = name;
        _displayName = displayName;
    }

    /// <summary>
    /// 开始构造
    /// </summary>
    /// <param name="name">定义名</param>
    /// <param name="displayName">显示名；为 <see langword="null"/> 时展示用定义名</param>
    /// <returns>新的构造器</returns>
    public static WorkflowDefinitionBuilder Create(WorkflowName name, string? displayName = null) => new(name, displayName);

    /// <summary>
    /// 说明
    /// </summary>
    /// <param name="description">说明；为 <see langword="null"/> 时没有说明</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder WithDescription(string? description)
    {
        _description = description;
        return this;
    }

    /// <summary>
    /// 分类
    /// </summary>
    /// <param name="category">分类；为 <see langword="null"/> 时不分类</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder WithCategory(string? category)
    {
        _category = category;
        return this;
    }

    /// <summary>
    /// 取消时按完成顺序逆序补偿
    /// </summary>
    /// <param name="enabled">是否启用</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder WithCompensation(bool enabled = true)
    {
        _compensation = enabled;
        return this;
    }

    /// <summary>
    /// 故障时也按完成顺序逆序补偿
    /// </summary>
    /// <param name="enabled">是否启用</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder WithCompensateOnFault(bool enabled = true)
    {
        _compensateOnFault = enabled;
        return this;
    }

    /// <summary>
    /// 实例级超时与到期动作
    /// </summary>
    /// <param name="timeout">实例从启动起最多运行多久，必须为正</param>
    /// <param name="action">到期动作，缺省使实例故障</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder WithTimeout(TimeSpan timeout, WorkflowTimeoutAction action = WorkflowTimeoutAction.Fault)
    {
        _timeout = timeout;
        _timeoutAction = action;
        return this;
    }

    /// <summary>
    /// 定义属性
    /// </summary>
    /// <param name="properties">扩展属性；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder WithProperties(JsonObject? properties)
    {
        _properties = properties;
        return this;
    }

    /// <summary>
    /// 声明变量
    /// </summary>
    /// <param name="name">变量名，不能为空白</param>
    /// <param name="required">是否必填：启动时没给又没有默认值即失败</param>
    /// <param name="defaultValue">启动时没给就用它；为 <see langword="null"/> 时没有默认值</param>
    /// <param name="description">说明；为 <see langword="null"/> 时没有说明</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddVariable(string name, bool required = false, JsonNode? defaultValue = null, string? description = null)
    {
        _variables.Add(new WorkflowVariableDefinition { Name = name, Required = required, DefaultValue = defaultValue, Description = description });
        return this;
    }

    /// <summary>
    /// 加节点
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="activityType">活动类型名</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <param name="configure">配置节点的属性、重试、超时等；为 <see langword="null"/> 时不配置</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddNode(string id, ActivityType activityType, string? displayName = null, Action<WorkflowNodeBuilder>? configure = null)
    {
        var builder = new WorkflowNodeBuilder(id, activityType, displayName);
        configure?.Invoke(builder);
        _nodes.Add(builder.Build());
        return this;
    }

    /// <summary>
    /// 开始节点
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddStart(string id = "start", string? displayName = null) => AddNode(id, new ActivityType(ActivityTypes.Start), displayName);

    /// <summary>
    /// 结束节点
    /// </summary>
    /// <remarks>
    /// <paramref name="outcome"/> 非空即带结果结束实例
    /// </remarks>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="outcome">实例的结果（模板）；为 <see langword="null"/> 时只结束本分支</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddEnd(string id = "end", string? outcome = null, string? displayName = null)
        => AddNode(id, new ActivityType(ActivityTypes.End), displayName, outcome is null ? null : builder => builder.WithProperty(EndActivity.OutcomeProperty, outcome));

    /// <summary>
    /// 决策节点
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddDecision(string id, string? displayName = null) => AddNode(id, new ActivityType(ActivityTypes.Decision), displayName);

    /// <summary>
    /// 并行网关
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddParallel(string id, string? displayName = null) => AddNode(id, new ActivityType(ActivityTypes.Parallel), displayName);

    /// <summary>
    /// 汇合节点
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="waitAny">为真时第一条入边到达就继续，为假时等全部入边到齐</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddJoin(string id, bool waitAny = false, string? displayName = null)
        => AddNode(id, new ActivityType(ActivityTypes.Join), displayName, builder => builder.WithProperty(JoinActivity.ModeProperty, waitAny ? JoinActivity.WaitAny : JoinActivity.WaitAll));

    /// <summary>
    /// 延时节点
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="duration">延时时长，必须为正</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddDelay(string id, TimeSpan duration, string? displayName = null)
        => AddNode(id, new ActivityType(ActivityTypes.Delay), displayName, builder => builder.WithProperty(DelayActivity.DurationProperty, JsonValue.Create(duration.TotalSeconds)));

    /// <summary>
    /// 用户任务节点
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <param name="configure">配置指派人、完成策略、标题等属性</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddUserTask(string id, string? displayName, Action<WorkflowNodeBuilder> configure) => AddNode(id, new ActivityType(ActivityTypes.UserTask), displayName, configure);

    /// <summary>
    /// 事件网关：等待多个信号或超时中先到的一个
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="signals">信号名（模板），至少一个</param>
    /// <param name="timeout">最多等多久；为 <see langword="null"/> 时一直等</param>
    /// <param name="acceptAnyCorrelation">为真时接受任意关联的信号，为假时只接受本实例关联 ID 的</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddEventGateway(string id, IReadOnlyList<string> signals, TimeSpan? timeout = null, bool acceptAnyCorrelation = false, string? displayName = null)
        => AddNode(id, new ActivityType(ActivityTypes.EventGateway), displayName, builder =>
        {
            builder.WithProperty(EventGatewayActivity.SignalsProperty, new JsonArray(signals.Select(static signal => (JsonNode?)JsonValue.Create(signal)).ToArray()));
            // 没给超时就不写这个属性：网关只等信号
            if (timeout is { } span)
            {
                builder.WithProperty(EventGatewayActivity.TimeoutSecondsProperty, JsonValue.Create(span.TotalSeconds));
            }

            builder.WithProperty(EventGatewayActivity.AcceptAnyCorrelationProperty, acceptAnyCorrelation);
        });

    /// <summary>
    /// HTTP 请求
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="url">请求地址（模板），渲染后必须是绝对的 http / https 地址</param>
    /// <param name="method">HTTP 方法，不区分大小写</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <param name="configure">继续配置请求头、请求体、超时等属性；为 <see langword="null"/> 时不配置</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddHttp(string id, string url, string method = "GET", string? displayName = null, Action<WorkflowNodeBuilder>? configure = null)
        => AddNode(id, new ActivityType(ActivityTypes.Http), displayName, builder =>
        {
            builder.WithProperty(HttpActivity.UrlProperty, url).WithProperty(HttpActivity.MethodProperty, method);
            configure?.Invoke(builder);
        });

    /// <summary>
    /// 外部任务
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="topic">任务主题（模板），工作者按它领取</param>
    /// <param name="payload">交给工作者的载荷；为 <see langword="null"/> 时没有</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddExternalTask(string id, string topic, JsonObject? payload = null, string? displayName = null)
        => AddNode(id, new ActivityType(ActivityTypes.ExternalTask), displayName, builder =>
        {
            builder.WithProperty(ExternalTaskActivity.TopicProperty, topic);
            // 没给载荷就不写这个属性
            if (payload is not null)
            {
                builder.WithProperty(ExternalTaskActivity.PayloadProperty, payload);
            }
        });

    /// <summary>
    /// 补偿节点
    /// </summary>
    /// <param name="id">节点 ID，在定义里唯一</param>
    /// <param name="nodeIds">要补偿的节点 ID；为 <see langword="null"/> 时补偿全部已完成的节点</param>
    /// <param name="displayName">节点显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddCompensate(string id, IReadOnlyList<string>? nodeIds = null, string? displayName = null)
        => AddNode(id, new ActivityType(ActivityTypes.Compensate), displayName, nodeIds is null ? null : builder => builder.WithProperty(CompensateActivity.NodeIdsProperty, new JsonArray(nodeIds.Select(static node => (JsonNode?)JsonValue.Create(node)).ToArray())));

    /// <summary>
    /// 加转移
    /// </summary>
    /// <remarks>
    /// ID 为 <c>源-目标.序号</c>，序号从 1 起
    /// </remarks>
    /// <param name="sourceNodeId">源节点 ID</param>
    /// <param name="targetNodeId">目标节点 ID</param>
    /// <param name="condition">条件表达式；为 <see langword="null"/> 时无条件成立</param>
    /// <param name="priority">优先级，小者先评估</param>
    /// <param name="displayName">转移的显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddTransition(string sourceNodeId, string targetNodeId, string? condition = null, int priority = 0, string? displayName = null)
    {
        _transitions.Add(new WorkflowTransition
        {
            Id = TransitionId(sourceNodeId, targetNodeId),
            SourceNodeId = sourceNodeId,
            TargetNodeId = targetNodeId,
            Condition = condition,
            Priority = priority,
            DisplayName = displayName,
        });
        return this;
    }

    /// <summary>
    /// 加默认转移（其他出边都不匹配时走）
    /// </summary>
    /// <param name="sourceNodeId">源节点 ID</param>
    /// <param name="targetNodeId">目标节点 ID</param>
    /// <param name="displayName">转移的显示名；为 <see langword="null"/> 时没有</param>
    /// <returns>构造器自身，便于链式调用</returns>
    public WorkflowDefinitionBuilder AddDefaultTransition(string sourceNodeId, string targetNodeId, string? displayName = null)
    {
        // 优先级取最大值：排在全部条件出边之后
        _transitions.Add(new WorkflowTransition
        {
            Id = TransitionId(sourceNodeId, targetNodeId),
            SourceNodeId = sourceNodeId,
            TargetNodeId = targetNodeId,
            IsDefault = true,
            Priority = int.MaxValue,
            DisplayName = displayName,
        });
        return this;
    }

    /// <summary>
    /// 生成定义
    /// </summary>
    /// <remarks>
    /// 草稿，版本 1；ID 是新的 UUID v7
    /// </remarks>
    /// <returns>新的定义；列表是拷贝，之后再改构造器不影响它</returns>
    public WorkflowDefinition Build() => new()
    {
        Id = WorkflowIdentifiers.NewId(),
        Name = _name,
        DisplayName = _displayName,
        Description = _description,
        Category = _category,
        EnableCompensation = _compensation,
        CompensateOnFault = _compensateOnFault,
        Timeout = _timeout,
        TimeoutAction = _timeoutAction,
        Nodes = _nodes.ToList(),
        Transitions = _transitions.ToList(),
        Variables = _variables.ToList(),
        Properties = _properties,
    };

    /// <summary>
    /// 转移 ID：同一对节点之间的第 n 条
    /// </summary>
    /// <param name="source">源节点 ID</param>
    /// <param name="target">目标节点 ID</param>
    /// <returns>转移 ID，同一对节点之间按序号区分</returns>
    private string TransitionId(string source, string target)
    {
        var count = _transitions.Count(transition => string.Equals(transition.SourceNodeId, source, StringComparison.Ordinal) && string.Equals(transition.TargetNodeId, target, StringComparison.Ordinal));
        return $"{source}-{target}.{(count + 1).ToString(CultureInfo.InvariantCulture)}";
    }
}
