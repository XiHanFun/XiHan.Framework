// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Workflow.Abstractions.Values;

/// <summary>
/// JSON 值与 .NET 值之间的转换（不用反射，AOT 可用）
/// </summary>
/// <remarks>
/// 数字跨类型、字符串解析成数字 / 布尔 / 时间 / Guid / 枚举，数组转字符串列表
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class WorkflowValues
{
    /// <summary>
    /// 转成 <typeparamref name="T"/>
    /// </summary>
    /// <remarks>
    /// <see langword="null"/>、转不成返回 <see langword="false"/>。支持 string、bool、int、long、double、decimal、float、DateTimeOffset、DateTime、TimeSpan、Guid、枚举、<see cref="JsonObject"/>、<see cref="JsonArray"/>、<see cref="JsonNode"/>。DateTimeOffset 与 DateTime 只从字符串按 RFC-0021「表达式」的「时间」文法读（<c>YYYY-MM-DD</c>，可接 <c>T</c> / 空格与 <c>HH:MM</c>，秒、小数与偏移可省，没有偏移是 UTC），读出的是 UTC；以前交给平台的日期解析，<c>12:30</c> 补上机器当天的日期（ADR-0296）
    /// </remarks>
    /// <typeparam name="T">目标类型</typeparam>
    /// <param name="node">JSON 值</param>
    /// <param name="value">转换结果；转不成时为缺省值</param>
    /// <returns>转换成功为真</returns>
    public static bool TryConvert<T>(JsonNode? node, out T? value)
    {
        value = default;
        // 空值转不成任何类型，由调用方决定缺省
        if (node is null)
        {
            return false;
        }

        // 容器类型直接按节点类型给出
        if (typeof(T) == typeof(JsonNode))
        {
            value = (T)(object)node;
            return true;
        }

        // 要对象：只有本身是对象才算，不从文本解析
        if (typeof(T) == typeof(JsonObject))
        {
            if (node is JsonObject obj)
            {
                value = (T)(object)obj;
                return true;
            }

            return false;
        }

        // 要数组：只有本身是数组才算
        if (typeof(T) == typeof(JsonArray))
        {
            if (node is JsonArray array)
            {
                value = (T)(object)array;
                return true;
            }

            return false;
        }

        // 余下的目标都是标量：数组与对象转不成
        if (node is not JsonValue scalar)
        {
            return false;
        }

        // 任何标量都有文本形式，不会失败
        if (typeof(T) == typeof(string))
        {
            value = (T)(object)AsString(scalar);
            return true;
        }

        // 布尔：也接受写成 true / false 的字符串
        if (typeof(T) == typeof(bool))
        {
            if (TryBool(scalar, out var b))
            {
                value = (T)(object)b;
                return true;
            }

            return false;
        }

        // 数字：统一先读成 decimal，再窄化到目标类型
        if (typeof(T) == typeof(decimal) || typeof(T) == typeof(double) || typeof(T) == typeof(float) || typeof(T) == typeof(int) || typeof(T) == typeof(long))
        {
            // 不是数字，或超出 decimal 的范围
            if (!TryDecimal(scalar, out var number))
            {
                return false;
            }

            if (typeof(T) == typeof(decimal))
            {
                value = (T)(object)number;
            }
            else if (typeof(T) == typeof(double))
            {
                value = (T)(object)(double)number;
            }
            else if (typeof(T) == typeof(float))
            {
                value = (T)(object)(float)number;
            }
            else if (typeof(T) == typeof(int))
            {
                // 超出 int 的范围；在范围内的小数部分直接截掉
                if (number is < int.MinValue or > int.MaxValue)
                {
                    return false;
                }

                value = (T)(object)(int)number;
            }
            else
            {
                // 超出 long 的范围；在范围内的小数部分直接截掉
                if (number is < long.MinValue or > long.MaxValue)
                {
                    return false;
                }

                value = (T)(object)(long)number;
            }

            return true;
        }

        // 时间：只认字符串，按时间文本的文法读
        if (typeof(T) == typeof(DateTimeOffset))
        {
            if (WorkflowTimeText.TryRead(scalar, out var when))
            {
                value = (T)(object)when;
                return true;
            }

            return false;
        }

        // 同一条文法，取 UTC 的 DateTime
        if (typeof(T) == typeof(DateTime))
        {
            if (WorkflowTimeText.TryRead(scalar, out var when))
            {
                value = (T)(object)when.UtcDateTime;
                return true;
            }

            return false;
        }

        var text = AsString(scalar);

        // 时长：数字按秒，否则按 .NET 的时长写法（如 00:05:00）
        if (typeof(T) == typeof(TimeSpan))
        {
            if (TryDecimal(scalar, out var seconds))
            {
                // 秒数大到 TimeSpan 装不下：不是一个可用的时长
                if (Math.Abs((double)seconds) >= TimeSpan.MaxValue.TotalSeconds)
                {
                    return false;
                }

                value = (T)(object)TimeSpan.FromSeconds((double)seconds);
                return true;
            }

            // 不是数字：按不随区域的时长写法再试一次
            if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span))
            {
                value = (T)(object)span;
                return true;
            }

            return false;
        }

        // GUID：.NET 认得的各种写法都接受
        if (typeof(T) == typeof(Guid))
        {
            if (Guid.TryParse(text, out var guid))
            {
                value = (T)(object)guid;
                return true;
            }

            return false;
        }

        // 枚举：名字或数字，见 TryEnum
        if (typeof(T).IsEnum)
        {
            return TryEnum(scalar, text, out value);
        }

        // 不支持的目标类型
        return false;
    }

    /// <summary>
    /// 转成 <typeparamref name="T"/>，转不成返回 <paramref name="fallback"/>
    /// </summary>
    /// <typeparam name="T">目标类型</typeparam>
    /// <param name="node">JSON 值</param>
    /// <param name="fallback">转不成时返回的值</param>
    /// <returns>转换结果，或 <paramref name="fallback"/></returns>
    public static T? ConvertOr<T>(JsonNode? node, T? fallback) => TryConvert<T>(node, out var value) ? value : fallback;

    /// <summary>
    /// 转成字符串列表
    /// </summary>
    /// <remarks>
    /// 数组逐项转字符串（跳过 null），字符串按逗号拆分并裁剪，其他标量单元素；<see langword="null"/> 为空列表
    /// </remarks>
    /// <param name="node">JSON 值；为 <see langword="null"/> 时得到空列表</param>
    /// <returns>字符串列表；没有为空列表</returns>
    public static IReadOnlyList<string> ToStringList(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return [];
            case JsonArray array:
                var items = new List<string>(array.Count);
                // 逐项取文本，次序不变
                foreach (var item in array)
                {
                    // 空项与嵌套的数组、对象跳过
                    if (item is JsonValue scalar)
                    {
                        items.Add(AsString(scalar));
                    }
                }

                return items;
            case JsonValue value:
                // 单个标量：按逗号拆开，空段丢掉；没有逗号就是一个元素
                var text = AsString(value);
                return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            default:
                // 对象没有列表含义，按空列表处理
                return [];
        }
    }

    /// <summary>
    /// 标量的字符串形式：字符串原文，数字的规范文本，布尔 <c>true</c> / <c>false</c>
    /// </summary>
    /// <remarks>
    /// 数字的规范文本只取决于数值（RFC-0021「表达式」的「数字」，ADR-0287）：不用指数，小数部分不带结尾的零，<c>1.50</c> 写成 <c>1.5</c>、<c>3.0</c> 写成 <c>3</c>；超出数字范围的 JSON 数字照 JSON 里的原文。由 CLR 类型构造的值（<see cref="DateTimeOffset"/>、<see cref="Guid"/> 等）按它的 JSON 形式，与过一遍存储之后读到的文本相同
    /// </remarks>
    /// <param name="value">标量</param>
    /// <returns>文本形式，不会是 <see langword="null"/></returns>
    public static string AsString(JsonValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        // 本来就是字符串：原文返回
        if (value.TryGetValue<string>(out var text))
        {
            return text;
        }

        switch (value.GetValueKind())
        {
            case JsonValueKind.True:
                return "true";
            case JsonValueKind.False:
                return "false";
            case JsonValueKind.Number:
                return TryDecimal(value, out var number) ? WorkflowNumberText.Format(number) : value.ToJsonString();
            case JsonValueKind.String:
                // 不是字符串的 CLR 值写成 JSON 是字符串：取转义还原之后的内容，不带引号也不带 \uXXXX
                using (var document = JsonDocument.Parse(value.ToJsonString()))
                {
                    return document.RootElement.GetString() ?? string.Empty;
                }

            default:
                return value.ToJsonString();
        }
    }

    /// <summary>
    /// 按条件判断的规则看一个 JSON 值是否为真
    /// </summary>
    /// <remarks>
    /// 布尔按值，数字非零为真，数组与对象非空为真，<see langword="null"/> 为假；字符串先按布尔、再按数字读，<c>"false"</c> 与 <c>"0"</c> 因此为假，其余字符串非空为真
    /// </remarks>
    /// <param name="node">JSON 值</param>
    /// <returns>视为真时为真</returns>
    public static bool IsTruthy(JsonNode? node) => node switch
    {
        null => false,
        JsonArray array => array.Count > 0,
        JsonObject obj => obj.Count > 0,
        // 写成 true / false 的字符串也按布尔判
        JsonValue value when TryBool(value, out var flag) => flag,
        // 写成数字的字符串也按数值判，文本 0 因此为假
        JsonValue value when TryDecimal(value, out var number) => number != 0,
        // 其余的字符串等标量：有内容就是真
        JsonValue value => AsString(value).Length > 0,
        _ => false,
    };

    /// <summary>
    /// 标量转 decimal：数字按数值，字符串按数字文本的文法读
    /// </summary>
    /// <remarks>
    /// 规则见 RFC-0021「表达式」的「数字」（ADR-0287）：数字文本是可选的首尾空白（U+0009–U+000D 与空格）、可选的符号、ASCII 数字（可带小数点）与可选的指数，按整串匹配；数值放不下 96 位整数（绝对值超过 79228162514264337593543950335）返回 <see langword="false"/>，比 10^(-28) 更细的部分按一半取偶舍入。JSON 里的数字按它的原文读，由 CLR 的 <see cref="double"/>、<see cref="float"/> 等构造的数字按它的 JSON 形式读，与过一遍存储之后的值相同
    /// </remarks>
    /// <param name="value">标量</param>
    /// <param name="number">读出的数字；读不出时为 0</param>
    /// <returns>读出数字为真</returns>
    public static bool TryDecimal(JsonValue value, out decimal number)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.TryGetValue<JsonElement>(out var element))
        {
            // 从 JSON 文本读来的值：数字与字符串都按原文过同一条文法，不经平台的数字解析
            switch (element.ValueKind)
            {
                case JsonValueKind.Number:
                    return TryNumberToken(JsonMarshal.GetRawUtf8Value(element), out number);
                case JsonValueKind.String:
                    return WorkflowNumberText.TryParse(element.GetString(), out number);
                default:
                    number = 0;
                    return false;
            }
        }

        // 由 CLR 构造的 decimal、int、long：直接取，没有精度损失
        if (value.TryGetValue<decimal>(out number))
        {
            return true;
        }

        if (value.TryGetValue<int>(out var i))
        {
            number = i;
            return true;
        }

        if (value.TryGetValue<long>(out var l))
        {
            number = l;
            return true;
        }

        // 由 CLR 构造的字符串：按数字文本的文法读
        if (value.TryGetValue<string>(out var text))
        {
            return WorkflowNumberText.TryParse(text, out number);
        }

        if ((value.TryGetValue<double>(out var d) && !double.IsFinite(d)) || (value.TryGetValue<float>(out var f) && !float.IsFinite(f)))
        {
            // 非数与无穷写不成 JSON
            number = 0;
            return false;
        }

        if (value.GetValueKind() == JsonValueKind.Number)
        {
            // 其余 CLR 类型的数字（double、float、short、ulong 等）按它的 JSON 形式：存储写下去再读回来就是这段文本
            return WorkflowNumberText.TryParse(value.ToJsonString(), out number);
        }

        // 布尔等其他标量不是数字
        number = 0;
        return false;
    }

    /// <summary>
    /// 按名字取对象的成员，名字区分大小写
    /// </summary>
    /// <remarks>
    /// <see cref="JsonObject"/> 区不区分大小写取决于它是怎样造出来的：按 Web 缺省选项反序列化出来的不区分，写进存储再读回来的区分。表达式里成员名一律按序数比较（RFC-0021「表达式」，ADR-0287）：不区分大小写的对象找到的成员名与要找的不是同一个字符串时当作没有，同一个对象过不过存储结果相同
    /// </remarks>
    /// <param name="obj">要查的对象</param>
    /// <param name="name">成员名，区分大小写</param>
    /// <param name="value">成员的值；没有该成员时为 <see langword="null"/></param>
    /// <returns>有大小写完全相同的成员为真，值为 null 也算有</returns>
    internal static bool TryMember(JsonObject obj, string name, out JsonNode? value)
    {
        // 找到的成员名还要逐字相同：对象本身可能不区分大小写
        if (obj.TryGetPropertyValue(name, out value, out var index) && string.Equals(obj.GetAt(index).Key, name, StringComparison.Ordinal))
        {
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// 读 JSON 文本里的一个数字
    /// </summary>
    /// <remarks>
    /// JSON 的数字只有 ASCII 字符，逐字节放宽成字符再过数字文本的文法；短的不分配
    /// </remarks>
    /// <param name="utf8">数字在 JSON 文本里的原始字节</param>
    /// <param name="number">读出的数字；读不出时为 0</param>
    /// <returns>读出数字为真</returns>
    private static bool TryNumberToken(ReadOnlySpan<byte> utf8, out decimal number)
    {
        Span<char> text = utf8.Length <= 128 ? stackalloc char[utf8.Length] : new char[utf8.Length];
        for (var index = 0; index < utf8.Length; index++)
        {
            text[index] = (char)utf8[index];
        }

        return WorkflowNumberText.TryParse(text, out number);
    }

    /// <summary>
    /// 标量转布尔：布尔直接取，字符串 <c>true</c> / <c>false</c>（不区分大小写）
    /// </summary>
    /// <param name="value">标量</param>
    /// <param name="flag">读出的布尔；读不出时为 <see langword="false"/></param>
    /// <returns>读出布尔为真</returns>
    public static bool TryBool(JsonValue value, out bool flag)
    {
        ArgumentNullException.ThrowIfNull(value);
        // 由 CLR 构造的布尔，或 JSON 的 true / false
        if (value.TryGetValue<bool>(out flag))
        {
            return true;
        }

        // 从 JSON 文本读来的布尔
        if (value.TryGetValue<JsonElement>(out var element) && element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            flag = element.GetBoolean();
            return true;
        }

        // 写成 true / false 的字符串，大小写不限
        if (value.TryGetValue<string>(out var text) && bool.TryParse(text, out flag))
        {
            return true;
        }

        flag = false;
        return false;
    }

    /// <summary>
    /// 标量转枚举：按名字（不区分大小写）或数字
    /// </summary>
    /// <typeparam name="T">枚举类型</typeparam>
    /// <param name="scalar">标量</param>
    /// <param name="text">标量的文本形式</param>
    /// <param name="value">枚举值；转不成时为缺省值</param>
    /// <returns>是已定义的成员为真</returns>
    private static bool TryEnum<T>(JsonValue scalar, string text, out T? value)
    {
        value = default;
        // JSON 的数字走这里；字符串（含数字文本）在下面交给 Enum.TryParse
        if (TryDecimal(scalar, out var number) && !scalar.TryGetValue<string>(out _))
        {
            // 超出 int 的范围，不会是已定义的成员
            if (number is < int.MinValue or > int.MaxValue)
            {
                return false;
            }

            // 数字形式：按底层整数值转换（框架的枚举都是 int 底层）
            if (Enum.TryParse(typeof(T), ((int)number).ToString(CultureInfo.InvariantCulture), ignoreCase: true, out var parsed) && Enum.IsDefined(typeof(T), parsed))
            {
                value = (T)parsed;
                return true;
            }

            return false;
        }

        // 按名字转换；没有定义的名字或数值不接受
        if (Enum.TryParse(typeof(T), text, ignoreCase: true, out var named) && Enum.IsDefined(typeof(T), named))
        {
            value = (T)named;
            return true;
        }

        return false;
    }
}
