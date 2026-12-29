// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions;

/// <summary>
/// 持久化子系统的能力 ID 与接口版本
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class PersistenceCapabilities
{
    /// <summary>
    /// 关系型持久化：仓储、工作单元、迁移
    /// </summary>
    public const string Relational = "persistence.relational";

    /// <summary>
    /// 文档型持久化
    /// </summary>
    public const string Document = "persistence.document";

    /// <summary>
    /// 当前接口版本
    /// </summary>
    public const int Version = 1;
}
