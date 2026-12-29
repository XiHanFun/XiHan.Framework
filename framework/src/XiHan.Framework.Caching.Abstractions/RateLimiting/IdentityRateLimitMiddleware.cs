// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.RateLimiting;

/// <summary>
/// Authorize 阶段开头的限流中间件
/// </summary>
/// <remarks>
/// 判定用到租户或主体的规则：Authenticate 与 Tenant 阶段都已结束，主体与租户可信；排在授权之前，被限流的调用不再查权限。不放行以 <see cref="Kernel.KernelErrors.RateLimited"/> 结束调用、不进后续阶段（RFC-0006「限流」）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class IdentityRateLimitMiddleware : IPipelineMiddleware
{
    /// <summary>
    /// 本位置判定的规则，按名字的序数次序
    /// </summary>
    private readonly RateLimitRule[] _rules;

    /// <summary>
    /// 限流存储
    /// </summary>
    private readonly IRateLimitStore _store;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">限流选项，从中取用到租户或主体的规则</param>
    /// <param name="store">限流存储</param>
    public IdentityRateLimitMiddleware(RateLimitingOptions options, IRateLimitStore store)
    {
        ArgumentNullException.ThrowIfNull(options);
        _rules = [.. options.Rules.Where(static rule => rule.UsesIdentity)];
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <inheritdoc />
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);
        // 有规则不放行：以限流错误结束，后面的阶段与处理器都不执行
        if (await RateLimitEvaluator.EvaluateAsync(context, _rules, _store).ConfigureAwait(false) is { } error)
        {
            context.SetOutcome(error);
            return;
        }

        await nextStep(context).ConfigureAwait(false);
    }
}
