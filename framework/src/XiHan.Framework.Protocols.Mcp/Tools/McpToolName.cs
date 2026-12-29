// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Mcp.Tools;

/// <summary>
/// MCP tool 名的文法：字母、数字、下划线与连字符，1 到 64 个字符
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static partial class McpToolName
{
    /// <summary>
    /// 最大长度
    /// </summary>
    public const int MaxLength = 64;

    /// <summary>
    /// 是否合法
    /// </summary>
    /// <param name="name">要判定的名字；可以为 <see langword="null"/></param>
    /// <returns>合法为真</returns>
    public static bool IsValid([NotNullWhen(true)] string? name) => name is not null && Pattern().IsMatch(name);

    /// <summary>
    /// 校验并原样返回
    /// </summary>
    /// <remarks>
    /// 不合法时抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="name">要核对的名字</param>
    /// <param name="paramName">出错时报出的参数名；为 <see langword="null"/> 时用 <c>name</c></param>
    /// <returns>原样返回合法的名字</returns>
    public static string Validate(string name, string? paramName = null)
    {
        if (!IsValid(name))
        {
            throw new ArgumentException($"Tool name '{name}' must match ^[A-Za-z0-9_-]{{1,{MaxLength}}}$.", paramName ?? nameof(name));
        }

        return name;
    }

    /// <summary>
    /// tool 名的匹配
    /// </summary>
    /// <returns>匹配 tool 名的正则</returns>
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}\\z")]
    private static partial Regex Pattern();
}
