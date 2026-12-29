// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Primitives;

/// <summary>
/// <see cref="Maybe{T}"/> 的工厂方法
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class Maybe
{
    /// <summary>
    /// 创建有值的 <see cref="Maybe{T}"/>
    /// </summary>
    /// <remarks>
    /// 值不能为 <see langword="null"/>
    /// </remarks>
    /// <typeparam name="T">值的类型</typeparam>
    /// <param name="value">值，不能为 <see langword="null"/></param>
    /// <returns>有值的实例</returns>
    public static Maybe<T> Some<T>(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(value);
    }

    /// <summary>
    /// 创建无值的 <see cref="Maybe{T}"/>
    /// </summary>
    /// <typeparam name="T">值的类型</typeparam>
    /// <returns>无值的实例</returns>
    public static Maybe<T> None<T>() => default;

    /// <summary>
    /// 从可空引用创建：<see langword="null"/> 为无值
    /// </summary>
    /// <typeparam name="T">值的类型</typeparam>
    /// <param name="value">可能为 <see langword="null"/> 的引用</param>
    /// <returns>有值或无值的实例</returns>
    public static Maybe<T> From<T>(T? value)
        where T : class
        => value is null ? default : new(value);

    /// <summary>
    /// 从可空值类型创建：<see langword="null"/> 为无值
    /// </summary>
    /// <typeparam name="T">值的类型</typeparam>
    /// <param name="value">可能为 <see langword="null"/> 的值</param>
    /// <returns>有值或无值的实例</returns>
    public static Maybe<T> From<T>(T? value)
        where T : struct
        => value.HasValue ? new(value.Value) : default;
}
