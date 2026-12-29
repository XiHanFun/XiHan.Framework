// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Filters;

/// <summary>
/// 登记实体过滤器与暂停观察者
/// </summary>
/// <remarks>
/// 登记任何一项都会以作用域服务登记 <see cref="EntityFilters"/>；没有登记时仓储不查过滤器（RFC-0005「实体过滤器」，ADR-0367）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class EntityFilterServiceCollectionExtensions
{
    /// <summary>
    /// 给实体登记一个过滤器
    /// </summary>
    /// <remarks>
    /// 过滤器是作用域服务，同一个实现类型对同一个实体只登记一次
    /// </remarks>
    /// <typeparam name="TEntity">实体类型</typeparam>
    /// <typeparam name="TFilter">过滤器实现</typeparam>
    /// <param name="services">服务集合</param>
    /// <returns>同一个服务集合，便于链式调用</returns>
    public static IServiceCollection AddEntityFilter<TEntity, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TFilter>(this IServiceCollection services)
        where TEntity : class
        where TFilter : class, IEntityFilter<TEntity>
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<EntityFilters>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IEntityFilter<TEntity>, TFilter>());
        return services;
    }

    /// <summary>
    /// 登记一个暂停观察者
    /// </summary>
    /// <typeparam name="TObserver">观察者实现</typeparam>
    /// <param name="services">服务集合</param>
    /// <returns>同一个服务集合，便于链式调用</returns>
    public static IServiceCollection AddEntityFilterBypassObserver<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TObserver>(this IServiceCollection services)
        where TObserver : class, IEntityFilterBypassObserver
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<EntityFilters>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IEntityFilterBypassObserver, TObserver>());
        return services;
    }
}
