// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Serialization;

namespace XiHan.Framework.Workflow.Abstractions.Activities;

/// <summary>
/// 活动类型名
/// </summary>
/// <remarks>
/// <c>^[A-Za-z][A-Za-z0-9._-]{0,63}$</c>；内置活动用 PascalCase 名（<c>Start</c>、<c>UserTask</c>）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
[JsonConverter(typeof(ActivityTypeJsonConverter))]
public readonly partial record struct ActivityType
{
    /// <summary>
    /// 最大长度
    /// </summary>
    public const int MaxLength = 64;

    /// <summary>
    /// 校验过的文本
    /// </summary>
    /// <remarks>
    /// 只有 <see langword="default"/> 值为 <see langword="null"/>
    /// </remarks>
    private readonly string? _value;

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// 不合法抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="value">类型名文本：ASCII 字母开头，后接至多 63 个字母、数字、<c>.</c>、<c>_</c> 或 <c>-</c></param>
    public ActivityType(string value)
    {
        _value = Validate(value);
    }

    /// <summary>
    /// 类型名文本
    /// </summary>
    /// <remarks>
    /// <see langword="default"/> 值没有类型名文本，读取抛出 <see cref="InvalidOperationException"/>（RFC-0001「标识值」）
    /// </remarks>
    public string Value => _value ?? throw new InvalidOperationException("The 'ActivityType' is the default value and has no text; create it with the constructor.");

    /// <summary>
    /// 从字符串显式创建
    /// </summary>
    /// <remarks>
    /// 不合法抛出 <see cref="ArgumentException"/>；会抛出的转换不做成隐式（RFC-0001「标识值」）
    /// </remarks>
    /// <param name="value">类型名文本</param>
    /// <returns>校验过的活动类型名</returns>
    public static explicit operator ActivityType(string value) => new(value);

    /// <summary>
    /// 是否合法
    /// </summary>
    /// <param name="value">要检查的文本</param>
    /// <returns>符合类型名的写法为真；<see langword="null"/> 为假</returns>
    public static bool IsValid([NotNullWhen(true)] string? value) => value is not null && Pattern().IsMatch(value);

    /// <summary>
    /// 校验并返回
    /// </summary>
    /// <remarks>
    /// 不合法抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="value">类型名文本</param>
    /// <returns>原样返回 <paramref name="value"/></returns>
    public static string Validate(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return IsValid(value)
            ? value
            : throw new ArgumentException($"Activity type '{value}' is invalid: it must match ^[A-Za-z][A-Za-z0-9._-]{{0,63}}$.", nameof(value));
    }

    /// <inheritdoc />
    public override string ToString() => _value ?? string.Empty;

    /// <summary>
    /// 类型名的匹配
    /// </summary>
    /// <returns>编译期生成的正则，整串匹配</returns>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]{0,63}\\z")]
    private static partial Regex Pattern();
}
