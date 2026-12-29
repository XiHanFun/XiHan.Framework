// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Primitives;

/// <summary>
/// 批量方法的逐项结果
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class ResultExtensions
{
    /// <summary>
    /// 逐项结果里的第一个失败
    /// </summary>
    /// <remarks>
    /// 用在「有一项失败就整批作废」的地方：把它作为调用结果返回，工作单元随之回滚
    /// </remarks>
    /// <param name="results">批量方法返回的逐项结果</param>
    /// <returns>第一个失败的结果；全部成功或没有任何项时为成功</returns>
    public static Result FirstFailure(this IEnumerable<Result> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        foreach (var result in results)
        {
            // 遇到第一个失败就返回，后面的不再看
            if (result.IsFailure)
            {
                return result;
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// 带值的逐项结果里的第一个失败
    /// </summary>
    /// <typeparam name="T">成功时的值类型</typeparam>
    /// <param name="results">批量方法返回的逐项结果</param>
    /// <returns>第一个失败项的错误；全部成功或没有任何项时为成功</returns>
    public static Result FirstFailure<T>(this IEnumerable<Result<T>> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        foreach (var result in results)
        {
            // 遇到第一个失败就返回，后面的不再看
            if (result.Error is { } error)
            {
                return error;
            }
        }

        return Result.Success();
    }
}
