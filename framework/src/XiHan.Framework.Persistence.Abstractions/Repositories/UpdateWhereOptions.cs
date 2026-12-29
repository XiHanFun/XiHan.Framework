// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Repositories;

/// <summary>
/// 按条件更新的选项
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record UpdateWhereOptions
{
    /// <summary>
    /// 缺省选项：算一次修改
    /// </summary>
    public static UpdateWhereOptions Default { get; } = new();

    /// <summary>
    /// 这次更新是否算修改了实体
    /// </summary>
    /// <remarks>
    /// 缺省为真：写修改时间、换并发戳，之后拿旧数据的 <c>UpdateAsync</c> 按并发冲突返回。为假时两者都不动，也不记差异日志，给下载次数、最近使用时间这类列用；这样改的值仍可能被别人的整行更新用旧值盖掉
    /// </remarks>
    public bool AsModification { get; init; } = true;
}
