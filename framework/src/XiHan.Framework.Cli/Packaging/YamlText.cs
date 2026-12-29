// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 极简 YAML 拼接
/// </summary>
/// <remarks>
/// 按缩进写行，标量按需加引号，多行文本用块标量。生成的清单只用映射、序列与标量三种结构
/// </remarks>
internal sealed class YamlText
{
    /// <summary>
    /// 不加引号会被读成布尔、空值、无穷或非数的单词，不分大小写
    /// </summary>
    /// <remarks>
    /// 取 YAML 1.1 与 1.2 的并集：Compose 与 kubectl 的解析器都还认 1.1 的写法
    /// </remarks>
    private static readonly string[] _reservedWords = ["true", "false", "yes", "no", "on", "off", "y", "n", "null", ".inf", ".nan"];

    /// <summary>
    /// 缓冲
    /// </summary>
    private readonly StringBuilder _builder = new();

    /// <summary>
    /// 写一行，前面补 <paramref name="indent"/> 个空格
    /// </summary>
    /// <param name="indent">缩进的空格数</param>
    /// <param name="text">行的内容，原样写出</param>
    /// <returns>本对象，供继续拼接</returns>
    public YamlText Line(int indent, string text)
    {
        _builder.Append(' ', indent).Append(text).Append('\n');
        return this;
    }

    /// <summary>
    /// 写 <c>key: value</c>，值按需加引号
    /// </summary>
    /// <param name="indent">缩进的空格数</param>
    /// <param name="key">键，原样写出</param>
    /// <param name="value">文本值</param>
    /// <returns>本对象，供继续拼接</returns>
    public YamlText Pair(int indent, string key, string value) => Line(indent, key + ": " + Scalar(value));

    /// <summary>
    /// 写 <c>key: 数字</c>
    /// </summary>
    /// <param name="indent">缩进的空格数</param>
    /// <param name="key">键，原样写出</param>
    /// <param name="value">整数值</param>
    /// <returns>本对象，供继续拼接</returns>
    public YamlText Pair(int indent, string key, int value) => Line(indent, key + ": " + value.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// 写 <c>key: 布尔</c>
    /// </summary>
    /// <param name="indent">缩进的空格数</param>
    /// <param name="key">键，原样写出</param>
    /// <param name="value">布尔值</param>
    /// <returns>本对象，供继续拼接</returns>
    public YamlText Pair(int indent, string key, bool value) => Line(indent, key + ": " + (value ? "true" : "false"));

    /// <summary>
    /// 写块标量 <c>key: |</c> 与缩进后的多行内容
    /// </summary>
    /// <param name="indent">键的缩进空格数，内容再多缩进两个</param>
    /// <param name="key">键，原样写出</param>
    /// <param name="content">多行内容，末尾的换行会去掉</param>
    /// <returns>本对象，供继续拼接</returns>
    public YamlText Block(int indent, string key, string content)
    {
        // 内容第一个非空行以空格开头时写明缩进：解析器默认拿这一行定缩进，会把它自己的空格也算进去
        Line(indent, key + (content.AsSpan().TrimStart("\r\n").StartsWith(' ') ? ": |2" : ": |"));
        // 换行统一成 LF，逐行补上缩进
        foreach (var line in content.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n'))
        {
            _builder.Append(' ', indent + 2).Append(line).Append('\n');
        }

        return this;
    }

    /// <summary>
    /// 空行
    /// </summary>
    /// <returns>本对象，供继续拼接</returns>
    public YamlText Blank()
    {
        _builder.Append('\n');
        return this;
    }

    /// <inheritdoc />
    public override string ToString() => _builder.ToString();

    /// <summary>
    /// 标量文本：字母数字与 URL、镜像名常见的安全符号直接写，其余加双引号并转义
    /// </summary>
    /// <param name="value">文本值</param>
    /// <returns>可以直接写在 YAML 里的标量</returns>
    public static string Scalar(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        // 看起来像数字、日期、布尔、空值，或含 YAML 特殊字符、": " 序列的都加引号，避免被重新解释
        var plain = value.Length > 0
            && (char.IsAsciiLetterOrDigit(value[0]) || value[0] is '/' or '.')
            && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':' or '@' or '=')
            && !LooksNumeric(value)
            && !value.Contains(": ", StringComparison.Ordinal)
            && !value.EndsWith(':')
            && !_reservedWords.Contains(value, StringComparer.OrdinalIgnoreCase);
        return plain ? value : Quoted(value);
    }

    /// <summary>
    /// 文本是否可能被读成数字或日期
    /// </summary>
    /// <remarks>
    /// 宁可多加引号：以数字或小数点开头，且只由各种数字与日期写法用到的字符组成就算，含六十进制 <c>8080:8080</c>、科学计数 <c>1e5</c>、十六进制与 ISO 日期
    /// </remarks>
    /// <param name="value">文本值</param>
    /// <returns>可能被读成数字或日期为真</returns>
    private static bool LooksNumeric(string value)
        => value.Length > 0
            && (char.IsAsciiDigit(value[0]) || value[0] == '.')
            && value.Any(char.IsAsciiDigit)
            && value.All(static c => char.IsAsciiHexDigit(c) || c is '.' or ':' or '-' or '_' or 'x' or 'X' or 'o' or 'O' or 't' or 'T' or 'z' or 'Z');

    /// <summary>
    /// 双引号标量，不能原样出现的字符写成转义
    /// </summary>
    /// <param name="value">文本值</param>
    /// <returns>带双引号的标量，始终只占一行</returns>
    private static string Quoted(string value)
    {
        var builder = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            _ = c switch
            {
                '\\' => builder.Append(@"\\"),
                '"' => builder.Append("\\\""),
                // 换行原样写会被折叠成空格
                '\n' => builder.Append(@"\n"),
                '\r' => builder.Append(@"\r"),
                '\t' => builder.Append(@"\t"),
                // 其余控制字符不允许出现在 YAML 文本里
                < ' ' or (>= '\u007f' and <= '\u009f') => builder.Append(@"\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture)),
                // 行分隔符、段分隔符按换行处理，字节序标记不可见，都写成转义
                '\u2028' or '\u2029' or '\ufeff' => builder.Append(@"\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)),
                _ => builder.Append(c),
            };
        }

        return builder.Append('"').ToString();
    }
}
