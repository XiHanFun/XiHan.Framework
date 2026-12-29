// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Abstractions.Remote;

/// <summary>
/// 远程配置客户端（RFC-0014）
/// </summary>
/// <remarks>
/// 按命名空间取整份带版本的文档。实现可以长轮询：<c>knownVersion</c> 未变化时阻塞到变化或自己的窗口到期，收到取消时返回无值而不是抛出
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IRemoteConfigurationClient
{
    /// <summary>
    /// 取命名空间的当前文档
    /// </summary>
    /// <remarks>
    /// <paramref name="knownVersion"/> 为空时总是返回文档；非空且远端未变化时返回无值。命名空间不存在 → <see cref="ConfigurationErrors.NamespaceNotFound"/>；不可达 → <see cref="ConfigurationErrors.RemoteUnavailable"/>
    /// </remarks>
    /// <param name="namespaceName">命名空间</param>
    /// <param name="knownVersion">手里已有的文档版本；<see langword="null"/> 表示还没有</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>当前文档；远端没有变化时无值；取不到时返回错误</returns>
    ValueTask<Result<Maybe<ConfigurationDocument>>> FetchAsync(string namespaceName, string? knownVersion, CancellationToken cancellationToken);
}
