// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 收到的原始报文
/// </summary>
/// <remarks>
/// 端点在读完请求体后组成，先交给存储写下，再交给接收方验签与派发；重放时由存储原样取回（<c>spec/protocol/webhooks.md</c>「原始报文」）。签名按 <see cref="Body"/> 的原始字节算；判断时效时以 <see cref="ReceivedAt"/> 为准、不取当前时刻，重放才能再次通过验签。成员经初始化器给出，以后加字段只加属性
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record InboundWebhook
{
    /// <summary>
    /// 报文标识
    /// </summary>
    /// <remarks>
    /// 端点在收到时生成：32 位小写十六进制、按时间有序（UUID v7 的 <c>N</c> 格式）。存储、重放与日志关联都用它，内部调用的关联 ID 也是它
    /// </remarks>
    public required string Id
    {
        get => field;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    }

    /// <summary>
    /// 接收方类型
    /// </summary>
    /// <remarks>
    /// 合 <see cref="WebhookKind"/> 的文法
    /// </remarks>
    public required string Kind
    {
        get => field;
        init => field = WebhookKind.Validate(value);
    }

    /// <summary>
    /// HTTP 方法
    /// </summary>
    /// <remarks>
    /// <c>GET</c> 或 <c>POST</c>
    /// </remarks>
    public required string Method
    {
        get => field;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    }

    /// <summary>
    /// 请求路径
    /// </summary>
    /// <remarks>
    /// 含 PathBase，不含查询串
    /// </remarks>
    public required string Path
    {
        get => field;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// 类型之后的子路径
    /// </summary>
    /// <remarks>
    /// 路由的 <c>{**subpath}</c>，不带开头的 <c>/</c>；没有时为空串。交给接收方区分同一类型下的不同来源（如商户账号）
    /// </remarks>
    public string Subpath
    {
        get => field;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = string.Empty;

    /// <summary>
    /// 查询串
    /// </summary>
    /// <remarks>
    /// 原样，带开头的 <c>?</c>；没有时为空串。按名取值用 <see cref="ReadQuery"/>
    /// </remarks>
    public string QueryString
    {
        get => field;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = string.Empty;

    /// <summary>
    /// 请求头
    /// </summary>
    /// <remarks>
    /// 每个头的每个值一项，同名的多个值保持收到的先后；<c>Cookie</c> 不记。按名取值用 <see cref="Header"/>
    /// </remarks>
    public IReadOnlyList<KeyValuePair<string, string>> Headers
    {
        get => field;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = [];

    /// <summary>
    /// 请求体的原始字节
    /// </summary>
    /// <remarks>
    /// 不论内容类型照原样；没有请求体时为空
    /// </remarks>
    public ReadOnlyMemory<byte> Body { get; init; }

    /// <summary>
    /// 来源地址
    /// </summary>
    /// <remarks>
    /// IP 文本，不含端口；IPv4 映射的 IPv6 已还原为 IPv4。宿主启用转发头处理时为改写后的客户端地址；没有对端时为 <see langword="null"/>
    /// </remarks>
    public string? RemoteAddress { get; init; }

    /// <summary>
    /// 接收时刻
    /// </summary>
    /// <remarks>
    /// 宿主时钟的 UTC 时刻；重放时不变
    /// </remarks>
    public required DateTimeOffset ReceivedAt { get; init; }

    /// <summary>
    /// 内容类型
    /// </summary>
    /// <remarks>
    /// <c>Content-Type</c> 头的值；没有时为 <see langword="null"/>
    /// </remarks>
    public string? ContentType => Header("Content-Type").TryGetValue(out var value) ? value : null;

    /// <summary>
    /// 按名取头的值
    /// </summary>
    /// <remarks>
    /// 名字不区分大小写；同名的多个值按收到的先后以 <c>", "</c> 连成一个（RFC 9110 §5.3）；没有这个头时无值
    /// </remarks>
    /// <param name="name">头的名字，不区分大小写</param>
    /// <returns>头的值；没有这个头时无值</returns>
    public Maybe<string> Header(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string? combined = null;
        foreach (var (key, value) in Headers)
        {
            // 同名的头可能有多项：接在已有的值后面
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                combined = combined is null ? value : combined + ", " + value;
            }
        }

        return combined is null ? Maybe.None<string>() : Maybe.Some(combined);
    }

    /// <summary>
    /// 解析查询串
    /// </summary>
    /// <remarks>
    /// 按 <c>application/x-www-form-urlencoded</c> 的写法：<c>&amp;</c> 分项、第一个 <c>=</c> 分名与值，<c>+</c> 是空格，再做百分号解码（不合法的 <c>%</c> 序列照原样）；保持原来的先后与重复的名字
    /// </remarks>
    /// <returns>参数名与值，按原来的先后</returns>
    public IReadOnlyList<KeyValuePair<string, string>> ReadQuery()
        => ParseUrlEncoded(QueryString.StartsWith('?') ? QueryString[1..] : QueryString);

    /// <summary>
    /// 把请求体按表单解析
    /// </summary>
    /// <remarks>
    /// 请求体按 UTF-8 解码后照 <see cref="ReadQuery"/> 的规则解析，不看 <see cref="ContentType"/>：签名要按原始字节核对的，用 <see cref="Body"/>
    /// </remarks>
    /// <returns>字段名与值，按原来的先后</returns>
    public IReadOnlyList<KeyValuePair<string, string>> ReadForm() => ParseUrlEncoded(ReadText());

    /// <summary>
    /// 把请求体按 UTF-8 解码成文本
    /// </summary>
    /// <remarks>
    /// 不合法的字节换成 U+FFFD；签名要按原始字节核对的，用 <see cref="Body"/>
    /// </remarks>
    /// <returns>请求体的文本</returns>
    public string ReadText() => Encoding.UTF8.GetString(Body.Span);

    /// <summary>
    /// 解析 <c>application/x-www-form-urlencoded</c> 文本
    /// </summary>
    /// <param name="text">表单编码的文本，不含开头的 <c>?</c></param>
    /// <returns>名与值，按原来的先后；空文本时为空列表</returns>
    private static List<KeyValuePair<string, string>> ParseUrlEncoded(string text)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        foreach (var segment in text.Split('&'))
        {
            // 连着的或首尾的分隔符之间没有内容，跳过
            if (segment.Length == 0)
            {
                continue;
            }

            // 没有等号的一段只有名字，值按空串
            var separator = segment.IndexOf('=', StringComparison.Ordinal);
            var name = separator < 0 ? segment : segment[..separator];
            var value = separator < 0 ? string.Empty : segment[(separator + 1)..];
            pairs.Add(new KeyValuePair<string, string>(Decode(name), Decode(value)));
        }

        return pairs;
    }

    /// <summary>
    /// 表单编码的一段：<c>+</c> 换成空格后百分号解码
    /// </summary>
    /// <param name="value">一段表单编码的文本</param>
    /// <returns>解码后的文本</returns>
    private static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));
}
