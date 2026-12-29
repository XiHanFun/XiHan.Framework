// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 特性的运行时记录：实例、节点、状态机
/// </summary>
/// <param name="node">本特性在已解析图中的节点</param>
/// <param name="feature">特性实例</param>
/// <param name="dormant">清单的节点角色与本节点不相交：宿主不调用它的启动与停止</param>
internal sealed class FeatureRuntime(ResolvedNode node, IFeature feature, bool dormant)
{
    /// <summary>
    /// 当前生命周期状态
    /// </summary>
    /// <remarks>
    /// 创建时已完成 Configure，因此从 Configured 起步
    /// </remarks>
    private LifecycleState _state = LifecycleState.Configured;

    /// <summary>
    /// 本特性在已解析图中的节点
    /// </summary>
    public ResolvedNode Node { get; } = node;

    /// <summary>
    /// 特性实例
    /// </summary>
    public IFeature Feature { get; } = feature;

    /// <summary>
    /// 是否在本节点上休眠
    /// </summary>
    /// <remarks>
    /// 清单的 <c>nodeRoles</c> 与本节点角色不相交（<see cref="NodeRoles.Admits"/>）：照常走完状态机，只是不调用 <see cref="IHostedFeature"/> 的启动与停止
    /// </remarks>
    public bool IsDormant { get; } = dormant;

    /// <summary>
    /// 当前生命周期状态
    /// </summary>
    public LifecycleState State => _state;

    /// <summary>
    /// 失败原因
    /// </summary>
    /// <remarks>
    /// 未失败时为 <see langword="null"/>
    /// </remarks>
    public Error? Error { get; private set; }

    /// <summary>
    /// 当前状态快照
    /// </summary>
    public FeatureStatus Status => new() { Manifest = Node.Manifest, State = _state, Error = Error, IsHosted = Feature is IHostedFeature, IsDormant = IsDormant };

    /// <summary>
    /// 迁移到新状态
    /// </summary>
    /// <remarks>
    /// 不合法的迁移抛出 <see cref="KernelErrors.InvalidAppState"/>，表示内核的状态机被误用
    /// </remarks>
    /// <param name="to">目标状态</param>
    public void Transition(LifecycleState to)
    {
        // 状态机不允许这样迁移：说明启动或停止的流程写错了，不是运行环境的问题
        if (!_state.CanTransitionTo(to))
        {
            throw new FrameworkException(KernelErrors.InvalidAppState, $"Feature '{Node.Manifest.Id}' cannot transition from '{_state}' to '{to}'.");
        }

        _state = to;
    }

    /// <summary>
    /// 记录失败原因并尽量进入 Failed
    /// </summary>
    /// <remarks>
    /// 已处于终态或已失败时只更新原因，不改状态
    /// </remarks>
    /// <param name="error">失败原因，对外的状态快照里可见</param>
    public void Fail(Error error)
    {
        Error = error;
        // 能进入 Failed 才改状态；已停止或已失败的保持原状态
        if (_state.CanTransitionTo(LifecycleState.Failed))
        {
            _state = LifecycleState.Failed;
        }
    }
}
