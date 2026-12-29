// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;

namespace XiHan.Framework.Kernel.Generators.Json;

/// <summary>
/// 属性命名策略的实现，与 System.Text.Json 的内置策略一致
/// </summary>
internal static class NamingPolicies
{
    /// <summary>
    /// 按策略转换属性名
    /// </summary>
    /// <param name="policy">命名策略</param>
    /// <param name="name">属性或枚举成员的原名</param>
    /// <returns>转换后的名字；没有设置策略时为原名</returns>
    public static string Apply(JsonNamingPolicyKind policy, string name)
        => policy switch
        {
            JsonNamingPolicyKind.CamelCase => CamelCase(name),
            JsonNamingPolicyKind.SnakeCaseLower => Separate(name, '_', upper: false),
            JsonNamingPolicyKind.SnakeCaseUpper => Separate(name, '_', upper: true),
            JsonNamingPolicyKind.KebabCaseLower => Separate(name, '-', upper: false),
            JsonNamingPolicyKind.KebabCaseUpper => Separate(name, '-', upper: true),
            _ => name,
        };

    /// <summary>
    /// camelCase：连续的前导大写字母一起转小写（<c>IOStream</c> → <c>ioStream</c>），与 STJ 一致
    /// </summary>
    /// <remarks>
    /// 前导大写后面跟着数字时，数字前的那个大写字母照 STJ 保留（<c>IP4</c> → <c>iP4</c>）
    /// </remarks>
    /// <param name="name">原名</param>
    /// <returns>首个单词转成小写后的名字</returns>
    private static string CamelCase(string name)
    {
        // 空名或首字母已是小写：不需要转换
        if (name.Length == 0 || !char.IsUpper(name[0]))
        {
            return name;
        }

        var characters = name.ToCharArray();
        for (var i = 0; i < characters.Length; i++)
        {
            // 第二个字符不是大写：只有首字母要转（OrderLines → orderLines）
            if (i == 1 && !char.IsUpper(characters[i]))
            {
                break;
            }

            // 下一个字符不是大写时停止：这个大写字母属于后面的单词（HTTPServer → httpServer），后面是数字也一样
            if (i > 0 && i + 1 < characters.Length && !char.IsUpper(characters[i + 1]))
            {
                break;
            }

            characters[i] = char.ToLowerInvariant(characters[i]);
        }

        return new string(characters);
    }

    /// <summary>
    /// 按单词边界插入分隔符
    /// </summary>
    /// <remarks>
    /// 边界都在大写字母之前：前一个是小写字母或数字，或者前一个是大写字母而后一个是小写字母。数字跟在字母后面不算边界（<c>Address1</c> → <c>address1</c>），字母与数字以外的字符原样写出
    /// </remarks>
    /// <param name="name">原名</param>
    /// <param name="separator">单词之间的分隔符</param>
    /// <param name="upper">为真时全部转大写，否则全部转小写</param>
    /// <returns>加好分隔符并统一大小写的名字</returns>
    private static string Separate(string name, char separator, bool upper)
    {
        var builder = new StringBuilder(name.Length + 4);
        // 逐字符写出：到了单词边界先写分隔符，再写转换大小写后的字符
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && IsBoundary(name, i))
            {
                builder.Append(separator);
            }

            builder.Append(upper ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    /// <summary>
    /// 位置 <paramref name="i"/> 之前是否是单词边界
    /// </summary>
    /// <param name="name">原名</param>
    /// <param name="i">字符位置，从 1 开始</param>
    /// <returns>是单词边界为真</returns>
    private static bool IsBoundary(string name, int i)
    {
        var previous = name[i - 1];
        var current = name[i];
        // 小写字母或数字后面出现大写字母：新单词开始，如 userId 的 I
        if (char.IsUpper(current) && (char.IsLower(previous) || char.IsDigit(previous)))
        {
            return true;
        }

        // 连续大写后面跟着小写：最后一个大写字母属于下一个单词，如 HTTPServer 的 S
        return char.IsUpper(current) && char.IsUpper(previous) && i + 1 < name.Length && char.IsLower(name[i + 1]);
    }
}
