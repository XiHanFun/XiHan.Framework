// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;

namespace XiHan.Framework.Scheduling.Kubernetes.Leases;

/// <summary>
/// Kubernetes MicroTime（RFC 3339，微秒，UTC）的读写
/// </summary>
internal static class MicroTime
{
    /// <summary>
    /// 写出格式
    /// </summary>
    private const string Pattern = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";

    /// <summary>
    /// 格式化为 UTC 文本
    /// </summary>
    /// <param name="time">时刻，任意时区</param>
    /// <returns>UTC 的 RFC 3339 文本，精确到微秒</returns>
    public static string Format(DateTimeOffset time) => time.UtcDateTime.ToString(Pattern, CultureInfo.InvariantCulture);

    /// <summary>
    /// 解析
    /// </summary>
    /// <remarks>
    /// 空或不合法为无值
    /// </remarks>
    /// <param name="text">RFC 3339 文本</param>
    /// <returns>UTC 时刻；空或不合法为 <see langword="null"/></returns>
    public static DateTimeOffset? Parse(string? text)
        => !string.IsNullOrWhiteSpace(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed) ? parsed : null;
}
