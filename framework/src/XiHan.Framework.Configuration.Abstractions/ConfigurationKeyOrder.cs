// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace XiHan.Framework.Configuration.Abstractions;

/// <summary>
/// 配置键的排序
/// </summary>
/// <remarks>
/// 逐段比较：两段都是整数按数值，只有一段是整数时整数在前，都不是则忽略大小写按序数；与 <c>Microsoft.Extensions.Configuration</c> 的子键顺序一致
/// </remarks>
internal sealed class ConfigurationKeyOrder : IComparer<string>
{
    /// <summary>
    /// 共享实例
    /// </summary>
    public static ConfigurationKeyOrder Instance { get; } = new();

    /// <inheritdoc />
    public int Compare(string? x, string? y)
    {
        var xs = (x ?? string.Empty).Split(ConfigurationPath.KeyDelimiter, StringSplitOptions.RemoveEmptyEntries);
        var ys = (y ?? string.Empty).Split(ConfigurationPath.KeyDelimiter, StringSplitOptions.RemoveEmptyEntries);
        var length = Math.Min(xs.Length, ys.Length);
        // 从左到右逐段比较
        for (var i = 0; i < length; i++)
        {
            var result = CompareSegment(xs[i], ys[i]);
            // 这一段已经分出先后，后面的不用再看
            if (result != 0)
            {
                return result;
            }
        }

        // 前面各段都相同：段数少的（上级键）排在前面
        return xs.Length.CompareTo(ys.Length);
    }

    /// <summary>
    /// 比较同一位置上的两段
    /// </summary>
    /// <param name="x">左边的段，不含分隔符</param>
    /// <param name="y">右边的段，不含分隔符</param>
    /// <returns>左边在前为负，相同为零，右边在前为正</returns>
    private static int CompareSegment(string x, string y)
    {
        var xIsNumber = int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var xn);
        var yIsNumber = int.TryParse(y, NumberStyles.Integer, CultureInfo.InvariantCulture, out var yn);
        return (xIsNumber, yIsNumber) switch
        {
            // 两边都是整数按数值比：9 在 10 之前
            (true, true) => xn.CompareTo(yn),
            // 都不是整数按不分大小写的文本比
            (false, false) => string.Compare(x, y, StringComparison.OrdinalIgnoreCase),
            // 只有一边是整数：整数一律在前，拿文本去比会让 9、10、1a 三者互相矛盾、排不出固定的次序
            _ => xIsNumber ? -1 : 1,
        };
    }
}
