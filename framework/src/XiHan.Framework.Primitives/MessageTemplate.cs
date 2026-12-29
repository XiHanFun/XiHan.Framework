// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace XiHan.Framework.Primitives;

/// <summary>
/// 消息键文法与模板格式化
/// </summary>
/// <remarks>
/// 消息键是专门的代码（如 <c>security.token.subject_missing</c>），各包在 <c>&lt;领域&gt;Messages</c> 常量类里定义，文案只存在于语言文件 <c>Localization/&lt;区域&gt;.json</c>（一种语言一个文件，含默认语言 <c>en-US</c>），由本地化器按调用方区域解析。模板语法：<c>{name}</c>（按名字）或 <c>{0}</c>（按位置）占位符从参数取值，可带 <c>:format</c> 格式说明符，<c>{{</c> 与 <c>}}</c> 是转义。值的文本形式、格式说明符与区域的数字符号都按 RFC-0010 的规则，不交给 .NET 的格式化：只认可移植的 <c>D</c>、<c>X</c>、<c>F</c>、<c>N</c>，区域只改变小数点与分组符，各语言 SDK 写出逐字相同的文本（ADR-0236）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static partial class MessageTemplate
{
    /// <summary>
    /// 消息键的最大长度
    /// </summary>
    public const int MaxKeyLength = 128;

    /// <summary>
    /// 消息键是否合法
    /// </summary>
    /// <remarks>
    /// <c>^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$</c>，首段是领域词的小写形式或应用自定义的小写标识（操作 ID 的资源段把连字符换成下划线后即是，如 <c>tenant_members.list.description</c>）
    /// </remarks>
    /// <param name="key">消息键</param>
    /// <returns>合文法且不超长时为真</returns>
    public static bool IsValidKey([NotNullWhen(true)] string? key)
        => key is not null && key.Length <= MaxKeyLength && KeyPattern().IsMatch(key);

    /// <summary>
    /// 校验消息键
    /// </summary>
    /// <remarks>
    /// 不合法抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="key">消息键</param>
    /// <param name="paramName">异常里报告的参数名，由编译器填入</param>
    /// <returns>原样的消息键，便于在初始化表达式里使用</returns>
    public static string ValidateKey(string key, [CallerArgumentExpression(nameof(key))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(key, paramName ?? nameof(key));
        return IsValidKey(key)
            ? key
            : throw new ArgumentException($"Message key '{key}' is not valid; expected lowercase dot-separated segments such as 'persistence.entity.not_found'.", paramName ?? nameof(key));
    }

    /// <summary>
    /// 消息键的首段（领域）
    /// </summary>
    /// <param name="key">消息键，不合法时抛出</param>
    /// <returns>领域段</returns>
    public static string DomainOf(string key)
    {
        ValidateKey(key);
        return key[..key.IndexOf('.', StringComparison.Ordinal)];
    }

    /// <summary>
    /// 未解析时的开发者可读形式
    /// </summary>
    /// <remarks>
    /// 键后跟参数列表，如 <c>persistence.entity.not_found (entity=Order, id=42)</c>。没有本地化器或目录里没有该键时，<see cref="Error.Message"/> 与本地化器都退回到它，让键与参数在日志里可见
    /// <c>arguments</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="key">消息键</param>
    /// <returns>消息键本身</returns>
    public static string Describe(string key)
        => Describe(key, null);

    /// <summary>
    /// 未解析时的开发者可读形式
    /// </summary>
    /// <remarks>
    /// 键后跟按名字序数排序的参数列表，如 <c>persistence.entity.not_found (entity=Order, id=42)</c>。没有本地化器或目录里没有该键时，<see cref="Error.Message"/> 与本地化器都退回到它，让键与参数在日志里可见
    /// </remarks>
    /// <param name="key">消息键</param>
    /// <param name="arguments">模板参数；可以为 <see langword="null"/></param>
    /// <returns>键与参数的描述</returns>
    public static string Describe(string key, IReadOnlyDictionary<string, object?>? arguments)
    {
        ArgumentNullException.ThrowIfNull(key);
        // 没有参数：只写键
        if (arguments is null || arguments.Count == 0)
        {
            return key;
        }

        var builder = new StringBuilder(key.Length + 16 * arguments.Count).Append(key).Append(" (");
        var first = true;

        // 按名字的序数顺序列出：参数字典的枚举顺序不是契约，无序映射的语言也要写出同样的文本（RFC-0010「模板」，ADR-0235）
        foreach (var (name, value) in arguments.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            if (!first)
            {
                builder.Append(", ");
            }

            first = false;
            builder.Append(name).Append('=').Append(Stringify(value, null, CultureInfo.InvariantCulture));
        }

        return builder.Append(')').ToString();
    }

    /// <summary>
    /// 宽松格式化
    /// </summary>
    /// <remarks>
    /// 缺值的占位符原样保留；<c>provider</c> 为空时用不变文化
    /// <c>provider</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="text">模板文本</param>
    /// <param name="arguments">模板参数；可以为 <see langword="null"/></param>
    /// <returns>格式化后的文本</returns>
    public static string Format(string text, IReadOnlyDictionary<string, object?>? arguments)
        => Format(text, arguments, null);

    /// <summary>
    /// 宽松格式化
    /// </summary>
    /// <remarks>
    /// 缺值的占位符原样保留；<paramref name="provider"/> 是 <see cref="CultureInfo"/> 时按它的名字取规范里的小数点与分组符（表外的区域与空值按不变文化）
    /// </remarks>
    /// <param name="text">模板文本</param>
    /// <param name="arguments">模板参数；可以为 <see langword="null"/></param>
    /// <param name="provider">数字符号的来源；为 <see langword="null"/> 时用不变文化</param>
    /// <returns>格式化后的文本</returns>
    public static string Format(string text, IReadOnlyDictionary<string, object?>? arguments, IFormatProvider? provider)
    {
        ArgumentNullException.ThrowIfNull(text);
        Render(text, arguments, provider ?? CultureInfo.InvariantCulture, strict: false, out var result);
        return result!;
    }

    /// <summary>
    /// 严格格式化：任一占位符缺值返回 <see langword="false"/>，供本地化拒绝半截译文
    /// </summary>
    /// <remarks>
    /// <paramref name="provider"/> 的含义与 <see cref="Format(string, IReadOnlyDictionary{string, object?}?, IFormatProvider?)"/> 相同
    /// </remarks>
    /// <param name="text">模板文本</param>
    /// <param name="arguments">模板参数；可以为 <see langword="null"/></param>
    /// <param name="provider">数字符号的来源；为 <see langword="null"/> 时用不变文化</param>
    /// <param name="result">格式化后的文本；缺值时为 <see langword="null"/></param>
    /// <returns>占位符都有值时为真</returns>
    public static bool TryFormat(string text, IReadOnlyDictionary<string, object?>? arguments, IFormatProvider? provider, [NotNullWhen(true)] out string? result)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Render(text, arguments, provider ?? CultureInfo.InvariantCulture, strict: true, out result);
    }

    /// <summary>
    /// 模板里的占位符名（不含格式说明符），按出现顺序去重
    /// </summary>
    /// <param name="text">模板文本</param>
    /// <returns>占位符名，没有时为空集合</returns>
    public static IReadOnlyList<string> PlaceholdersOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var names = new List<string>();
        var i = 0;
        // 逐段往后读，只关心占位符，字面量跳过
        while (i < text.Length)
        {
            ReadSegment(text, ref i, out var name, out _, out var literal);
            if (literal is null && !names.Contains(name!))
            {
                names.Add(name!);
            }
        }

        return names;
    }

    /// <summary>
    /// 逐段渲染模板
    /// </summary>
    /// <remarks>
    /// 占位符取值并按 <see cref="Stringify"/> 格式化，转义还原为单个花括号
    /// </remarks>
    /// <param name="text">模板文本</param>
    /// <param name="arguments">模板参数；可以为 <see langword="null"/></param>
    /// <param name="provider">数字符号的来源</param>
    /// <param name="strict">占位符缺值时是否整条拒绝</param>
    /// <param name="result">渲染结果；严格模式下缺值时为 <see langword="null"/></param>
    /// <returns>严格模式下任一占位符缺值返回 <see langword="false"/></returns>
    private static bool Render(string text, IReadOnlyDictionary<string, object?>? arguments, IFormatProvider provider, bool strict, out string? result)
    {
        var builder = new StringBuilder(text.Length + 16);
        var i = 0;
        // 逐段处理：字面量照抄，占位符换成参数值的文本
        while (i < text.Length)
        {
            ReadSegment(text, ref i, out var name, out var format, out var literal);
            // 字面量直接写出，不查参数
            if (literal is not null)
            {
                builder.Append(literal);
                continue;
            }

            if (arguments is null || !arguments.TryGetValue(name!, out var value))
            {
                // 缺值：严格模式整条拒绝；宽松模式把占位符原样留在文本里，让遗漏可见而不是悄悄吞掉
                if (strict)
                {
                    result = null;
                    return false;
                }

                builder.Append('{').Append(name).Append(format is null ? string.Empty : ":" + format).Append('}');
                continue;
            }

            builder.Append(Stringify(value, format, provider));
        }

        result = builder.ToString();
        return true;
    }

    /// <summary>
    /// 参数值的文本形式
    /// </summary>
    /// <remarks>
    /// 按 RFC-0010「模板」的值模型、可移植的格式说明符与区域数字符号写出，见 <see cref="MessageValueText"/>（ADR-0236）
    /// </remarks>
    /// <param name="value">参数值</param>
    /// <param name="format">占位符里冒号后的格式说明符；没有时为 <see langword="null"/></param>
    /// <param name="provider">数字符号的来源</param>
    /// <returns>值的文本</returns>
    private static string Stringify(object? value, string? format, IFormatProvider provider)
        => MessageValueText.Format(value, format, provider);

    /// <summary>
    /// 从 <paramref name="index"/> 读取下一段
    /// </summary>
    /// <remarks>
    /// 占位符（<paramref name="name"/> 与可选 <paramref name="format"/>）或字面量（<paramref name="literal"/>，含转义后的单个花括号与普通字符）。没有闭合或名字不合法的花括号按字面量处理；<paramref name="index"/> 读完后前移
    /// </remarks>
    /// <param name="text">模板文本</param>
    /// <param name="index">读取的位置，返回时移到下一段的开头</param>
    /// <param name="name">占位符名；读到字面量时为 <see langword="null"/></param>
    /// <param name="format">占位符的格式说明符；没有时为 <see langword="null"/></param>
    /// <param name="literal">字面量；读到占位符时为 <see langword="null"/></param>
    private static void ReadSegment(string text, ref int index, out string? name, out string? format, out string? literal)
    {
        name = null;
        format = null;
        var c = text[index];

        // "{{" 与 "}}" 是转义的单个花括号
        if ((c == '{' || c == '}') && index + 1 < text.Length && text[index + 1] == c)
        {
            literal = c.ToString();
            index += 2;
            return;
        }

        // 普通字符，或没有配对的右花括号：逐个原样写出
        if (c != '{')
        {
            literal = c.ToString();
            index++;
            return;
        }

        var end = text.IndexOf('}', index + 1);
        if (end < 0)
        {
            // 没有闭合的左花括号按字面量输出
            literal = text[index..];
            index = text.Length;
            return;
        }

        var body = text[(index + 1)..end];
        var separator = body.IndexOf(':', StringComparison.Ordinal);
        var candidate = separator < 0 ? body : body[..separator];
        if (!PlaceholderName().IsMatch(candidate))
        {
            // 花括号里不是合法名字（如 JSON 片段）按字面量输出
            literal = text[index..(end + 1)];
            index = end + 1;
            return;
        }

        // 合法的占位符：冒号之前是名字，之后是格式说明符
        name = candidate;
        format = separator < 0 ? null : body[(separator + 1)..];
        literal = null;
        index = end + 1;
    }

    /// <summary>
    /// 消息键文法：至少两段，每段小写字母开头，可含数字与下划线
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+\\z")]
    private static partial Regex KeyPattern();

    /// <summary>
    /// 占位符名文法：字母开头的字母、数字与下划线（按名字），或纯数字（按位置）
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^([A-Za-z][A-Za-z0-9_]*|[0-9]+)\\z")]
    private static partial Regex PlaceholderName();
}
