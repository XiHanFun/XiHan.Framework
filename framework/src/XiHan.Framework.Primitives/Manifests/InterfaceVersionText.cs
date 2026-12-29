// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;

namespace XiHan.Framework.Primitives.Manifests;

/// <summary>
/// 接口版本号的文本
/// </summary>
/// <remarks>
/// 文法 <c>[1-9][0-9]*</c> 且在 32 位有符号整数范围内（RFC-0002，ADR-0236）：不接受前导零、符号与空白，与清单 Schema 的 <c>^[1-9][0-9]*$</c> 一致
/// </remarks>
internal static class InterfaceVersionText
{
    /// <summary>
    /// 解析接口版本号
    /// </summary>
    /// <param name="text">版本文本</param>
    /// <param name="version">解析出的版本号；不合法时为 0</param>
    /// <returns>是 32 位范围内的正整数时为真</returns>
    public static bool TryParse(ReadOnlySpan<char> text, out int version)
    {
        version = 0;
        // 首位必须是 1 到 9：排除空文本、前导零、0 与符号
        if (text.IsEmpty || text[0] is < '1' or > '9')
        {
            return false;
        }

        foreach (var c in text)
        {
            // 其余各位只能是 ASCII 数字
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        // 到这里只可能因为超出 32 位范围而失败
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out version);
    }
}
