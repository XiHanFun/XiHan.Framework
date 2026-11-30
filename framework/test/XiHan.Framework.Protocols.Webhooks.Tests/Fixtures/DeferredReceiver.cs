// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 先存后应答的测试接收方
/// </summary>
/// <remarks>
/// 验签、派发与应答同 <see cref="SignedReceiver"/>
/// </remarks>
internal sealed class DeferredReceiver : SignedReceiver
{
    /// <inheritdoc />
    public override WebhookProcessing Processing => WebhookProcessing.Defer;
}
