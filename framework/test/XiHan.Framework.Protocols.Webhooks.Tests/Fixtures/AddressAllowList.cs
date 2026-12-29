// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 只放行 <see cref="Allowed"/> 的来源地址钩子
/// </summary>
internal sealed class AddressAllowList : IWebhookSourceFilter
{
    /// <summary>
    /// 放行的地址
    /// </summary>
    public static readonly IPAddress Allowed = IPAddress.Parse("10.0.0.1");

    /// <inheritdoc />
    public ValueTask<bool> AllowsAsync(string kind, IPAddress? address, CancellationToken cancellationToken)
        => ValueTask.FromResult(Allowed.Equals(address));
}
