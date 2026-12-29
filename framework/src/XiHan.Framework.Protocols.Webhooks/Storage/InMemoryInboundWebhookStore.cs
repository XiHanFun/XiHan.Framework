// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Storage;

/// <summary>
/// 入站报文存储的内存实现
/// </summary>
/// <remarks>
/// 有容量上限的环形缓冲：满了淘汰最早写下的一条；回写的报文已被淘汰时什么也不做。只在本进程内、重启即丢，适合开发与不需要报文管理的应用（<c>XiHan:Protocols:Webhooks:StoreCapacity</c>，缺省 1000）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class InMemoryInboundWebhookStore : IInboundWebhookStore
{
    /// <summary>
    /// 保护 <see cref="_records"/> 与 <see cref="_order"/>
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 标识到报文
    /// </summary>
    private readonly Dictionary<string, InboundWebhookRecord> _records = new(StringComparer.Ordinal);

    /// <summary>
    /// 标识，按写下的先后
    /// </summary>
    private readonly Queue<string> _order = new();

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="capacity">容量（条），至少 1</param>
    public InMemoryInboundWebhookStore(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    /// <summary>
    /// 容量（条）
    /// </summary>
    public int Capacity { get; }

    /// <summary>
    /// 现有的条数
    /// </summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _records.Count;
            }
        }
    }

    /// <inheritdoc />
    public ValueTask SaveAsync(InboundWebhook webhook, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(webhook);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            // 同一标识再写一次只换内容，不占第二个位置；新标识在满时先淘汰最早的一条，条数不超过容量
            if (_records.ContainsKey(webhook.Id))
            {
                _records[webhook.Id] = new InboundWebhookRecord { Webhook = webhook };
                return ValueTask.CompletedTask;
            }

            // 已到容量：按写下的先后从最早的开始淘汰，直到腾出一个位置
            while (_order.Count >= Capacity)
            {
                _records.Remove(_order.Dequeue());
            }

            _records[webhook.Id] = new InboundWebhookRecord { Webhook = webhook };
            _order.Enqueue(webhook.Id);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RecordVerificationAsync(string id, WebhookVerificationResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();
        // 读出旧记录与写回新记录在同一把锁内，不会盖掉同时写入的处理结果
        lock (_gate)
        {
            // 报文可能已经被淘汰：没有记录可补，直接忽略
            if (_records.TryGetValue(id, out var record))
            {
                _records[id] = record with { Verification = result };
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RecordProcessingAsync(string id, WebhookProcessingResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();
        // 读出旧记录与写回新记录在同一把锁内，不会盖掉同时写入的验签结果
        lock (_gate)
        {
            // 报文可能已经被淘汰：没有记录可补，直接忽略
            if (_records.TryGetValue(id, out var record))
            {
                _records[id] = record with { Processing = result };
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<InboundWebhookRecord>> FindManyAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        cancellationToken.ThrowIfCancellationRequested();
        var found = new List<InboundWebhookRecord>(ids.Count);
        // 在锁内取完整批，取到的是同一时刻的内容
        lock (_gate)
        {
            // 重复的标识只取一次，找不到的不放进结果
            foreach (var id in ids.Distinct(StringComparer.Ordinal))
            {
                if (id is not null && _records.TryGetValue(id, out var record))
                {
                    found.Add(record);
                }
            }
        }

        return ValueTask.FromResult<IReadOnlyList<InboundWebhookRecord>>(found);
    }
}
