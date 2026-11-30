// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Protocols.Webhooks.Receivers;
using XiHan.Framework.Protocols.Webhooks.Storage;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 什么都写不下的存储
/// </summary>
/// <remarks>
/// 模拟数据库故障：每个方法都抛出
/// </remarks>
internal sealed class BrokenStore : IInboundWebhookStore
{
    /// <inheritdoc />
    public ValueTask SaveAsync(InboundWebhook webhook, CancellationToken cancellationToken) => throw new InvalidOperationException("The store is down.");

    /// <inheritdoc />
    public ValueTask RecordVerificationAsync(string id, WebhookVerificationResult result, CancellationToken cancellationToken) => throw new InvalidOperationException("The store is down.");

    /// <inheritdoc />
    public ValueTask RecordProcessingAsync(string id, WebhookProcessingResult result, CancellationToken cancellationToken) => throw new InvalidOperationException("The store is down.");

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<InboundWebhookRecord>> FindManyAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken) => throw new InvalidOperationException("The store is down.");
}
