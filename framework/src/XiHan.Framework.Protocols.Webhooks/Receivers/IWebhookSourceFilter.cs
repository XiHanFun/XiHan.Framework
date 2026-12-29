// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 来源地址钩子
/// </summary>
/// <remarks>
/// 应用按需登记（<c>services.AddWebhookSourceFilter&lt;T&gt;()</c>，作用域服务），用来做来源 IP 白名单之类的判定。端点在读请求体之前逐个询问，全部放行才继续，任一不放行即 403 <see cref="WebhooksErrors.AddressDenied"/>，报文不进存储；没有登记即全部放行
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IWebhookSourceFilter
{
    /// <summary>
    /// 是否放行来自这个地址的这类报文
    /// </summary>
    /// <param name="kind">接收方类型</param>
    /// <param name="address">连接的对端地址（宿主启用转发头处理时为改写后的客户端地址，IPv4 映射的 IPv6 已还原为 IPv4）；没有对端时为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>放行为真</returns>
    ValueTask<bool> AllowsAsync(string kind, IPAddress? address, CancellationToken cancellationToken);
}
