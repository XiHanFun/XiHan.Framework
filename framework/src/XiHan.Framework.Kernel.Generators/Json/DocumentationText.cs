// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace XiHan.Framework.Kernel.Generators.Json;

/// <summary>
/// 从符号的 XML 文档注释取 Schema 的 <c>description</c>
/// </summary>
/// <remarks>
/// 取 <c>&lt;summary&gt;</c> 或某个 <c>&lt;param&gt;</c> 的纯文本：<c>&lt;see cref&gt;</c> 取最后一段名字，<c>&lt;see langword&gt;</c>、<c>&lt;c&gt;</c>、<c>&lt;paramref&gt;</c>、<c>&lt;typeparamref&gt;</c> 取文本，空白折叠成一个空格
/// 项目没有生成文档注释、符号没有注释或注释不是合法 XML 时为 <see langword="null"/>
/// </remarks>
internal static class DocumentationText
{
    /// <summary>
    /// 符号的 <c>&lt;summary&gt;</c> 文本
    /// </summary>
    /// <param name="symbol">类型或属性等符号</param>
    /// <returns>合并空白后的说明文字；没有注释、没有 <c>summary</c> 或内容为空时为 <see langword="null"/></returns>
    public static string? Summary(ISymbol symbol) => Text(Load(symbol)?.Descendants("summary").FirstOrDefault());

    /// <summary>
    /// 类型上某个 <c>&lt;param&gt;</c> 的文本（位置记录的主构造参数）
    /// </summary>
    /// <param name="type">声明这些参数的类型</param>
    /// <param name="name">参数名，区分大小写</param>
    /// <returns>合并空白后的参数说明；没有对应的 <c>param</c> 或内容为空时为 <see langword="null"/></returns>
    public static string? Parameter(ISymbol type, string name)
        => Text(Load(type)?.Descendants("param").FirstOrDefault(p => string.Equals((string?)p.Attribute("name"), name, StringComparison.Ordinal)));

    /// <summary>
    /// 解析符号的文档注释
    /// </summary>
    /// <remarks>
    /// 没有或不合法时为 <see langword="null"/>
    /// </remarks>
    /// <param name="symbol">要读注释的符号</param>
    /// <returns>注释的根元素；没有注释或 XML 不合法时为 <see langword="null"/></returns>
    private static XElement? Load(ISymbol symbol)
    {
        var xml = symbol.GetDocumentationCommentXml(expandIncludes: false);
        // 编译没有开启文档输出，或这个符号没写注释：没有可用的说明
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }

        try
        {
            return XElement.Parse(xml, LoadOptions.None);
        }
        catch (XmlException)
        {
            // 注释写错时编译器另有警告，这里不让它影响生成
            return null;
        }
    }

    /// <summary>
    /// 元素的纯文本
    /// </summary>
    /// <remarks>
    /// 为空时为 <see langword="null"/>
    /// </remarks>
    /// <param name="element"><c>summary</c> 或 <c>param</c> 元素；为 <see langword="null"/> 表示注释里没有这一段</param>
    /// <returns>连续空白合并后的文字</returns>
    private static string? Text(XElement? element)
    {
        // 注释里没有这一段：Schema 里不写说明
        if (element is null)
        {
            return null;
        }

        // 第一步：把元素里的文字与引用名按出现顺序拼成一段
        var builder = new StringBuilder();
        Append(builder, element);
        // 第二步：合并连续空白，去掉首尾空白，中文之间的换行直接相连
        var collapsed = new StringBuilder(builder.Length);
        var space = false;
        var newline = false;
        foreach (var ch in builder.ToString())
        {
            // 空白先记下不写：开头的空白不算，是否要补空格等遇到下一个非空白字符再定
            if (char.IsWhiteSpace(ch))
            {
                space = collapsed.Length > 0;
                newline |= ch is '\n' or '\r';
                continue;
            }

            // 中文在注释里换行不是词间空格：换行两侧有一侧是中日韩字符或全角标点时直接相连
            if (space && !(newline && (IsWide(collapsed[collapsed.Length - 1]) || IsWide(ch))))
            {
                collapsed.Append(' ');
            }

            space = false;
            newline = false;
            collapsed.Append(ch);
        }

        return collapsed.Length > 0 ? collapsed.ToString() : null;
    }

    /// <summary>
    /// 中日韩字符与全角标点
    /// </summary>
    /// <param name="ch">要判断的字符</param>
    /// <returns>属于中日韩文字、假名、谚文或全角标点的编码区间为真</returns>
    private static bool IsWide(char ch) => ch is (>= '\u2E80' and <= '\u9FFF') or (>= '\uAC00' and <= '\uD7AF') or (>= '\uF900' and <= '\uFAFF') or (>= '\uFF00' and <= '\uFFEF');

    /// <summary>
    /// 把节点的文本追加进去，按标签取引用的名字或文字
    /// </summary>
    /// <param name="builder">输出</param>
    /// <param name="element">要展开的元素</param>
    private static void Append(StringBuilder builder, XElement element)
    {
        // 按子节点的种类分别处理：纯文字照抄，引用类标签取名字，换行类标签当空白，其他标签只取里面的文字
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text:
                    builder.Append(text.Value);
                    break;
                case XElement child when child.Name.LocalName is "see" or "seealso":
                    // <see langword> 取关键字本身，如 null、true
                    if ((string?)child.Attribute("langword") is { } langword)
                    {
                        builder.Append(langword);
                    }
                    else if (!child.IsEmpty)
                    {
                        // 标签里自带显示文字：以文字为准，不看引用目标
                        Append(builder, child);
                    }
                    else if ((string?)child.Attribute("cref") is { } cref)
                    {
                        // 没有显示文字的类型或成员引用：取目标的简短名字
                        builder.Append(NameOf(cref));
                    }
                    else if ((string?)child.Attribute("href") is { } href)
                    {
                        // 外部链接没有文字时只能写出地址
                        builder.Append(href);
                    }

                    break;
                case XElement child when child.Name.LocalName is "paramref" or "typeparamref":
                    builder.Append((string?)child.Attribute("name"));
                    break;
                case XElement child when child.Name.LocalName is "para" or "br":
                    builder.Append(' ');
                    Append(builder, child);
                    builder.Append(' ');
                    break;
                case XElement child:
                    Append(builder, child);
                    break;
                default:
                    // 注释、处理指令等节点不产生文字
                    break;
            }
        }
    }

    /// <summary>
    /// <c>cref</c> 的显示名：去掉 <c>T:</c> 等前缀与参数表，取最后一段，泛型元数去掉
    /// </summary>
    /// <param name="cref">编译器写出的引用标识，如 <c>T:System.String</c>、<c>M:Foo.Bar(System.Int32)</c></param>
    /// <returns>最后一段的简短名字</returns>
    private static string NameOf(string cref)
    {
        // 去掉「T:」「M:」这类两个字符的种类前缀
        var name = cref.Length > 2 && cref[1] == ':' ? cref.Substring(2) : cref;
        var parameters = name.IndexOf('(');
        // 方法引用带参数表，参数类型里也有点号，要先去掉再取最后一段
        if (parameters >= 0)
        {
            name = name.Substring(0, parameters);
        }

        var dot = name.LastIndexOf('.');
        // 有命名空间或外层类型时只留最后一段
        if (dot >= 0)
        {
            name = name.Substring(dot + 1);
        }

        // 泛型引用带反引号与元数（如 List`1），一并去掉
        var arity = name.IndexOf('`');
        return arity >= 0 ? name.Substring(0, arity) : name;
    }
}
