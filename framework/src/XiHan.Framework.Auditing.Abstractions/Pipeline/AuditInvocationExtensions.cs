// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Auditing.Abstractions.Pipeline;

/// <summary>
/// 在调用期间补充审计信息
/// </summary>
/// <remarks>
/// 显式动作（让非操作调用或未声明权限的操作也被记录）、资源名与细节
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class AuditInvocationExtensions
{
    /// <summary>
    /// 显式动作的键
    /// </summary>
    private static readonly ContextItemKey<string> _actionKey = new("xihan.audit.action");

    /// <summary>
    /// 资源名的键
    /// </summary>
    private static readonly ContextItemKey<string> _resourceKey = new("xihan.audit.resource");

    /// <summary>
    /// 细节的键
    /// </summary>
    private static readonly ContextItemKey<Dictionary<string, JsonElement>> _detailsKey = new("xihan.audit.details");

    /// <summary>
    /// 显式声明本次调用的审计动作（如 <c>orders.export</c>）
    /// </summary>
    /// <remarks>
    /// 声明后无论选择规则如何都会记录。动作只有空白、有控制字符（<see cref="char.IsControl(char)"/>）或孤立的代理项时抛出 <see cref="ArgumentException"/>（ADR-0334）
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="action">动作名，写进审计记录并可按它查询</param>
    public static void SetAuditAction(this InvocationContext context, string action)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        // 动作是程序给的，进审计记录、日志与按动作的查询：换行能在日志里伪造一行，宽松编码之后只差在孤立代理项上的两个动作分不开
        if (action.Any(char.IsControl) || UnicodeText.HasLoneSurrogate(action))
        {
            throw new ArgumentException("The audit action must not contain control characters or lone surrogates.", nameof(action));
        }

        context.Set(_actionKey, action);
    }

    /// <summary>
    /// 读取显式声明的审计动作
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>声明的动作；没有声明过时无值</returns>
    public static Maybe<string> FindAuditAction(this InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Find(_actionKey);
    }

    /// <summary>
    /// 声明本次调用作用的资源
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="resource">资源名，以 <c>xrn:</c> 文本记下；重复声明以最后一次为准</param>
    public static void SetAuditResource(this InvocationContext context, ResourceName resource)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Set(_resourceKey, resource.ToString());
    }

    /// <summary>
    /// 读取声明的资源名（<c>xrn:</c> 文本）
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>资源名的 <c>xrn:</c> 文本；没有声明过时无值</returns>
    public static Maybe<string> FindAuditResource(this InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Find(_resourceKey);
    }

    /// <summary>
    /// 追加一条细节
    /// </summary>
    /// <remarks>
    /// 值是 JSON：字符串、数值、布尔、日期与 <see cref="Guid"/> 都能隐式转成 <see cref="JsonNode"/>，<see langword="null"/> 记为 JSON null。追加时即固化成 <see cref="JsonElement"/>，之后改原节点不影响已记下的细节；同名覆盖（ADR-0159）。键只有空白或有孤立的代理项时抛出 <see cref="ArgumentException"/>（ADR-0321）
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="key">细节的名字，区分大小写</param>
    /// <param name="value">细节的值；<see langword="null"/> 记为 JSON null</param>
    public static void AddAuditDetail(this InvocationContext context, string key, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        // 细节写进审计记录与 JSON 时键编成 UTF-8：宽松编码之后只差在孤立代理项上的两个键是同一个名字，读回时分不开
        if (UnicodeText.HasLoneSurrogate(key))
        {
            throw new ArgumentException("The audit detail key has a lone surrogate.", nameof(key));
        }
        // 第一次追加：在调用上下文里建一个字典，之后的细节都追加到它上面
        if (!context.Find(_detailsKey).TryGetValue(out var details))
        {
            details = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            context.Set(_detailsKey, details);
        }

        details[key] = Freeze(value);
    }

    /// <summary>
    /// 查找已追加的细节
    /// </summary>
    /// <remarks>
    /// 没有追加过时无值；有值时是此刻的只读副本，之后追加的细节不会出现在里面
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <returns>细节的只读副本；没有追加过时无值</returns>
    public static Maybe<IReadOnlyDictionary<string, JsonElement>> FindAuditDetails(this InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // 交出副本：内部字典随调用继续追加，交出原对象会让调用方改到之后写进审计的内容
        return context.Find(_detailsKey).TryGetValue(out var details)
            ? new Dictionary<string, JsonElement>(details, StringComparer.Ordinal).AsReadOnly()
            : Maybe.None<IReadOnlyDictionary<string, JsonElement>>();
    }

    /// <summary>
    /// 把节点固化成脱离文档的 JSON 值
    /// </summary>
    /// <remarks>
    /// 经 UTF-8 写出再解析，不走反射序列化（AOT 可用）
    /// </remarks>
    /// <param name="value">要固化的节点；<see langword="null"/> 得到 JSON null</param>
    /// <returns>不依赖原节点与解析文档的值，可以长期持有</returns>
    private static JsonElement Freeze(JsonNode? value)
    {
        // 先把节点写成 UTF-8 的 JSON 文本；空引用没有节点可写，直接写 null
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            if (value is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                value.WriteTo(writer);
            }
        }

        // 再把文本解析回来，得到与原节点无关的值
        // 文档随 using 释放，值要克隆出来才能在之后使用
        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }
}
