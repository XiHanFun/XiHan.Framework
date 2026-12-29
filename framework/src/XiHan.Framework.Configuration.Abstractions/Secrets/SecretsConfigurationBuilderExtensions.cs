// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Abstractions.Secrets;

/// <summary>
/// 密钥配置的构建器扩展
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class SecretsConfigurationBuilderExtensions
{
    /// <summary>
    /// 添加密钥配置源：构建时按 <see cref="SecretsConfigurationOptions.Mappings"/> 一次批量读取，可按 <see cref="SecretsConfigurationOptions.RefreshInterval"/> 重读
    /// </summary>
    /// <param name="builder">配置构建器</param>
    /// <param name="store">密钥库</param>
    /// <param name="options">键到密钥名的映射、加载超时与重读间隔等选项</param>
    /// <returns>传入的 <paramref name="builder"/>，便于链式调用</returns>
    public static IConfigurationBuilder AddXiHanSecrets(this IConfigurationBuilder builder, ISecretStore store, SecretsConfigurationOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.Add(new SecretsConfigurationSource(store, options));
    }
}
