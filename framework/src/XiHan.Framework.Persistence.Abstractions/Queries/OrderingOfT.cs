// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Queries;

/// <summary>
/// 查询的一项排序
/// </summary>
/// <typeparam name="T">实体类型</typeparam>
/// <param name="KeySelector">排序键</param>
/// <param name="Descending">是否降序</param>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record Ordering<T>(Expression<Func<T, object?>> KeySelector, bool Descending)
{
    /// <summary>
    /// 升序的一项排序
    /// </summary>
    /// <param name="keySelector">排序键</param>
    public Ordering(Expression<Func<T, object?>> keySelector)
        : this(keySelector, false)
    {
    }
}
