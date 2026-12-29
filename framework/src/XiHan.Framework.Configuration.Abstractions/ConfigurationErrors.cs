// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Abstractions;

/// <summary>
/// 配置子系统的错误码
/// </summary>
/// <remarks>
/// 登记在 <c>spec/conventions/error-codes.md</c>。选项与名字不合法是编程错误，在构造时抛出
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class ConfigurationErrors
{
    /// <summary>
    /// 远程配置的命名空间不存在
    /// </summary>
    public const string NamespaceNotFound = "CONFIGURATION_NOTFOUND_001";

    /// <summary>
    /// 密钥不存在
    /// </summary>
    public const string SecretNotFound = "CONFIGURATION_NOTFOUND_002";

    /// <summary>
    /// 远程配置不可达或超时
    /// </summary>
    public const string RemoteUnavailable = "CONFIGURATION_UNAVAILABLE_001";

    /// <summary>
    /// 密钥库不可达或超时
    /// </summary>
    public const string SecretsUnavailable = "CONFIGURATION_UNAVAILABLE_002";

    /// <summary>
    /// 没有读取该密钥的权限
    /// </summary>
    public const string SecretDenied = "CONFIGURATION_DENIED_001";

    /// <summary>
    /// 远程配置文档不是声明的格式
    /// </summary>
    public const string DocumentInvalid = "CONFIGURATION_VALIDATION_001";
}
