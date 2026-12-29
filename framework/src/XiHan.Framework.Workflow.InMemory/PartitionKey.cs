// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Workflow.InMemory;

/// <summary>
/// 分区里的一条记录的键：分区（平台为空串）加记录 ID
/// </summary>
/// <remarks>
/// 合法的租户 ID 不是空串（RFC-0007），空串留给平台不会撞上租户。各分区的 ID 互不相干：一个分区里的写入碰不到另一个分区里同 ID 的记录
/// </remarks>
/// <param name="Tenant">分区：租户 ID，平台为空串</param>
/// <param name="Id">记录 ID</param>
internal readonly record struct PartitionKey(string Tenant, string Id)
{
    /// <summary>
    /// 分区名：租户 ID，平台（空）为空串
    /// </summary>
    /// <param name="tenantId">租户 ID；平台为 <see langword="null"/></param>
    /// <returns>分区名</returns>
    public static string Of(string? tenantId) => tenantId ?? string.Empty;

    /// <summary>
    /// 分区里某条记录的键
    /// </summary>
    /// <param name="tenantId">租户 ID，即分区；平台为 <see langword="null"/></param>
    /// <param name="id">记录 ID</param>
    /// <returns>分区加记录 ID 的键</returns>
    public static PartitionKey In(string? tenantId, string id) => new(Of(tenantId), id);

    /// <summary>
    /// 写入的记录属于的租户必须等于写入的分区：不一致是调用方的编程错误，不替它改写
    /// </summary>
    /// <param name="tenantId">写入的分区</param>
    /// <param name="ownerTenantId">记录自己带的租户 ID</param>
    /// <param name="kind">记录的种类，只用于错误消息</param>
    /// <param name="id">记录 ID，只用于错误消息</param>
    public static void EnsureOwned(string? tenantId, string? ownerTenantId, string kind, string id)
    {
        if (!string.Equals(tenantId, ownerTenantId, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The {kind} '{id}' belongs to tenant '{ownerTenantId}' but was written into the partition of tenant '{tenantId}'.", nameof(ownerTenantId));
        }
    }
}
