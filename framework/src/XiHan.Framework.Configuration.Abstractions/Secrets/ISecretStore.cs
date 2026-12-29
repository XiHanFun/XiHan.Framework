// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Abstractions.Secrets;

/// <summary>
/// 密钥库（RFC-0014）
/// </summary>
/// <remarks>
/// 按名字批量读取，只读；写入与轮换属于运维工具，不在应用契约里
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface ISecretStore
{
    /// <summary>
    /// 批量读取，逐项结果与 <paramref name="names"/> 同序、等长，重复项各自作答，空集合返回空
    /// </summary>
    /// <remarks>
    /// 不存在 → <see cref="ConfigurationErrors.SecretNotFound"/>；无权限 → <see cref="ConfigurationErrors.SecretDenied"/>；不可达 → <see cref="ConfigurationErrors.SecretsUnavailable"/>
    /// </remarks>
    /// <param name="names">要读取的密钥名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="names"/> 一一对应的结果；读不到的项带着各自的错误</returns>
    ValueTask<IReadOnlyList<Result<SecretValue>>> GetAsync(IReadOnlyList<SecretName> names, CancellationToken cancellationToken);
}
