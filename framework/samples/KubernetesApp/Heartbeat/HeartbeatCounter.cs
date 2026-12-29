// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace KubernetesApp.Heartbeat;

/// <summary>
/// 心跳作业的运行计数
/// </summary>
public sealed class HeartbeatCounter
{
    /// <summary>
    /// 计数
    /// </summary>
    private long _ticks;

    /// <summary>
    /// 已运行次数
    /// </summary>
    public long Ticks => Interlocked.Read(ref _ticks);

    /// <summary>
    /// 加一
    /// </summary>
    /// <returns>加一之后的计数</returns>
    public long Increment() => Interlocked.Increment(ref _ticks);
}
