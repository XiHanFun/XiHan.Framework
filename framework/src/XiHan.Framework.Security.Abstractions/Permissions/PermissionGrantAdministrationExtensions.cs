// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Permissions;

/// <summary>
/// 授予管理的单条便捷方法
/// </summary>
/// <remarks>
/// 单条是批量的特例，转调批量方法取第一项（批量优先第 1 条）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class PermissionGrantAdministrationExtensions
{
    /// <summary>
    /// 授予一条
    /// </summary>
    /// <param name="grants">授予管理</param>
    /// <param name="grant">要授予的权限授予</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功，或这一条的错误</returns>
    public static async ValueTask<Result> GrantAsync(this IPermissionGrantAdministration grants, PermissionGrant grant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(grant);
        // 转调批量方法，只有一项，取第一个结果
        var results = await grants.GrantAsync([grant], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    /// <summary>
    /// 撤销一条
    /// </summary>
    /// <remarks>
    /// 不存在返回 <see cref="SecurityErrors.GrantNotFound"/>
    /// </remarks>
    /// <param name="grants">授予管理</param>
    /// <param name="grant">要撤销的权限授予</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>成功，或这一条的错误</returns>
    public static async ValueTask<Result> RevokeAsync(this IPermissionGrantAdministration grants, PermissionGrant grant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(grant);
        // 转调批量方法，只有一项，取第一个结果
        var results = await grants.RevokeAsync([grant], cancellationToken).ConfigureAwait(false);
        return results[0];
    }
}
