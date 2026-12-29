// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Conditions;

/// <summary>
/// 条件引擎的登记：属性登记项逐个进容器，登记表、编译器与求值器按单例登记一次
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class ConditionServiceCollectionExtensions
{
    /// <summary>
    /// 登记条件属性
    /// </summary>
    /// <remarks>
    /// 并确保 <see cref="IConditionAttributeRegistry"/>、<see cref="IConditionCompiler"/>、<see cref="IConditionEvaluator"/> 已登记。各模块可各自调用；登记表在首次解析时一次建好，重名、别名冲突即抛出。不带参数时只登记三项服务
    /// </remarks>
    /// <param name="services">服务集合</param>
    /// <param name="attributes">要登记的条件属性</param>
    /// <returns>同一个服务集合</returns>
    public static IServiceCollection AddConditionAttributes(this IServiceCollection services, params ConditionAttributeDescriptor[] attributes)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(attributes);
        foreach (var attribute in attributes)
        {
            services.AddSingleton(attribute ?? throw new ArgumentException("Condition attributes must not contain null.", nameof(attributes)));
        }

        // 登记表推迟到首次解析时才建：此时各模块登记的属性都已经在容器里
        services.TryAddSingleton<IConditionAttributeRegistry>(static sp => new ConditionAttributeRegistry(sp.GetServices<ConditionAttributeDescriptor>()));
        services.TryAddSingleton<IConditionCompiler, ConditionCompiler>();
        services.TryAddSingleton<IConditionEvaluator, ConditionEvaluator>();
        return services;
    }
}
