// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.Abstractions.Jobs;

/// <summary>
/// 作业类型登记表
/// </summary>
/// <remarks>
/// 类型键 → 类型。存储里的作业只记类型键，运行时经此表解析；以实例注册进容器，特性与应用经 <c>AddJobType</c> 在装配时填充，装配之后只读（ADR-0135）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class JobTypeRegistry
{
    /// <summary>
    /// 按键索引的类型
    /// </summary>
    private readonly Dictionary<string, Type> _types = new(StringComparer.Ordinal);

    /// <summary>
    /// 按类型索引的键
    /// </summary>
    private readonly Dictionary<Type, string> _keys = [];

    /// <summary>
    /// 已登记的类型键
    /// </summary>
    /// <remarks>
    /// 按序数排序；管理界面据此列出运行时新建作业可选的类型（ADR-0053）
    /// </remarks>
    public IReadOnlyList<string> Keys => [.. _types.Keys.Order(StringComparer.Ordinal)];

    /// <summary>
    /// 类型的默认键：类型全名
    /// </summary>
    /// <param name="jobType">作业类型</param>
    /// <returns>类型全名；没有全名时为类型短名</returns>
    public static string KeyOf(Type jobType)
    {
        ArgumentNullException.ThrowIfNull(jobType);
        return jobType.FullName ?? jobType.Name;
    }

    /// <summary>
    /// 按键找类型
    /// </summary>
    /// <remarks>
    /// 未登记为无值
    /// </remarks>
    /// <param name="key">登记时的键</param>
    /// <returns>登记的作业类型；未登记为无值</returns>
    public Maybe<Type> Find(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _types.TryGetValue(key, out var type) ? Maybe.Some(type) : default;
    }

    /// <summary>
    /// 类型的键
    /// </summary>
    /// <remarks>
    /// 未登记为无值
    /// </remarks>
    /// <param name="jobType">作业类型</param>
    /// <returns>登记时的键；未登记为无值</returns>
    public Maybe<string> KeyFor(Type jobType)
    {
        ArgumentNullException.ThrowIfNull(jobType);
        return _keys.TryGetValue(jobType, out var key) ? Maybe.Some(key) : default;
    }

    /// <summary>
    /// 登记
    /// </summary>
    /// <remarks>
    /// 同一个键对应不同类型是编程错误，同一类型用同一个键重复登记是幂等的
    /// </remarks>
    /// <param name="key">类型的键，存储里用它代表作业类型</param>
    /// <param name="jobType">作业类型，必须实现 <c>IJob</c></param>
    /// <returns>登记表自身，便于连续登记</returns>
    internal JobTypeRegistry Add(string key, Type jobType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(jobType);
        if (!typeof(IJob).IsAssignableFrom(jobType))
        {
            throw new ArgumentException($"Job type '{jobType}' must implement {nameof(IJob)}.", nameof(jobType));
        }

        // 键已登记：同一类型再登记一次不算错；换了类型就会让存储里的作业指向别的实现，必须拒绝
        if (_types.TryGetValue(key, out var existing))
        {
            if (existing != jobType)
            {
                throw new ArgumentException($"Job type key '{key}' is already registered for '{existing}'.", nameof(key));
            }

            return this;
        }

        _types[key] = jobType;
        // 一个类型可以有多个键；反查时以最先登记的为准
        _keys.TryAdd(jobType, key);
        return this;
    }
}
