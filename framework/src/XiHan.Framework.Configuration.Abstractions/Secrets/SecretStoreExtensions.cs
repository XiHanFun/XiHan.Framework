// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Abstractions.Secrets;

/// <summary>
/// 单条便捷方法
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class SecretStoreExtensions
{
    /// <summary>
    /// 读取一个密钥
    /// </summary>
    /// <param name="store">密钥库</param>
    /// <param name="name">密钥名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>密钥的值与版本；不存在、无权限或密钥库不可达时返回错误</returns>
    public static async ValueTask<Result<SecretValue>> GetAsync(this ISecretStore store, SecretName name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var lookups = await store.GetAsync([name], cancellationToken).ConfigureAwait(false);
        return lookups[0];
    }
}
