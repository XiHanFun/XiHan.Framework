// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Scheduling.Abstractions.Jobs;

/// <summary>
/// 作业名（也用作领导选举的资源名）：<c>^[a-z0-9][a-z0-9._-]{0,127}$</c>
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public readonly partial record struct JobName
{
    /// <summary>
    /// 最大长度
    /// </summary>
    public const int MaxLength = 128;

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
    /// <param name="value">作业名文本</param>
    public JobName(string value)
    {
        _value = Validate(value);
    }

    /// <summary>
    /// 名字文本
    /// </summary>
    /// <remarks>
    /// <see langword="default"/> 值没有名字文本，读取抛出 <see cref="InvalidOperationException"/>（RFC-0001「标识值」）
    /// </remarks>
    public string Value => _value ?? throw new InvalidOperationException("The 'JobName' is the default value and has no text; create it with the constructor.");

    /// <summary>
    /// 从字符串显式创建
    /// </summary>
    /// <remarks>
    /// 不合法抛出 <see cref="ArgumentException"/>；会抛出的转换不做成隐式（RFC-0001「标识值」）
    /// </remarks>
    /// <param name="value">作业名文本</param>
    /// <returns>校验过的作业名</returns>
    public static explicit operator JobName(string value) => new(value);

    /// <summary>
    /// 是否合法
    /// </summary>
    /// <param name="value">要检查的文本</param>
    /// <returns>合法为真；<see langword="null"/> 为假</returns>
    public static bool IsValid([NotNullWhen(true)] string? value) => value is not null && Pattern().IsMatch(value);

    /// <summary>
    /// 校验并返回
    /// </summary>
    /// <remarks>
    /// 不合法抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="value">要校验的文本</param>
    /// <returns>原样返回的文本</returns>
    public static string Validate(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return IsValid(value)
            ? value
            : throw new ArgumentException($"Job name '{value}' is invalid: it must match ^[a-z0-9][a-z0-9._-]{{0,127}}$.", nameof(value));
    }

    /// <inheritdoc />
    public override string ToString() => _value ?? string.Empty;

    /// <summary>
    /// 名字的匹配
    /// </summary>
    /// <returns>编译期生成的正则</returns>
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,127}\\z")]
    private static partial Regex Pattern();
}
