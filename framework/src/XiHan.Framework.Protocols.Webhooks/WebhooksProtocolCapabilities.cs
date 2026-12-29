// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks;

/// <summary>
/// 入站 Webhook 协议适配器的能力 ID 与接口版本
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class WebhooksProtocolCapabilities
{
    /// <summary>
    /// 入站 Webhook 协议：第三方回调经接收方验签后以服务身份调用内部操作
    /// </summary>
    public const string Webhooks = "protocols.webhooks";

    /// <summary>
    /// 当前接口版本
    /// </summary>
    public const int Version = 1;
}
