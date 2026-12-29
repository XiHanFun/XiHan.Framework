// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Permissions;

/// <summary>
/// 权限授予存储，Provider 实现它
/// </summary>
/// <remarks>
/// 只有批量读取：判定一次权限要读用户与它的全部角色，一次调用读完（批量优先）；单个主体的写法是扩展方法 <see cref="PermissionGrantStoreExtensions.GetGrantsAsync"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public interface IPermissionGrantStore
{
    /// <summary>
    /// 取一组主体在租户下的有效授予
    /// </summary>
    /// <remarks>
    /// 结果与 <paramref name="subjects"/> 等长、顺序一致，每项是该主体对这次调用生效的授予：<paramref name="tenantId"/> 为 <see langword="null"/> 时是平台授予，否则是每个租户的授予加该租户的授予（<see cref="PermissionGrant.VisibleScopes"/>，ADR-0197），<paramref name="tenantId"/> 是 <see cref="PermissionGrant.AnyTenant"/> 时抛出 <see cref="ArgumentException"/>；没有授予的主体是空集合；重复的主体各得一份相同的结果；空集合不访问后端，返回空列表。
    /// 存储不可达（连接、超时、事务失败）整批返回 <see cref="SecurityErrors.StoreUnavailable"/>，不能以空集合代替：空集合会被判定为不持有（403），故障必须以 503 结束
    /// </remarks>
    /// <param name="subjects">要查的主体，可以重复</param>
    /// <param name="tenantId">当前调用的租户；不带租户时为 <see langword="null"/></param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>与 <paramref name="subjects"/> 一一对应的权限码集合；存储不可达时为对应的错误</returns>
    ValueTask<Result<IReadOnlyList<IReadOnlyCollection<string>>>> GetManyAsync(IReadOnlyList<GrantSubject> subjects, string? tenantId, CancellationToken cancellationToken);
}
