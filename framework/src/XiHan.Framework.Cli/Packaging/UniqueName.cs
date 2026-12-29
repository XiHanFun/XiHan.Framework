// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 给产物里的东西取互不重复的名字
/// </summary>
internal static class UniqueName
{
    /// <summary>
    /// 取一个没被占用的名字并占住它
    /// </summary>
    /// <param name="taken">已被占用的名字，取到的也加进去</param>
    /// <param name="name">想用的名字，没被占用、不超长就用它</param>
    /// <param name="separator">名字与数字之间的分隔符</param>
    /// <param name="maxLength">连同数字最多多少个字符，超出的从 <paramref name="name"/> 的末尾截掉</param>
    /// <returns>没有重复的名字</returns>
    public static string Take(HashSet<string> taken, string name, string separator, int maxLength)
    {
        var tail = string.Empty;
        // 被占用就从 2 起往后找第一个空着的
        for (var suffix = 2; ; suffix++)
        {
            // 截短给数字留位置；截口正好落在连字符上时一并去掉，不让它落在结尾或与分隔符相连
            var head = name.Length + tail.Length > maxLength ? name[..(maxLength - tail.Length)].TrimEnd('-') : name;
            if (taken.Add(head + tail))
            {
                return head + tail;
            }

            tail = separator + suffix.ToString(CultureInfo.InvariantCulture);
        }
    }
}
