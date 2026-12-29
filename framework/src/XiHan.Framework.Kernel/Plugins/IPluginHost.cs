// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Plugins;

/// <summary>
/// 插件宿主
/// </summary>
/// <remarks>
/// 加载、启动、停止、卸载插件并上报状态。具体隔离机制由 <c>Plugins.*</c> 包实现
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IPluginHost
{
    /// <summary>
    /// 当前已加载的插件
    /// </summary>
    IReadOnlyList<PluginStatus> Plugins { get; }

    /// <summary>
    /// 加载并启动插件
    /// </summary>
    /// <remarks>
    /// 失败以 <see cref="Result{T}"/> 返回，不抛出
    /// </remarks>
    /// <param name="source">插件的来源</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>加载后的插件状态；加载或启动失败时为错误</returns>
    Task<Result<PluginStatus>> LoadAsync(PluginSource source, CancellationToken cancellationToken);

    /// <summary>
    /// 停止并卸载插件
    /// </summary>
    /// <param name="manifestId">插件的清单 ID</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>已停止并卸载，或说明原因的错误</returns>
    Task<Result> UnloadAsync(string manifestId, CancellationToken cancellationToken);
}
