// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Plugins;

/// <summary>
/// 插件契约
/// </summary>
/// <remarks>
/// 运行期加载、隔离；失败不影响宿主
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IPlugin
{
    /// <summary>
    /// 插件清单
    /// </summary>
    /// <remarks>
    /// <see cref="Manifest.Kind"/> 必须是 <see cref="ManifestKind.Plugin"/>
    /// </remarks>
    Manifest Manifest { get; }

    /// <summary>
    /// 配置插件自己的服务与贡献点
    /// </summary>
    /// <param name="context">插件的装配上下文</param>
    void Configure(PluginContext context);

    /// <summary>
    /// 启动
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task StartAsync(IServiceProvider services, CancellationToken cancellationToken);

    /// <summary>
    /// 停止
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    Task StopAsync(CancellationToken cancellationToken);
}
