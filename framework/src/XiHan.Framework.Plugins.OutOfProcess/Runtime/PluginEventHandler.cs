// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Plugins.OutOfProcess.Runtime;

/// <summary>
/// 把订阅主题的消息转交给订阅了它的插件
/// </summary>
/// <remarks>
/// 按主题登记一次，实际路由由宿主按握手声明决定
/// </remarks>
/// <param name="host">进程外插件宿主</param>
internal sealed class PluginEventHandler(OutOfProcessPluginHost host) : IMessageHandler
{
    /// <inheritdoc />
    public ValueTask<Result> HandleAsync(MessageDelivery delivery, InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(context);
        return host.DeliverAsync(delivery, context);
    }
}
