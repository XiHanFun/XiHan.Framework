// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Abstractions.Remote;

/// <summary>
/// 把 <see cref="IRemoteConfigurationClient"/> 接进 <see cref="IConfigurationBuilder"/> 的配置源
/// </summary>
/// <remarks>
/// 通常经 <see cref="RemoteConfigurationBuilderExtensions.AddXiHanRemoteConfiguration(IConfigurationBuilder, IRemoteConfigurationClient, RemoteConfigurationOptions)"/> 使用。客户端由调用方持有，Provider 释放时不释放它
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class RemoteConfigurationSource : IConfigurationSource
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="client">远程配置客户端，由调用方释放</param>
    /// <param name="options">命名空间、加载超时与轮询间隔等选项</param>
    public RemoteConfigurationSource(IRemoteConfigurationClient client, RemoteConfigurationOptions options)
    {
        Client = client ?? throw new ArgumentNullException(nameof(client));
        Options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// 客户端
    /// </summary>
    public IRemoteConfigurationClient Client { get; }

    /// <summary>
    /// 选项
    /// </summary>
    public RemoteConfigurationOptions Options { get; }

    /// <inheritdoc />
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new RemoteConfigurationProvider(Client, Options);
}
