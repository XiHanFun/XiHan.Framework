// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Domain.Specifications;

/// <summary>
/// <see cref="Specification{T}"/> 的工厂
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class Specification
{
    /// <summary>
    /// 恒真规约
    /// </summary>
    /// <typeparam name="T">判定对象的类型</typeparam>
    /// <returns>对任何对象都成立的规约，同一类型共用一个实例</returns>
    public static Specification<T> All<T>() => AllOf<T>.Instance;

    /// <summary>
    /// 用表达式创建规约
    /// </summary>
    /// <typeparam name="T">判定对象的类型</typeparam>
    /// <param name="criteria">判定条件</param>
    /// <returns>持有这个条件的规约</returns>
    public static Specification<T> Of<T>(Expression<Func<T, bool>> criteria) => new(criteria);

    /// <summary>
    /// 按类型缓存恒真规约，避免每次调用 <see cref="All{T}"/> 都新建实例
    /// </summary>
    /// <typeparam name="T">判定对象的类型</typeparam>
    private static class AllOf<T>
    {
        /// <summary>
        /// 该类型的恒真规约单例
        /// </summary>
        public static readonly Specification<T> Instance = new(static _ => true);
    }
}
