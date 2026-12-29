// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Security;

/// <summary>
/// 权限定义
/// </summary>
/// <remarks>
/// 权限码与说明。权限码小写、点分、至少两段，每段以小写字母开头，可含数字与连字符，如 <c>orders.read</c>；要带领域前缀时写成 <c>sales.orders.read</c>（RFC-0008「授权」第 2 条）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial record PermissionDefinition
{
    /// <summary>
    /// 创建权限定义
    /// </summary>
    /// <remarks>
    /// <c>description</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="code">权限码：小写、点分隔、至少两段</param>
    /// <param name="displayName">显示名</param>
    public PermissionDefinition(string code, string displayName)
        : this(code, displayName, null)
    {
    }

    /// <summary>
    /// 创建权限定义
    /// </summary>
    /// <param name="code">权限码：小写、点分隔、至少两段</param>
    /// <param name="displayName">显示名</param>
    /// <param name="description">说明；没有时为 <see langword="null"/></param>
    public PermissionDefinition(string code, string displayName, string? description)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        // 权限码不合文法：创建时就拒绝，不留到授权判定
        if (!IsValidCode(code))
        {
            throw new ArgumentException($"Permission code '{code}' must be a lowercase dot-separated identifier with at least two segments.", nameof(code));
        }

        Code = code;
        DisplayName = displayName;
        Description = description;
    }

    /// <summary>
    /// 权限码
    /// </summary>
    public string Code { get; }

    /// <summary>
    /// 显示名
    /// </summary>
    public string DisplayName { get; }

    /// <summary>
    /// 说明
    /// </summary>
    public string? Description { get; }

    /// <summary>
    /// 权限码是否合文法
    /// </summary>
    /// <remarks>
    /// 插件清单 <c>contributes.permissions</c> 的每一项由清单读取器按它核对（宿主要替插件登记这些码，ADR-0080）
    /// </remarks>
    /// <param name="code">权限码</param>
    /// <returns>合文法为真，<see langword="null"/> 为假</returns>
    internal static bool IsValidCode(string? code) => code is not null && CodePattern().IsMatch(code);

    /// <summary>
    /// 权限码格式的正则：至少两段、点分隔、每段小写字母开头并允许数字与连字符
    /// </summary>
    /// <returns>编译期生成的正则</returns>
    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z][a-z0-9-]*)+\\z")]
    private static partial Regex CodePattern();
}
