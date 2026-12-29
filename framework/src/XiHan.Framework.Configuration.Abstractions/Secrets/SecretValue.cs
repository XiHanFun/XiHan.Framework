// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Abstractions.Secrets;

/// <summary>
/// 一个密钥的值与版本
/// </summary>
/// <remarks>
/// <see cref="ToString"/> 固定返回遮蔽文本，防止值进入日志或异常消息
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class SecretValue
{
    /// <summary>
    /// 遮蔽文本
    /// </summary>
    public const string Redacted = "***";

    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// <c>version</c> 取 <c>null</c>
    /// </remarks>
    /// <param name="value">密钥的明文，可以是空字符串</param>
    public SecretValue(string value)
        : this(value, null)
    {
    }

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="value">密钥的明文，可以是空字符串</param>
    /// <param name="version">密钥的版本；密钥库没有版本时为 <see langword="null"/></param>
    public SecretValue(string value, string? version)
    {
        Value = value ?? throw new ArgumentNullException(nameof(value));
        Version = version;
    }

    /// <summary>
    /// 值
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// 版本
    /// </summary>
    /// <remarks>
    /// 密钥库不提供时为 <see langword="null"/>
    /// </remarks>
    public string? Version { get; }

    /// <inheritdoc />
    public override string ToString() => Redacted;
}
