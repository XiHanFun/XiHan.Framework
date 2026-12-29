// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Configuration.Abstractions.Remote;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Conformance.Remote;

/// <summary>
/// 远程配置套件的夹具：被测客户端与向远端发布文档的钩子
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class RemoteConfigurationFixture
{
    /// <summary>
    /// 被测客户端
    /// </summary>
    public abstract IRemoteConfigurationClient Client { get; }

    /// <summary>
    /// 向远端发布（创建或整体替换）命名空间的键值
    /// </summary>
    /// <remarks>
    /// 返回后客户端应能取到新版本
    /// </remarks>
    /// <param name="namespaceName">命名空间</param>
    /// <param name="values">发布的全部键值，原来有而这里没有的键随之消失</param>
    /// <param name="cancellationToken">取消令牌</param>
    public abstract Task PublishAsync(string namespaceName, IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken);
}
