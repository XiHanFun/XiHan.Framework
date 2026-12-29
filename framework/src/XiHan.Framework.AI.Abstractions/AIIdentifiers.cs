// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions;

/// <summary>
/// AI 子系统的名字文法
/// </summary>
/// <remarks>
/// Provider、提示词与工具名 <c>^[a-z0-9][a-z0-9._-]{0,63}$</c>（工具名另允许大写字母与下划线开头，见 <see cref="IsValidToolName"/>）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static partial class AIIdentifiers
{
    /// <summary>
    /// 名字最大长度
    /// </summary>
    public const int MaxNameLength = 64;

    /// <summary>
    /// Provider 或提示词名是否合法
    /// </summary>
    /// <param name="value">待检查的名字</param>
    /// <returns>合法为真；<see langword="null"/> 或不合文法为假</returns>
    public static bool IsValidName([NotNullWhen(true)] string? value) => value is not null && Name().IsMatch(value);

    /// <summary>
    /// 工具名是否合法：模型 API 接受的 <c>^[A-Za-z0-9_-]{1,64}$</c>
    /// </summary>
    /// <param name="value">待检查的工具名</param>
    /// <returns>合法为真；<see langword="null"/> 或不合文法为假</returns>
    public static bool IsValidToolName([NotNullWhen(true)] string? value) => value is not null && ToolName().IsMatch(value);

    /// <summary>
    /// 校验 Provider 或提示词名，不合法抛 <see cref="ArgumentException"/>
    /// </summary>
    /// <param name="value">待校验的名字</param>
    /// <param name="parameterName">抛异常时写进去的参数名</param>
    /// <returns>原样返回的 <paramref name="value"/></returns>
    public static string ValidateName(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value);
        return IsValidName(value) ? value : throw new ArgumentException($"'{value}' is not a valid AI name; expected '^[a-z0-9][a-z0-9._-]{{0,63}}$'.", parameterName);
    }

    /// <summary>
    /// 名字文法
    /// </summary>
    /// <returns>编译期生成的正则：1 到 64 个小写字母、数字或 <c>._-</c>，以字母或数字开头</returns>
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}\\z")]
    private static partial Regex Name();

    /// <summary>
    /// 工具名文法
    /// </summary>
    /// <returns>编译期生成的正则：1 到 64 个字母、数字、下划线或连字符</returns>
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}\\z")]
    private static partial Regex ToolName();
}
