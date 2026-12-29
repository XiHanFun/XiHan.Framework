// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 登记的活动：类型名、实现类与出边选择方式
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record ActivityDefinition
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <paramref name="activityClass"/> 必须实现 <see cref="IActivity"/>
    /// </remarks>
    /// <param name="type">活动类型名</param>
    /// <param name="activityClass">活动的实现类，执行节点时从服务作用域解析</param>
    /// <param name="outgoing">节点完成后如何选出边，缺省走全部成立的出边</param>
    /// <param name="descriptor">面向设计器的描述；为 <see langword="null"/> 时只带类型名</param>
    public ActivityDefinition(ActivityType type, Type activityClass, ActivityOutgoing outgoing = ActivityOutgoing.AllMatched, ActivityDescriptor? descriptor = null)
    {
        Type = type;
        ActivityClass = activityClass ?? throw new ArgumentNullException(nameof(activityClass));
        // 登记时就拦下没实现 IActivity 的类，不等到执行节点才失败
        if (!typeof(IActivity).IsAssignableFrom(activityClass))
        {
            throw new ArgumentException($"Activity class '{activityClass}' must implement {nameof(IActivity)}.", nameof(activityClass));
        }

        Outgoing = outgoing;
        Descriptor = descriptor ?? new ActivityDescriptor(type.Value);
    }

    /// <summary>
    /// 类型名
    /// </summary>
    public ActivityType Type { get; }

    /// <summary>
    /// 实现类（作用域服务）
    /// </summary>
    public Type ActivityClass { get; }

    /// <summary>
    /// 出边选择方式
    /// </summary>
    public ActivityOutgoing Outgoing { get; }

    /// <summary>
    /// 面向设计器的描述（显示名、分类、输入属性）
    /// </summary>
    public ActivityDescriptor Descriptor { get; }
}
