// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Domain.Events;
using XiHan.Framework.Messaging.Abstractions.DomainEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Persistence.Abstractions.UnitOfWork;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions;

/// <summary>
/// 处理器订阅扩展
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class MessagingServiceCollectionExtensions
{
    /// <summary>
    /// 订阅主题：处理器注册为作用域服务，每条消息在新作用域内解析
    /// </summary>
    /// <remarks>
    /// <c>mode</c> 缺省为竞争消费：订阅了主题的实例里只有一个收到；<see cref="SubscriptionMode.Broadcast"/> 时每个在线实例各收到一份，尽力而为、不进死信（RFC-0009「订阅方式」）。同一主题可以同时以两种方式订阅
    /// <c>mode</c> 取 <c>SubscriptionMode.Competing</c>
    /// </remarks>
    /// <typeparam name="THandler">处理器类型，注册为作用域服务</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="topic">主题，须合主题文法</param>
    /// <returns>同一个服务集合，便于链式调用</returns>
    public static IServiceCollection AddMessageHandler<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(this IServiceCollection services, string topic)
        where THandler : class, IMessageHandler
        => AddMessageHandler<THandler>(services, topic, SubscriptionMode.Competing);

    /// <summary>
    /// 订阅主题：处理器注册为作用域服务，每条消息在新作用域内解析
    /// </summary>
    /// <remarks>
    /// <paramref name="mode"/> 缺省为竞争消费：订阅了主题的实例里只有一个收到；<see cref="SubscriptionMode.Broadcast"/> 时每个在线实例各收到一份，尽力而为、不进死信（RFC-0009「订阅方式」）。同一主题可以同时以两种方式订阅
    /// </remarks>
    /// <typeparam name="THandler">处理器类型，注册为作用域服务</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="topic">主题，须合主题文法</param>
    /// <param name="mode">订阅方式</param>
    /// <returns>同一个服务集合，便于链式调用</returns>
    public static IServiceCollection AddMessageHandler<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(this IServiceCollection services, string topic, SubscriptionMode mode)
        where THandler : class, IMessageHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<THandler>();
        services.GetMessageSubscriptions().Add(topic, typeof(THandler), mode);
        return services;
    }

    /// <summary>
    /// 登记一种领域事件（RFC-0009）
    /// </summary>
    /// <remarks>
    /// 聚合记录的 <typeparamref name="TEvent"/> 在工作单元提交前发布到 <paramref name="topic"/>，CloudEvents <c>type</c> 为 <paramref name="type"/>，数据用 <paramref name="info"/> 序列化（源生成，不经反射），<c>subject</c> 给出信封的 <c>subject</c>。首次调用同时注册 <see cref="IDomainEventDispatcher"/> 的实现 <see cref="DomainEventDispatcher"/>（作用域）
    /// <c>subject</c> 取 <c>null</c>
    /// </remarks>
    /// <typeparam name="TEvent">领域事件类型，每种只能登记一次</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="topic">发布到的主题，须合主题文法</param>
    /// <param name="type">CloudEvents <c>type</c>（如 <c>orders.placed</c>）</param>
    /// <param name="info">事件类型的序列化元数据（源生成）</param>
    /// <returns>同一个服务集合，便于链式调用</returns>
    public static IServiceCollection AddDomainEvent<TEvent>(this IServiceCollection services, string topic, string type, JsonTypeInfo<TEvent> info)
        where TEvent : IDomainEvent
        => AddDomainEvent<TEvent>(services, topic, type, info, null);

    /// <summary>
    /// 登记一种领域事件（RFC-0009）
    /// </summary>
    /// <remarks>
    /// 聚合记录的 <typeparamref name="TEvent"/> 在工作单元提交前发布到 <paramref name="topic"/>，CloudEvents <c>type</c> 为 <paramref name="type"/>，数据用 <paramref name="info"/> 序列化（源生成，不经反射），<paramref name="subject"/> 给出信封的 <c>subject</c>。首次调用同时注册 <see cref="IDomainEventDispatcher"/> 的实现 <see cref="DomainEventDispatcher"/>（作用域）
    /// </remarks>
    /// <typeparam name="TEvent">领域事件类型，每种只能登记一次</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="topic">发布到的主题，须合主题文法</param>
    /// <param name="type">CloudEvents <c>type</c>（如 <c>orders.placed</c>）</param>
    /// <param name="info">事件类型的序列化元数据（源生成）</param>
    /// <param name="subject">从事件算出信封的 <c>subject</c>；为 <see langword="null"/> 时信封不带</param>
    /// <returns>同一个服务集合，便于链式调用</returns>
    public static IServiceCollection AddDomainEvent<TEvent>(this IServiceCollection services, string topic, string type, JsonTypeInfo<TEvent> info, Func<TEvent, string?>? subject)
        where TEvent : IDomainEvent
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(info);
        // 选择器按事件对象调用，登记表只认非泛型委托；强制转换在这里完成一次
        Func<IDomainEvent, string?>? selector = subject is null ? null : domainEvent => subject((TEvent)domainEvent);
        services.GetDomainEventRegistry().Add(new DomainEventRegistration(typeof(TEvent), topic, type, info, selector));
        services.TryAddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        return services;
    }

    /// <summary>
    /// 为一个 CloudEvents <c>type</c> 登记数据模式（RFC-0009「框架事件的数据模式」）
    /// </summary>
    /// <remarks>
    /// 领域事件、调度与工作流发布 <paramref name="type"/> 的信封时带上 <c>dataschema</c> = <paramref name="dataSchema"/>；应用自己构造的信封不受影响。取值照 <see cref="MessageEnvelope.DataSchema"/>：不能为空或只有空白，不核对 URI 语法；<paramref name="type"/> 不能为空或只有空白；两者都不能有孤立的代理项，不合即抛出 <see cref="ArgumentException"/>。
    /// 同一个 <c>type</c> 再登记同一个值只记一次，另一个值抛出 <see cref="ArgumentException"/>；登记表最多 10000 个 <c>type</c>，满了抛出 <see cref="InvalidOperationException"/>（ADR-0323）
    /// </remarks>
    /// <param name="services">服务集合</param>
    /// <param name="type">CloudEvents <c>type</c></param>
    /// <param name="dataSchema">数据模式的 URI</param>
    /// <returns>同一个服务集合，便于链式调用</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public static IServiceCollection AddMessageDataSchema(this IServiceCollection services, string type, string dataSchema)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.GetMessageDataSchemas().Add(type, dataSchema);
        return services;
    }

    /// <summary>
    /// 取（必要时创建）数据模式登记表
    /// </summary>
    /// <remarks>
    /// 以实例注册，多次调用返回同一对象
    /// </remarks>
    /// <param name="services">服务集合</param>
    /// <returns>数据模式登记表</returns>
    internal static MessageDataSchemas GetMessageDataSchemas(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // 已有实例就用它，各处登记的进同一张表
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(MessageDataSchemas) && descriptor.ImplementationInstance is MessageDataSchemas existing)
            {
                return existing;
            }
        }

        var schemas = new MessageDataSchemas();
        services.AddSingleton(schemas);
        return schemas;
    }

    /// <summary>
    /// 取（必要时创建）领域事件登记表
    /// </summary>
    /// <remarks>
    /// 以实例注册，多次调用返回同一对象
    /// </remarks>
    /// <param name="services">服务集合</param>
    /// <returns>领域事件登记表</returns>
    internal static DomainEventRegistry GetDomainEventRegistry(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // 已有实例就用它，各处登记的进同一张表
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(DomainEventRegistry) && descriptor.ImplementationInstance is DomainEventRegistry existing)
            {
                return existing;
            }
        }

        var registry = new DomainEventRegistry();
        services.AddSingleton(registry);
        return registry;
    }

    /// <summary>
    /// 取（必要时创建）订阅表
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <returns>订阅表</returns>
    public static MessageSubscriptions GetMessageSubscriptions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // 订阅表以实例注册，多次调用返回同一对象，特性与应用可以共同填充
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(MessageSubscriptions) && descriptor.ImplementationInstance is MessageSubscriptions existing)
            {
                return existing;
            }
        }

        var subscriptions = new MessageSubscriptions();
        services.AddSingleton(subscriptions);
        return subscriptions;
    }
}
