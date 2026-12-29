// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.RateLimiting;

/// <summary>
/// 限流规则按哪些维度分区
/// </summary>
/// <remarks>
/// 可以组合；规范串按这里的次序写（RFC-0006「限流」第 3 条）。用到 <see cref="Tenant"/> 或 <see cref="Principal"/> 的规则在 Authorize 阶段开头判定，其余在 Resilience 阶段末尾
/// </remarks>
[Flags]
[ApiLevel(Stability.Preview, "5.0")]
public enum RateLimitDimensions
{
    /// <summary>
    /// 不分区：规则下的调用共用一个分区
    /// </summary>
    None = 0,

    /// <summary>
    /// 操作 ID
    /// </summary>
    Operation = 1,

    /// <summary>
    /// 来源地址：IPv4 整个地址，IPv6 前 64 位
    /// </summary>
    Address = 2,

    /// <summary>
    /// 租户 ID
    /// </summary>
    Tenant = 4,

    /// <summary>
    /// 已认证主体的认证方案与 ID
    /// </summary>
    Principal = 8,
}
