// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Inbound;

/// <summary>
/// 一项重放的结果
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WebhookReplayResult
{
    /// <summary>
    /// 报文标识
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// 结果
    /// </summary>
    /// <remarks>
    /// 找不到报文为 <see cref="WebhooksErrors.RecordNotFound"/>，类型没有登记接收方为 <see cref="WebhooksErrors.ReceiverUnknown"/>，验签不通过为验签的错误，其余是处理结果
    /// </remarks>
    public required Result Outcome { get; init; }

    /// <summary>
    /// 接收方派发时给出的业务键
    /// </summary>
    /// <remarks>
    /// 没有走到派发或没给时为 <see langword="null"/>
    /// </remarks>
    public string? BusinessKey { get; init; }
}
