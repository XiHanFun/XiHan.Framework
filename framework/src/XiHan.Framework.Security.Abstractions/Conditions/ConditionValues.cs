// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace XiHan.Framework.Security.Abstractions.Conditions;

/// <summary>
/// 条件值的解析、转换与比较
/// </summary>
/// <remarks>
/// 各值种类统一成一种 CLR 表示：字符串 → <see cref="string"/>、数字 → <see cref="decimal"/>、布尔 → <see cref="bool"/>、日期时间 → <see cref="DateTimeOffset"/>、日期 → <see cref="DateOnly"/>、时刻 → <see cref="TimeOnly"/>、IP → <see cref="IPAddress"/>（IPv4 映射地址还原成 IPv4），条件值集合里的网段 → <see cref="IPNetwork"/>
/// </remarks>
internal static class ConditionValues
{
    /// <summary>
    /// 解析条件值原文里的一个元素
    /// </summary>
    /// <remarks>
    /// <paramref name="allowNetwork"/> 时 IP 可写成 CIDR 网段
    /// </remarks>
    /// <param name="text">元素文本</param>
    /// <param name="kind">目标值种类</param>
    /// <param name="timeZone">解释不带偏移的日期时间用的时区</param>
    /// <param name="allowNetwork">IP 是否可以写成网段；只有集合里允许</param>
    /// <param name="value">解析出的值；失败时不可使用</param>
    /// <returns>解析成功为真</returns>
    public static bool TryParseText(string text, ConditionValueKind kind, TimeZoneInfo timeZone, bool allowNetwork, out object value)
    {
        value = null!;
        var trimmed = text.Trim();
        // 每个分支只在解析成功时匹配，解析不了的都落到 default
        switch (kind)
        {
            case ConditionValueKind.String:
                value = trimmed;
                return true;
            case ConditionValueKind.Number when decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var number):
                value = number;
                return true;
            case ConditionValueKind.Boolean when TryParseBoolean(trimmed, out var boolean):
                value = boolean;
                return true;
            case ConditionValueKind.DateTime when TryParseDateTime(trimmed, timeZone, out var dateTime):
                value = dateTime;
                return true;
            case ConditionValueKind.Date when DateOnly.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date):
                value = date;
                return true;
            case ConditionValueKind.TimeOfDay when TimeOnly.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time):
                value = time;
                return true;
            // 带斜杠的按网段解析；不允许网段时落到单个地址的分支，解析会失败
            case ConditionValueKind.IpAddress when allowNetwork && trimmed.Contains('/'):
                if (TryParseNetwork(trimmed, out var network))
                {
                    value = network;
                    return true;
                }

                return false;
            case ConditionValueKind.IpAddress when TryParseAddress(trimmed, out var address):
                value = address;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// 把属性的原始 CLR 值转换成值种类的统一表示
    /// </summary>
    /// <remarks>
    /// 类型对不上时按文本再解析一次
    /// </remarks>
    /// <param name="raw">属性的原始值</param>
    /// <param name="kind">目标值种类</param>
    /// <param name="timeZone">折算日期与时刻、解释未指明时区的日期时间用的时区</param>
    /// <param name="value">转换出的值；失败时不可使用</param>
    /// <returns>转换成功为真</returns>
    public static bool TryConvertAttribute(object raw, ConditionValueKind kind, TimeZoneInfo timeZone, out object value)
    {
        value = null!;
        // 先按 CLR 类型直接转换；类型不对应的跳出，走末尾的按文本解析
        switch (kind)
        {
            case ConditionValueKind.String:
                value = raw switch
                {
                    string text => text,
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    _ => raw.ToString() ?? string.Empty,
                };
                return true;
            // 数值统一成 decimal，比较时不受原类型影响
            case ConditionValueKind.Number:
                switch (raw)
                {
                    case decimal number:
                        value = number;
                        return true;
                    // 浮点数按各自的有效位数取整成十进制，0.1 就等于条件里写的 0.1
                    case double number:
                        return TryFromFloatingPoint(number.ToString("G15", CultureInfo.InvariantCulture), out value);
                    case float number:
                        return TryFromFloatingPoint(number.ToString("G7", CultureInfo.InvariantCulture), out value);
                    // 枚举按底层的整数取值，底层是 ulong 的也不先过一道 long
                    case byte or sbyte or short or ushort or int or uint or long or ulong or Enum:
                        value = Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
                        return true;
                }

                break;
            case ConditionValueKind.Boolean when raw is bool boolean:
                value = boolean;
                return true;
            // 日期时间统一成带偏移的时刻
            case ConditionValueKind.DateTime:
                switch (raw)
                {
                    case DateTimeOffset offset:
                        value = offset;
                        return true;
                    case DateTime dateTime when TryFromDateTime(dateTime, timeZone, out var moment):
                        value = moment;
                        return true;
                }

                break;
            // 日期时间属性按给定时区折算成当地日期
            case ConditionValueKind.Date:
                switch (raw)
                {
                    case DateOnly date:
                        value = date;
                        return true;
                    case DateTimeOffset offset:
                        value = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(offset, timeZone).DateTime);
                        return true;
                    case DateTime dateTime when TryFromDateTime(dateTime, timeZone, out var moment):
                        value = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, timeZone).DateTime);
                        return true;
                }

                break;
            // 日期时间属性按给定时区折算成当地时刻；时长只收一天以内的
            case ConditionValueKind.TimeOfDay:
                switch (raw)
                {
                    case TimeOnly time:
                        value = time;
                        return true;
                    case TimeSpan span when span >= TimeSpan.Zero && span < TimeSpan.FromDays(1):
                        value = TimeOnly.FromTimeSpan(span);
                        return true;
                    case DateTimeOffset offset:
                        value = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(offset, timeZone).DateTime);
                        return true;
                    case DateTime dateTime when TryFromDateTime(dateTime, timeZone, out var moment):
                        value = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, timeZone).DateTime);
                        return true;
                }

                break;
            case ConditionValueKind.IpAddress when raw is IPAddress address:
                value = Normalize(address);
                return true;
        }

        // 其余情况一律按文本再解析一次（字符串形式的数字、日期、地址等）
        return raw is string text2 && TryParseText(text2, kind, timeZone, allowNetwork: false, out value);
    }

    /// <summary>
    /// 两个同种类的值是否相等：字符串不区分大小写，IP 与网段按包含
    /// </summary>
    /// <param name="left">属性值</param>
    /// <param name="right">条件值；值种类是 IP 时可以是网段</param>
    /// <param name="kind">值种类</param>
    /// <returns>相等或被网段包含为真</returns>
    public static bool AreEqual(object left, object right, ConditionValueKind kind) => kind switch
    {
        ConditionValueKind.String => string.Equals((string)left, (string)right, StringComparison.OrdinalIgnoreCase),
        ConditionValueKind.IpAddress => right is IPNetwork network ? network.Contains((IPAddress)left) : ((IPAddress)left).Equals((IPAddress)right),
        _ => Compare(left, right, kind) == 0,
    };

    /// <summary>
    /// 比较两个同种类的值
    /// </summary>
    /// <remarks>
    /// 数字、布尔、日期时间、日期、时刻，以及字符串的不区分大小写序数比较
    /// </remarks>
    /// <param name="left">左值</param>
    /// <param name="right">右值</param>
    /// <param name="kind">两个值的种类</param>
    /// <returns>小于零、零、大于零分别表示小于、等于、大于</returns>
    public static int Compare(object left, object right, ConditionValueKind kind) => kind switch
    {
        ConditionValueKind.Number => ((decimal)left).CompareTo((decimal)right),
        ConditionValueKind.Boolean => ((bool)left).CompareTo((bool)right),
        ConditionValueKind.DateTime => ((DateTimeOffset)left).CompareTo((DateTimeOffset)right),
        ConditionValueKind.Date => ((DateOnly)left).CompareTo((DateOnly)right),
        ConditionValueKind.TimeOfDay => ((TimeOnly)left).CompareTo((TimeOnly)right),
        ConditionValueKind.String => string.Compare((string)left, (string)right, StringComparison.OrdinalIgnoreCase),
        _ => throw new InvalidOperationException($"Values of kind '{kind}' cannot be ordered."),
    };

    /// <summary>
    /// 是否为可比较大小的值种类
    /// </summary>
    /// <param name="kind">值种类</param>
    /// <returns>可以比大小为真</returns>
    public static bool IsOrdered(ConditionValueKind kind)
        => kind is ConditionValueKind.Number or ConditionValueKind.DateTime or ConditionValueKind.Date or ConditionValueKind.TimeOfDay;

    /// <summary>
    /// 输出给说明用的不变文化文本
    /// </summary>
    /// <param name="value">要输出的值</param>
    /// <returns>不随当前区域变化的文本</returns>
    public static string Format(object value) => value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value.ToString() ?? string.Empty;

    /// <summary>
    /// 把 IPv4 映射的 IPv6 地址还原成 IPv4
    /// </summary>
    /// <param name="address">IP 地址</param>
    /// <returns>还原后的地址；本来就不是映射地址时原样返回</returns>
    public static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>
    /// 把取整后的浮点数文本换成 <see cref="decimal"/>
    /// </summary>
    /// <remarks>
    /// 不用 <see cref="Convert.ToDecimal(double)"/>：它在 .NET 10 按 15 位有效数字取整，.NET 11 起不取整（0.1 变成 0.1000000000000000055…），同一条件的判定会随运行时变
    /// </remarks>
    /// <param name="text">不变文化的浮点数文本，可以带指数</param>
    /// <param name="value">换成的 <see cref="decimal"/>；失败时不可使用</param>
    /// <returns>转换成功为真；NaN、无穷与超出 <see cref="decimal"/> 范围的为假</returns>
    private static bool TryFromFloatingPoint(string text, out object value)
    {
        var converted = decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number);
        value = number;
        return converted;
    }

    /// <summary>
    /// 布尔：<c>true</c> / <c>false</c> / <c>1</c> / <c>0</c>（不区分大小写）
    /// </summary>
    /// <param name="text">文本</param>
    /// <param name="value">解析出的布尔值；失败时为假</param>
    /// <returns>解析成功为真</returns>
    private static bool TryParseBoolean(string text, out bool value)
    {
        switch (text.ToLowerInvariant())
        {
            case "true" or "1":
                value = true;
                return true;
            case "false" or "0":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }

    /// <summary>
    /// 日期时间：带偏移或 Z 的按原偏移，不带的按给定时区的墙钟解释
    /// </summary>
    /// <param name="text">文本</param>
    /// <param name="timeZone">文本不带偏移时用的时区</param>
    /// <param name="value">解析出的时刻；失败时为默认值</param>
    /// <returns>解析成功为真</returns>
    private static bool TryParseDateTime(string text, TimeZoneInfo timeZone, out DateTimeOffset value)
    {
        value = default;
        // 保留解析器认出的时区信息：文本里没有偏移时 Kind 是未指定，不靠文本样子猜（12-25-2024 的末尾像偏移）
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var local))
        {
            return false;
        }

        // 自带偏移：时刻已经确定，与给定时区无关，再按带偏移的类型读一次以保留原偏移
        if (local.Kind != DateTimeKind.Unspecified)
        {
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        }

        // 不带偏移：读出的是墙钟时间，按给定时区换成时刻
        return TryFromDateTime(local, timeZone, out value);
    }

    /// <summary>
    /// <see cref="DateTime"/> 按 Kind 换成时刻
    /// </summary>
    /// <remarks>
    /// UTC 与本地按其含义，未指定的按给定时区的墙钟。未赋值的 <see cref="DateTime"/> 在东边的时区里换成 UTC 会早于能表示的最早时刻，按换不了处理
    /// </remarks>
    /// <param name="dateTime">日期时间</param>
    /// <param name="timeZone">没指明时区时用的时区</param>
    /// <param name="value">带偏移的时刻；换不了时为默认值</param>
    /// <returns>换成 UTC 后仍在可表示的范围内为真</returns>
    private static bool TryFromDateTime(DateTime dateTime, TimeZoneInfo timeZone, out DateTimeOffset value)
    {
        var offset = dateTime.Kind switch
        {
            DateTimeKind.Utc => TimeSpan.Zero,
            DateTimeKind.Local => TimeZoneInfo.Local.GetUtcOffset(dateTime),
            _ => timeZone.GetUtcOffset(dateTime),
        };
        var utcTicks = dateTime.Ticks - offset.Ticks;
        // 换成 UTC 后越过公元元年或 9999 年末：表示不了
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
        {
            value = default;
            return false;
        }

        // 偏移已经定下，去掉 Kind 再组合，构造时不再按 Kind 核对偏移
        value = new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified), offset);
        return true;
    }

    /// <summary>
    /// IP 地址：IPv4 只收四段点分（<see cref="IPAddress.TryParse(string, out IPAddress)"/> 认 <c>10.1</c> 这类简写），IPv6 不收区域标识
    /// </summary>
    /// <param name="text">文本</param>
    /// <param name="address">解析出的地址；失败时为 <c>255.255.255.255</c></param>
    /// <returns>解析成功为真</returns>
    private static bool TryParseAddress(string text, out IPAddress address)
    {
        address = IPAddress.None;
        if (text.Length == 0
            || text.Contains('%')
            || (!text.Contains(':') && text.Count(static ch => ch == '.') != 3)
            || !IPAddress.TryParse(text, out var parsed))
        {
            return false;
        }

        address = Normalize(parsed);
        return true;
    }

    /// <summary>
    /// CIDR 网段
    /// </summary>
    /// <remarks>
    /// 前缀不超过地址位数，主机位必须为零（如 <c>203.0.113.5/24</c> 多半是笔误，不替使用者猜是哪个网段）
    /// </remarks>
    /// <param name="text">带斜杠的文本</param>
    /// <param name="network">解析出的网段；失败时为默认值</param>
    /// <returns>解析成功为真</returns>
    private static bool TryParseNetwork(string text, out IPNetwork network)
    {
        network = default;
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        // 斜杠前面不是合法地址
        if (!TryParseAddress(text[..slash], out var address))
        {
            return false;
        }

        var maxPrefix = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        // 前缀不是整数、超过地址位数，或主机位不为零
        if (!int.TryParse(text.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) || prefix > maxPrefix || !HostBitsAreZero(address, prefix))
        {
            return false;
        }

        network = new IPNetwork(address, prefix);
        return true;
    }

    /// <summary>
    /// 前缀之后的位是否全为零
    /// </summary>
    /// <param name="address">网段的地址部分</param>
    /// <param name="prefix">前缀长度</param>
    /// <returns>主机位全为零为真</returns>
    private static bool HostBitsAreZero(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        // 从前缀之后的第一位查到末尾；字节内高位在前，0x80 右移得到这一位的掩码
        for (var bit = prefix; bit < bytes.Length * 8; bit++)
        {
            if ((bytes[bit / 8] & (0x80 >> (bit % 8))) != 0)
            {
                return false;
            }
        }

        return true;
    }
}
