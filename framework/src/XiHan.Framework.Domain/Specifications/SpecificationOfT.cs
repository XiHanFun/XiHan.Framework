// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Domain.Specifications;

/// <summary>
/// 规约基类：持有表达式，惰性编译内存判定，提供 And / Or / Not 组合
/// </summary>
/// <typeparam name="T">候选对象类型</typeparam>
[ApiLevel(Stability.Stable, "5.0")]
public class Specification<T> : ISpecification<T>
{
    /// <summary>
    /// <see cref="Criteria"/> 编译后的委托
    /// </summary>
    /// <remarks>
    /// 首次内存判定时才编译，只交给查询提供器翻译的规约不付编译代价
    /// </remarks>
    private Func<T, bool>? _predicate;

    /// <summary>
    /// 用表达式创建规约
    /// </summary>
    /// <param name="criteria">判定条件</param>
    public Specification(Expression<Func<T, bool>> criteria)
    {
        Criteria = criteria ?? throw new ArgumentNullException(nameof(criteria));
    }

    /// <inheritdoc />
    public Expression<Func<T, bool>> Criteria { get; }

    /// <inheritdoc />
    public bool IsSatisfiedBy(T candidate) => (_predicate ??= Criteria.Compile())(candidate);

    /// <summary>
    /// 与
    /// </summary>
    /// <param name="other">另一个规约</param>
    /// <returns>两个条件都满足才成立的新规约</returns>
    public Specification<T> And(ISpecification<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new Specification<T>(Combine(Criteria, other.Criteria, Expression.AndAlso));
    }

    /// <summary>
    /// 或
    /// </summary>
    /// <param name="other">另一个规约</param>
    /// <returns>任一条件满足即成立的新规约</returns>
    public Specification<T> Or(ISpecification<T> other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new Specification<T>(Combine(Criteria, other.Criteria, Expression.OrElse));
    }

    /// <summary>
    /// 非
    /// </summary>
    /// <returns>条件取反的新规约</returns>
    public Specification<T> Not()
        => new(Expression.Lambda<Func<T, bool>>(Expression.Not(Criteria.Body), Criteria.Parameters));

    /// <summary>
    /// 用 <paramref name="merge"/> 把两个表达式的主体合并成一个新的 lambda
    /// </summary>
    /// <param name="left">左侧条件，合并后沿用它的参数</param>
    /// <param name="right">右侧条件</param>
    /// <param name="merge">合并两个主体的方式：与或或</param>
    /// <returns>合并后的条件</returns>
    private static Expression<Func<T, bool>> Combine(
        Expression<Func<T, bool>> left,
        Expression<Func<T, bool>> right,
        Func<Expression, Expression, BinaryExpression> merge)
    {
        // 两个 lambda 各有自己的参数；必须把右侧主体里的参数替换成左侧参数，合并后的表达式才只有一个参数，
        // 否则 LINQ 提供器（如 EF Core）无法翻译
        var parameter = left.Parameters[0];
        var rightBody = new ParameterReplacer(right.Parameters[0], parameter).Visit(right.Body);
        return Expression.Lambda<Func<T, bool>>(merge(left.Body, rightBody), parameter);
    }

    /// <summary>
    /// 把表达式树里的参数 <paramref name="from"/> 全部替换为 <paramref name="to"/>
    /// </summary>
    /// <param name="from">要替换掉的参数</param>
    /// <param name="to">换成的参数</param>
    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        /// <summary>
        /// 命中待替换参数时返回目标参数，其余节点交给基类处理
        /// </summary>
        /// <param name="node">访问到的参数节点</param>
        /// <returns>替换后的节点</returns>
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
