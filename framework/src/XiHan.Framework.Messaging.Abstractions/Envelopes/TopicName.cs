// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Abstractions.Envelopes;

/// <summary>
/// 主题文法：小写字母或数字开头，之后是小写字母、数字、<c>.</c>、<c>_</c>、<c>-</c>，不超过 128 个字符
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static partial class TopicName
{
    /// <summary>
    /// 最大长度
    /// </summary>
    public const int MaxLength = 128;

    /// <summary>
    /// 是否合法
    /// </summary>
    /// <param name="topic">主题；为 <see langword="null"/> 时不合法</param>
    /// <returns>合主题文法为真</returns>
    public static bool IsValid(string? topic) => topic is not null && Pattern().IsMatch(topic);

    /// <summary>
    /// 校验并返回
    /// </summary>
    /// <remarks>
    /// 不合法抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="topic">主题</param>
    /// <returns>原样返回的主题</returns>
    public static string Validate(string topic)
    {
        ArgumentNullException.ThrowIfNull(topic);
        return IsValid(topic)
            ? topic
            : throw new ArgumentException($"Topic '{topic}' is invalid: it must start with a lowercase letter or digit, contain only lowercase letters, digits, '.', '_', and '-', and be at most {MaxLength} characters long.", nameof(topic));
    }

    /// <summary>
    /// 主题文法的正则：首字符小写字母或数字，总长不超过 <see cref="MaxLength"/>
    /// </summary>
    /// <returns>编译期生成的正则</returns>
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,127}\\z")]
    private static partial Regex Pattern();
}
