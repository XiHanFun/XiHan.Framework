// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.RateLimiting;

/// <summary>
/// 一次取许可的判定
/// </summary>
/// <remarks>
/// 不放行时用 <see cref="ToError"/> 得到与内核按操作的限流相同的错误（<see cref="KernelErrors.RateLimited"/>），HTTP 宿主据此返回 429 并写 <c>Retry-After</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record RateLimitDecision
{
    /// <summary>
    /// 是否放行
    /// </summary>
    public required bool IsAllowed { get; init; }

    /// <summary>
    /// 这次判定之后还能立刻取的许可数
    /// </summary>
    public required int Remaining
    {
        get => field;
        init => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The remaining permits must not be negative.");
    }

    /// <summary>
    /// 多久之后再取这么多许可才会放行
    /// </summary>
    /// <remarks>
    /// 放行时为零
    /// </remarks>
    public required TimeSpan RetryAfter
    {
        get => field;
        init => field = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The retry delay must not be negative.");
    }

    /// <summary>
    /// 多久之后额度补满
    /// </summary>
    public required TimeSpan ResetAfter
    {
        get => field;
        init => field = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The reset delay must not be negative.");
    }

    /// <summary>
    /// 不放行时这次调用的错误
    /// </summary>
    /// <remarks>
    /// <see cref="KernelErrors.RateLimited"/> + <see cref="KernelMessages.RateLimited"/>，参数 <c>id</c> 与 <c>retryAfter</c>（<see cref="RetryAfter"/> 按秒向上取整，至少 1），与内核按操作的限流相同（RFC-0006「限流」第 5 条）
    /// </remarks>
    /// <param name="operationId">被限流的操作 ID</param>
    /// <returns>限流错误，参数带操作 ID 与建议的重试秒数</returns>
    /// <exception cref="InvalidOperationException">判定是放行</exception>
    public Error ToError(string operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        // 放行的判定没有错误可给：调用方没有先看是否放行
        if (IsAllowed)
        {
            throw new InvalidOperationException("An allowed rate limit decision has no error.");
        }

        // 容量不超过 24 小时，向上取整后远在 int 范围之内；至少 1 秒，免得客户端立刻重试
        var seconds = (int)Math.Max(1, Math.Ceiling(RetryAfter.TotalSeconds));
        return Error.Unavailable(KernelErrors.RateLimited, KernelMessages.RateLimited, MessageArguments.Of(("id", operationId), ("retryAfter", seconds)));
    }
}
