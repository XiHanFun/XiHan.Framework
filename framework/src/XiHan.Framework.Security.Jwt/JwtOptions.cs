// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Jwt;

/// <summary>
/// JWT 选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Security:Jwt</c> 显式读取
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record JwtOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Security:Jwt";

    /// <summary>
    /// 对称密钥最小字节数（HS256）
    /// </summary>
    public const int MinSecretBytes = 32;

    /// <summary>
    /// 严格的 UTF-8：遇到孤立的代理项抛出，不换成 U+FFFD
    /// </summary>
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 对称密钥
    /// </summary>
    /// <remarks>
    /// 按严格的 UTF-8 编码成密钥字节，至少 <see cref="MinSecretBytes"/> 字节，不能有孤立的代理项：宽松的编码把它们都换成 U+FFFD，十一个孤立的代理项就按 33 字节过了最小长度，实际的密钥却是公开的十一个 U+FFFD
    /// </remarks>
    public required string Secret
    {
        get => field;
        init => field = value is not null && SecretBytes(value) >= MinSecretBytes
            ? value
            : throw new ArgumentException($"The JWT secret must be at least {MinSecretBytes} bytes of UTF-8 text without lone surrogates.", nameof(value));
    }

    /// <summary>
    /// 签发者
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 不校验
    /// </remarks>
    public string? Issuer { get; init; }

    /// <summary>
    /// 受众
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 不校验
    /// </remarks>
    public string? Audience { get; init; }

    /// <summary>
    /// 时钟偏移
    /// </summary>
    /// <remarks>
    /// 默认 60 秒
    /// </remarks>
    public TimeSpan ClockSkew
    {
        get => field;
        init => field = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The clock skew must not be negative.");
    } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 作为主体 ID 的声明类型
    /// </summary>
    /// <remarks>
    /// 默认 <c>sub</c>
    /// </remarks>
    public string NameClaim
    {
        get => field;
        init => field = !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The subject claim type must not be empty.", nameof(value));
    } = "sub";

    /// <summary>
    /// 从配置读取：<c>Secret</c>（必填）、<c>Issuer</c>、<c>Audience</c>、<c>ClockSkewSeconds</c>、<c>NameClaim</c>
    /// </summary>
    /// <param name="configuration">应用配置，选项从其中的 <c>XiHan:Security:Jwt</c> 节读取</param>
    /// <returns>读出的选项；没写的项保持默认值</returns>
    public static JwtOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new JwtOptions
        {
            Secret = configuration[$"{ConfigurationSection}:Secret"] ?? throw new ArgumentException($"{ConfigurationSection}:Secret is required."),
            Issuer = configuration[$"{ConfigurationSection}:Issuer"],
            Audience = configuration[$"{ConfigurationSection}:Audience"],
        };

        // 写了才覆盖默认的时钟偏移；0 表示不容许偏差
        if (ConfigurationValues.ReadSeconds(configuration, $"{ConfigurationSection}:ClockSkewSeconds", allowZero: true) is { } skew)
        {
            options = options with { ClockSkew = skew };
        }

        // 写了才覆盖默认的主体声明类型
        if (configuration[$"{ConfigurationSection}:NameClaim"] is { } nameClaim)
        {
            options = options with { NameClaim = nameClaim };
        }

        return options;
    }

    /// <summary>
    /// 密钥字节：<see cref="Secret"/> 按严格的 UTF-8 编码
    /// </summary>
    /// <remarks>
    /// 与校验最小长度时用同一个编码：<see cref="Secret"/> 已拒收孤立的代理项，这里不会失败
    /// </remarks>
    /// <returns>密钥的 UTF-8 字节</returns>
    internal byte[] EncodeSecret() => _strictUtf8.GetBytes(Secret);

    /// <summary>
    /// 密钥按严格的 UTF-8 编码的字节数
    /// </summary>
    /// <param name="value">密钥文本</param>
    /// <returns>字节数；有孤立的代理项编码不成时为 -1</returns>
    private static int SecretBytes(string value)
    {
        try
        {
            return _strictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException)
        {
            // 有孤立的代理项：用 -1 告诉调用处编码不成
            return -1;
        }
    }

    /// <summary>
    /// 打印成员，凭据以 <see cref="Redaction.Mask"/> 代替
    /// </summary>
    /// <remarks>
    /// 记录的 <c>ToString()</c> 经它输出：对象可能整个进日志与异常消息，对称签名密钥不能明文出现（RFC-0014「选项里的凭据」）。其余成员同编译器生成的写法；新加属性时在这里一并补上，架构测试 <c>CredentialRedactionTests</c> 会核对
    /// </remarks>
    /// <param name="builder">输出</param>
    /// <returns>总是为真：有成员输出</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        // 凭据只打印遮蔽文本，null 仍打印为空：看得出有没有配置，看不到值
        builder.Append("Secret = ").Append(Redaction.Redact(Secret))
            .Append(", Issuer = ").Append(Issuer)
            .Append(", Audience = ").Append(Audience)
            .Append(", ClockSkew = ").Append(ClockSkew)
            .Append(", NameClaim = ").Append(NameClaim);
        return true;
    }
}
