// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace XiHan.Framework.Cli.Migration;

/// <summary>
/// 作用于 C# 语法树的规则
/// </summary>
/// <remarks>
/// 解析、改写、回写；语法树没变就不碰文件
/// </remarks>
internal abstract class SyntaxFixer : MigrationFixer
{
    /// <inheritdoc />
    public override bool Handles(MigrationFile file) => file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override string Apply(MigrationFile file, string text, MigrationSession session)
    {
        var root = CSharpSyntaxTree.ParseText(text, path: file.Path).GetCompilationUnitRoot();
        var rewritten = Rewrite(root, file, session);
        return ReferenceEquals(rewritten, root) ? text : rewritten.ToFullString();
    }

    /// <summary>
    /// 改写语法树
    /// </summary>
    /// <remarks>
    /// 没有改动时返回传入的根
    /// </remarks>
    /// <param name="root">当前文本解析出的语法树</param>
    /// <param name="file">正在改写的文件</param>
    /// <param name="session">本次迁移的共享状态</param>
    /// <returns>改写后的语法树；没有改动时为 <paramref name="root"/> 本身</returns>
    protected abstract CompilationUnitSyntax Rewrite(CompilationUnitSyntax root, MigrationFile file, MigrationSession session);

    /// <summary>
    /// 节点起始位置的 1 起行号
    /// </summary>
    /// <param name="node">语法树里的节点</param>
    /// <returns>1 起的行号</returns>
    protected static int LineOf(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    /// <summary>
    /// 补上缺少的顶层 <c>using</c>
    /// </summary>
    /// <remarks>
    /// 按字典序插入，文件头注释留在第一条上；原来没有 using 时，后面的声明前空一行
    /// </remarks>
    /// <param name="root">要补 using 的语法树</param>
    /// <param name="namespaces">需要的命名空间</param>
    /// <param name="newLine">文件使用的换行符</param>
    /// <returns>补齐后的语法树；一个都不缺时为 <paramref name="root"/> 本身</returns>
    protected static CompilationUnitSyntax WithUsings(CompilationUnitSyntax root, IEnumerable<string> namespaces, string newLine)
    {
        ArgumentNullException.ThrowIfNull(root);
        var existing = root.Usings.Select(static u => u.Name?.ToString()).ToHashSet(StringComparer.Ordinal);
        var missing = namespaces.Where(ns => !existing.Contains(ns)).Distinct(StringComparer.Ordinal).OrderBy(static ns => ns, StringComparer.Ordinal).ToList();
        // 需要的都已经有了
        if (missing.Count == 0)
        {
            return root;
        }

        var first = root.GetFirstToken();
        var header = first.LeadingTrivia;
        var usings = root.Usings.ToList();
        if (usings.Count > 0)
        {
            // 头注释先从第一条 using 上摘下来，排好序后挂回新的第一条
            usings[0] = usings[0].WithLeadingTrivia(SyntaxFactory.TriviaList());
        }
        else
        {
            // 原来没有 using：头注释从第一个声明上摘下来，换成一个空行
            root = root.ReplaceToken(first, first.WithLeadingTrivia(SyntaxFactory.EndOfLine(newLine)));
        }

        // 逐个按字典序插到合适的位置，其余 using 的先后不动
        foreach (var ns in missing)
        {
            var directive = SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(ns).WithLeadingTrivia(SyntaxFactory.Space)).WithTrailingTrivia(SyntaxFactory.EndOfLine(newLine));
            // 别名与 static 的 using 不参与比较；没有比它大的就放到最后
            var index = usings.FindIndex(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && string.CompareOrdinal(u.Name?.ToString(), ns) > 0);
            usings.Insert(index < 0 ? usings.Count : index, directive);
        }

        // 头注释挂回排好后的第一条
        usings[0] = usings[0].WithLeadingTrivia(header);
        return root.WithUsings(SyntaxFactory.List(usings));
    }
}
