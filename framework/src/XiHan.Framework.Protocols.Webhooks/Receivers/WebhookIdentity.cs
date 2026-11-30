// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 入站 Webhook 调用内部操作时所用的服务身份
/// </summary>
/// <remarks>
/// 主体的认证方案是 <see cref="Scheme"/>，主体 ID 是接收方类型，没有声明；调用不带凭据，Authenticate 阶段不改写它（<c>spec/protocol/webhooks.md</c>「处理方式」）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class WebhookIdentity
{
    /// <summary>
    /// 服务主体的认证方案
    /// </summary>
    public const string Scheme = "Webhook";
}
