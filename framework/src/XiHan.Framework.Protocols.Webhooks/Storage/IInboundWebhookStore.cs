// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Storage;

/// <summary>
/// 入站报文的存储钩子
/// </summary>
/// <remarks>
/// 收到的报文在验签之前写下，验签与处理的结果回写，重放按标识批量取回（<c>spec/protocol/webhooks.md</c>「存储」）。缺省实现是有容量上限的内存环形缓冲 <see cref="InMemoryInboundWebhookStore"/>；持久化的实现由应用提供（单例或作用域服务都可以，适配器总在当次的作用域里解析），先于本特性登记或以 <c>Replace</c> 替换缺省实现。存储故障以异常抛出：写下失败时端点 503 <see cref="WebhooksErrors.StoreUnavailable"/>、不验签不处理；回写失败只记 Error 日志，不改变应答
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IInboundWebhookStore
{
    /// <summary>
    /// 写下收到的原始报文
    /// </summary>
    /// <param name="webhook">原始报文</param>
    /// <param name="cancellationToken">取消令牌</param>
    ValueTask SaveAsync(InboundWebhook webhook, CancellationToken cancellationToken);

    /// <summary>
    /// 回写验签结果
    /// </summary>
    /// <remarks>
    /// 报文已不在存储里时什么也不做
    /// </remarks>
    /// <param name="id">报文标识</param>
    /// <param name="result">验签结果</param>
    /// <param name="cancellationToken">取消令牌</param>
    ValueTask RecordVerificationAsync(string id, WebhookVerificationResult result, CancellationToken cancellationToken);

    /// <summary>
    /// 回写处理结果
    /// </summary>
    /// <remarks>
    /// 首次处理与每次重放都写；报文已不在存储里时什么也不做
    /// </remarks>
    /// <param name="id">报文标识</param>
    /// <param name="result">处理结果</param>
    /// <param name="cancellationToken">取消令牌</param>
    ValueTask RecordProcessingAsync(string id, WebhookProcessingResult result, CancellationToken cancellationToken);

    /// <summary>
    /// 按标识批量取报文
    /// </summary>
    /// <remarks>
    /// 找不到的不在结果里，结果的先后不作要求；空集合返回空结果
    /// </remarks>
    /// <param name="ids">报文标识</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>找到的报文及其验签、处理结果</returns>
    ValueTask<IReadOnlyList<InboundWebhookRecord>> FindManyAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken);
}
