// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Envelopes;

/// <summary>
/// CloudEvents 1.0 信封
/// </summary>
/// <remarks>
/// 数据是字节；<see cref="DataContentType"/> 说明其格式，JSON 数据在结构化编码里内联，其他数据按 Base64 编码
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record MessageEnvelope
{
    /// <summary>
    /// 共享的空扩展表
    /// </summary>
    /// <remarks>
    /// 没有扩展的信封都指向它
    /// </remarks>
    private static readonly IReadOnlyDictionary<string, string> _noExtensions = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// CloudEvents 规范版本
    /// </summary>
    public const string SpecVersion = "1.0";

    /// <summary>
    /// 事件 ID
    /// </summary>
    /// <remarks>
    /// 与 <see cref="Source"/> 一起唯一
    /// </remarks>
    public required string Id
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The event ID must not be empty.", nameof(value));
    }

    /// <summary>
    /// 来源（URI 引用，如 <c>/orders</c>）
    /// </summary>
    public required string Source
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The source must not be empty.", nameof(value));
    }

    /// <summary>
    /// 事件类型（如 <c>orders.placed</c>）
    /// </summary>
    public required string Type
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The event type must not be empty.", nameof(value));
    }

    /// <summary>
    /// 发生时间
    /// </summary>
    public DateTimeOffset? Time { get; init; }

    /// <summary>
    /// 主题标识（事件所涉对象）
    /// </summary>
    /// <remarks>
    /// 可选，<see langword="null"/> 表示没有；给了就不能是空串，否则抛出 <see cref="ArgumentException"/>：CloudEvents 1.0 规定 <c>subject</c> 出现时必须是非空字符串，结构化 JSON 的 <c>"subject": ""</c> 与 binary 的空 <c>ce-subject</c> 头都不合法，构造时就拒，写出一侧不会写出读不回来的值（RFC-0009「信封」，ADR-0332；以前照收）。只有空白的照收
    /// </remarks>
    public string? Subject
    {
        get => field;
        init => field = value is null || value.Length > 0 ? value : throw new ArgumentException("The subject must not be empty.", nameof(value));
    }

    /// <summary>
    /// 数据遵循的模式（CloudEvents <c>dataschema</c>）
    /// </summary>
    /// <remarks>
    /// 取值是 URI，如 <c>https://example.com/schemas/order.json</c>。可选，<see langword="null"/> 表示没有；给了就不能为空或只有空白，否则抛出 <see cref="ArgumentException"/>。与 <see cref="Source"/> 一样只核对非空，不核对 URI 语法，框架也不按它取模式或校验数据；四个代理、CloudEvents 协议绑定与插件协议都原样收发（RFC-0009「信封」，ADR-0305）
    /// </remarks>
    public string? DataSchema
    {
        get => field;
        init => field = value is null || !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The data schema must not be empty.", nameof(value));
    }

    /// <summary>
    /// 数据内容类型
    /// </summary>
    /// <remarks>
    /// 默认 <c>application/json</c>
    /// </remarks>
    public string DataContentType
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The data content type must not be empty.", nameof(value));
    } = "application/json";

    /// <summary>
    /// 数据
    /// </summary>
    public ReadOnlyMemory<byte> Data { get; init; }

    /// <summary>
    /// 扩展属性
    /// </summary>
    /// <remarks>
    /// 名称须满足 <see cref="EnvelopeExtensions.IsValidName"/>：不合文法或是保留名（CloudEvents 的规范属性名与结构化 JSON 格式的成员名）抛出 <see cref="ArgumentException"/>，构造时就拒绝，不等到写出（ADR-0298）
    /// </remarks>
    public IReadOnlyDictionary<string, string> Extensions
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            foreach (var name in value.Keys)
            {
                // 保留名合文法却同样不收：写出来与规范属性是重复的成员，读回时扩展属性的值顶掉规范属性
                if (name is not null && EnvelopeExtensions.IsReservedName(name))
                {
                    throw new ArgumentException($"Extension attribute name '{name}' is reserved: it is a CloudEvents context attribute or a member of the JSON event format.", nameof(value));
                }

                if (!EnvelopeExtensions.IsValidName(name))
                {
                    throw new ArgumentException($"Extension attribute name '{name}' is invalid: it must contain only lowercase letters and digits and be at most 20 characters long.", nameof(value));
                }
            }

            field = value;
        }
    } = _noExtensions;

    /// <summary>
    /// 数据是否为 JSON（<c>application/json</c> 或 <c>+json</c> 结尾）
    /// </summary>
    public bool IsJsonData
        => DataContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)
            || DataContentType.Split(';')[0].TrimEnd().EndsWith("+json", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 派生带一个扩展属性的信封
    /// </summary>
    /// <param name="name">扩展属性名，不合文法或是保留名时抛出异常</param>
    /// <param name="value">扩展属性的值；已有同名属性时覆盖它</param>
    /// <returns>带上该属性的新信封，原信封不变</returns>
    public MessageEnvelope WithExtension(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        // 拷贝一份再写入：原信封的扩展表不受影响
        var extensions = new Dictionary<string, string>(Extensions, StringComparer.Ordinal) { [name] = value };
        return this with { Extensions = extensions };
    }

    /// <summary>
    /// 读扩展属性
    /// </summary>
    /// <param name="name">扩展属性名</param>
    /// <returns>扩展属性的值；信封没有带时为无值</returns>
    public Maybe<string> Extension(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Extensions.TryGetValue(name, out var value) ? Maybe.Some(value) : default;
    }
}
