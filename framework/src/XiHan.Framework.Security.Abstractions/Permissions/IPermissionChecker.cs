// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Permissions;

/// <summary>
/// 判定主体是否持有权限
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public interface IPermissionChecker
{
    /// <summary>
    /// 判定
    /// </summary>
    /// <remarks>
    /// 成功的 <see langword="true"/> / <see langword="false"/> 是持有 / 不持有；授予存储、授予来源或收窄过滤器失败时原样返回该失败（如 <see cref="SecurityErrors.StoreUnavailable"/>），调用方不得把失败当作不持有
    /// </remarks>
    /// <param name="security">当前调用的主体与租户</param>
    /// <param name="permission">权限码</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>是否持有；判定不了时为对应的错误</returns>
    ValueTask<Result<bool>> HasPermissionAsync(SecurityContext security, string permission, CancellationToken cancellationToken);
}
