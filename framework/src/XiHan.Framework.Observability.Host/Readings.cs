// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Security;

namespace XiHan.Framework.Observability.Host;

/// <summary>
/// 单项读取的容错
/// </summary>
/// <remarks>
/// 权限不足、文件缺失、平台不支持与格式不对都让该项为空（RFC-0023），其他异常照常抛出
/// </remarks>
internal static class Readings
{
    /// <summary>
    /// 读一个值，失败为空
    /// </summary>
    /// <typeparam name="T">值的类型</typeparam>
    /// <param name="read">可能因平台或权限而失败的读取</param>
    /// <returns>读到的值；读不到时为 <see langword="null"/></returns>
    public static T? Optional<T>(Func<T> read)
        where T : struct
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (IsUnreadable(exception))
        {
            // 平台不支持、没有权限等按没有这一项处理，其他异常照常抛出
            return null;
        }
    }

    /// <summary>
    /// 读一段文本，失败、空白为空
    /// </summary>
    /// <param name="read">可能因平台或权限而失败的读取</param>
    /// <returns>去掉首尾空白的文本；读不到或为空白时为 <see langword="null"/></returns>
    public static string? Text(Func<string?> read)
    {
        try
        {
            return Clean(read());
        }
        catch (Exception exception) when (IsUnreadable(exception))
        {
            // 平台不支持、没有权限等按没有这一项处理，其他异常照常抛出
            return null;
        }
    }

    /// <summary>
    /// 去掉首尾空白与结尾的空字符
    /// </summary>
    /// <remarks>
    /// 结果为空串时为空
    /// </remarks>
    /// <param name="value">原始文本；没有时为 <see langword="null"/></param>
    /// <returns>清理后的文本；清理后什么都不剩时为 <see langword="null"/></returns>
    public static string? Clean(string? value)
    {
        // 注册表的字符串可能带结尾的空字符：先去空白再去空字符，最后去掉露出来的空白
        var trimmed = value?.Trim().TrimEnd('\0').Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// 是否属于"读不到"
    /// </summary>
    /// <param name="exception">异常</param>
    /// <returns>平台不支持、没有权限、读写失败或内容不合格式为真</returns>
    public static bool IsUnreadable(Exception exception)
        => exception is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException or InvalidOperationException or Win32Exception or NetworkInformationException or FormatException or OverflowException;
}
