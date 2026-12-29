// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace XiHan.Framework.Primitives.Manifests;

/// <summary>
/// 节点角色名的文法
/// </summary>
/// <remarks>
/// 小写字母开头，其余是小写字母、数字与连字符，不超过 <see cref="MaxLength"/> 个字符（RFC-0002「节点角色」）。清单的 <see cref="Manifest.NodeRoles"/>、内核读清单时的形状检查与节点配置 <c>XiHan:Hosting:Roles</c> 共用这一处（ADR-0370）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static partial class NodeRoleName
{
    /// <summary>
    /// 角色名的最大长度
    /// </summary>
    public const int MaxLength = 64;

    /// <summary>
    /// 是否合文法
    /// </summary>
    /// <param name="value">节点角色名</param>
    /// <returns>合文法且不超长时为真</returns>
    public static bool IsValid([NotNullWhen(true)] string? value) => value is { Length: <= MaxLength } && Pattern().IsMatch(value);

    /// <summary>
    /// 角色名的文法
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[a-z][a-z0-9-]*\\z")]
    private static partial Regex Pattern();
}
