// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Plugins.Protocol.Proxies;

namespace XiHan.Framework.Plugins.Protocol.Handshake;

/// <summary>
/// 一次成功握手的结果
/// </summary>
/// <param name="ProtocolVersion">协商出的协议版本</param>
/// <param name="CanonicalManifest">插件清单的规范化 JSON，用于重启后核对</param>
/// <param name="Operations">插件服务的操作</param>
/// <param name="Subscriptions">插件订阅的主题</param>
/// <param name="Catalogs">插件的消息目录</param>
/// <param name="Sdk">插件 SDK 描述（名 / 版本 / 语言）</param>
internal sealed record HandshakeInfo(
    uint ProtocolVersion,
    string CanonicalManifest,
    IReadOnlyList<ProxyOperation> Operations,
    IReadOnlyList<PluginSubscription> Subscriptions,
    IReadOnlyList<MessageCatalog> Catalogs,
    string Sdk)
{
    /// <summary>
    /// 声明里不认识、因而没有生效的暴露面，每项形如 <c>操作 ID: 名字</c>
    /// </summary>
    /// <remarks>
    /// 较新的插件可能声明这个宿主还不支持的协议，所以不拒绝握手；写错名字也落在这里，由载体记一条警告
    /// </remarks>
    public IReadOnlyList<string> IgnoredExposures { get; init; } = [];

    /// <summary>
    /// 两次握手是否描述同一个插件：清单、操作 ID 与订阅都相同
    /// </summary>
    /// <param name="other">另一次握手的结果</param>
    /// <returns>描述同一个插件为真</returns>
    public bool IsSameAs(HandshakeInfo other)
        => string.Equals(CanonicalManifest, other.CanonicalManifest, StringComparison.Ordinal)
            && Operations.Select(static o => o.Contract.Id).SequenceEqual(other.Operations.Select(static o => o.Contract.Id), StringComparer.Ordinal)
            && Subscriptions.SequenceEqual(other.Subscriptions);
}
