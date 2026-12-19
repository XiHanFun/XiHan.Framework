// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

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
            // 下一个字符是小写时停止，保留后面单词的首字母（HTTPServer → httpServer）
            if (i > 0 && i + 1 < characters.Length && char.IsLower(characters[i + 1]))
            {
                break;
            }

            // 前导的大写字母到此为止，后面保持原样
            if (!char.IsUpper(characters[i]))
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
    /// 小写后接大写、大写后接"大写+小写"、字母与数字之间都算边界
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
        if (char.IsUpper(current) && char.IsUpper(previous) && i + 1 < name.Length && char.IsLower(name[i + 1]))
        {
            return true;
        }

        // 字母后面出现数字也算边界
        return char.IsDigit(current) && char.IsLetter(previous);
    }
}
