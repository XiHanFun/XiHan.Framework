// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Messaging.Abstractions.Handlers;

namespace XiHan.Framework.Plugins.Protocol.Handshake;

/// <summary>
/// 握手声明的一个事件订阅
/// </summary>
/// <param name="Topic">主题</param>
/// <param name="MessageType">只投递该 CloudEvents 类型；空为全部</param>
/// <param name="Mode">订阅方式：竞争或广播（RFC-0009「订阅方式」）</param>
internal sealed record PluginSubscription(string Topic, string? MessageType, SubscriptionMode Mode)
{
    /// <summary>
    /// 该投递是否命中本订阅
    /// </summary>
    /// <remarks>
    /// 主题、订阅方式都要相同，类型为空时不限类型：以竞争方式订阅的插件收不到广播投递，反之亦然
    /// </remarks>
    /// <param name="topic">投递的主题</param>
    /// <param name="messageType">投递的消息类型</param>
    /// <param name="mode">投递的方式</param>
    /// <returns>命中为真</returns>
    public bool Matches(string topic, string messageType, SubscriptionMode mode)
        => Mode == mode && string.Equals(Topic, topic, StringComparison.Ordinal) && (MessageType is null || string.Equals(MessageType, messageType, StringComparison.Ordinal));

    /// <summary>
    /// 状态快照里的订阅
    /// </summary>
    /// <param name="handshake">成功的握手；还没有时为空</param>
    /// <returns>各订阅的快照；还没握手成功时为空列表</returns>
    public static IReadOnlyList<PluginEventSubscription> ToStatus(HandshakeInfo? handshake)
        => handshake is null ? [] : [.. handshake.Subscriptions.Select(static s => new PluginEventSubscription(s.Topic, s.MessageType, PluginSubscriptionModes.ToProto(s.Mode)))];

    /// <summary>
    /// 宿主没有为它订阅主题的那些
    /// </summary>
    /// <remarks>
    /// 宿主向消息代理订阅（主题，方式）只在配置阶段：配置阶段发现的插件与应用预先登记的（ADR-0363）。运行期才登记的插件，握手里别的订阅收不到消息
    /// </remarks>
    /// <param name="handshake">成功的握手</param>
    /// <param name="table">宿主的订阅表；没有消息运行时为空，这时全都没有订阅</param>
    /// <param name="handler">宿主把消息转交给插件的处理器</param>
    /// <returns>收不到消息的订阅；全都有订阅时为空列表</returns>
    public static IReadOnlyList<PluginSubscription> Uncovered(HandshakeInfo handshake, MessageSubscriptions? table, Type handler)
        => [.. handshake.Subscriptions.Where(s => table?.HandlersFor(s.Topic, s.Mode).Contains(handler) != true)];
}
