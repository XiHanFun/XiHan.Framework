// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;

namespace XiHan.Framework.Architecture.Tests.Model;

/// <summary>
/// 规范的能力 ID 登记表
/// </summary>
/// <remarks>
/// 从 <c>spec/conventions/capability-ids.md</c> 读取。一行可以登记几个 ID；含义一栏写了「保留，尚无实现」的是保留项，一行几个 ID 而只保留其中一个时，标注写成「（`&lt;ID&gt;` 保留，尚无实现）」
/// </remarks>
internal static partial class CapabilityRegistry
{
    /// <summary>
    /// 登记表的路径，相对规范根目录
    /// </summary>
    public const string Document = "conventions/capability-ids.md";

    /// <summary>
    /// 含义一栏里保留项的标注
    /// </summary>
    private const string ReservedMark = "保留，尚无实现";

    /// <summary>
    /// 「已登记的能力」一节的全部 ID，按出现的顺序，保留重复
    /// </summary>
    public static IReadOnlyList<string> Registered { get; } = [.. Rows("已登记的能力").SelectMany(static row => row.Ids)];

    /// <summary>
    /// 「已登记的能力」一节里标了保留的 ID
    /// </summary>
    public static IReadOnlyList<string> Marked { get; } = [.. Rows("已登记的能力").SelectMany(static row => MarkedIn(row.Ids, row.Meaning))];

    /// <summary>
    /// 「保留、尚无实现的能力」一节列出的 ID
    /// </summary>
    public static IReadOnlyList<string> Reserved { get; } = [.. Rows("保留、尚无实现的能力").SelectMany(static row => row.Ids)];

    /// <summary>
    /// 一行里标了保留的 ID
    /// </summary>
    /// <param name="ids">这一行登记的 ID</param>
    /// <param name="meaning">含义一栏</param>
    /// <returns>标注点了名的只算点到的，没点名时整行都是；没有标注为空</returns>
    private static IReadOnlyList<string> MarkedIn(IReadOnlyList<string> ids, string meaning)
    {
        if (!meaning.Contains(ReservedMark, StringComparison.Ordinal))
        {
            return [];
        }

        var named = ids.Where(id => meaning.Contains($"`{id}` 保留", StringComparison.Ordinal)).ToList();
        return named.Count == 0 ? ids : named;
    }

    /// <summary>
    /// 读出一节里表格的数据行
    /// </summary>
    /// <param name="section">二级标题的文字</param>
    /// <returns>每行首列反引号括起的 ID 与第二列的含义</returns>
    private static List<(IReadOnlyList<string> Ids, string Meaning)> Rows(string section)
    {
        var rows = new List<(IReadOnlyList<string> Ids, string Meaning)>();
        var inside = false;
        foreach (var line in File.ReadAllLines(SpecDocuments.PathOf(Document)))
        {
            // 遇到下一个二级标题就换节
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inside = string.Equals(line[3..].Trim(), section, StringComparison.Ordinal);
                continue;
            }

            // 数据行以反引号开头，表头与分隔行不是
            var cells = line.Split('|');
            if (inside && line.StartsWith("| `", StringComparison.Ordinal) && cells.Length >= 4)
            {
                rows.Add(([.. Backticked().Matches(cells[1]).Select(static m => m.Groups["text"].Value)], cells[2]));
            }
        }

        return rows;
    }

    /// <summary>
    /// 反引号括起的一项
    /// </summary>
    [GeneratedRegex("`(?<text>[^`]+)`")]
    private static partial Regex Backticked();
}
