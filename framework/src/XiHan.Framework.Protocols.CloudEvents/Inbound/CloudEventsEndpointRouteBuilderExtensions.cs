// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Hosting.AspNetCore.Endpoints;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.CloudEvents.Inbound;

/// <summary>
/// 入站 CloudEvents 端点
/// </summary>
/// <remarks>
/// <c>POST</c> 收 binary / structured / batch 事件，按类型映射到主题，派发模式下在请求内经内核管道交给主题的处理器，发布模式下按主题分组批量交给消息代理；全部成功回 202。端点经过 <c>UseXiHan()</c>：请求的凭据先在外层认证，失败结果写成 Problem Details；限制调用方由宿主负责，见 <see cref="MapXiHanCloudEvents"/>。必须放在 <c>UseXiHan()</c> 之后
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class CloudEventsEndpointRouteBuilderExtensions
{
    /// <summary>
    /// 两种订阅方式，按派发模式的投递顺序
    /// </summary>
    private static readonly SubscriptionMode[] _modes = [SubscriptionMode.Competing, SubscriptionMode.Broadcast];

    /// <summary>
    /// 映射入站端点
    /// </summary>
    /// <remarks>
    /// 需要 <see cref="CloudEventsProtocolFeature"/> 已装配。框架不给端点加任何要求，权限要由宿主在返回的构建器上挂 <c>RequireXiHanPermission(...)</c>：扩展属性 <c>xihantenant</c>、<c>xihanprincipal</c> 是发送方给的，能调端点的人就能选租户、写审计主体（ADR-0121）。
    /// 本节点没有 <see cref="NodeRoles.Http"/> 角色时不映射，返回不含端点的路由组（RFC-0002「节点角色」，ADR-0370）
    /// </remarks>
    /// <param name="endpoints">路由构建器</param>
    /// <param name="pattern">端点的路由模式，缺省 <c>/events</c></param>
    /// <returns>用来给端点挂权限等约定的构建器</returns>
    public static IEndpointConventionBuilder MapXiHanCloudEvents(this IEndpointRouteBuilder endpoints, string pattern = "/events")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        var options = endpoints.ServiceProvider.GetService<CloudEventsProtocolOptions>()
            ?? throw new FrameworkException(KernelErrors.InvalidAppState, "MapXiHanCloudEvents() requires the CloudEvents protocol feature; add UseFeature<CloudEventsProtocolFeature>() to the application.");
        // 入站端点是 HTTP 端点：装配错误在每个节点上都报出，之后才看角色，没有 http 角色的节点返回空的路由组
        if (!endpoints.ServiceProvider.GetRequiredService<NodeRoles>().Has(NodeRoles.Http))
        {
            return endpoints.MapGroup(string.Empty);
        }

        return endpoints.MapPost(pattern, httpContext => HandleAsync(httpContext, options)).WithName("xihan.protocols.cloudevents");
    }

    /// <summary>
    /// 端点处理
    /// </summary>
    /// <remarks>
    /// 读事件，先把每个事件的类型解析成主题（任一事件没有映射整批 400，不处理任何事件），再派发或发布；派发按顺序处理、第一个失败即停止，发布按主题分组一次发布、第一个失败的结果作为响应（已处理的不回滚，发送方重试整批时处理器按消息 ID 去重）
    /// </remarks>
    /// <param name="httpContext">当前请求</param>
    /// <param name="options">协议选项：入站模式、类型映射与请求上限</param>
    private static async Task HandleAsync(HttpContext httpContext, CloudEventsProtocolOptions options)
    {
        // 没有调用上下文：宿主没有装配 UseXiHan() 或次序不对，是配置错误
        if (!httpContext.FindXiHanContext().TryGetValue(out var context))
        {
            throw new FrameworkException(KernelErrors.InvalidAppState, "The CloudEvents endpoint requires UseXiHan() to run after routing and before the endpoint executes; the invocation context is missing.");
        }

        var read = await CloudEventsHttpBinding.ReadAsync(httpContext.Request, options, context.CancellationToken).ConfigureAwait(false);
        // 读不出事件（格式不对、超过上限等）：错误写成调用结果，一个事件也不处理
        if (!read.TryGetValue(out var envelopes))
        {
            context.SetOutcome(read.Error!);
            return;
        }

        var topics = new string[envelopes.Count];
        // 先解析全部主题再处理：有一个解析不出就整批拒绝
        for (var index = 0; index < envelopes.Count; index++)
        {
            if (!options.TopicFor(envelopes[index].Type).TryGetValue(out var topic))
            {
                // 两种原因同一个错误码：没有映射又不接受未映射的类型（缺省），或接受了但类型本身不是合法主题
                context.SetOutcome(options.AcceptUnmappedTypes
                    ? Error.Validation(CloudEventsErrors.TopicUnresolved, CloudEventsMessages.TopicUnresolved, MessageArguments.Of(("type", envelopes[index].Type)))
                    : Error.Validation(CloudEventsErrors.TopicUnresolved, CloudEventsMessages.TypeUnmapped, MessageArguments.Of(("type", envelopes[index].Type))));
                return;
            }

            topics[index] = topic;
        }

        // 按入站模式二选一：写进消息代理，或在这个请求里直接交给处理器
        var services = httpContext.RequestServices;
        var outcome = options.Inbound == CloudEventsInboundMode.Publish
            ? await PublishAsync(services.GetRequiredService<IMessagePublisher>(), topics, envelopes, context.CancellationToken).ConfigureAwait(false)
            : await DispatchAsync(services, topics, envelopes, context.CancellationToken).ConfigureAwait(false);
        // 以失败的结果作为响应，已经处理的不回滚
        if (outcome.IsFailure)
        {
            context.SetOutcome(outcome);
            return;
        }

        // 全部处理完：202，没有响应体
        httpContext.Response.StatusCode = StatusCodes.Status202Accepted;
    }

    /// <summary>
    /// 发布模式
    /// </summary>
    /// <remarks>
    /// 按主题分组（保持首次出现的主题顺序与组内到达顺序），每组一次批量发布；返回第一个失败的结果
    /// </remarks>
    /// <param name="publisher">消息发布者</param>
    /// <param name="topics">各事件的主题，与 <paramref name="envelopes"/> 同序</param>
    /// <param name="envelopes">请求里的事件，按到达顺序</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部发布为成功；否则是第一个失败的结果</returns>
    private static async Task<Result> PublishAsync(IMessagePublisher publisher, string[] topics, IReadOnlyList<MessageEnvelope> envelopes, CancellationToken cancellationToken)
    {
        var groups = new Dictionary<string, List<MessageEnvelope>>(StringComparer.Ordinal);
        var order = new List<string>();
        for (var index = 0; index < envelopes.Count; index++)
        {
            // 第一次遇到这个主题：建一组，并记下它的先后
            if (!groups.TryGetValue(topics[index], out var group))
            {
                group = [];
                groups[topics[index]] = group;
                order.Add(topics[index]);
            }

            group.Add(envelopes[index]);
        }

        // 每个主题一次批量发布；遇到第一个失败就停，后面的主题不再发
        foreach (var topic in order)
        {
            foreach (var result in await publisher.PublishManyAsync(topic, groups[topic], cancellationToken).ConfigureAwait(false))
            {
                if (result.IsFailure)
                {
                    return result;
                }
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// 派发模式：逐个在请求内经管道交给本实例里主题的处理器，第一个失败即停止
    /// </summary>
    /// <remarks>
    /// 竞争订阅与广播订阅各一次投递，先竞争后广播（<c>spec/protocol/cloudevents.md</c>）。派发只发生在接收请求的这个实例，要让广播订阅到达每个实例用发布模式
    /// </remarks>
    /// <param name="services">服务提供者</param>
    /// <param name="topics">各事件的主题，与 <paramref name="envelopes"/> 同序</param>
    /// <param name="envelopes">请求里的事件，按到达顺序</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部处理为成功；否则是第一个失败的结果，或没有处理器的错误</returns>
    private static async Task<Result> DispatchAsync(IServiceProvider services, string[] topics, IReadOnlyList<MessageEnvelope> envelopes, CancellationToken cancellationToken)
    {
        var subscriptions = services.GetRequiredService<MessageSubscriptions>();
        var dispatcher = services.GetRequiredService<MessageDispatcher>();
        for (var index = 0; index < envelopes.Count; index++)
        {
            var modes = _modes.Where(mode => subscriptions.HandlersFor(topics[index], mode).Count > 0).ToList();
            // 派发模式下两种方式都没有处理器的主题是配置错误：404 让发送方停止重试，而不是静默吞掉事件
            if (modes.Count == 0)
            {
                return Error.NotFound(CloudEventsErrors.NoSubscriber, CloudEventsMessages.NoSubscriber, MessageArguments.Of(("topic", topics[index])));
            }

            // 每种订阅方式只派发一次：这里不重试，由发送方决定是否重发
            foreach (var mode in modes)
            {
                var outcome = await dispatcher.DispatchAsync(new MessageDelivery
                {
                    Topic = topics[index],
                    Envelope = envelopes[index],
                    Attempt = 1,
                    Mode = mode,
                }, cancellationToken).ConfigureAwait(false);
                // 第一个失败即停止，后面的事件不再派发
                if (outcome.IsFailure)
                {
                    return outcome;
                }
            }
        }

        return Result.Success();
    }
}
