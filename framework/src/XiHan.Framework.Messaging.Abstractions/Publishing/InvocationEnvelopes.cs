// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Publishing;

/// <summary>
/// 发布时从当前调用补齐信封的扩展属性
/// </summary>
/// <remarks>
/// RFC-0009「信封」：<c>traceparent</c> 取当前调用的追踪 ID、父跨度与采样标志（RFC-0003 规则 7）；租户先取安全上下文再取 Baggage；主体取已认证主体的 ID，匿名时取 Baggage；关联与区域取 Baggage。信封上已有的扩展保持不变，不在调用内时原样返回
/// </remarks>
internal static class InvocationEnvelopes
{
    /// <summary>
    /// 补齐一个信封
    /// </summary>
    /// <param name="envelope">消息信封</param>
    /// <param name="invocation">当前调用的访问器；没有为 <see langword="null"/></param>
    /// <returns>补齐后的信封；不在调用内时是原信封</returns>
    public static MessageEnvelope Enrich(MessageEnvelope envelope, IInvocationAccessor? invocation)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return Current(invocation) is { } context ? Merge(envelope, FromContext(context)) : envelope;
    }

    /// <summary>
    /// 补齐一批信封
    /// </summary>
    /// <remarks>
    /// 从调用取值只做一次；没有要补的扩展时返回原列表
    /// </remarks>
    /// <param name="envelopes">要补齐的信封</param>
    /// <param name="invocation">当前调用的访问器；没有为 <see langword="null"/></param>
    /// <returns>与 <paramref name="envelopes"/> 同序的信封；不在调用内时是原列表</returns>
    public static IReadOnlyList<MessageEnvelope> Enrich(IReadOnlyList<MessageEnvelope> envelopes, IInvocationAccessor? invocation)
    {
        ArgumentNullException.ThrowIfNull(envelopes);
        // 空列表，或不在调用内（如后台任务）：没有可补的
        if (envelopes.Count == 0 || Current(invocation) is not { } context)
        {
            return envelopes;
        }

        var extensions = FromContext(context);
        var enriched = new MessageEnvelope[envelopes.Count];
        // 逐条并进同一份扩展：一次调用里的消息来源相同
        for (var index = 0; index < envelopes.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(envelopes[index]);
            enriched[index] = Merge(envelopes[index], extensions);
        }

        return enriched;
    }

    /// <summary>
    /// 补齐一批排期消息的信封
    /// </summary>
    /// <remarks>
    /// 最早投递时刻原样保留；从调用取值只做一次，不在调用内时返回原列表（RFC-0009「延迟投递」第 2 条）
    /// </remarks>
    /// <param name="messages">要补齐的排期消息</param>
    /// <param name="invocation">当前调用的访问器；没有为 <see langword="null"/></param>
    /// <returns>与 <paramref name="messages"/> 同序的排期消息；不在调用内时是原列表</returns>
    public static IReadOnlyList<ScheduledMessage> Enrich(IReadOnlyList<ScheduledMessage> messages, IInvocationAccessor? invocation)
    {
        ArgumentNullException.ThrowIfNull(messages);
        // 空列表，或不在调用内：没有可补的
        if (messages.Count == 0 || Current(invocation) is not { } context)
        {
            return messages;
        }

        var extensions = FromContext(context);
        var enriched = new ScheduledMessage[messages.Count];
        // 只换信封，最早投递时刻照旧
        for (var index = 0; index < messages.Count; index++)
        {
            ArgumentNullException.ThrowIfNull(messages[index]);
            enriched[index] = new ScheduledMessage(Merge(messages[index].Envelope, extensions), messages[index].NotBefore);
        }

        return enriched;
    }

    /// <summary>
    /// 当前调用的上下文
    /// </summary>
    /// <remarks>
    /// 没有访问器或不在调用内为 <see langword="null"/>
    /// </remarks>
    /// <param name="invocation">当前调用的访问器；没有为 <see langword="null"/></param>
    /// <returns>当前调用的上下文</returns>
    private static InvocationContext? Current(IInvocationAccessor? invocation)
        => invocation is not null && invocation.Current.TryGetValue(out var context) ? context : null;

    /// <summary>
    /// 从调用上下文算出要补的扩展
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>扩展属性名到值；调用里没有的项不在其中</returns>
    private static Dictionary<string, string> FromContext(InvocationContext context)
    {
        var extensions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnvelopeExtensions.TraceParent] = context.OutgoingTraceParent().ToString(),
        };

        // 租户与主体先看安全上下文：HTTP + JWT 这条路上认证后的主体与解析出的租户不写进 Baggage；匿名或只带 Baggage 的调用再回退到 Baggage
        var security = context.GetSecurity();
        foreach (var (extension, baggageKey) in EnvelopeExtensions.BaggageMappings)
        {
            // 租户与主体按安全上下文取，取不到再看 Baggage；关联与区域只看 Baggage
            var value = extension switch
            {
                EnvelopeExtensions.Tenant when security.Tenant is { } tenant => tenant.Id,
                EnvelopeExtensions.Principal when security.Principal.IsAuthenticated => security.Principal.Id,
                _ => context.TryGetBaggage(baggageKey, out var carried) ? carried : null,
            };
            // 空值视为没有，不写空的扩展属性
            if (!string.IsNullOrEmpty(value))
            {
                extensions[extension] = value;
            }
        }

        return extensions;
    }

    /// <summary>
    /// 把调用里的扩展并进信封，信封已有的扩展优先
    /// </summary>
    /// <remarks>
    /// 都已存在时返回原信封
    /// </remarks>
    /// <param name="envelope">消息信封</param>
    /// <param name="extensions">从调用上下文取出的扩展</param>
    /// <returns>补齐后的信封</returns>
    private static MessageEnvelope Merge(MessageEnvelope envelope, Dictionary<string, string> extensions)
    {
        // 该有的扩展信封自己都带了：不必再拷贝一份
        if (extensions.Keys.All(envelope.Extensions.ContainsKey))
        {
            return envelope;
        }

        var merged = new Dictionary<string, string>(extensions, StringComparer.Ordinal);
        foreach (var (name, value) in envelope.Extensions)
        {
            merged[name] = value;
        }

        return envelope with { Extensions = merged };
    }
}
