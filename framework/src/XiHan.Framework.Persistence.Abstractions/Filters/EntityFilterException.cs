// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Filters;

/// <summary>
/// 实体过滤器给不出条件
/// </summary>
/// <remarks>
/// 过滤器返回失败时仓储抛出，携带那个错误；Transaction 阶段回滚并以 <see cref="Error"/> 结束调用，管道外原样抛出（RFC-0005「实体过滤器」第 4 条）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class EntityFilterException : FrameworkException
{
    /// <summary>
    /// 创建异常
    /// </summary>
    /// <param name="filter">过滤器名</param>
    /// <param name="error">过滤器返回的错误</param>
    public EntityFilterException(string filter, Error error)
        : base((error ?? throw new ArgumentNullException(nameof(error))).Code, $"Entity filter '{filter}' could not resolve its criteria: {error.Message}")
    {
        Filter = filter;
        Error = error;
    }

    /// <summary>
    /// 过滤器名
    /// </summary>
    public string Filter { get; }

    /// <summary>
    /// 过滤器返回的错误
    /// </summary>
    public Error Error { get; }
}
