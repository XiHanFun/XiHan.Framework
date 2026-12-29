// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.Abstractions.Blobs;

/// <summary>
/// 写入选项：内容类型、自定义元数据（名 <c>^[a-z0-9][a-z0-9-]{0,63}$</c>）、是否允许覆盖
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial record BlobPutOptions
{
    /// <summary>
    /// 默认内容类型
    /// </summary>
    public const string DefaultContentType = "application/octet-stream";

    /// <summary>
    /// 内容类型的最大长度
    /// </summary>
    /// <remarks>
    /// 内容类型只有 ASCII，字符数即字节数
    /// </remarks>
    public const int MaxContentTypeLength = 255;

    /// <summary>
    /// 自定义元数据的名与值合计的最大 UTF-8 字节数
    /// </summary>
    /// <remarks>
    /// 与 S3 用户元数据的上限一致（ADR-0214）
    /// </remarks>
    public const int MaxMetadataBytes = 2048;

    /// <summary>
    /// 默认选项：二进制、无元数据、允许覆盖
    /// </summary>
    public static BlobPutOptions Default { get; } = new();

    /// <summary>
    /// 内容类型
    /// </summary>
    /// <remarks>
    /// 须满足 <see cref="IsValidContentType"/>：它会进 S3 的请求头与文件系统的元数据文件，换行能拆出别的头（ADR-0214）。Provider 原样存取它，不规范化；存储客户端写不出原值的 Provider 以 <see cref="ObjectStorageErrors.ContentTypeUnsupported"/> 拒绝写入（RFC-0012，ADR-0295）
    /// </remarks>
    public string ContentType
    {
        get => field;
        init => field = IsValidContentType(value) ? value : throw new ArgumentException($"The content type must be a media type 'type/subtype', optionally followed by ';' parameters of printable ASCII, not ending with a space and at most {MaxContentTypeLength} characters long.", nameof(value));
    } = DefaultContentType;

    /// <summary>
    /// 自定义元数据
    /// </summary>
    /// <remarks>
    /// 名须满足 <see cref="IsValidMetadataName"/>；值不含控制字符与孤立的代理项（成对的代理项照常合法，ADR-0322）；名与值合计不超过 <see cref="MaxMetadataBytes"/> 个 UTF-8 字节（ADR-0214）。不合法即抛出 <see cref="ArgumentException"/>
    /// </remarks>
    public IReadOnlyDictionary<string, string> Metadata
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var total = 0;
            foreach (var (name, text) in value)
            {
                if (!IsValidMetadataName(name))
                {
                    throw new ArgumentException($"Metadata name '{name}' is invalid: it must be 1 to 64 lowercase letters, digits or hyphens, starting with a letter or digit.", nameof(value));
                }

                ArgumentNullException.ThrowIfNull(text, nameof(value));
                // 值进 S3 的请求头：CR、LF 能拆出别的头，其余控制字符也没有合理的用途
                if (text.AsSpan().ContainsAnyInRange('\u0000', '\u001F') || text.AsSpan().ContainsAnyInRange('\u007F', '\u009F'))
                {
                    throw new ArgumentException($"Metadata '{name}' contains control characters.", nameof(value));
                }

                // 值要编成 UTF-8 才进得了 S3 的请求头与文件系统的元数据文件：孤立的代理项被宽松的编码换成 U+FFFD，读回的不是写入的值（ADR-0322）
                if (UnicodeText.HasLoneSurrogate(text))
                {
                    throw new ArgumentException($"Metadata '{name}' contains lone surrogates.", nameof(value));
                }

                // 名是 ASCII，字节数就是长度
                total += name.Length + Encoding.UTF8.GetByteCount(text);
                if (total > MaxMetadataBytes)
                {
                    throw new ArgumentException($"The metadata names and values must total at most {MaxMetadataBytes} UTF-8 bytes.", nameof(value));
                }
            }

            field = value;
        }
    } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 已存在时是否覆盖
    /// </summary>
    /// <remarks>
    /// 为 <see langword="false"/> 时已存在返回 <see cref="ObjectStorageErrors.BlobExists"/>
    /// </remarks>
    public bool Overwrite { get; init; } = true;

    /// <summary>
    /// 内容类型是否合法
    /// </summary>
    /// <remarks>
    /// 媒体类型 <c>type/subtype</c>，两段都是 HTTP 的 token 字符，可跟若干个 <c>;</c> 起头的参数，整体 1 到 <see cref="MaxContentTypeLength"/> 个字符。参数照 RFC 9110 的 <c>*( OWS ";" OWS [ parameter ] )</c>：每个 <c>;</c> 两侧可以有空格（只取空格，不收制表符），参数可以为空——<c>text/plain;</c>、结尾多出的 <c>;</c> 与连续的 <c>;</c> 都合法；不为空的参数是不含 <c>;</c> 的可打印 ASCII 与空格，不解析引号（RFC-0012，ADR-0282、ADR-0295）。整串不以空格结尾：HTTP 的字段值不含首尾空白，靠 HTTP 头存内容类型的存储存不住它，<c>text/plain; </c> 与 <c>text/plain; charset=utf-8 </c> 不合法（ADR-0308）
    /// </remarks>
    /// <param name="contentType">内容类型；为 <see langword="null"/> 时不合法</param>
    /// <returns>合乎媒体类型文法且长度在范围内为真</returns>
    public static bool IsValidContentType([NotNullWhen(true)] string? contentType)
        => contentType is { Length: > 0 and <= MaxContentTypeLength } && MediaType().IsMatch(contentType);

    /// <summary>
    /// 自定义元数据名是否合法
    /// </summary>
    /// <param name="name">元数据名；为 <see langword="null"/> 时不合法</param>
    /// <returns>以小写字母或数字开头、只含小写字母、数字与连字符且不超过 64 个字符为真</returns>
    public static bool IsValidMetadataName(string? name) => name is not null && MetadataName().IsMatch(name);

    /// <summary>
    /// 元数据名的匹配
    /// </summary>
    /// <returns>匹配元数据名的正则</returns>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}\\z")]
    private static partial Regex MetadataName();

    /// <summary>
    /// 媒体类型的匹配
    /// </summary>
    /// <remarks>
    /// token 字符取 RFC 9110。参数可以为空，所以第一个 <c>;</c>（之前可以有空格）之后是任意的可打印 ASCII 与空格：这样一串在每个 <c>;</c> 处都能切成可以为空的参数，与逐段写的文法是同一个集合，也没有嵌套的量词可回溯；参数内部不细分，不解析引号，不含制表与换行。<c>;</c> 之后要么为空，要么最后一个字符不是空格：整串不以空格结尾（ADR-0308）
    /// </remarks>
    /// <returns>匹配媒体类型的正则</returns>
    [GeneratedRegex(@"^[!#$%&'*+.^_`|~0-9A-Za-z-]+/[!#$%&'*+.^_`|~0-9A-Za-z-]+(?: *;(?:[\x20-\x7E]*[\x21-\x7E])?)?\z")]
    private static partial Regex MediaType();
}
