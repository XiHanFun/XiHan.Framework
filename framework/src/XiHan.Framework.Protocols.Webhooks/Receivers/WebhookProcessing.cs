// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 验签通过之后报文的处理方式
/// </summary>
/// <remarks>
/// 由接收方声明（<c>spec/protocol/webhooks.md</c>「处理方式」）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public enum WebhookProcessing
{
    /// <summary>
    /// 同步派发：在请求内派发并调用操作，处理结果决定应答
    /// </summary>
    Dispatch = 0,

    /// <summary>
    /// 先存后应答：放进有上限的后台队列后立即按成功应答
    /// </summary>
    /// <remarks>
    /// 后台逐个派发并调用操作、回写处理结果，不再验签；队列满时按失败应答。后台处理只在本进程内进行，进程停止时没处理完的以重放补上
    /// </remarks>
    Defer = 1,
}
