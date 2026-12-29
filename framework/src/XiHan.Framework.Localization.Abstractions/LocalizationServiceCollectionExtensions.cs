// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Localization.Abstractions;

/// <summary>
/// 消息目录的注册扩展
/// </summary>
/// <remarks>
/// 两种注册都一并登记 <see cref="MessageCatalogRegistry"/>（单例），本地化器从它读目录
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class LocalizationServiceCollectionExtensions
{
    /// <summary>
    /// 注册消息目录
    /// </summary>
    /// <remarks>
    /// 同名目录合并为一份，留在先注册的位置：内容相同（多个 Provider 都带同一个抽象包的目录）时什么都不变；互为补充（如插件带两种语言、宿主包带全部十种）时区域与键取并集。同一键同一区域的模板不同抛出携带 <see cref="LocalizationErrors.DuplicateCatalog"/> 的 <see cref="FrameworkException"/>，不丢弃任何一份
    /// </remarks>
    /// <param name="services">服务集合</param>
    /// <param name="catalog">要注册的目录</param>
    /// <returns>传入的 <paramref name="services"/>，便于链式调用</returns>
    public static IServiceCollection AddMessageCatalog(this IServiceCollection services, MessageCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(catalog);
        TryAddRegistry(services);
        // 先在已注册的服务里找同名目录
        for (var index = 0; index < services.Count; index++)
        {
            // 不是目录的登记，或目录名不同：跳过
            if (services[index].ServiceType != typeof(MessageCatalog) || services[index].ImplementationInstance is not MessageCatalog existing || !string.Equals(existing.Name, catalog.Name, StringComparison.Ordinal))
            {
                continue;
            }

            var merged = existing.MergeWith(catalog);
            // 带来了新的区域或键：用合并后的目录顶替原来的登记
            if (!ReferenceEquals(merged, existing))
            {
                services[index] = ServiceDescriptor.Singleton(merged);
            }

            return services;
        }

        services.AddSingleton(catalog);
        return services;
    }

    /// <summary>
    /// 以一个归属注册消息目录
    /// </summary>
    /// <remarks>
    /// 不与同名目录合并成一份，可以按归属撤回（<see cref="MessageCatalogRegistry.RemoveOwnedBy"/>）；插件宿主以插件的清单 ID 为归属注册配置阶段发现的插件的目录（ADR-0252）。建立登记表时按归属成组登记，规则同 <see cref="MessageCatalogRegistry.Add"/>：与同名目录在同一键同一区域的模板不同时抛出携带 <see cref="LocalizationErrors.DuplicateCatalog"/> 的 <see cref="FrameworkException"/>，应用启动失败
    /// </remarks>
    /// <param name="services">服务集合</param>
    /// <param name="owner">归属，撤回时凭它找到自己的目录</param>
    /// <param name="catalog">要注册的目录</param>
    /// <returns>传入的 <paramref name="services"/>，便于链式调用</returns>
    public static IServiceCollection AddMessageCatalog(this IServiceCollection services, string owner, MessageCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentNullException.ThrowIfNull(catalog);
        TryAddRegistry(services);
        services.AddSingleton(new OwnedMessageCatalog(owner, catalog));
        return services;
    }

    /// <summary>
    /// 登记目录登记表（已有时不变）
    /// </summary>
    /// <param name="services">服务集合</param>
    private static void TryAddRegistry(IServiceCollection services)
        => services.TryAddSingleton(static sp => new MessageCatalogRegistry(sp.GetServices<MessageCatalog>(), sp.GetServices<OwnedMessageCatalog>()));
}
