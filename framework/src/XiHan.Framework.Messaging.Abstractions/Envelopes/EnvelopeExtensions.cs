// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Envelopes;

/// <summary>
/// 框架约定的 CloudEvents 扩展属性名
/// </summary>
/// <remarks>
/// 扩展属性名只含小写字母与数字、不超过 20 个字符，且不是 <see cref="ReservedNames"/> 里的保留名（RFC-0009「信封」，ADR-0298）。租户、主体、关联与区域四个扩展与 Baggage 的对应见 <see cref="BaggageMappings"/>（<c>spec/conventions/baggage-keys.md</c> 的 CloudEvents 载体）；幂等键不进入消息
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static partial class EnvelopeExtensions
{
    /// <summary>
    /// 租户 ID，派发时进入 Baggage <c>xihan.tenant</c>
    /// </summary>
    public const string Tenant = "xihantenant";

    /// <summary>
    /// 主体 ID，派发时进入 Baggage <c>xihan.principal</c>
    /// </summary>
    public const string Principal = "xihanprincipal";

    /// <summary>
    /// 关联 ID，派发时进入 Baggage <c>xihan.correlation</c>
    /// </summary>
    public const string Correlation = "xihancorrelation";

    /// <summary>
    /// 请求文化（BCP 47），派发时进入 Baggage <c>xihan.locale</c>
    /// </summary>
    public const string Locale = "xihanlocale";

    /// <summary>
    /// W3C <c>traceparent</c>（CloudEvents 分布式追踪扩展）
    /// </summary>
    public const string TraceParent = "traceparent";

    /// <summary>
    /// 分区键：流能力按它选分区，同一主题内同键的消息按发布顺序投递
    /// </summary>
    public const string PartitionKey = "xihankey";

    /// <summary>
    /// 扩展属性与 Baggage 键的对应
    /// </summary>
    /// <remarks>
    /// 发布者从当前调用的 Baggage 补齐这些扩展，派发器把它们放回新调用的 Baggage。<c>xihan.idempotency-key</c> 不在其中：派发不写幂等键（RFC-0009 投递第 4 条）
    /// </remarks>
    public static IReadOnlyList<(string Extension, string BaggageKey)> BaggageMappings { get; } =
    [
        (Tenant, BaggageKeys.Tenant),
        (Principal, BaggageKeys.Principal),
        (Correlation, BaggageKeys.Correlation),
        (Locale, BaggageKeys.Locale),
    ];

    /// <summary>
    /// 不能用作扩展属性名的保留名（按序数升序）
    /// </summary>
    /// <remarks>
    /// CloudEvents 1.0 的规范属性名与结构化 JSON 格式的成员名：用作扩展属性名，写出来与规范属性是重复的成员，读回时扩展属性的值顶掉规范属性。<c>dataschema</c> 由 <see cref="MessageEnvelope.DataSchema"/> 承载（ADR-0305），照旧是保留名；<c>data_base64</c> 本来就不合文法，列进来是为了清单完整（RFC-0009「信封」，ADR-0298）
    /// </remarks>
    public static IReadOnlyList<string> ReservedNames { get; } =
    [
        "data",
        "data_base64",
        "datacontenttype",
        "dataschema",
        "id",
        "source",
        "specversion",
        "subject",
        "time",
        "type",
    ];

    /// <summary>
    /// 扩展属性名是否合法
    /// </summary>
    /// <remarks>
    /// 合文法且不是保留名；以前（ADR-0283）文法收得下保留名里不带下划线的九个，要到 <c>CloudEventsFormat.Encode</c> 写出重复的成员时才被拒（ADR-0298）
    /// </remarks>
    /// <param name="name">要核对的属性名；为 <see langword="null"/> 时不合法</param>
    /// <returns>可以用作扩展属性名为真</returns>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name) && !IsReservedName(name);

    /// <summary>
    /// 是否是保留名
    /// </summary>
    /// <param name="name">要核对的属性名</param>
    /// <returns>是保留名为真</returns>
    internal static bool IsReservedName(string name)
    {
        // 保留名只有十个，逐个精确比较，命中一个即是
        foreach (var reserved in ReservedNames)
        {
            if (string.Equals(name, reserved, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 扩展属性名文法：小写字母与数字，1 到 20 个字符
    /// </summary>
    /// <returns>编译期生成的正则</returns>
    [GeneratedRegex("^[a-z0-9]{1,20}\\z")]
    private static partial Regex NamePattern();
}
