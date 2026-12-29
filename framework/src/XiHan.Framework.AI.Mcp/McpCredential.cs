// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Encodings.Web;
using System.Text.Json;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 连接外部 MCP 服务用的密钥，以及它放在请求的哪里
/// </summary>
/// <remarks>
/// 密钥由应用解开后给出，只在发出请求的那一刻写进请求；没有读取它的公开成员，打印出来是 <c>***</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class McpCredential
{
    /// <summary>
    /// 密钥转义之后的几种写法，与原文相同的不列
    /// </summary>
    private readonly string[] _escaped;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="placement">放在哪</param>
    /// <param name="name">请求头或地址参数的名字</param>
    /// <param name="secret">密钥</param>
    private McpCredential(McpCredentialPlacement placement, string name, string secret)
    {
        Placement = placement;
        Name = name;
        Secret = secret;
        // 放进地址、JSON 里都会转义，对方回显的可能是转义后的样子
        string[] forms = [Uri.EscapeDataString(secret), JsonEncodedText.Encode(secret).Value, JsonEncodedText.Encode(secret, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).Value];
        _escaped = [.. forms.Where(form => !string.Equals(form, secret, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// 放在哪
    /// </summary>
    internal McpCredentialPlacement Placement { get; }

    /// <summary>
    /// 请求头或地址参数的名字
    /// </summary>
    internal string Name { get; }

    /// <summary>
    /// 密钥
    /// </summary>
    internal string Secret { get; }

    /// <summary>
    /// 放在 <c>Authorization: Bearer</c> 里
    /// </summary>
    /// <param name="secret">密钥，只能有可见的 ASCII 字符与空格</param>
    /// <returns>密钥</returns>
    /// <exception cref="ArgumentException">密钥为空，或有不能放进请求头的字符</exception>
    public static McpCredential Bearer(string secret)
    {
        EnsureHeaderValue(secret);
        return new McpCredential(McpCredentialPlacement.Bearer, "Authorization", secret);
    }

    /// <summary>
    /// 放在指定的请求头里
    /// </summary>
    /// <param name="name">请求头名</param>
    /// <param name="secret">密钥，只能有可见的 ASCII 字符与空格</param>
    /// <returns>密钥</returns>
    /// <exception cref="ArgumentException">请求头名不合法，或密钥为空、有不能放进请求头的字符</exception>
    public static McpCredential Header(string name, string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        EnsureHeaderValue(secret);
        using var probe = new HttpRequestMessage();
        // 非法的名字与只能用在正文上的头（如 Content-Type）写不进请求：在这里报出来，不等发请求时悄悄丢掉
        if (!probe.Headers.TryAddWithoutValidation(name, secret))
        {
            throw new ArgumentException($"'{name}' cannot be used as a request header.", nameof(name));
        }

        return new McpCredential(McpCredentialPlacement.Header, name, secret);
    }

    /// <summary>
    /// 放在指定的地址参数里
    /// </summary>
    /// <param name="name">参数名</param>
    /// <param name="secret">密钥</param>
    /// <returns>密钥</returns>
    /// <exception cref="ArgumentException">参数名或密钥为空</exception>
    public static McpCredential Query(string name, string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        return new McpCredential(McpCredentialPlacement.Query, name, secret);
    }

    /// <inheritdoc />
    /// <remarks>
    /// 只有遮蔽文本，放在哪、叫什么也不打印
    /// </remarks>
    public override string ToString() => Redaction.Mask;

    /// <summary>
    /// 抹掉文字里的密钥
    /// </summary>
    /// <remarks>
    /// 对方的报错与返回可能带着收到的密钥，交给模型、写进日志或显示出来之前都过一遍
    /// </remarks>
    /// <param name="text">文字</param>
    /// <returns>密钥的原文与转义后的写法都换成 <c>***</c> 的文字</returns>
    internal string Redact(string text)
    {
        text = text.Replace(Secret, Redaction.Mask, StringComparison.Ordinal);
        foreach (var form in _escaped)
        {
            // 转义里的十六进制数字大小写都有人写
            text = text.Replace(form, Redaction.Mask, StringComparison.OrdinalIgnoreCase);
        }

        return text;
    }

    /// <summary>
    /// 核对密钥能放进请求头
    /// </summary>
    /// <remarks>
    /// 异常消息不带密钥
    /// </remarks>
    /// <param name="secret">密钥</param>
    private static void EnsureHeaderValue(string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        // 换行能多塞出一个头，非 ASCII 字符要到发请求时才报错
        if (secret.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            throw new ArgumentException("The secret has characters that cannot be sent in a request header.", nameof(secret));
        }
    }
}
