// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.RateLimiting;

/// <summary>
/// 按一组规则判定一次调用
/// </summary>
/// <remarks>
/// 两个限流中间件共用：规则已按名字的序数排好，逐条在作用的分区上取 1 个许可，遇到第一条不放行的即返回错误（RFC-0006「限流」第 4 条）
/// </remarks>
internal static class RateLimitEvaluator
{
    /// <summary>
    /// 判定
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="rules">要判定的规则，按给出的次序逐条判定</param>
    /// <param name="store">限流存储</param>
    /// <returns>不放行时的错误；全部放行或没有规则作用时为 <see langword="null"/></returns>
    public static async ValueTask<Error?> EvaluateAsync(InvocationContext context, IReadOnlyList<RateLimitRule> rules, IRateLimitStore store)
    {
        // 逐条取许可，有一条不放行就停下
        foreach (var rule in rules)
        {
            // 这条规则不作用于这次调用：跳过
            if (!rule.PartitionFor(context).TryGetValue(out var partition))
            {
                continue;
            }

            // 前面的规则已取的许可不退还：GCRA 的退还要再改一次状态，并发下与别的调用交错，退回的未必是自己取的那份
            var decision = await store.AcquireAsync(partition, rule.Limit, 1, context.CancellationToken).ConfigureAwait(false);
            if (!decision.IsAllowed)
            {
                // 规则作用即说明有操作描述，PartitionFor 已经核对过
                return context.FindOperation().TryGetValue(out var descriptor) ? decision.ToError(descriptor.Id) : null;
            }
        }

        return null;
    }
}
