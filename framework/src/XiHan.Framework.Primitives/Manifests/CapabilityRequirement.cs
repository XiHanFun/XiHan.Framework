// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace XiHan.Framework.Primitives.Manifests;

/// <summary>
/// 清单 <c>requires</c> 中的一项
/// </summary>
/// <remarks>
/// 依赖的能力、接口版本与是否可选。文本形式 <c>id@version[?]</c>，版本前允许 <c>^</c>（接口版本是整数，<c>^1</c> 与 <c>1</c> 等价）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record CapabilityRequirement
{
    /// <summary>
    /// 创建依赖
    /// </summary>
    /// <param name="id">能力 ID</param>
    /// <param name="version">接口版本，正整数</param>
    /// <remarks>
    /// 可选依赖经初始化器 <see cref="Optional"/> 声明：以后加字段只加属性，不改构造签名（ADR-0137）
    /// </remarks>
    public CapabilityRequirement(string id, int version)
    {
        Id = CapabilityId.Validate(id);
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        Version = version;
    }

    /// <summary>
    /// 能力 ID
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// 接口版本
    /// </summary>
    public int Version { get; }

    /// <summary>
    /// 是否可选
    /// </summary>
    /// <remarks>
    /// 可选依赖缺失不阻止启动，特性进入 Degraded
    /// </remarks>
    public bool Optional { get; init; }

    /// <summary>
    /// 声明是否满足本依赖：能力 ID 相同且接口版本相同
    /// </summary>
    /// <param name="declaration">某个包提供的能力</param>
    /// <returns>能满足本依赖时为真</returns>
    public bool IsSatisfiedBy(CapabilityDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        return string.Equals(declaration.Id, Id, StringComparison.Ordinal) && declaration.Version == Version;
    }

    /// <summary>
    /// 解析 <c>id@version[?]</c> 形式，例如 <c>multitenancy.context@^1?</c>
    /// </summary>
    /// <param name="text">依赖文本</param>
    /// <returns>能力依赖；格式不合法时抛出</returns>
    public static CapabilityRequirement Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryParse(text, out var requirement)
            ? requirement
            : throw new ArgumentException($"'{text}' is not a valid capability requirement; expected '<capability-id>@[^]<version>[?]'.", nameof(text));
    }

    /// <summary>
    /// 尝试解析 <c>id@version[?]</c> 形式
    /// </summary>
    /// <param name="text">依赖文本；可以为 <see langword="null"/></param>
    /// <param name="requirement">解析出的能力依赖；不合法时为 <see langword="null"/></param>
    /// <returns>解析成功时为真</returns>
    public static bool TryParse(string? text, [NotNullWhen(true)] out CapabilityRequirement? requirement)
    {
        requirement = null;
        // 没有文本，不算合法的依赖
        if (text is null)
        {
            return false;
        }

        // 先剥掉末尾的可选标记，再按 '@' 拆分能力 ID 与版本
        var optional = text.EndsWith('?');
        var body = optional ? text[..^1] : text;
        var at = body.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || !CapabilityId.IsValid(body[..at]))
        {
            return false;
        }

        // 接口版本是整数，'^' 只是兼容 SemVer 习惯的书写，语义上与不带前缀相同
        var versionText = body[(at + 1)..];
        if (versionText.StartsWith('^'))
        {
            versionText = versionText[1..];
        }

        // 版本是不带前导零、符号与空白的正整数，在 32 位范围内（ADR-0236）
        if (!InterfaceVersionText.TryParse(versionText, out var version))
        {
            return false;
        }

        requirement = new CapabilityRequirement(body[..at], version) { Optional = optional };
        return true;
    }

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Id}@{Version}{(Optional ? "?" : string.Empty)}");
}
