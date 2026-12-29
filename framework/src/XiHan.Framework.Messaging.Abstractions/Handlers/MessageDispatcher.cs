// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Handlers;

/// <summary>
/// 把投递变成一次内核调用
/// </summary>
/// <remarks>
/// 新作用域、从扩展属性构造 Baggage（租户、主体、关联、区域，见 <see cref="EnvelopeExtensions.BaggageMappings"/>）与追踪（<c>traceparent</c>），经完整管道执行该主题、与投递同一订阅方式的处理器，第一个失败即为调用结果。不写幂等键：重试必须重新执行处理器
/// </remarks>
/// <param name="services">根服务提供者，每次投递从它创建新作用域</param>
/// <param name="app">应用，投递经它的完整管道执行</param>
/// <param name="subscriptions">订阅表，创建派发器时即冻结</param>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial class MessageDispatcher(IServiceProvider services, App app, MessageSubscriptions subscriptions)
{
    /// <summary>
    /// 调用上下文里存放当前投递的键
    /// </summary>
    private static readonly ContextItemKey<MessageDelivery> _deliveryKey = new("xihan.messaging.delivery");

    /// <summary>
    /// 根服务提供者
    /// </summary>
    /// <remarks>
    /// 每次投递从它创建新作用域
    /// </remarks>
    private readonly IServiceProvider _services = services ?? throw new ArgumentNullException(nameof(services));

    /// <summary>
    /// 应用
    /// </summary>
    /// <remarks>
    /// 投递经它的完整管道执行
    /// </remarks>
    private readonly App _app = app ?? throw new ArgumentNullException(nameof(app));

    /// <summary>
    /// 订阅表
    /// </summary>
    /// <remarks>
    /// 决定主题有哪些处理器
    /// </remarks>
    private readonly MessageSubscriptions _subscriptions = (subscriptions ?? throw new ArgumentNullException(nameof(subscriptions))).Frozen();

    /// <summary>
    /// 读取本次调用正在处理的投递
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>当前投递；不是由消息派发发起的调用时为无值</returns>
    public static Maybe<MessageDelivery> FindDelivery(InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Find(_deliveryKey);
    }

    /// <summary>
    /// 派发
    /// </summary>
    /// <remarks>
    /// 只执行以 <see cref="MessageDelivery.Mode"/> 订阅了该主题的处理器：同一条消息到达竞争订阅与广播订阅是两次投递，各执行各的。没有处理器的订阅直接成功
    /// </remarks>
    /// <param name="delivery">这次投递，带主题、信封、尝试号与订阅方式</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部处理器成功，或没有处理器时为成功；否则是第一个失败的结果</returns>
    public async ValueTask<Result> DispatchAsync(MessageDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        var handlers = _subscriptions.HandlersFor(delivery.Topic, delivery.Mode);
        // 这个主题没有以这种方式订阅的处理器：没有要做的事，按成功了结
        if (handlers.Count == 0)
        {
            return Result.Success();
        }

        // 每次投递一个新作用域与新调用上下文：租户、主体、关联 ID 与区域来自扩展属性，追踪 ID、父跨度与采样标志来自 traceparent（与 HTTP 入站一致）
        await using var scope = _services.CreateAsyncScope();
        var (traceId, spanId, traceFlags) = TraceOf(delivery.Envelope);
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { TraceId = traceId, SpanId = spanId, Baggage = BaggageOf(delivery.Envelope), TraceFlags = traceFlags }, cancellationToken);
        context.Set(_deliveryKey, delivery);
        context.SetOrigin(new InvocationOrigin { Protocol = InvocationProtocols.Messaging, Target = delivery.Topic });

        return await _app.InvokeAsync(context, async ctx =>
        {
            // 按订阅顺序依次执行，第一个失败即终止并作为调用结果；不写幂等键，重试时必须重新执行
            foreach (var handlerType in handlers)
            {
                var handler = (IMessageHandler)ctx.Services.GetRequiredService(handlerType);
                var handled = await handler.HandleAsync(delivery, ctx).ConfigureAwait(false);
                // 这个处理器失败：把它写成调用结果并停下，后面的处理器不执行
                if (handled.IsFailure)
                {
                    ctx.SetOutcome(handled);
                    return;
                }
            }
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// 从信封扩展属性构造 Baggage
    /// </summary>
    /// <remarks>
    /// 按 <see cref="EnvelopeExtensions.BaggageMappings"/>：租户、主体、关联与区域；幂等键不在其中，派发不写幂等键。空值视为缺失
    /// </remarks>
    /// <param name="envelope">消息信封</param>
    /// <returns>Baggage 键到值；信封没带的项不在其中</returns>
    private static Dictionary<string, string> BaggageOf(MessageEnvelope envelope)
    {
        var baggage = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (extension, baggageKey) in EnvelopeExtensions.BaggageMappings)
        {
            // 信封带了且不为空才写进 Baggage
            if (envelope.Extension(extension).TryGetValue(out var value) && value.Length > 0)
            {
                baggage[baggageKey] = value;
            }
        }

        return baggage;
    }

    /// <summary>
    /// 从 <c>traceparent</c> 扩展取追踪 ID、父跨度 ID 与采样标志
    /// </summary>
    /// <remarks>
    /// 缺失或不合 <see cref="TraceParent"/> 的文法时三者都为 <see langword="null"/>，内核另起追踪；采样位原样保留，上游「不采样」不被改成采样（RFC-0003 规则 7）
    /// </remarks>
    /// <param name="envelope">消息信封</param>
    /// <returns>追踪 ID、父跨度 ID 与采样标志</returns>
    private static (string? TraceId, string? SpanId, ActivityTraceFlags? TraceFlags) TraceOf(MessageEnvelope envelope)
        => envelope.Extension(EnvelopeExtensions.TraceParent).TryGetValue(out var text) && TraceParent.TryParse(text, out var traceparent)
            ? (traceparent.TraceId, traceparent.SpanId, traceparent.Sampled ? ActivityTraceFlags.Recorded : ActivityTraceFlags.None)
            : (null, null, null);
}
