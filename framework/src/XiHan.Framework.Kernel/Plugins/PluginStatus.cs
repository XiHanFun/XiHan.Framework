// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Plugins;

/// <summary>
/// 插件状态快照
/// </summary>
/// <param name="Manifest">清单</param>
/// <param name="State">生命周期状态</param>
/// <param name="Error">失败原因</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record PluginStatus(Manifest Manifest, LifecycleState State, Error? Error = null)
{
    /// <summary>
    /// 握手声明的订阅
    /// </summary>
    /// <remarks>
    /// 还没握手成功时为空（ADR-0363）
    /// </remarks>
    public IReadOnlyList<PluginEventSubscription> Subscriptions { get; init; } = [];
}
