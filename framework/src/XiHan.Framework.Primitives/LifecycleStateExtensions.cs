// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Primitives;

/// <summary>
/// 生命周期状态的合法迁移表
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class LifecycleStateExtensions
{
    /// <summary>
    /// 判断从 <paramref name="from"/> 迁移到 <paramref name="to"/> 是否合法
    /// </summary>
    /// <remarks>
    /// 任何非终态都可以迁移到 <see cref="LifecycleState.Failed"/>；<see cref="LifecycleState.Failed"/> 只能回到<see cref="LifecycleState.Resolved"/>（重启）；<see cref="LifecycleState.Stopped"/> 是终态
    /// </remarks>
    /// <param name="from">当前状态</param>
    /// <param name="to">目标状态</param>
    /// <returns>允许这样迁移时为真</returns>
    public static bool CanTransitionTo(this LifecycleState from, LifecycleState to)
    {
        // 自迁移不算迁移，避免状态机把重复进入同一状态当作合法事件
        if (from == to)
        {
            return false;
        }

        // Failed 是通配目标：除终态 Stopped 与已经失败外，任何状态都可以失败
        if (to == LifecycleState.Failed)
        {
            return from is not LifecycleState.Stopped and not LifecycleState.Failed;
        }

        // 其余迁移逐对枚举，与 spec/conformance/vectors/primitives/lifecycle-transitions.json 保持一致
        return (from, to) switch
        {
            (LifecycleState.Declared, LifecycleState.Resolved) => true,
            (LifecycleState.Resolved, LifecycleState.Configured) => true,
            (LifecycleState.Configured, LifecycleState.Started) => true,
            (LifecycleState.Started, LifecycleState.Ready) => true,
            (LifecycleState.Started, LifecycleState.Degraded) => true,
            (LifecycleState.Started, LifecycleState.Draining) => true,
            (LifecycleState.Ready, LifecycleState.Degraded) => true,
            (LifecycleState.Ready, LifecycleState.Draining) => true,
            (LifecycleState.Degraded, LifecycleState.Ready) => true,
            (LifecycleState.Degraded, LifecycleState.Draining) => true,
            (LifecycleState.Draining, LifecycleState.Stopped) => true,
            (LifecycleState.Failed, LifecycleState.Resolved) => true,
            _ => false,
        };
    }

    /// <summary>
    /// 状态是否表示可以接收调用（<see cref="LifecycleState.Ready"/> 或 <see cref="LifecycleState.Degraded"/>）
    /// </summary>
    /// <param name="state">当前状态</param>
    /// <returns>可以接收调用时为真</returns>
    public static bool IsServing(this LifecycleState state) => state is LifecycleState.Ready or LifecycleState.Degraded;

    /// <summary>
    /// 状态是否为终态（<see cref="LifecycleState.Stopped"/>）
    /// </summary>
    /// <param name="state">当前状态</param>
    /// <returns>不再有后续迁移时为真</returns>
    public static bool IsTerminal(this LifecycleState state) => state == LifecycleState.Stopped;
}
