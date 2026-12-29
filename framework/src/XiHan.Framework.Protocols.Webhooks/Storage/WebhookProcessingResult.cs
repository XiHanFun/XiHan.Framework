// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Storage;

/// <summary>
/// 一次处理的结果
/// </summary>
/// <remarks>
/// 首次处理与每次重放各回写一次，存储保留最近的一次（持久化的实现也可以逐次留下）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WebhookProcessingResult
{
    /// <summary>
    /// 结果
    /// </summary>
    /// <remarks>
    /// 派发的错误、操作调用的结果，或后台队列满的 <see cref="WebhooksErrors.DeferredFull"/>
    /// </remarks>
    public required Result Outcome { get; init; }

    /// <summary>
    /// 第几次处理
    /// </summary>
    /// <remarks>
    /// 首次处理为 1，每次重放在上一次的基础上加 1
    /// </remarks>
    public required int Attempt
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The attempt must be positive.");
    }

    /// <summary>
    /// 调用的操作 ID
    /// </summary>
    /// <remarks>
    /// 派发失败或不调用操作时为 <see langword="null"/>
    /// </remarks>
    public string? OperationId { get; init; }

    /// <summary>
    /// 接收方派发时给出的业务键
    /// </summary>
    public string? BusinessKey { get; init; }

    /// <summary>
    /// 处理完成的时刻
    /// </summary>
    public required DateTimeOffset ProcessedAt { get; init; }
}
