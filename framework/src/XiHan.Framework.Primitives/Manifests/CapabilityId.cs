// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace XiHan.Framework.Primitives.Manifests;

/// <summary>
/// 能力 ID 格式
/// </summary>
/// <remarks>
/// <c>&lt;领域小写&gt;.&lt;能力&gt;</c>，例如 <c>persistence.relational</c>。见 <c>spec/conventions/capability-ids.md</c>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static partial class CapabilityId
{
    /// <summary>
    /// 是否符合格式
    /// </summary>
    /// <param name="id">能力 ID</param>
    /// <returns>格式正确时为真</returns>
    public static bool IsValid(string? id) => id is not null && Pattern().IsMatch(id);

    /// <summary>
    /// 校验格式，不合法时抛出 <see cref="ArgumentException"/>
    /// </summary>
    /// <param name="id">能力 ID</param>
    /// <param name="paramName">异常里报告的参数名，由编译器填入</param>
    /// <returns>原样的能力 ID，便于在初始化表达式里使用</returns>
    public static string Validate(string id, [CallerArgumentExpression(nameof(id))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(id, paramName);
        if (!Pattern().IsMatch(id))
        {
            throw new ArgumentException($"Capability ID '{id}' does not match the '<domain>.<capability>' format.", paramName);
        }

        return id;
    }

    /// <summary>
    /// 取领域段，例如 <c>persistence.relational</c> 的 <c>persistence</c>
    /// </summary>
    /// <param name="id">能力 ID，格式不合法时抛出</param>
    /// <returns>领域段</returns>
    public static string DomainOf(string id)
    {
        Validate(id);
        return id[..id.IndexOf('.', StringComparison.Ordinal)];
    }

    /// <summary>
    /// 能力 ID 格式的正则：小写领域段，点，小写字母开头的能力段（允许数字与连字符）
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[a-z][a-z0-9]*\\.[a-z][a-z0-9-]*\\z")]
    private static partial Regex Pattern();
}
