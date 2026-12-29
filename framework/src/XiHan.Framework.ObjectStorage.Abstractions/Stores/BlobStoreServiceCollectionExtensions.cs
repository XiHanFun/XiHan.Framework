// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions.Stores;

/// <summary>
/// 命名存储实例的登记
/// </summary>
/// <remarks>
/// 存储包在装配时登记自己的 <see cref="IBlobStoreProvider"/>，注册表 <see cref="BlobStores"/> 与它的健康项只登记一次
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class BlobStoreServiceCollectionExtensions
{
    /// <summary>
    /// 登记一个 Provider（同一类型只登记一次）
    /// </summary>
    /// <remarks>
    /// 并确保 <see cref="BlobStores"/> 已登记为单例与健康项贡献者。配置定义的实例从 <paramref name="configuration"/> 读（先登记的那次为准，特性都传宿主配置）
    /// </remarks>
    /// <typeparam name="TProvider">Provider 类型，登记为单例</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="configuration">宿主配置，从中读命名实例的定义</param>
    /// <returns>同一个服务集合</returns>
    public static IServiceCollection AddBlobStoreProvider<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TProvider>(this IServiceCollection services, IConfiguration configuration)
        where TProvider : class, IBlobStoreProvider
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IBlobStoreProvider, TProvider>());
        // 注册表只登记一次：多个存储包先后调用时共用先登记的那一个，它会收集到全部 Provider
        if (!services.Any(static d => d.ServiceType == typeof(BlobStores)))
        {
            services.AddSingleton(sp => new BlobStores(sp.GetServices<IBlobStoreProvider>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>(), configuration));
            services.AddSingleton<IHealthContributor>(static sp => sp.GetRequiredService<BlobStores>());
        }

        return services;
    }
}
