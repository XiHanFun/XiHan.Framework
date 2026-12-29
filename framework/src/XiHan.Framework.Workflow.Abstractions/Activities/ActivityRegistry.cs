// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 活动登记表
/// </summary>
/// <remarks>
/// 类型名 → 定义；以实例注册，只经 <c>AddActivity&lt;TActivity&gt;</c> 填充，应用只读取
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ActivityRegistry
{
    /// <summary>
    /// 类型名 → 定义，按名字排序
    /// </summary>
    private readonly SortedDictionary<string, ActivityDefinition> _activities = new(StringComparer.Ordinal);

    /// <summary>
    /// 由装配扩展创建
    /// </summary>
    /// <remarks>
    /// 只登记进表、不注册进容器的活动要到运行时才失败，所以不公开构造与 <see cref="Add"/>
    /// </remarks>
    internal ActivityRegistry()
    {
    }

    /// <summary>
    /// 全部定义，按类型名排序
    /// </summary>
    public IReadOnlyCollection<ActivityDefinition> Activities => _activities.Values;

    /// <summary>
    /// 按类型名找定义
    /// </summary>
    /// <param name="type">活动类型名，区分大小写</param>
    /// <returns>登记的定义；没登记为无值</returns>
    public Maybe<ActivityDefinition> Find(ActivityType type) => _activities.TryGetValue(type.Value, out var definition) ? Maybe.Some(definition) : default;

    /// <summary>
    /// 是否已登记
    /// </summary>
    /// <param name="type">活动类型名，区分大小写</param>
    /// <returns>已登记为真</returns>
    public bool Contains(ActivityType type) => _activities.ContainsKey(type.Value);

    /// <summary>
    /// 登记
    /// </summary>
    /// <remarks>
    /// 同一类型名登记两个不同的类是编程错误，同一个类重复登记忽略
    /// </remarks>
    /// <param name="definition">要登记的活动定义</param>
    /// <returns>登记表自身，便于链式调用</returns>
    internal ActivityRegistry Add(ActivityDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (_activities.TryGetValue(definition.Type.Value, out var existing))
        {
            // 同名不同类：两处登记冲突，登记时就报出来
            if (existing.ActivityClass != definition.ActivityClass)
            {
                throw new ArgumentException($"Activity type '{definition.Type}' is already registered with '{existing.ActivityClass}'.", nameof(definition));
            }

            return this;
        }

        _activities[definition.Type.Value] = definition;
        return this;
    }
}
