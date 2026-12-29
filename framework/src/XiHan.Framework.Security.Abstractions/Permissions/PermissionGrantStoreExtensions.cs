// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Permissions;

/// <summary>
/// 授予存储的单主体写法
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class PermissionGrantStoreExtensions
{
    /// <summary>
    /// 取一个主体在租户下的有效授予
    /// </summary>
    /// <remarks>
    /// 等于只含这个主体的 <see cref="IPermissionGrantStore.GetManyAsync"/>；要读多个主体时直接调批量方法，不要在循环里调它
    /// </remarks>
    /// <param name="store">授予存储</param>
    /// <param name="subject">要查的主体</param>
    /// <param name="tenantId">当前调用的租户；不带租户时为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>这个主体的权限码集合；存储不可达时为对应的错误</returns>
    public static async ValueTask<Result<IReadOnlyCollection<string>>> GetGrantsAsync(this IPermissionGrantStore store, GrantSubject subject, string? tenantId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var read = await store.GetManyAsync([subject], tenantId, cancellationToken).ConfigureAwait(false);
        return read.Map(static grants => grants[0]);
    }
}
