// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.RateLimiting;

/// <summary>
/// 缓存 Provider 登记限流存储与限流中间件
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class RateLimitingFeatureExtensions
{
    /// <summary>
    /// 登记限流存储，并按配置的规则登记限流中间件
    /// </summary>
    /// <remarks>
    /// 由被选中提供 <c>caching.distributed</c> 且有限流存储的 Provider 在 <c>Configure</c> 里调用（RFC-0006「限流」第 6 条）。存储与 <see cref="RateLimitingOptions"/> 总是登记，应用可以不经配置直接取许可；有不用租户与主体的规则时在 Resilience 阶段末尾登记 <see cref="RateLimitMiddleware"/>，有用到它们的规则时在 Authorize 阶段开头登记 <see cref="IdentityRateLimitMiddleware"/>。没有规则就不进管道
    /// </remarks>
    /// <param name="context">当前特性的配置上下文</param>
    /// <param name="store">从容器里取出限流存储的函数</param>
    /// <returns>传入的 <paramref name="context"/>，便于链式调用</returns>
    /// <exception cref="ArgumentException">限流配置有未知的键或非法值</exception>
    public static FeatureContext AddRateLimiting(this FeatureContext context, Func<IServiceProvider, IRateLimitStore> store)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        var options = RateLimitingOptions.FromConfiguration(context.Configuration);
        context.Services.TryAddSingleton(options);
        context.Services.TryAddSingleton(store);
        // 只看操作或地址的规则：早点挡住，不必等认证
        if (options.Rules.Any(static rule => !rule.UsesIdentity))
        {
            context.AddMiddleware<RateLimitMiddleware>(PipelineStage.Resilience, Placement.End);
        }

        // 用到租户或主体的规则：要等认证与租户解析之后才有值
        if (options.Rules.Any(static rule => rule.UsesIdentity))
        {
            context.AddMiddleware<IdentityRateLimitMiddleware>(PipelineStage.Authorize, Placement.Beginning);
        }

        return context;
    }
}
