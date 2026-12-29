// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;

namespace XiHan.Framework.Architecture.Tests.Model;

/// <summary>
/// 规范的错误码登记表
/// </summary>
/// <remarks>
/// 从 <c>spec/conventions/error-codes.md</c> 读取，按二级标题分成已登记与已撤销两部分；「规则」等其他节里出现的码不算登记
/// </remarks>
internal static partial class ErrorCodeRegistry
{
    /// <summary>
    /// 登记表的路径，相对规范根目录
    /// </summary>
    public const string Document = "conventions/error-codes.md";

    /// <summary>
    /// 「已登记的框架错误码」一节的全部错误码，按出现的顺序，保留重复
    /// </summary>
    public static IReadOnlyList<string> Registered { get; } = Load("已登记的框架错误码");

    /// <summary>
    /// 「已撤销的错误码」一节的全部错误码，按出现的顺序，保留重复
    /// </summary>
    /// <remarks>
    /// 撤销的码不再由任何路径产生，序号也不复用
    /// </remarks>
    public static IReadOnlyList<string> Retired { get; } = Load("已撤销的错误码");

    /// <summary>
    /// 归登记表管的错误码域：术语表里的全部错误码域
    /// </summary>
    /// <remarks>
    /// 域不在其中的是应用自定义的码（示例里的 <c>ORDERS</c> 等）
    /// </remarks>
    public static IReadOnlySet<string> Domains { get; } =
        Vocabulary.Entries.Select(static e => e.ErrorDomain).Where(static d => d is not ("" or "—")).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// 取错误码的域
    /// </summary>
    /// <param name="code">合文法的错误码</param>
    /// <returns>第一个下划线之前的部分</returns>
    public static string DomainOf(string code) => code[..code.IndexOf('_', StringComparison.Ordinal)];

    /// <summary>
    /// 读出一节里各表行首列的错误码
    /// </summary>
    /// <param name="section">二级标题的文字</param>
    /// <returns>这一节的错误码，按出现的顺序</returns>
    private static List<string> Load(string section)
    {
        var codes = new List<string>();
        var inside = false;
        foreach (var line in File.ReadAllLines(SpecDocuments.PathOf(Document)))
        {
            // 遇到下一个二级标题就换节
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inside = string.Equals(line[3..].Trim(), section, StringComparison.Ordinal);
                continue;
            }

            if (inside && Row().Match(line) is { Success: true } match)
            {
                codes.Add(match.Groups["code"].Value);
            }
        }

        return codes;
    }

    /// <summary>
    /// 登记表的一行：行首单元格是反引号括起的错误码
    /// </summary>
    [GeneratedRegex(@"^\|\s*`(?<code>[A-Z]+_[A-Z]+_[0-9]{3})`\s*\|")]
    private static partial Regex Row();
}
