// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.MultiTenancy.Abstractions;

/// <summary>
/// 多租户错误码
/// </summary>
/// <remarks>
/// 登记在 <c>spec/conventions/error-codes.md</c>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class MultiTenancyErrors
{
    /// <summary>
    /// 租户 ID 不合法
    /// </summary>
    public const string InvalidTenantId = "MULTITENANCY_VALIDATION_001";

    /// <summary>
    /// 调用必须带租户但没有解析到
    /// </summary>
    public const string MissingTenant = "MULTITENANCY_VALIDATION_002";

    /// <summary>
    /// 租户不存在
    /// </summary>
    public const string NotFound = "MULTITENANCY_NOTFOUND_001";

    /// <summary>
    /// 租户已禁用
    /// </summary>
    public const string Disabled = "MULTITENANCY_DENIED_001";

    /// <summary>
    /// 租户存储容量已满
    /// </summary>
    public const string CapacityExceeded = "MULTITENANCY_UNAVAILABLE_001";

    /// <summary>
    /// 租户分片无法解析（租户存储不可达）
    /// </summary>
    public const string ShardUnavailable = "MULTITENANCY_UNAVAILABLE_002";

    /// <summary>
    /// 租户存储不可达（连接、超时、事务失败）
    /// </summary>
    public const string StoreUnavailable = "MULTITENANCY_UNAVAILABLE_003";

    /// <summary>
    /// 租户列表查询不合法（每页条数越界、续页令牌无效）
    /// </summary>
    public const string QueryInvalid = "MULTITENANCY_VALIDATION_003";

    /// <summary>
    /// 已认证主体带多个值不同的租户声明
    /// </summary>
    /// <remarks>
    /// 签发方给出了矛盾的身份，取哪个都可能是错的租户，不取其中任何一个（ADR-0218）
    /// </remarks>
    public const string ClaimsConflict = "MULTITENANCY_VALIDATION_004";

    /// <summary>
    /// 租户 ID 属于已删除的租户，不能再新建
    /// </summary>
    /// <remarks>
    /// 删除租户留墓碑：按租户 ID 归属的数据不随删除清理，复用 ID 的新租户会接手（ADR-0225）
    /// </remarks>
    public const string IdRetired = "MULTITENANCY_CONFLICT_001";
}
