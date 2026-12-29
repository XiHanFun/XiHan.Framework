// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace XiHan.Framework.Cli.Migration;

/// <summary>
/// 留给人的标记
/// </summary>
/// <remarks>
/// <c>// xihan-migrate(&lt;规则&gt;): &lt;说明&gt;</c>，插在节点前的独立一行，沿用节点缩进；同一节点同一规则只插一次
/// </remarks>
internal static class Markers
{
    /// <summary>
    /// 标记前缀
    /// </summary>
    public const string Prefix = "xihan-migrate";

    /// <summary>
    /// 节点前是否已有该规则、该文案的标记
    /// </summary>
    /// <param name="node">要检查的节点</param>
    /// <param name="rule">规则编号</param>
    /// <param name="message">标记文案</param>
    /// <returns>已有相同的标记时为真</returns>
    public static bool Has(SyntaxNode node, string rule, string message)
        => node.GetLeadingTrivia().Any(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && trivia.ToString() == Line(rule, message));

    /// <summary>
    /// 标记正文
    /// </summary>
    /// <remarks>
    /// 不带注释前缀；XML 注释里用
    /// </remarks>
    /// <param name="rule">规则编号</param>
    /// <param name="message">标记文案</param>
    /// <returns>不带注释前缀的标记文本</returns>
    public static string Text(string rule, string message) => $"{Prefix}({rule}): {message}";

    /// <summary>
    /// 标记行文本（C# 单行注释）
    /// </summary>
    /// <param name="rule">规则编号</param>
    /// <param name="message">标记文案</param>
    /// <returns>带 <c>//</c> 前缀的一行文本</returns>
    public static string Line(string rule, string message) => "// " + Text(rule, message);

    /// <summary>
    /// 在节点前插入标记
    /// </summary>
    /// <remarks>
    /// 已有同规则同文案的标记时原样返回
    /// </remarks>
    /// <typeparam name="TNode">节点类型</typeparam>
    /// <param name="node">要标记的节点</param>
    /// <param name="rule">规则编号</param>
    /// <param name="message">标记文案</param>
    /// <param name="newLine">文件使用的换行符</param>
    /// <returns>前面带上标记的节点；已有相同标记时为原节点</returns>
    public static TNode With<TNode>(TNode node, string rule, string message, string newLine)
        where TNode : SyntaxNode
    {
        // 再跑一遍迁移时标记已在，不重复插入
        if (Has(node, rule, message))
        {
            return node;
        }

        var leading = node.GetLeadingTrivia().ToList();
        // 缩进取前导 trivia 末尾的空白；标记插在这段缩进之前，缩进继续服务节点本身
        var indent = leading.Count > 0 && leading[^1].IsKind(SyntaxKind.WhitespaceTrivia) ? leading[^1].ToString() : string.Empty;
        var at = indent.Length > 0 ? leading.Count - 1 : leading.Count;
        leading.InsertRange(at,
        [
            SyntaxFactory.Whitespace(indent),
            SyntaxFactory.Comment(Line(rule, message)),
            SyntaxFactory.EndOfLine(newLine),
        ]);
        return node.WithLeadingTrivia(SyntaxFactory.TriviaList(leading));
    }
}
