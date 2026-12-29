// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Plugins.OutOfProcess.Runtime;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Plugins.OutOfProcess;

/// <summary>
/// 为运行期才加载的进程外插件预先订阅主题
/// </summary>
/// <remarks>
/// <c>plugin/invocation.md</c> §4（ADR-0363）：宿主只在配置阶段向消息代理订阅主题。运行期加载（<c>LoadAsync</c>）的插件握手里的订阅，只有（主题，方式）已被宿主订阅时才收得到消息：
/// 配置阶段发现的插件订阅的，或应用在这里预先登记的。登记的主题即使没有插件订阅也会消费，消息到了没有插件订阅即按成功处理
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class OutOfProcessPluginSubscriptions
{
    /// <summary>
    /// 以竞争方式为插件订阅一个主题
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="topic">主题（RFC-0009 文法）</param>
    /// <returns>同一个服务集合</returns>
    public static IServiceCollection AddOutOfProcessPluginSubscription(this IServiceCollection services, string topic)
        => AddOutOfProcessPluginSubscription(services, topic, SubscriptionMode.Competing);

    /// <summary>
    /// 以指定方式为插件订阅一个主题
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="topic">主题（RFC-0009 文法）</param>
    /// <param name="mode">订阅方式</param>
    /// <returns>同一个服务集合</returns>
    public static IServiceCollection AddOutOfProcessPluginSubscription(this IServiceCollection services, string topic, SubscriptionMode mode)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);

        // 与配置阶段发现的插件同一个转交处理器：同一（主题，方式）只登记一次，投给哪个插件在投递时按握手决定
        return services.AddMessageHandler<PluginEventHandler>(topic, mode);
    }
}
