// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Domain.Specifications;

/// <summary>
/// 查询规约：同一条件既能在内存判定，也能交给查询提供器翻译
/// </summary>
/// <typeparam name="T">候选对象类型</typeparam>
[ApiLevel(Stability.Stable, "5.0")]
public interface ISpecification<T>
{
    /// <summary>
    /// 条件表达式
    /// </summary>
    Expression<Func<T, bool>> Criteria { get; }

    /// <summary>
    /// 在内存中判定
    /// </summary>
    /// <param name="candidate">待判定的对象</param>
    /// <returns>满足条件为真</returns>
    bool IsSatisfiedBy(T candidate);
}
