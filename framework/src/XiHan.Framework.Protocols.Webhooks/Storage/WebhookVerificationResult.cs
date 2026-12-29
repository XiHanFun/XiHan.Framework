// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Storage;

/// <summary>
/// 一次验签的结果
/// </summary>
/// <remarks>
/// 收到时与每次重放各回写一次，存储保留最近的一次
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WebhookVerificationResult
{
    /// <summary>
    /// 结果
    /// </summary>
    /// <remarks>
    /// 成功即验签通过；失败带接收方给出的错误
    /// </remarks>
    public required Result Outcome { get; init; }

    /// <summary>
    /// 判定时刻
    /// </summary>
    public required DateTimeOffset VerifiedAt { get; init; }
}
