// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 一个特性的状态快照
/// </summary>
/// <remarks>
/// 成员都经初始化器给出，以后加字段只加属性（ADR-0142）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record FeatureStatus
{
    /// <summary>
    /// 清单
    /// </summary>
    /// <exception cref="ArgumentNullException">为 <see langword="null"/></exception>
    public required Manifest Manifest
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>
    /// 生命周期状态
    /// </summary>
    public required LifecycleState State { get; init; }

    /// <summary>
    /// 失败原因
    /// </summary>
    /// <remarks>
    /// 没有失败为 <see langword="null"/>
    /// </remarks>
    public Error? Error { get; init; }

    /// <summary>
    /// 是否实现 <see cref="IHostedFeature"/>
    /// </summary>
    public required bool IsHosted { get; init; }

    /// <summary>
    /// 是否在本节点上休眠
    /// </summary>
    /// <remarks>
    /// 清单声明的 <c>nodeRoles</c> 与本节点角色不相交（RFC-0002「节点角色」，ADR-0370）：特性照常装配、状态照常推进，宿主不调用 <see cref="IHostedFeature"/> 的启动与停止。没有配置节点角色时总为 <see langword="false"/>
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public bool IsDormant { get; init; }
}
