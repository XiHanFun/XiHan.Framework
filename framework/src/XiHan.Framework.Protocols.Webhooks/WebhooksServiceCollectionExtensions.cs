// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;

namespace XiHan.Framework.Protocols.Webhooks;

/// <summary>
/// 接收方与来源地址钩子的登记扩展
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class WebhooksServiceCollectionExtensions
{
    /// <summary>
    /// 按类型登记接收方：接收方注册为作用域服务
    /// </summary>
    /// <remarks>
    /// 类型是路由段 <c>{prefix}/{kind}</c>，也是服务主体的 ID；同一个实现可以按不同类型登记多次，接收方从 <see cref="InboundWebhook.Kind"/> 知道这次是哪一种
    /// </remarks>
    /// <typeparam name="TReceiver">接收方的实现类型</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="kind">接收方类型，合 <see cref="WebhookKind"/> 的文法</param>
    /// <returns>传入的服务集合，便于连写</returns>
    /// <exception cref="ArgumentException"><paramref name="kind"/> 不合文法，或已经登记过</exception>
    public static IServiceCollection AddWebhookReceiver<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TReceiver>(this IServiceCollection services, string kind)
        where TReceiver : class, IWebhookReceiver
    {
        ArgumentNullException.ThrowIfNull(services);
        WebhookKind.Validate(kind);
        // 一个类型只能有一个接收方：重复登记在装配时就失败，而不是请求到来时才发现选哪一个
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(WebhookReceiverRegistration) && descriptor.ImplementationInstance is WebhookReceiverRegistration existing && string.Equals(existing.Kind, kind, StringComparison.Ordinal))
            {
                throw new ArgumentException($"A webhook receiver is already registered for kind '{kind}' ('{existing.ReceiverType.FullName}').", nameof(kind));
            }
        }

        // 同一个实现按不同类型登记多次时，服务只注册一次，登记项各有一条
        services.TryAddScoped<TReceiver>();
        services.AddSingleton(new WebhookReceiverRegistration(kind, typeof(TReceiver)));
        return services;
    }

    /// <summary>
    /// 登记来源地址钩子：注册为作用域服务
    /// </summary>
    /// <remarks>
    /// 可以登记多个，全部放行才继续；同一实现只登记一次
    /// </remarks>
    /// <typeparam name="TFilter">来源地址钩子的实现类型</typeparam>
    /// <param name="services">服务集合</param>
    /// <returns>传入的服务集合，便于连写</returns>
    public static IServiceCollection AddWebhookSourceFilter<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TFilter>(this IServiceCollection services)
        where TFilter : class, IWebhookSourceFilter
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IWebhookSourceFilter, TFilter>());
        return services;
    }
}
