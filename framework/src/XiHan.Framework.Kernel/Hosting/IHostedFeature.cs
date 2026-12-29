// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 需要启动与停止的能力包入口
/// </summary>
/// <remarks>
/// 启动按拓扑正序，停止按逆序；每一步带取消与超时
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IHostedFeature : IFeature
{
    /// <summary>
    /// 启动
    /// </summary>
    /// <remarks>
    /// 返回后特性进入 <see cref="LifecycleState.Ready"/>（或因可选依赖缺失进入 <see cref="LifecycleState.Degraded"/>）
    /// </remarks>
    /// <param name="services">服务提供者</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task StartAsync(IServiceProvider services, CancellationToken cancellationToken);

    /// <summary>
    /// 停止
    /// </summary>
    /// <remarks>
    /// 调用前特性已进入 <see cref="LifecycleState.Draining"/>
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    Task StopAsync(CancellationToken cancellationToken);
}
