// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Domain.Specifications;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Filters;

/// <summary>
/// 实体过滤器给出的条件
/// </summary>
/// <remarks>
/// 不限制、不匹配任何行，或者一条规约，经 <see cref="EntityFilterCriteria"/> 创建。规约既要能交给查询提供器翻译，也要能内存判定（RFC-0005「实体过滤器」第 3 条）
/// </remarks>
/// <typeparam name="TEntity">实体类型</typeparam>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class EntityFilterCriteria<TEntity>
    where TEntity : class
{
    /// <summary>
    /// 创建条件
    /// </summary>
    /// <param name="specification">行要满足的规约；不限制或不匹配任何行时为 <see langword="null"/></param>
    /// <param name="matchesNothing">是否一行都不放行</param>
    internal EntityFilterCriteria(ISpecification<TEntity>? specification, bool matchesNothing)
    {
        Specification = specification;
        MatchesNothing = matchesNothing;
    }

    /// <summary>
    /// 满足规约的行
    /// </summary>
    /// <remarks>
    /// 不限制与不匹配任何行时为 <see langword="null"/>
    /// </remarks>
    public ISpecification<TEntity>? Specification { get; }

    /// <summary>
    /// 是否不匹配任何行
    /// </summary>
    public bool MatchesNothing { get; }

    /// <summary>
    /// 是否不限制
    /// </summary>
    public bool IsUnrestricted => Specification is null && !MatchesNothing;
}
