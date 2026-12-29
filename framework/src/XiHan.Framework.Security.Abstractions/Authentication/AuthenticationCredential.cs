// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Authentication;

/// <summary>
/// 协议层提取的凭据
/// </summary>
/// <remarks>
/// 方案（如 <c>Bearer</c>、<c>ApiKey</c>）与值。方案比较不区分大小写
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record AuthenticationCredential
{
    /// <summary>
    /// 创建凭据
    /// </summary>
    /// <param name="scheme">认证方案名，如 <c>Bearer</c>，不能为空白</param>
    /// <param name="value">凭据内容，不能为空</param>
    public AuthenticationCredential(string scheme, string value)
    {
        Scheme = !string.IsNullOrWhiteSpace(scheme) ? scheme : throw new ArgumentException("The authentication scheme must not be empty.", nameof(scheme));
        Value = !string.IsNullOrEmpty(value) ? value : throw new ArgumentException("The credential value must not be empty.", nameof(value));
    }

    /// <summary>
    /// 方案
    /// </summary>
    public string Scheme { get; }

    /// <summary>
    /// 值
    /// </summary>
    /// <remarks>
    /// 不写入日志
    /// </remarks>
    public string Value { get; }

    /// <summary>
    /// 解析 <c>&lt;scheme&gt; &lt;value&gt;</c> 形式（如 HTTP <c>Authorization</c> 头）
    /// </summary>
    /// <param name="header">请求头的原文；没有这个头时为 <see langword="null"/></param>
    /// <param name="credential">解析出的凭据；失败时为 <see langword="null"/></param>
    /// <returns>解析出方案与值为真</returns>
    public static bool TryParse([NotNullWhen(true)] string? header, [NotNullWhen(true)] out AuthenticationCredential? credential)
    {
        credential = null;
        // 没有这个头或只有空白
        if (string.IsNullOrWhiteSpace(header))
        {
            return false;
        }

        var trimmed = header.Trim();
        // 分隔符不能在首尾：方案与值都必须非空，"Bearer" 或 " token" 都不算凭据
        var separator = trimmed.IndexOf(' ', StringComparison.Ordinal);
        if (separator <= 0 || separator == trimmed.Length - 1)
        {
            return false;
        }

        // 方案后面可以有多个空格，裁掉后值仍须非空
        var value = trimmed[(separator + 1)..].Trim();
        if (value.Length == 0)
        {
            return false;
        }

        credential = new AuthenticationCredential(trimmed[..separator], value);
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => $"{Scheme} ***";
}
