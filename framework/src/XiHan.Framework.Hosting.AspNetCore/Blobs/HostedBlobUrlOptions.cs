// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.AspNetCore.Blobs;

/// <summary>
/// 宿主代收发的预签名地址选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:ObjectStorage:SignedUrls</c> 显式读取：<c>BaseUrl</c>（缺省 <c>/blobs</c>）、<c>Secret</c>（必填，严格编码成 UTF-8 至少 32 字节、不能有孤立的代理项；多实例部署须一致）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record HostedBlobUrlOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:ObjectStorage:SignedUrls";

    /// <summary>
    /// 签名密钥的最小字节数
    /// </summary>
    public const int MinSecretBytes = 32;

    /// <summary>
    /// 严格的 UTF-8：遇到孤立的代理项抛出，不换成 U+FFFD
    /// </summary>
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 地址前缀
    /// </summary>
    /// <remarks>
    /// 绝对地址（<c>https://files.example.com/blobs</c>）或以 <c>/</c> 开头的路径（相对应用的源，缺省 <c>/blobs</c>）；末尾的 <c>/</c> 去掉
    /// </remarks>
    public string BaseUrl
    {
        get => field;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            var trimmed = value.TrimEnd('/');
            var valid = trimmed.StartsWith('/') || (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" && string.IsNullOrEmpty(absolute.Query));
            field = valid && trimmed.Length > 0 ? trimmed : throw new ArgumentException($"The signed URL base '{value}' must be an absolute http(s) URL without a query or a path starting with '/'.", nameof(value));
        }
    } = "/blobs";

    /// <summary>
    /// HMAC-SHA256 签名密钥（至少 <see cref="MinSecretBytes"/> 字节）
    /// </summary>
    public required ReadOnlyMemory<byte> Secret
    {
        get => field;
        init => field = value.Length >= MinSecretBytes ? value : throw new ArgumentException($"The signing secret must be at least {MinSecretBytes} bytes.", nameof(value));
    }

    /// <summary>
    /// 端点的路由前缀：<see cref="BaseUrl"/> 的路径部分
    /// </summary>
    public string BasePath => BaseUrl.StartsWith('/') ? BaseUrl : new Uri(BaseUrl).AbsolutePath.TrimEnd('/');

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// <c>Secret</c> 缺失、太短或有孤立的代理项时抛出：按严格的 UTF-8 编码成密钥字节，宽松的编码把孤立的代理项都换成 U+FFFD，十一个孤立的代理项就按 33 字节过了最小长度，实际的密钥却是公开的十一个 U+FFFD
    /// </remarks>
    /// <param name="configuration">应用配置</param>
    /// <returns>校验过的选项</returns>
    public static HostedBlobUrlOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var secret = configuration[$"{ConfigurationSection}:Secret"];
        // 编码不成与缺失、太短是同一个配置错误：都不是至少 32 字节的 UTF-8 文本
        var key = string.IsNullOrEmpty(secret) ? null : Encode(secret);
        if (key is null || key.Length < MinSecretBytes)
        {
            throw new ArgumentException($"{ConfigurationSection}:Secret is required and must be at least {MinSecretBytes} bytes of UTF-8 text.");
        }

        var options = new HostedBlobUrlOptions { Secret = key };
        return configuration[$"{ConfigurationSection}:BaseUrl"] is { } baseUrl && !string.IsNullOrWhiteSpace(baseUrl) ? options with { BaseUrl = baseUrl } : options;
    }

    /// <summary>
    /// 按严格的 UTF-8 编码密钥文本
    /// </summary>
    /// <param name="secret">配置里的密钥文本</param>
    /// <returns>密钥字节；有孤立的代理项编码不成时为 <see langword="null"/></returns>
    private static byte[]? Encode(string secret)
    {
        try
        {
            return _strictUtf8.GetBytes(secret);
        }
        catch (EncoderFallbackException)
        {
            // 编码不成：交给调用方与缺失、太短一并报错
            return null;
        }
    }

    /// <summary>
    /// 打印成员，凭据以 <see cref="Redaction.Mask"/> 代替
    /// </summary>
    /// <remarks>
    /// 记录的 <c>ToString()</c> 经它输出：对象可能整个进日志与异常消息，签名密钥不能明文出现（RFC-0014「选项里的凭据」）。其余成员同编译器生成的写法；新加属性时在这里一并补上，架构测试 <c>CredentialRedactionTests</c> 会核对
    /// </remarks>
    /// <param name="builder">输出</param>
    /// <returns>恒为真，表示写出了成员</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        // 凭据只打印遮蔽文本，null 仍打印为空：看得出有没有配置，看不到值
        builder.Append("BaseUrl = ").Append(BaseUrl)
            .Append(", Secret = ").Append(Redaction.Mask)
            .Append(", BasePath = ").Append(BasePath);
        return true;
    }
}
