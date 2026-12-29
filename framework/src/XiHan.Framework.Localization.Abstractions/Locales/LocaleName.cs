// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Localization.Abstractions.Locales;

/// <summary>
/// 区域名文法（BCP 47 的常用子集）
/// </summary>
/// <remarks>
/// 2–3 个字母的语言子标签，之后是 0 到多个 2–8 位字母数字的子标签，用 <c>-</c> 连接。比较不区分大小写；<see cref="Normalize"/> 给出规范大小写（语言小写、两位地区大写、四位文字首字母大写）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static partial class LocaleName
{
    /// <summary>
    /// 最大长度
    /// </summary>
    public const int MaxLength = 35;

    /// <summary>
    /// 是否合法
    /// </summary>
    /// <param name="locale">要判断的区域名</param>
    /// <returns>合法为真；<see langword="null"/> 为假</returns>
    public static bool IsValid([NotNullWhen(true)] string? locale)
        => locale is not null && locale.Length <= MaxLength && Pattern().IsMatch(locale);

    /// <summary>
    /// 校验并规范化
    /// </summary>
    /// <remarks>
    /// 不合法抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="locale">要校验的区域名</param>
    /// <returns>大小写规范化之后的区域名；不合法时抛出</returns>
    public static string Validate(string locale)
    {
        ArgumentNullException.ThrowIfNull(locale);
        return IsValid(locale)
            ? Normalize(locale)
            : throw new ArgumentException($"Locale '{locale}' is not valid; expected a BCP 47 tag such as 'en-US'.", nameof(locale));
    }

    /// <summary>
    /// 规范化大小写
    /// </summary>
    /// <remarks>
    /// <c>zh-cn</c> → <c>zh-CN</c>，<c>ZH-hant-tw</c> → <c>zh-Hant-TW</c>。输入必须已合法
    /// </remarks>
    /// <param name="locale">合法的区域名</param>
    /// <returns>大小写规范化之后的区域名</returns>
    public static string Normalize(string locale)
    {
        ArgumentNullException.ThrowIfNull(locale);
        var parts = locale.Split('-');
        // 逐段按位置与长度决定大小写
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = i switch
            {
                // 语言子标签一律小写
                0 => parts[i].ToLowerInvariant(),
                // 四位是文字子标签（Hant、Latn），首字母大写
                _ when parts[i].Length == 4 => char.ToUpperInvariant(parts[i][0]) + parts[i][1..].ToLowerInvariant(),
                // 两位是地区子标签，大写；三位数字地区（419）大小写无关，其余子标签一律小写
                _ when parts[i].Length == 2 => parts[i].ToUpperInvariant(),
                _ => parts[i].ToLowerInvariant(),
            };
        }

        return string.Join('-', parts);
    }

    /// <summary>
    /// 取语言子标签（<c>zh-CN</c> → <c>zh</c>），小写
    /// </summary>
    /// <param name="locale">合法的区域名</param>
    /// <returns>小写的语言子标签；没有分隔符时为整个区域名的小写</returns>
    public static string LanguageOf(string locale)
    {
        ArgumentNullException.ThrowIfNull(locale);
        var separator = locale.IndexOf('-', StringComparison.Ordinal);
        return (separator < 0 ? locale : locale[..separator]).ToLowerInvariant();
    }

    /// <summary>
    /// 区域对应的文化
    /// </summary>
    /// <remarks>
    /// 运行时不认识的区域（或不变全球化模式）用不变文化
    /// </remarks>
    /// <param name="locale">区域名</param>
    /// <returns>用来格式化数字与日期的文化</returns>
    public static CultureInfo CultureOf(string locale)
    {
        ArgumentNullException.ThrowIfNull(locale);
        try
        {
            return CultureInfo.GetCultureInfo(locale);
        }
        catch (CultureNotFoundException)
        {
            // 运行时不认识这个区域：用不变文化，格式化不会因此失败
            return CultureInfo.InvariantCulture;
        }
    }

    /// <summary>
    /// 两个区域名是否相同（不区分大小写）
    /// </summary>
    /// <param name="left">一个区域名；可以为 <see langword="null"/></param>
    /// <param name="right">另一个区域名；可以为 <see langword="null"/></param>
    /// <returns>相同为真；两个都为 <see langword="null"/> 也为真</returns>
    public static bool AreEqual(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 区域名文法：2–3 个字母的语言子标签，之后是 0 到多个 2–8 位字母数字子标签
    /// </summary>
    /// <returns>只匹配文法的正则，长度上限另行判断</returns>
    [GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*\\z")]
    private static partial Regex Pattern();
}
