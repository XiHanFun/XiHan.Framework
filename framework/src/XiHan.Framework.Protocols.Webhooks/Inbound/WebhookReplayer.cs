// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Storage;

namespace XiHan.Framework.Protocols.Webhooks.Inbound;

/// <summary>
/// 按存储的标识重放入站报文
/// </summary>
/// <remarks>
/// 用存下的原始报文再走一遍接收方：重新验签，通过后派发并以服务身份调用操作，验签与处理结果都回写存储（<c>spec/protocol/webhooks.md</c>「重放」）。处理方必须幂等。单例，由 <see cref="WebhooksProtocolFeature"/> 登记
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial class WebhookReplayer
{
    /// <summary>
    /// 共用的处理流程
    /// </summary>
    private readonly WebhookProcessor _processor;

    /// <summary>
    /// 日志器
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="processor">与入站端点共用的处理流程</param>
    /// <param name="loggerFactory">日志工厂</param>
    internal WebhookReplayer(WebhookProcessor processor, ILoggerFactory loggerFactory)
    {
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _logger = (loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory))).CreateLogger<WebhookReplayer>();
    }

    /// <summary>
    /// 重放一批报文
    /// </summary>
    /// <remarks>
    /// 批量优先：逐项给出结果，顺序同入参首次出现的顺序，重复的标识只处理一次，空集合返回空结果。去重后超过 <see cref="WebhooksProtocolOptions.MaxReplayBatchSize"/> 即整次失败 <see cref="WebhooksErrors.ReplayTooLarge"/>，存储读不出即整次失败 <see cref="WebhooksErrors.StoreUnavailable"/>，都一项也不处理。逐项依次处理，一项失败不影响其余；取消在两项之间生效，已处理的照常回写，以 <see cref="OperationCanceledException"/> 结束
    /// </remarks>
    /// <param name="ids">报文标识</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>每个标识一项结果；超过批量上限或存储读不出时为整次失败</returns>
    /// <exception cref="ArgumentException"><paramref name="ids"/> 里有空或空白的标识</exception>
    public async ValueTask<Result<IReadOnlyList<WebhookReplayResult>>> ReplayAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        // 第一步：去重并保持首次出现的次序
        var distinct = new List<string>(ids.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("Webhook IDs to replay must not be null, empty or whitespace.", nameof(ids));
            }

            if (seen.Add(id))
            {
                distinct.Add(id);
            }
        }

        // 没有要重放的：直接给空结果，不碰存储
        if (distinct.Count == 0)
        {
            return Result.Success<IReadOnlyList<WebhookReplayResult>>([]);
        }

        var max = _processor.Options.MaxReplayBatchSize;
        // 去重之后才比上限：重复的标识不占名额
        if (distinct.Count > max)
        {
            return Error.Validation(WebhooksErrors.ReplayTooLarge, WebhooksMessages.ReplayTooLarge, MessageArguments.Of(("count", distinct.Count), ("max", max)));
        }

        // 一次批量取出全部报文，不逐项读存储
        Dictionary<string, InboundWebhookRecord> records;
        await using (var lookup = _processor.CreateScope())
        {
            try
            {
                var found = await lookup.ServiceProvider.GetRequiredService<IInboundWebhookStore>().FindManyAsync(distinct, cancellationToken).ConfigureAwait(false);
                records = new Dictionary<string, InboundWebhookRecord>(StringComparer.Ordinal);
                foreach (var record in found)
                {
                    records[record.Webhook.Id] = record;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // 存储读不出：一项也没处理，按服务不可用返回，可以稍后整批再试
                LogFindFailed(_logger, exception, distinct.Count);
                return Error.Unavailable(WebhooksErrors.StoreUnavailable, WebhooksMessages.StoreUnreadable);
            }
        }

        // 第二步：逐项重放，每一项各有自己的结果
        var results = new List<WebhookReplayResult>(distinct.Count);
        foreach (var id in distinct)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await ReplayOneAsync(id, records, cancellationToken).ConfigureAwait(false));
        }

        return Result.Success<IReadOnlyList<WebhookReplayResult>>(results);
    }

    /// <summary>
    /// 重放一项
    /// </summary>
    /// <remarks>
    /// 新作用域里解析接收方；处理的次数在存储记下的上一次之上加 1
    /// </remarks>
    /// <param name="id">报文标识</param>
    /// <param name="records">从存储取出的报文，按标识</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>这一项的结果</returns>
    private async ValueTask<WebhookReplayResult> ReplayOneAsync(string id, Dictionary<string, InboundWebhookRecord> records, CancellationToken cancellationToken)
    {
        // 存储里没有这份报文：可能从没收到过，也可能已被清理
        if (!records.TryGetValue(id, out var record))
        {
            return new WebhookReplayResult { Id = id, Outcome = Error.NotFound(WebhooksErrors.RecordNotFound, WebhooksMessages.RecordNotFound, MessageArguments.Of(("id", id))) };
        }

        var webhook = record.Webhook;
        // 报文还在但接收方已经不在了：没有人认得这种报文
        if (!_processor.Receivers.Find(webhook.Kind).TryGetValue(out var registration))
        {
            return new WebhookReplayResult { Id = id, Outcome = Error.NotFound(WebhooksErrors.ReceiverUnknown, WebhooksMessages.ReceiverUnknown, MessageArguments.Of(("kind", webhook.Kind))) };
        }

        await using var scope = _processor.CreateScope();
        var resolved = _processor.ResolveReceiver(scope.ServiceProvider, registration, webhook);
        // 建不出接收方只算这一份失败，同一批的其余报文照常重放
        if (!resolved.TryGetValue(out var receiver))
        {
            return new WebhookReplayResult { Id = id, Outcome = resolved.ToResult() };
        }

        // 重放同样先验签，时效仍以当初收到报文的时刻为准
        var verified = await _processor.VerifyAsync(scope.ServiceProvider, receiver, webhook, cancellationToken).ConfigureAwait(false);
        // 验签不过：不再派发，也不算一次处理
        if (verified.IsFailure)
        {
            return new WebhookReplayResult { Id = id, Outcome = verified };
        }

        // 处理次数接着上一次往后数，没有处理过的从 1 开始
        var attempt = (record.Processing?.Attempt ?? 0) + 1;
        var processed = await _processor.ProcessAsync(scope.ServiceProvider, receiver, webhook, attempt, live: false, cancellationToken).ConfigureAwait(false);
        return new WebhookReplayResult { Id = id, Outcome = processed.Result.Outcome, BusinessKey = processed.Result.BusinessKey };
    }

    /// <summary>
    /// 记录重放时存储读不出报文
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="count">要重放的报文数</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The webhook store could not read {Count} webhooks to replay.")]
    private static partial void LogFindFailed(ILogger logger, Exception exception, int count);
}
