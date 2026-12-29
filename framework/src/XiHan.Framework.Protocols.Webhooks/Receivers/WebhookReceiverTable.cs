// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Frozen;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 类型到接收方的登记表
/// </summary>
/// <remarks>
/// 容器建好后第一次解析时由全部 <see cref="WebhookReceiverRegistration"/> 建成，之后只读；同一类型只能登记一次，在登记时就已核对
/// </remarks>
internal sealed class WebhookReceiverTable
{
    /// <summary>
    /// 类型到登记
    /// </summary>
    private readonly FrozenDictionary<string, WebhookReceiverRegistration> _registrations;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="registrations">全部登记，类型不能重复</param>
    public WebhookReceiverTable(IEnumerable<WebhookReceiverRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        _registrations = registrations.ToFrozenDictionary(static r => r.Kind, StringComparer.Ordinal);
    }

    /// <summary>
    /// 取类型登记的接收方
    /// </summary>
    /// <remarks>
    /// 没有登记时无值
    /// </remarks>
    /// <param name="kind">接收方类型，大小写敏感</param>
    /// <returns>该类型的登记；没有登记时无值</returns>
    public Maybe<WebhookReceiverRegistration> Find(string kind)
        => _registrations.TryGetValue(kind, out var registration) ? Maybe.Some(registration) : Maybe.None<WebhookReceiverRegistration>();
}
