// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 操作看到的一次调用
/// </summary>
/// <param name="Order">订单号</param>
/// <param name="PrincipalId">主体 ID</param>
/// <param name="Scheme">主体的认证方案</param>
/// <param name="Protocol">调用来源的协议</param>
/// <param name="Target">调用来源的请求目标</param>
/// <param name="RemoteAddress">调用来源的远端地址</param>
/// <param name="Correlation">Baggage 里的关联 ID</param>
/// <param name="PlatformCall">是否声明为平台调用</param>
internal sealed record PaymentCall(string Order, string? PrincipalId, string? Scheme, string? Protocol, string? Target, string? RemoteAddress, string? Correlation, bool PlatformCall);
