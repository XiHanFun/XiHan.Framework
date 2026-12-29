// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 一个类型登记的接收方
/// </summary>
/// <remarks>
/// <c>AddWebhookReceiver</c> 以单例实例放进容器，<see cref="WebhookReceiverTable"/> 汇总
/// </remarks>
/// <param name="Kind">接收方类型</param>
/// <param name="ReceiverType">接收方的实现类型，已登记为作用域服务</param>
internal sealed record WebhookReceiverRegistration(string Kind, Type ReceiverType)
{
    /// <summary>
    /// 在作用域里解析接收方
    /// </summary>
    /// <param name="services">服务提供者</param>
    /// <returns>接收方实例，归作用域释放</returns>
    public IWebhookReceiver Resolve(IServiceProvider services)
        => (IWebhookReceiver)(services.GetService(ReceiverType) ?? throw new InvalidOperationException($"The webhook receiver '{ReceiverType.FullName}' for kind '{Kind}' is not registered in the container."));
}
