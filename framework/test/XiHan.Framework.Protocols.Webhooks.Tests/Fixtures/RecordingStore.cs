// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using XiHan.Framework.Protocols.Webhooks.Receivers;
using XiHan.Framework.Protocols.Webhooks.Storage;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 记下写进来的报文的存储
/// </summary>
/// <remarks>
/// 内容交给 <see cref="InMemoryInboundWebhookStore"/>；应用先于特性登记它，替换缺省实现
/// </remarks>
internal sealed class RecordingStore : IInboundWebhookStore
{
    /// <summary>
    /// 实际存放的内存存储
    /// </summary>
    private readonly InMemoryInboundWebhookStore _inner = new(100);

    /// <summary>
    /// 写进来的报文，按先后
    /// </summary>
    public ConcurrentQueue<InboundWebhook> Saved { get; } = new();

    /// <summary>
    /// 最近写进来的报文
    /// </summary>
    public InboundWebhook Last => Saved.Last();

    /// <inheritdoc />
    public ValueTask SaveAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        Saved.Enqueue(webhook);
        return _inner.SaveAsync(webhook, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask RecordVerificationAsync(string id, WebhookVerificationResult result, CancellationToken cancellationToken) => _inner.RecordVerificationAsync(id, result, cancellationToken);

    /// <inheritdoc />
    public ValueTask RecordProcessingAsync(string id, WebhookProcessingResult result, CancellationToken cancellationToken) => _inner.RecordProcessingAsync(id, result, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<InboundWebhookRecord>> FindManyAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken) => _inner.FindManyAsync(ids, cancellationToken);

    /// <summary>
    /// 取一条报文的记录
    /// </summary>
    public async Task<InboundWebhookRecord> RecordAsync(string id)
        => Assert.Single(await _inner.FindManyAsync([id], CancellationToken.None));

    /// <summary>
    /// 等到这条报文有处理结果
    /// </summary>
    /// <remarks>
    /// 后台处理的用例用它；最多等 10 秒
    /// </remarks>
    public async Task<InboundWebhookRecord> ProcessedAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var record = await RecordAsync(id);
            if (record.Processing is not null || DateTime.UtcNow >= deadline)
            {
                Assert.NotNull(record.Processing);
                return record;
            }

            await Task.Delay(20);
        }
    }
}
