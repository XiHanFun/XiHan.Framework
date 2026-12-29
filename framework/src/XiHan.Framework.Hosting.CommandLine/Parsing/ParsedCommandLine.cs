// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.CommandLine.Parsing;

/// <summary>
/// 解析后的命令行：命令名、位置参数与选项（同名选项可重复，值按出现顺序）
/// </summary>
/// <remarks>
/// 成员经初始化器给出，以后加字段只加属性（ADR-0142）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record ParsedCommandLine
{
    /// <summary>
    /// 第一个非选项记号
    /// </summary>
    /// <remarks>
    /// 没有时为 <see langword="null"/>
    /// </remarks>
    public string? Command { get; init; }

    /// <summary>
    /// 命令名之后的位置参数
    /// </summary>
    public required IReadOnlyList<string> Arguments { get; init; }

    /// <summary>
    /// 选项名（不含 <c>--</c>）→ 值
    /// </summary>
    /// <remarks>
    /// 无值的标志记为 <c>true</c>
    /// </remarks>
    public required IReadOnlyDictionary<string, IReadOnlyList<string>> Options { get; init; }

    /// <summary>
    /// 选项的最后一个值
    /// </summary>
    /// <param name="name">选项名，不含 <c>--</c></param>
    /// <returns>最后一次给出的值；没有给出时无值</returns>
    public Maybe<string> Option(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Options.TryGetValue(name, out var values) && values.Count > 0 ? values[^1] : default(Maybe<string>);
    }

    /// <summary>
    /// 选项的全部值
    /// </summary>
    /// <remarks>
    /// 没有时为空
    /// </remarks>
    /// <param name="name">选项名，不含 <c>--</c></param>
    /// <returns>全部值，按出现的顺序</returns>
    public IReadOnlyList<string> OptionValues(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Options.TryGetValue(name, out var values) ? values : [];
    }

    /// <summary>
    /// 是否给出了该选项（含无值的标志）
    /// </summary>
    /// <param name="name">选项名，不含 <c>--</c></param>
    /// <returns>给出了该选项时为真</returns>
    public bool HasOption(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Options.ContainsKey(name);
    }
}
