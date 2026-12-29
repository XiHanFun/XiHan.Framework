// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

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
